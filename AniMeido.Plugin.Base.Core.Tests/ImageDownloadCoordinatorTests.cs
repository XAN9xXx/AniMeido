using System.Net;
using System.Net.Http.Headers;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class ImageDownloadCoordinatorTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpiredFailuresClearedByAnotherImage_DoNotReturnAfterClockCorrection(bool alreadyCached)
    {
        using var temp = new TempDirectory();
        var time = new ServiceTestTime();
        var recovered = false;
        using var handler = new DelegateHandler((_, request, _) => Task.FromResult(
            recovered || request.RequestUri!.AbsolutePath == "/current.jpg"
                ? ImageResponse()
                : new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var http = new HttpClient(handler);
        var cooldown = TimeSpan.FromSeconds(30);
        await using var coordinator = new ImageDownloadCoordinator(
            temp.Path, http, retryDelay: TimeSpan.Zero, failureCooldown: cooldown, time: time);
        Task<ImageDownloadResult> Load(int id) => coordinator.GetOrDownloadAsync(
            ImageCacheKey.Cover(id), TestUrl(id == 21 ? "current" : id.ToString()));

        if (alreadyCached) Assert.True((await Load(21)).IsSuccess);
        for (var id = 1; id <= 20; id++)
            Assert.Equal(ImageDownloadStatus.Failed, (await Load(id)).Status);

        recovered = true;
        time.Advance(cooldown);
        Assert.True((await Load(21)).IsSuccess);
        Assert.Equal(21, handler.CallCount);

        // 如果只清理当前键，校时后其他图片仍会命中旧的失败记录。
        time.AdjustUtc(-cooldown);
        for (var id = 1; id <= 20; id++)
            Assert.True((await Load(id)).IsSuccess);
        Assert.Equal(41, handler.CallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownWaitsForActualDownloadAfterSubscribersLeave(bool clearCache)
    {
        using var temp = new TempDirectory();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelegateHandler(async (_, _, token) =>
        {
            using var registration = token.Register(() => cancelled.TrySetResult());
            started.TrySetResult();
            // 模拟已经收到取消但仍在收尾的 I/O。
            await release.Task;
            return ImageResponse();
        });
        var coordinator = CreateCoordinator(temp.Path, handler);
        using var cancellation = new CancellationTokenSource();
        var download = coordinator.GetOrDownloadAsync(ImageCacheKey.Cover(1), TestUrl("1"), cancellation.Token);
        Task rejected = Task.CompletedTask;
        try
        {
            await started.Task.WaitAsync(Budget);
            cancellation.Cancel();
            Assert.Equal(ImageDownloadStatus.Cancelled, (await download.WaitAsync(Budget)).Status);
            if (clearCache)
                coordinator.ClearAll();

            var shutdown = coordinator.DisposeAsync().AsTask();
            await cancelled.Task.WaitAsync(Budget);
            Assert.False(shutdown.IsCompleted);
            Assert.Same(shutdown, coordinator.DisposeAsync().AsTask());
            var afterShutdown = coordinator.GetOrDownloadAsync(ImageCacheKey.Cover(2), TestUrl("2"));
            rejected = afterShutdown;
            Assert.Equal(ImageDownloadStatus.Cancelled, (await afterShutdown.WaitAsync(Budget)).Status);
            release.TrySetResult();
            await shutdown.WaitAsync(Budget);
            Assert.False(coordinator.HasLocalCache(ImageCacheKey.Cover(1)));
        }
        finally
        {
            release.TrySetResult();
            await coordinator.DisposeAsync().AsTask().WaitAsync(Budget);
            await ObserveAsync(Task.WhenAll(download, rejected)).WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task ExpiringAnOlderFailureDoesNotReleaseTheCooldownAfterAManualRetry()
    {
        using var temp = new TempDirectory();
        var time = new ServiceTestTime();
        using var handler = new DelegateHandler((call, _, _) =>
            Task.FromResult(call <= 2 ? new HttpResponseMessage(HttpStatusCode.NotFound) : ImageResponse()));
        using var http = new HttpClient(handler);
        await using var coordinator = new ImageDownloadCoordinator(
            temp.Path, http, failureCooldown: TimeSpan.FromSeconds(10), time: time);
        var key = ImageCacheKey.Cover(1);
        Task<ImageDownloadResult> RequestAsync() => coordinator.GetOrDownloadAsync(key, TestUrl("1"));

        Assert.Equal(ImageDownloadStatus.Failed, (await RequestAsync()).Status);
        time.Advance(TimeSpan.FromSeconds(5));
        coordinator.Invalidate(key);
        Assert.Equal(ImageDownloadStatus.Failed, (await RequestAsync()).Status);

        // 第一次失败已过期，手动重试产生的第二次失败仍有五秒冷却。
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(ImageDownloadStatus.Failed, (await RequestAsync()).Status);
        Assert.Equal(2, handler.CallCount);

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.True((await RequestAsync()).IsSuccess);
        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task DiskBudgetCombinesCoversAndAvatarsAndEvictsOldestFirstToEightyPercent()
    {
        using var temp = new TempDirectory();
        using var http = new HttpClient(new StubHttpHandler(_ => throw new InvalidOperationException("磁盘维护不应联网")));
        await using var coordinator = new ImageDownloadCoordinator(temp.Path, http);
        var oldest = coordinator.GetLocalPath(ImageCacheKey.Avatar(TestUrl("avatar")));
        var middle = coordinator.GetLocalPath(ImageCacheKey.Cover(1));
        var newest = coordinator.GetLocalPath(ImageCacheKey.Cover(2));
        var pending = $"{middle}.tmp.in-progress";
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await WriteAsync(oldest, 10, 1);
        await WriteAsync(middle, 30, 2);
        await WriteAsync(newest, 70, 3);
        await WriteAsync(pending, 200, 0);

        await coordinator.EvictIfNeededAsync(maxBytes: 110);
        Assert.Equal((3, 110d / 1024 / 1024), coordinator.GetCacheStats());
        Assert.True(File.Exists(oldest));

        // 仅删最旧的文件就能回到上限，但还没达到目标水位。
        await coordinator.EvictIfNeededAsync(maxBytes: 100);
        Assert.False(File.Exists(oldest));
        Assert.False(File.Exists(middle));
        Assert.True(File.Exists(newest));
        Assert.Equal((1, 70d / 1024 / 1024), coordinator.GetCacheStats());

        coordinator.ClearAll();
        Assert.False(File.Exists(newest));
        Assert.True(File.Exists(pending));
        Assert.Equal((0, 0d), coordinator.GetCacheStats());

        async Task WriteAsync(string path, int bytes, int day)
        {
            await File.WriteAllBytesAsync(path, new byte[bytes]);
            File.SetLastWriteTimeUtc(path, start.AddDays(day));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5 * 1024 * 1024 + 1)]
    public async Task InvalidStreamedLengthNeverPublishesAPartialFile(int length)
    {
        using var temp = new TempDirectory();
        using var handler = new DelegateHandler((_, _, _) =>
        {
            var content = new ByteArrayContent(new byte[length]);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            content.Headers.ContentLength = null;
            Assert.Null(content.Headers.ContentLength);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        await using var coordinator = CreateCoordinator(temp.Path, handler);

        var result = await coordinator.GetOrDownloadAsync(ImageCacheKey.Cover(17), TestUrl("17"));

        Assert.Equal(ImageDownloadStatus.Failed, result.Status);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("http://images.test/cover.jpg")]
    [InlineData("https://other.test/cover.jpg")]
    public async Task RejectedLocationsNeverReachTheTransport(string url)
    {
        using var temp = new TempDirectory();
        using var handler = new DelegateHandler((_, _, _) => Task.FromResult(ImageResponse()));
        using var http = new HttpClient(handler);
        await using var coordinator = new ImageDownloadCoordinator(
            temp.Path, http, uriValidator: uri => uri.Host == "images.test");

        var result = await coordinator.GetOrDownloadAsync(ImageCacheKey.Cover(18), url);

        Assert.Equal(ImageDownloadStatus.Failed, result.Status);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task SameKey_CoalescesConcurrentRequests()
    {
        using var temp = new TempDirectory();
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelegateHandler(async (_, _, token) =>
        {
            await release.Task.WaitAsync(token);
            return ImageResponse();
        });
        var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Cover(42);

        var first = coordinator.GetOrDownloadAsync(key, TestUrl("42"));
        var second = coordinator.GetOrDownloadAsync(key, TestUrl("42"));
        try
        {
            release.SetResult();
            var results = await Task.WhenAll(first, second).WaitAsync(Budget);
            Assert.All(results, result => Assert.True(result.IsSuccess));
            Assert.Equal(1, handler.CallCount);
        }
        finally
        {
            release.TrySetResult();
            await coordinator.DisposeAsync().AsTask().WaitAsync(Budget);
            await ObserveAsync(Task.WhenAll(first, second)).WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task CancellingOneSubscriber_DoesNotCancelSharedDownload()
    {
        using var temp = new TempDirectory();
        var requestStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelegateHandler(async (_, _, token) =>
        {
            requestStarted.TrySetResult();
            await release.Task.WaitAsync(token);
            return ImageResponse();
        });
        var coordinator = CreateCoordinator(temp.Path, handler);
        using var cancellation = new CancellationTokenSource();
        var key = ImageCacheKey.Cover(7);

        var cancelled = coordinator.GetOrDownloadAsync(
            key,
            TestUrl("7"),
            cancellation.Token);
        var retained = coordinator.GetOrDownloadAsync(key, TestUrl("7"));
        try
        {
            await requestStarted.Task.WaitAsync(Budget);
            cancellation.Cancel();
            var cancelledResult = await cancelled.WaitAsync(Budget);
            release.SetResult();
            var retainedResult = await retained.WaitAsync(Budget);

            Assert.Equal(ImageDownloadStatus.Cancelled, cancelledResult.Status);
            Assert.True(retainedResult.IsSuccess);
            Assert.Equal(1, handler.CallCount);
        }
        finally
        {
            release.TrySetResult();
            await coordinator.DisposeAsync().AsTask().WaitAsync(Budget);
            await ObserveAsync(Task.WhenAll(cancelled, retained)).WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task LastSubscriberCancellation_ReleasesDownloadSlot()
    {
        using var temp = new TempDirectory();
        var firstStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelegateHandler(async (call, _, token) =>
        {
            if (call == 1)
            {
                firstStarted.SetResult();
                await release.Task.WaitAsync(token);
            }
            secondStarted.TrySetResult();
            return ImageResponse();
        });
        var coordinator = CreateCoordinator(temp.Path, handler, maxConcurrency: 1);
        using var cancellation = new CancellationTokenSource();

        var obsolete = coordinator.GetOrDownloadAsync(
            ImageCacheKey.Cover(1),
            TestUrl("1"),
            cancellation.Token);
        Task current = Task.CompletedTask;
        try
        {
            await firstStarted.Task.WaitAsync(Budget);
            var next = coordinator.GetOrDownloadAsync(ImageCacheKey.Cover(2), TestUrl("2"));
            current = next;
            cancellation.Cancel();

            await secondStarted.Task.WaitAsync(Budget);
            Assert.Equal(ImageDownloadStatus.Cancelled, (await obsolete.WaitAsync(Budget)).Status);
            Assert.True((await next.WaitAsync(Budget)).IsSuccess);
        }
        finally
        {
            release.TrySetResult();
            await coordinator.DisposeAsync().AsTask().WaitAsync(Budget);
            await ObserveAsync(Task.WhenAll(obsolete, current)).WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task TransientFailure_RetriesOnceAfterTheConfiguredDelay()
    {
        using var temp = new TempDirectory();
        using var handler = new DelegateHandler((call, _, _) => Task.FromResult(
            call == 1
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : ImageResponse()));
        using var http = new HttpClient(handler);
        var time = new ServiceTestTime();
        var delay = TimeSpan.FromSeconds(2);
        await using var coordinator = new ImageDownloadCoordinator(temp.Path, http, retryDelay: delay, time: time);

        var request = coordinator.GetOrDownloadAsync(ImageCacheKey.Cover(3), TestUrl("3"));
        await time.WaitForDelayAsync(delay);
        time.Advance(delay - TimeSpan.FromTicks(1));
        Assert.Equal(1, handler.CallCount);
        Assert.False(request.IsCompleted);

        time.Advance(TimeSpan.FromTicks(1));
        Assert.True((await request.WaitAsync(Budget)).IsSuccess);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task AnotherWriterCanFillTheCacheDuringRetryDelay()
    {
        using var temp = new TempDirectory();
        using var http = new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("offline")));
        var time = new ServiceTestTime();
        var delay = TimeSpan.FromSeconds(2);
        await using var coordinator = new ImageDownloadCoordinator(temp.Path, http, retryDelay: delay, time: time);
        var key = ImageCacheKey.Cover(33);
        var path = coordinator.GetLocalPath(key);

        var pending = coordinator.GetOrDownloadAsync(key, TestUrl("33"));
        await time.WaitForDelayAsync(delay);
        await File.WriteAllBytesAsync(path, [3, 4, 5]);
        time.Advance(delay);

        var result = await pending.WaitAsync(Budget);
        Assert.Equal(ImageDownloadStatus.Success, result.Status);
        Assert.Equal(path, result.LocalPath);
        Assert.Equal(new byte[] { 3, 4, 5 }, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedStreamDropsItsPartialBytesBeforeRetry(bool recovers)
    {
        using var temp = new TempDirectory();
        using var handler = new DelegateHandler((attempt, _, _) =>
        {
            if (attempt > 1 && recovers) return Task.FromResult(ImageResponse());
            return Task.FromResult(StreamResponse(new InterruptedStream()));
        });
        await using var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Avatar(TestUrl("portrait"));
        var result = await coordinator.GetOrDownloadAsync(key, TestUrl("portrait")).WaitAsync(Budget);

        Assert.Equal(recovers ? ImageDownloadStatus.Success : ImageDownloadStatus.Failed, result.Status);
        Assert.Equal(2, handler.CallCount);
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*.tmp.*", SearchOption.AllDirectories));
        if (recovers)
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, await File.ReadAllBytesAsync(result.LocalPath!));
        else
            Assert.False(coordinator.HasLocalCache(key));
    }

    [Fact]
    public async Task ClearAfterTheLastBytePreventsPublishingAnOldGeneration()
    {
        using var temp = new TempDirectory();
        var body = new ClosingStream();
        using var handler = new DelegateHandler((_, _, _) => Task.FromResult(StreamResponse(body)));
        await using var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Cover(32);
        var cleared = false;
        // 输入流关闭时最后一批字节已写完，之后不能仅靠取消读取阻止旧图片重新出现。
        body.Closing = () =>
        {
            coordinator.ClearAll();
            cleared = true;
        };

        var result = await coordinator.GetOrDownloadAsync(key, TestUrl("32")).WaitAsync(Budget);

        Assert.True(cleared);
        Assert.Equal(ImageDownloadStatus.Cancelled, result.Status);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(Directory.EnumerateFiles(temp.Path, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task MissingCacheDirectoryIsEmptyAndRecreatedForTheNextDownload()
    {
        using var temp = new TempDirectory();
        var cache = Path.Combine(temp.Path, "images");
        using var handler = new DelegateHandler((_, _, _) => Task.FromResult(ImageResponse()));
        await using var coordinator = CreateCoordinator(cache, handler);
        Directory.Delete(Path.Combine(cache, "avatars"));
        Directory.Delete(cache);

        Assert.Equal((0, 0d), coordinator.GetCacheStats());
        await coordinator.EvictIfNeededAsync(0);
        coordinator.ClearAll();

        var url = TestUrl("restored");
        var result = await coordinator.GetOrDownloadAsync(ImageCacheKey.Avatar(url), url);
        Assert.True(result.IsSuccess);
        Assert.True(File.Exists(result.LocalPath));
    }

    [Fact]
    public async Task TerminalFailure_UsesCooldownWithoutRetrying()
    {
        using var temp = new TempDirectory();
        var handler = new DelegateHandler((_, _, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.NotFound)));
        await using var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Cover(4);

        var first = await coordinator.GetOrDownloadAsync(key, TestUrl("4"));
        var second = await coordinator.GetOrDownloadAsync(key, TestUrl("4"));

        Assert.Equal(ImageDownloadStatus.Failed, first.Status);
        Assert.Equal(ImageDownloadStatus.Failed, second.Status);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task InvalidContentType_IsTerminalAndDoesNotRetry()
    {
        using var temp = new TempDirectory();
        var handler = new DelegateHandler((_, _, _) =>
        {
            var content = new StringContent("not an image");
            content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
            });
        });
        await using var coordinator = CreateCoordinator(temp.Path, handler);

        var result = await coordinator.GetOrDownloadAsync(
            ImageCacheKey.Cover(40),
            TestUrl("40"));

        Assert.Equal(ImageDownloadStatus.Failed, result.Status);
        Assert.Equal(1, handler.CallCount);
        Assert.False(coordinator.HasLocalCache(ImageCacheKey.Cover(40)));
    }

    [Fact]
    public async Task SvgPlaceholder_IsTransientAndIsNotCachedAsCover()
    {
        using var temp = new TempDirectory();
        var handler = new DelegateHandler((_, _, _) =>
        {
            var content = new StringContent("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
            content.Headers.ContentType = new MediaTypeHeaderValue("image/svg+xml");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
            });
        });
        await using var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Cover(44);

        var result = await coordinator.GetOrDownloadAsync(key, TestUrl("44"));

        Assert.Equal(ImageDownloadStatus.Failed, result.Status);
        Assert.Equal(2, handler.CallCount);
        Assert.False(coordinator.HasLocalCache(key));
    }

    [Fact]
    public async Task Invalidate_ClearsFailureCooldownForManualRetry()
    {
        using var temp = new TempDirectory();
        var handler = new DelegateHandler((call, _, _) => Task.FromResult(
            call == 1
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : ImageResponse()));
        await using var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Cover(45);

        var failed = await coordinator.GetOrDownloadAsync(key, TestUrl("45"));
        coordinator.Invalidate(key);
        var retried = await coordinator.GetOrDownloadAsync(key, TestUrl("45"));

        Assert.Equal(ImageDownloadStatus.Failed, failed.Status);
        Assert.True(retried.IsSuccess);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task OversizedContentLength_IsTerminalAndDoesNotCreateCache()
    {
        using var temp = new TempDirectory();
        var handler = new DelegateHandler((_, _, _) =>
        {
            var response = ImageResponse();
            response.Content.Headers.ContentLength = (5 * 1024 * 1024) + 1;
            return Task.FromResult(response);
        });
        await using var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Cover(43);

        var result = await coordinator.GetOrDownloadAsync(key, TestUrl("43"));

        Assert.Equal(ImageDownloadStatus.Failed, result.Status);
        Assert.Equal(1, handler.CallCount);
        Assert.False(coordinator.HasLocalCache(key));
    }

    [Fact]
    public async Task ClearAll_CancelsDownloadAndPreventsLateWriteBack()
    {
        using var temp = new TempDirectory();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelegateHandler(async (_, _, token) =>
        {
            started.SetResult();
            await release.Task.WaitAsync(token);
            return ImageResponse();
        });
        var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Cover(41);

        var download = coordinator.GetOrDownloadAsync(key, TestUrl("41"));
        try
        {
            await started.Task.WaitAsync(Budget);
            coordinator.ClearAll();
            var result = await download.WaitAsync(Budget);

            Assert.Equal(ImageDownloadStatus.Cancelled, result.Status);
            Assert.False(coordinator.HasLocalCache(key));
        }
        finally
        {
            release.TrySetResult();
            await coordinator.DisposeAsync().AsTask().WaitAsync(Budget);
            await ObserveAsync(download).WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task Invalidate_RemovesCorruptCacheAndDownloadsAgain()
    {
        using var temp = new TempDirectory();
        var handler = new DelegateHandler((_, _, _) => Task.FromResult(ImageResponse()));
        await using var coordinator = CreateCoordinator(temp.Path, handler);
        var key = ImageCacheKey.Cover(5);
        await File.WriteAllTextAsync(coordinator.GetLocalPath(key), "broken");

        coordinator.Invalidate(key);
        var result = await coordinator.GetOrDownloadAsync(key, TestUrl("5"));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, handler.CallCount);
        Assert.True(new FileInfo(coordinator.GetLocalPath(key)).Length > "broken".Length);
    }

    [Fact]
    public async Task AvatarCacheKey_IsStableAndSeparateFromCoverCache()
    {
        using var temp = new TempDirectory();
        await using var coordinator = CreateCoordinator(temp.Path, new DelegateHandler(
            (_, _, _) => Task.FromResult(ImageResponse())));

        var first = coordinator.GetLocalPath(ImageCacheKey.Avatar(TestUrl("avatar")));
        var second = coordinator.GetLocalPath(ImageCacheKey.Avatar(TestUrl("avatar")));
        var cover = coordinator.GetLocalPath(ImageCacheKey.Cover(1));

        Assert.Equal(first, second);
        Assert.NotEqual(first, cover);
        Assert.Contains($"{Path.DirectorySeparatorChar}avatars{Path.DirectorySeparatorChar}", first);
    }

    [Fact]
    public async Task ClearAllDuringFailedDownload_DoesNotRestoreTheOldFailureCooldown()
    {
        using var temp = new TempDirectory();
        ImageDownloadCoordinator? owner = null;
        var handler = new DelegateHandler((call, _, _) =>
        {
            if (call == 1)
            {
                owner!.ClearAll();
                throw new InvalidOperationException("Synthetic download failure after cache clearing");
            }
            return Task.FromResult(ImageResponse());
        });
        using var http = new HttpClient(handler);
        await using var coordinator = new ImageDownloadCoordinator(
            temp.Path, http, retryDelay: TimeSpan.Zero);
        owner = coordinator;
        var key = ImageCacheKey.Cover(47);

        var old = await coordinator.GetOrDownloadAsync(key, TestUrl("47"))
            .WaitAsync(TimeSpan.FromSeconds(5));
        var retried = await coordinator.GetOrDownloadAsync(key, TestUrl("47"))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ImageDownloadStatus.Failed, old.Status);
        Assert.True(retried.IsSuccess);
        Assert.Equal(2, handler.CallCount);
        Assert.True(coordinator.HasLocalCache(key));
    }

    [Fact]
    public async Task UnexpectedDownloadFailure_ReturnsFailedAndAllowsShutdown()
    {
        using var temp = new TempDirectory();
        var handler = new DelegateHandler((_, _, _) =>
            throw new InvalidOperationException("Synthetic handler failure"));
        await using var coordinator = CreateCoordinator(temp.Path, handler);

        var result = await coordinator.GetOrDownloadAsync(ImageCacheKey.Cover(46), TestUrl("46"));

        Assert.Equal(ImageDownloadStatus.Failed, result.Status);
        await coordinator.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task ObserveAsync(Task task)
        => await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private static ImageDownloadCoordinator CreateCoordinator(
        string root,
        HttpMessageHandler handler,
        int maxConcurrency = 4)
        => new(
            root,
            new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
            maxConcurrency,
            retryDelay: TimeSpan.Zero,
            failureCooldown: TimeSpan.FromMinutes(1),
            uriValidator: _ => true);

    private static string TestUrl(string id) => $"https://images.test/{id}.jpg";

    private static HttpResponseMessage ImageResponse()
    {
        var content = new ByteArrayContent([1, 2, 3, 4, 5, 6, 7, 8]);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage StreamResponse(Stream stream)
    {
        var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class InterruptedStream() : MemoryStream([91, 92, 93])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Position == 0
                ? base.ReadAsync(buffer, cancellationToken)
                : ValueTask.FromException<int>(new IOException("合成传输中断"));
    }

    private sealed class ClosingStream() : MemoryStream([1, 2, 3])
    {
        internal Action? Closing { get; set; }

        protected override void Dispose(bool disposing)
        {
            var callback = Closing;
            Closing = null;
            base.Dispose(disposing);
            if (disposing) callback?.Invoke();
        }
    }

    private sealed class DelegateHandler(
        Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback)
        : HttpMessageHandler
    {
        private int _callCount;
        public int CallCount => Volatile.Read(ref _callCount);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => callback(Interlocked.Increment(ref _callCount), request, cancellationToken);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"AniMeido-image-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
