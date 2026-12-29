using System.Net;
using System.Threading.Channels;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

public sealed partial class RecommendationRoundIntegrityTests
{
    [Fact]
    public async Task RestartedRecommendationCacheHitQueuesOnePersonalRemapAtTheAlreadyCheckedVersion()
    {
        var archive = new ArchiveService(_db.Factory);
        await archive.UpsertArchiveAsync(101, "旧作品", 8, "保留摘要");
        await ExecuteAsync("INSERT INTO config(Key,Value) VALUES('public-id-check-version','20261112.1')");
        var previousCache = new CacheService(_db.Factory);
        await previousCache.SetCacheAsync("metadata:detail:101", """
            {"dataVersion":"20261112.1","data":{"id":201,"names":[{"kind":"main","lang":"zh","text":"合并后作品"}]}}
            """, TimeSpan.FromDays(7));
        await previousCache.SetCacheAsync(MetadataDataSource.VersionCacheKey, "20261112.1", TimeSpan.FromDays(7));

        var detailCalls = 0;
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            Interlocked.Increment(ref detailCalls);
            throw new InvalidOperationException("本场景应读取持久详情缓存。");
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var restartedCache = new CacheService(_db.Factory);
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, restartedCache);
        var remap = new PersonalIdRemapService(_db.Factory, NullLogger<PersonalIdRemapService>.Instance, restartedCache);
        var requests = new PendingIdChecks();
        using var statusClient = requests.CreateClient();
        await using var checker = new PublicIdCheckService(_db.Factory, statusClient, remote, remap, NullLogger<PublicIdCheckService>.Instance);
        await using var provider = new RecommendationCandidateProvider(
            new PersonalAnimeDataSource(remote, _db.Factory), NullLogger<RecommendationCandidateProvider>.Instance);

        checker.Start();
        await ResolveAsync();
        var reply = await requests.ExpectAsync(101);
        await ResolveAsync();
        await ResolveAsync();
        Assert.NotNull(await archive.GetArchiveAsync(101));
        await CommitMergeAsync(remap, reply);
        Assert.Null(await archive.GetArchiveAsync(101));
        var saved = await archive.GetArchiveAsync(201);
        Assert.NotNull(saved);
        Assert.Equal(8, saved.PersonalRating);
        Assert.Equal("保留摘要", saved.SummaryNote);
        Assert.Equal(1, requests.Count);
        Assert.Equal(0, detailCalls);

        async Task ResolveAsync()
        {
            var seeds = await provider.ResolveTitlesAsync([new(101, "", 1)], default);
            Assert.Equal("合并后作品", Assert.Single(seeds).Title);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownMergeExcludesCanonicalCandidateWhilePersonalRemapIsQueued(bool rated)
    {
        await ExecuteAsync("INSERT INTO config(Key,Value) VALUES('public-id-check-version','20261112.1')");
        var archive = new ArchiveService(_db.Factory);
        var tracking = new TrackingService(_db.Factory);
        if (rated) await archive.UpsertArchiveAsync(101, "旧作品", 8, "");
        else await tracking.SetStatusAsync(101, AnimeTrackingStatus.Blocked);
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (uri.AbsolutePath == "/v1/vocab") return Json(new { items = new[] { new { category = "tag", code = "a", nameZh = "A" } } });
            if (uri.AbsolutePath == "/v1/brief") return Json(new { items = new[] { new { id = 201, firstDate = "2026-01-01", ratings = new[] { new { platform = "bangumi", score = 8, votes = 1000 } } } } });
            if (uri.AbsolutePath == "/v1/works") return Json(new { items = new[] { new { id = 201, firstDate = "2026-01-01" } }, total = 1 });
            if (uri.AbsolutePath == "/v1/works/101")
            {
                var response = Json(new { code = "merged", mergedInto = 201 }); response.StatusCode = HttpStatusCode.NotFound; return response;
            }
            return Json(new { data = new { id = 201, firstDate = "2026-01-01", tags = new[] { "a" } } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        var personal = new PersonalAnimeDataSource(remote, _db.Factory);
        var remap = new PersonalIdRemapService(_db.Factory, NullLogger<PersonalIdRemapService>.Instance);
        var requests = new PendingIdChecks();
        using var statusClient = requests.CreateClient();
        await using var checker = new PublicIdCheckService(_db.Factory, statusClient, remote, remap, NullLogger<PublicIdCheckService>.Instance);

        checker.Start();
        Assert.Equal(101, (await personal.GetAnimeDetailAsync(101, default))!.ID);
        var reply = await requests.ExpectAsync(101);
        await using var provider = new RecommendationCandidateProvider(personal, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.SetFeaturePreferenceAsync(Tag.Feature, RecommendationAdjustment.Like);
        Assert.DoesNotContain((await service.RefreshAsync())!.Snapshot.Items, item => item.Anime.ID == 201);
        if (rated) Assert.NotNull(await archive.GetArchiveAsync(101));
        else Assert.Equal(AnimeTrackingStatus.Blocked, await tracking.GetStatusAsync(101));

        await CommitMergeAsync(remap, reply);
        if (rated) Assert.Equal(8, (await archive.GetArchiveAsync(201))!.PersonalRating);
        else Assert.Equal(AnimeTrackingStatus.Blocked, await tracking.GetStatusAsync(201));
    }

    [Fact]
    public async Task RepeatedMergeNoticesCoalesceUntilFailureAndTheNextNoticeCanRetry()
    {
        var archive = new ArchiveService(_db.Factory);
        await archive.UpsertArchiveAsync(101, "合并前", 8, "");
        await archive.UpsertArchiveAsync(102, "未合并", 6, "");
        await ExecuteAsync("INSERT INTO config(Key,Value) VALUES('public-id-check-version','20261112.1')");
        using var metadata = new HttpClient(new StubHttpHandler(_ => Json(new { })))
        {
            BaseAddress = new Uri("https://example.invalid"),
        };
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, metadata, new CacheService(_db.Factory));
        var log = new ServiceTestLogger<PublicIdCheckService>();
        var remap = new PersonalIdRemapService(_db.Factory, NullLogger<PersonalIdRemapService>.Instance);
        var requests = new PendingIdChecks();
        using var statusClient = requests.CreateClient();
        await using var checker = new PublicIdCheckService(_db.Factory, statusClient, remote, remap, log);
        checker.Start();

        remote.QueueMergedCheck(101);
        var first = await requests.ExpectAsync(101);
        remote.QueueMergedCheck(101);
        remote.QueueMergedCheck(101);
        remote.QueueMergedCheck(102);
        first.SetResult(Json(new { items = Array.Empty<object>() }));

        // 101 没有被改写，重复入队就会在 102 前再查一次；等 102 可同时确认上轮已退出。
        var next = await requests.ExpectAsync(102);
        Assert.NotNull(await archive.GetArchiveAsync(101));
        Assert.Equal(1, log.Count(LogLevel.Warning));
        next.SetResult(Json(new { items = new[] { new { id = 102, status = "airing" } } }));

        remote.QueueMergedCheck(101);
        var retry = await requests.ExpectAsync(101);
        await CommitMergeAsync(remap, retry);
        Assert.Null(await archive.GetArchiveAsync(101));
        Assert.Equal(8, (await archive.GetArchiveAsync(201))!.PersonalRating);
        Assert.Equal(6, (await archive.GetArchiveAsync(102))!.PersonalRating);
        Assert.Equal(3, requests.Count);
        Assert.Equal(0, log.Count(LogLevel.Error));
    }

    private static async Task CommitMergeAsync(
        PersonalIdRemapService remap, TaskCompletionSource<HttpResponseMessage> reply)
    {
        // 每一批成功检查都会通知。只在目标请求到达之后订阅，不能把前一批的通知当成合并完成。
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed() => committed.TrySetResult();
        remap.Changed += Changed;
        try
        {
            reply.SetResult(Json(new { items = new[] { new { id = 101, status = "merged", mergedInto = 201 } } }));
            await committed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            remap.Changed -= Changed;
        }
    }

    private sealed class PendingIdChecks : HttpMessageHandler
    {
        private readonly Channel<(string Path, TaskCompletionSource<HttpResponseMessage> Reply)> _requests
            = Channel.CreateUnbounded<(string, TaskCompletionSource<HttpResponseMessage>)>();
        private int _count;

        internal int Count => Volatile.Read(ref _count);
        internal HttpClient CreateClient() => new(this) { BaseAddress = new Uri("https://example.invalid") };

        internal async Task<TaskCompletionSource<HttpResponseMessage>> ExpectAsync(int id)
        {
            var (path, reply) = await _requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal($"/v1/works?ids={id}", path);
            return reply;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Increment(ref _count);
            _requests.Writer.TryWrite((request.RequestUri!.PathAndQuery, reply));
            return reply.Task.WaitAsync(cancellationToken);
        }
    }
}
