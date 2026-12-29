using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace AniMeido.Tests;

public sealed partial class RecommendationRoundIntegrityTests
{
    [Fact]
    public async Task SuccessfulFeaturesDoNotPublishAnUnconfirmedIdentity()
    {
        var detailCalls = 0;
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (uri.AbsolutePath == "/v1/vocab") return Json(new { items = new[] { new { category = "tag", code = "a", nameZh = "A" } } });
            if (uri.AbsolutePath == "/v1/brief") return Json(new { items = new[] { new { id = 101, firstDate = "2026-01-01", ratings = new[] { new { platform = "bangumi", score = 8, votes = 1000 } } } } });
            if (uri.AbsolutePath == "/v1/works") return Json(new { items = new[] { new { id = 101, firstDate = "2026-01-01" } } });
            if (uri.AbsolutePath == "/v1/works/101")
            {
                if (++detailCalls == 1) throw new HttpRequestException("第一次详情读取失败");
                var response = Json(new { code = "merged", mergedInto = 201 }); response.StatusCode = HttpStatusCode.NotFound; return response;
            }
            return Json(new { data = new { id = 201, firstDate = "2026-01-01", tags = new[] { "a" } } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(new PersonalAnimeDataSource(remote, _db.Factory), NullLogger<RecommendationCandidateProvider>.Instance);
        var round = new CandidateRound([Tag], new HashSet<int> { 201 }, new DateOnly(2026, 11, 12), TasteRanking.WithoutHistory());
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.True(round.HasMore);
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.False(round.HasMore);
        Assert.Equal(2, detailCalls);
    }

    [Fact]
    public async Task RepeatedDetailFailureExitsWithinItsExistingBudget()
    {
        var source = new Source { Ids = [101], DetailFailures = 2 };
        await using var provider = Provider(source);
        var round = new CandidateRound([Tag], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        for (var i = 0; i < 3; i++) Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.False(round.HasMore); Assert.Equal(2, source.Calls[(101, "detail")]);
        Assert.Equal(1, source.Calls[(101, "tags")]);
    }

    [Fact]
    public async Task MissingDetailRemovesTheCandidateInsteadOfUsingItsSourceIdentity()
    {
        var source = new Source { Ids = [101], MissingDetails = true };
        await using var provider = Provider(source);
        var round = new CandidateRound([Tag], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.False(round.HasMore); Assert.Equal(1, source.Calls[(101, "detail")]);
    }

    [Fact]
    public async Task FailedAliasExclusionAlsoRemovesSuccessfulAliasFromTheSameWindow()
    {
        var source = new Source { Ids = [101, 102], Canonical = _ => 201, FailTag = (id, attempt) => id == 101 || attempt == 1 };
        await using var provider = Provider(source);
        RecommendationFeatureProfile negative = new(new(RecommendationFeatureKind.Tag, "B", "B"), -2, null, []);
        var round = new CandidateRound([Tag, negative], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.Contains(201, round.ExcludedIds); Assert.False(round.HasMore);
        Assert.Equal(2, source.Calls[(101, "tags")]); Assert.Equal(2, source.Calls[(102, "tags")]);
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task CancellationDuringAcceptedCacheWriteCommitsOneRecoverableBatch()
    {
        var source = new Source { Ids = Enumerable.Range(1, 21).ToArray() };
        await using var provider = Provider(source);
        var cache = new CacheService(_db.Factory);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        await service.SetFeaturePreferenceAsync(Tag.Feature, RecommendationAdjustment.Like);
        var first = (await service.RefreshAsync())!.Snapshot;
        Assert.Equal(20, first.Items.Count); Assert.True(first.HasMore);
        using var cancellation = new CancellationTokenSource();
        // 只占住 SQLite 的写入资格；候选筛选和快照校验仍能读取，直至缓存接纳新批次。
        using var blocker = await _db.Factory.OpenAsync();
        using var reservation = blocker.BeginTransaction(deferred: false);
        var loading = service.LoadMoreAsync(first, new HashSet<int>(), cancellation.Token);
        try
        {
            await RecommendationTestServices.WaitForPauseAsync(loading, () => cache.IsStoreBusy);
            cancellation.Cancel();
        }
        finally { reservation.Rollback(); }
        var next = await loading;
        Assert.Single(next.Items); Assert.Equal(21, next.Snapshot.Items.Count); Assert.False(next.Snapshot.HasMore);
        using var store = new RecommendationSnapshotStore(cache);
        Assert.Equal(21, (await store.ReadAsync(true, default))!.Items.Count);
        var fromCache = (await service.GetCachedSnapshotAsync(true))!;
        var fromMemory = await service.FilterRatedItemsAsync(first);
        Assert.Equal(21, fromCache.Items.Count); Assert.False(fromCache.HasMore);
        Assert.Equal(21, fromMemory.Items.Count); Assert.False(fromMemory.HasMore);
        Assert.Empty((await service.LoadMoreAsync(fromMemory, new HashSet<int>())).Items);
    }

    [Fact]
    public async Task FilteringAnotherGenerationDoesNotReplaceTheCommittedPage()
    {
        await using var provider = Provider(new Source { Ids = Enumerable.Range(1, 21).ToArray() });
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.SetFeaturePreferenceAsync(Tag.Feature, RecommendationAdjustment.Like);
        var first = (await service.RefreshAsync())!.Snapshot;
        var next = await service.LoadMoreAsync(first, new HashSet<int>());
        Assert.Single(next.Items);

        var older = first with { GeneratedAt = first.GeneratedAt.AddDays(-1) };
        Assert.Equal(20, (await service.FilterRatedItemsAsync(older)).Items.Count);
        var resumed = await service.LoadMoreAsync(first, new HashSet<int>());
        Assert.Equal(next.Snapshot.Items.Select(i => i.Anime.ID), resumed.Snapshot.Items.Select(i => i.Anime.ID));
        Assert.Equal(next.Items.Single().Anime.ID, Assert.Single(resumed.Items).Anime.ID);
        Assert.False(resumed.Snapshot.HasMore);
    }

    [Fact]
    public async Task RemovingRatingDoesNotRestoreAFilteredWorkInTheSameRound()
    {
        await using var provider = Provider(new Source { Ids = [1, 2] });
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.SetFeaturePreferenceAsync(Tag.Feature, RecommendationAdjustment.Like);
        var first = (await service.RefreshAsync())!.Snapshot;
        var archive = new ArchiveService(_db.Factory);
        await archive.UpsertArchiveAsync(1, "作品1", 8, "");
        var filtered = await service.FilterRatedItemsAsync(first);
        Assert.Equal(2, Assert.Single(filtered.Items).Anime.ID);
        await archive.UpsertArchiveAsync(1, "作品1", null, "");
        Assert.Equal(2, Assert.Single((await service.FilterRatedItemsAsync(filtered)).Items).Anime.ID);
        Assert.Equal(2, Assert.Single((await service.GetCachedSnapshotAsync(true))!.Items).Anime.ID);
        Assert.Equal(2, Assert.Single((await service.LoadMoreAsync(first, new HashSet<int>())).Snapshot.Items).Anime.ID);
        Assert.Contains((await service.RefreshAsync())!.Snapshot.Items, item => item.Anime.ID == 1);
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task ConcurrentFilterWaitsForContinuationAndKeepsItsNewItems()
    {
        await using var provider = Provider(new Source { Ids = Enumerable.Range(1, 21).ToArray() });
        var cache = new CacheService(_db.Factory);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        await service.SetFeaturePreferenceAsync(Tag.Feature, RecommendationAdjustment.Like);
        var first = (await service.RefreshAsync())!.Snapshot;
        using var blocker = await _db.Factory.OpenAsync();
        using var reservation = blocker.BeginTransaction(deferred: false);
        Task<RecommendationPageBatch>? continuation = null;
        Task<RecommendationSnapshot>? filtering = null;
        try
        {
            continuation = service.LoadMoreAsync(first, new HashSet<int>());
            await RecommendationTestServices.WaitForPauseAsync(continuation, () => cache.IsStoreBusy);
            filtering = service.FilterRatedItemsAsync(first);
            await RecommendationTestServices.WaitForPauseAsync(filtering, () => service.Activity.WaitingBatches == 1);
        }
        finally
        {
            reservation.Rollback();
            if (continuation is not null) await continuation;
            if (filtering is not null) await filtering;
        }
        Assert.Equal(21, (await filtering!).Items.Count);
        Assert.False((await filtering).HasMore);
        Assert.Equal(21, (await service.GetCachedSnapshotAsync(true))!.Items.Count);
    }
}
