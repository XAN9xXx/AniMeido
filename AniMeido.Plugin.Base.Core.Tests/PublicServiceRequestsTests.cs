using System.Net;
using System.Net.Http.Headers;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class PublicServiceRequestsTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Headerless429WaitsTwentySecondsOutsideTheNetworkAttemptAndRetriesOnce()
    {
        var time = new ServiceTestTime();
        using var handler = new Handler(call => call == 1 ? Limited(20) : Ok());
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time);
        var reading = Read(requests);
        try
        {
            await time.WaitForDelayAsync(TimeSpan.FromSeconds(20)).WaitAsync(Budget);
            Assert.False(reading.IsCompleted);
            Assert.Equal(1, handler.Calls);
            time.Advance(TimeSpan.FromSeconds(20));
            Assert.Equal("ok", await reading.WaitAsync(Budget));
            Assert.Equal(2, handler.Calls);
            Assert.Empty(time.OpenTimerPeriods);
        }
        finally
        {
            time.Advance(TimeSpan.FromDays(1));
            await Observe(reading);
        }
    }

    [Fact]
    public async Task AReadBudgetContinuesAcrossPagesAndKeepsTheLongerServiceCooldown()
    {
        var time = new ServiceTestTime();
        using var handler = new Handler(call => call switch { 1 => Limited(20), 3 => Limited(15), _ => Ok() });
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time);
        var budget = new ServiceReadBudget();
        var first = Read(requests, budget);
        try
        {
            await time.WaitForDelayAsync(TimeSpan.FromSeconds(20)).WaitAsync(Budget);
            time.Advance(TimeSpan.FromSeconds(20));
            await first.WaitAsync(Budget);
            Assert.Equal(TimeSpan.FromSeconds(10), budget.Remaining);
            await Assert.ThrowsAsync<MetadataServiceException>(() => Read(requests, budget).WaitAsync(Budget));
            Assert.Equal(3, handler.Calls);
            time.Advance(TimeSpan.FromSeconds(15));
            Assert.Equal("ok", await Read(requests).WaitAsync(Budget));
        }
        finally
        {
            time.Advance(TimeSpan.FromDays(1));
            await Observe(first);
        }
    }

    [Fact]
    public async Task Final429StillDelaysTheNextReadAndLongCooldownReturnsWithoutSending()
    {
        var time = new ServiceTestTime();
        using var handler = new Handler(call => call == 1 ? Limited(0) : call == 2 ? Limited(60) : Ok());
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time);
        await Assert.ThrowsAsync<MetadataServiceException>(() => Read(requests).WaitAsync(Budget));
        Assert.Equal(2, handler.Calls);
        await Assert.ThrowsAsync<MetadataServiceException>(() => Read(requests).WaitAsync(Budget));
        Assert.Equal(2, handler.Calls);
        time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal("ok", await Read(requests).WaitAsync(Budget));
    }

    [Fact]
    public async Task ShorterConcurrent429CannotShortenTheSharedCooldownAndCancellingOneWaiterKeepsTheOther()
    {
        var time = new ServiceTestTime();
        using var handler = new Handler(call => call <= 2 ? Limited(call == 1 ? 20 : 5) : Ok());
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time);
        await Assert.ThrowsAsync<MetadataServiceException>(() => requests.ReadOnceAsync("/", Content, default, new()).WaitAsync(Budget));
        // 第二个已发送请求的反馈，按同一服务的规则合并。
        using var shorter = Limited(5);
        requests.ObserveRateLimit(shorter);
        using var cancelled = new CancellationTokenSource();
        var first = Read(requests, ct: cancelled.Token);
        var second = Read(requests);
        try
        {
            await time.WaitForDelayAsync(TimeSpan.FromSeconds(20)).WaitAsync(Budget);
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Budget));
            time.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(1, handler.Calls);
            Assert.False(second.IsCompleted);
            time.Advance(TimeSpan.FromSeconds(15));
            // 预留的第二次限流反馈为 5 秒，仍需等待后才重发。
            await time.WaitForDelayAsync(TimeSpan.FromSeconds(5)).WaitAsync(Budget);
            time.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal("ok", await second.WaitAsync(Budget));
        }
        finally
        {
            cancelled.Cancel();
            time.Advance(TimeSpan.FromDays(1));
            await Observe(first, second);
        }
    }

    [Fact]
    public async Task ConcurrencyPermitCoversTheWholeBodyAndTheFifthRequestWaits()
    {
        var release = Signal();
        var entered = new SemaphoreSlim(0);
        using var handler = new Handler(_ => Ok());
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http);
        var reads = Enumerable.Range(0, 5).Select(_ => requests.ReadAsync("/", async (_, ct) =>
        {
            entered.Release();
            await release.Task.WaitAsync(ct);
            return "done";
        }, default)).ToArray();
        try
        {
            for (var i = 0; i < 4; i++)
                Assert.True(await entered.WaitAsync(Budget));
            Assert.Equal(4, handler.Calls);
            Assert.False(reads[4].IsCompleted);
            release.TrySetResult();
            await Task.WhenAll(reads).WaitAsync(Budget);
            Assert.Equal(5, handler.Calls);
        }
        finally
        {
            release.TrySetResult();
            await Observe(reads);
            entered.Dispose();
        }
    }

    [Fact]
    public async Task MetadataListsShareTwoSlotsWithoutBlockingSingleWorkDetails()
    {
        using var handler = new Handler(_ => Ok());
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http);
        var release = Signal();
        using var cancel = new CancellationTokenSource();
        Task<string> Hold(string path, CancellationToken ct = default) =>
            requests.ReadAsync(path, async (_, token) =>
            {
                await release.Task.WaitAsync(token);
                return "ok";
            }, ct);

        var tags = Hold("/v1/brief?tag=a");
        var works = Hold("/v1/works?ids=12,34");
        var cancelled = Hold("/v1/participants/1/works?offset=0", cancel.Token);
        var queued = Hold("/v1/participants/2/works?relation=staff");
        try
        {
            Assert.Equal(2, handler.Calls);
            Assert.Equal("ok", await requests.ReadAsync("/v1/works/10", Content, default).WaitAsync(Budget));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Budget));
            Assert.Equal(3, handler.Calls);
            release.TrySetResult();
            await Task.WhenAll(tags, works, queued).WaitAsync(Budget);
            Assert.Equal(4, handler.Calls);
        }
        finally
        {
            release.TrySetResult();
            await Observe(tags, works, cancelled, queued);
        }
    }

    [Fact]
    public async Task MetadataPacesActualSendsAcrossRoutesAndCancellationDoesNotSpendTheNextSlot()
    {
        var time = new ServiceTestTime();
        using var handler = new Handler(_ => Ok());
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time);
        using var cancel = new CancellationTokenSource();
        for (int i = 1; i <= 12; i++)
            await requests.ReadAsync($"/v1/works/{i}", Content, default).WaitAsync(Budget);
        var pending = requests.ReadAsync("/v1/works?ids=13", Content, cancel.Token);
        var budget = new ServiceReadBudget();
        var detail = requests.ReadAsync("/v1/works/14", Content, default, budget);
        try
        {
            Assert.Equal(12, handler.Calls);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Budget));
            time.Advance(TimeSpan.FromMilliseconds(109));
            Assert.Equal(12, handler.Calls);
            time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal("ok", await detail.WaitAsync(Budget));
            Assert.Equal(13, handler.Calls);
            Assert.Equal(TimeSpan.FromSeconds(30), budget.Remaining);
            // 图片服务有单独的并发和冷却，不挤占资料请求的额度。
            Assert.Equal("ok", await requests.ReadOnceAsync("https://images.example.test/v1/cover", Content,
                default, new()).WaitAsync(Budget));
        }
        finally
        {
            cancel.Cancel();
            time.Advance(TimeSpan.FromDays(1));
            await Observe(pending, detail);
        }
    }

    [Fact]
    public async Task MetadataRechecksServerCooldownAfterLocalPacing()
    {
        var time = new ServiceTestTime();
        using var handler = new Handler(_ => Ok());
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time);
        for (int i = 1; i <= 12; i++)
            await requests.ReadAsync($"/v1/works/{i}", Content, default).WaitAsync(Budget);
        var waiting = requests.ReadAsync("/v1/brief?tag=a", Content, default);
        try
        {
            using var limited = Limited(2);
            requests.ObserveRateLimit(limited);
            time.Advance(TimeSpan.FromMilliseconds(110));
            await time.WaitForDelayAsync(TimeSpan.FromMilliseconds(1890)).WaitAsync(Budget);
            Assert.Equal(12, handler.Calls);
            time.Advance(TimeSpan.FromMilliseconds(1890));
            Assert.Equal("ok", await waiting.WaitAsync(Budget));
            Assert.Equal(13, handler.Calls);
        }
        finally
        {
            time.Advance(TimeSpan.FromDays(1));
            await Observe(waiting);
        }
    }

    [Fact]
    public async Task AttemptTimeoutCancelsBodyButRetainsThePermitUntilActualWorkEnds()
    {
        var time = new ServiceTestTime();
        var entered = Signal();
        var release = Signal();
        using var handler = new Handler(_ => Ok());
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time, maxConcurrency: 1);
        var first = requests.ReadAsync("/", async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            return "late";
        }, default);
        Task<string>? second = null;
        try
        {
            await entered.Task.WaitAsync(Budget);
            time.Advance(TimeSpan.FromSeconds(10));
            second = Read(requests);
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
            Assert.Equal(1, handler.Calls);
            release.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Budget));
            Assert.Equal("ok", await second.WaitAsync(Budget));
        }
        finally
        {
            release.TrySetResult();
            time.Advance(TimeSpan.FromDays(1));
            await Observe(first, second);
        }
    }

    [Theory]
    [InlineData("date", 12)]
    [InlineData("missing", 2)]
    [InlineData("invalid", 2)]
    public async Task RetryAfterDatesAndFallbackValuesUseTheExpectedCooldown(string kind, int seconds)
    {
        var time = new ServiceTestTime();
        using var handler = new Handler(call =>
        {
            if (call > 1) return Ok();
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            if (kind == "date") response.Headers.RetryAfter = new RetryConditionHeaderValue(time.GetUtcNow().AddSeconds(seconds));
            if (kind == "invalid") response.Headers.TryAddWithoutValidation("Retry-After", "invalid");
            return response;
        });
        using var http = Client(handler);
        var reading = Read(new PublicServiceRequests(http, time: time));
        try
        {
            await time.WaitForDelayAsync(TimeSpan.FromSeconds(seconds)).WaitAsync(Budget);
            time.Advance(TimeSpan.FromSeconds(seconds));
            Assert.Equal("ok", await reading.WaitAsync(Budget));
            Assert.Equal(2, handler.Calls);
            Assert.Empty(time.OpenTimerPeriods);
        }
        finally
        {
            time.Advance(TimeSpan.FromDays(1));
            await Observe(reading);
        }
    }

    [Fact]
    public async Task ExtendingAnExistingCooldownUsesTheRemainingBudgetInsteadOfStartingAnotherThirtySeconds()
    {
        var time = new ServiceTestTime();
        using var handler = new Handler(_ => Limited(20));
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time);
        await Assert.ThrowsAsync<MetadataServiceException>(() => requests.ReadOnceAsync("/", Content, default, new()));
        var reading = Read(requests);
        try
        {
            await time.WaitForDelayAsync(TimeSpan.FromSeconds(20)).WaitAsync(Budget);
            time.Advance(TimeSpan.FromSeconds(5));
            using var extension = Limited(60);
            requests.ObserveRateLimit(extension);
            time.Advance(TimeSpan.FromSeconds(15));
            var error = await Assert.ThrowsAsync<MetadataServiceException>(() => reading.WaitAsync(Budget));
            Assert.True(error.IsRateLimited);
            Assert.Equal(1, handler.Calls);
        }
        finally
        {
            time.Advance(TimeSpan.FromDays(1));
            await Observe(reading);
        }
    }

    [Fact]
    public async Task QueuedSendRechecksTheCooldownAfterThe429ResponseHasBeenReleased()
    {
        var time = new ServiceTestTime();
        var responseReady = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var content = new TrackedContent();
        using var handler = new AsyncHandler(call => call == 1 ? responseReady.Task : Task.FromResult(Ok()));
        using var http = Client(handler);
        var requests = new PublicServiceRequests(http, time: time, maxConcurrency: 1);
        var first = Read(requests);
        var queued = Read(requests);
        try
        {
            Assert.Equal(1, handler.Calls);
            var limited = Limited(20);
            limited.Content = content;
            responseReady.SetResult(limited);
            await time.WaitForDelayAsync(TimeSpan.FromSeconds(20), count: 2).WaitAsync(Budget);
            Assert.True(content.IsDisposed);
            Assert.Equal(1, handler.Calls);
            Assert.False(first.IsCompleted);
            Assert.False(queued.IsCompleted);

            time.Advance(TimeSpan.FromSeconds(20));
            Assert.Equal(new[] { "ok", "ok" }, await Task.WhenAll(first, queued).WaitAsync(Budget));
            Assert.Equal(3, handler.Calls);
        }
        finally
        {
            if (!responseReady.Task.IsCompleted)
                responseReady.TrySetResult(Ok());
            time.Advance(TimeSpan.FromDays(1));
            await Observe(first, queued);
        }
    }

    private static Task<string> Read(PublicServiceRequests requests, ServiceReadBudget? budget = null, CancellationToken ct = default)
        => requests.ReadAsync("/", Content, ct, budget);
    private static Task<string> Content(HttpResponseMessage response, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        return response.Content.ReadAsStringAsync(ct);
    }
    private static HttpClient Client(HttpMessageHandler handler) => new(handler) { BaseAddress = new Uri("https://api.example.test") };
    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK) { Content = new StringContent("ok") };
    private static HttpResponseMessage Limited(int seconds) => new(HttpStatusCode.TooManyRequests)
    {
        Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds)) },
    };
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task Observe(params Task?[] tasks)
    {
        foreach (var task in tasks)
            if (task is not null) await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
    private sealed class TrackedContent() : ByteArrayContent([])
    {
        internal bool IsDisposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class AsyncHandler(Func<int, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(Interlocked.Increment(ref _calls));
    }

    private sealed class Handler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(Interlocked.Increment(ref _calls)));
    }
}
