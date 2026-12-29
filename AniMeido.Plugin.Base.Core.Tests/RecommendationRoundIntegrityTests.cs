using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace AniMeido.Tests;

public sealed partial class RecommendationRoundIntegrityTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();
    private static RecommendationFeatureProfile Tag => new(new(RecommendationFeatureKind.Tag, "A", "A"), 2, null, []);
    private static CandidateRound SingleHit(RecommendationFeatureProfile[] profile)
    {
        var round = new CandidateRound(profile, new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory())
        {
            InitialFetchComplete = true,
        };
        foreach (var cursor in round.Cursors) cursor.Complete();
        round.Add(new Anime(1, "", null, [], null, null, "", 0, 0), Tag);
        return round;
    }

    private static RecommendationCandidateProvider Provider(Source source) => new(source, NullLogger<RecommendationCandidateProvider>.Instance);

    [Fact]
    public async Task TrimmingOldDetailsPreservesTheCurrentWindowAndDoesNotConsumeCandidates()
    {
        var source = new Source { Ids = [] };
        await using var provider = Provider(source);
        var round = new CandidateRound([Tag], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());

        // 同分时小 ID 优先。让最后一批恰好排在最前，也最容易被按 ID 淘汰。
        for (int start = 121; start >= 1; start -= 30)
        {
            var ids = Enumerable.Range(start, 30);
            foreach (var id in ids) round.Add(Source.Anime(id), Tag);
            var page = await provider.GetNextWindowAsync(round, 30, default);
            Assert.Equal(ids, page.Select(item => item.Anime.ID));
        }

        Assert.Equal(120, round.Enriched.Count);
        var retry = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(Enumerable.Range(1, 30), retry.Select(item => item.Anime.ID));
        Assert.All(retry, item => Assert.Equal(1, source.Calls[(item.Anime.ID, "detail")]));

        round.Consume(retry.Select(item => item.Anime.ID));
        var next = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(Enumerable.Range(31, 30), next.Select(item => item.Anime.ID));
    }

    [Theory]
    [InlineData(101, true)]
    [InlineData(301, true)]
    [InlineData(101, false)]
    [InlineData(301, false)]
    public async Task MergedDiscoveryRequiresDirectEvidenceAndUsesTheCanonicalDetails(int alias, bool directDiscovery)
    {
        await using var provider = Provider(new Source { Ids = [] });
        var round = new CandidateRound([Tag], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        var canonical = Source.Anime(201) with { Score = 7.6 };
        round.Add(Source.Anime(alias), Tag, discovery: true);
        round.Add(canonical, Tag, discovery: directDiscovery);
        // 两个摘要入围后才知道它们是同一部作品；前作信息来自不同时间的详情。
        round.EnrichmentFor(alias).RecordDetail(new(canonical, []) { RatingCount = 10, PrequelIds = [4, 5] }, []);
        round.EnrichmentFor(201).RecordDetail(new(canonical, []) { RatingCount = 500, PrequelIds = [5, 6] }, []);

        var candidate = Assert.Single(await provider.GetNextWindowAsync(round, 30, default));
        Assert.Equal(directDiscovery, candidate.IsDiscovery);
        Assert.Equal(500, candidate.RatingCount);
        Assert.Equal([4, 5, 6], candidate.PrequelIds.Order());

        var popular = Enumerable.Range(11, 20).Select(id => new RecommendationCandidate(Source.Anime(id), [Tag.Feature])
            { RatingCount = 10000 });
        var page = RecommendationScorer.Personalized(round.Taste).RankPage([Tag], [.. popular, candidate], round.Today);
        Assert.Equal(20, page.Count);
        Assert.Equal(directDiscovery, page.Any(item => item.Anime.ID == 201));
        round.Consume([201]);
        Assert.False(round.HasMore);
    }

    [Fact]
    public async Task CanonicalIdentityIsDeduplicatedConsumedAndExcluded()
    {
        var source = new Source { Ids = [101, 102], Canonical = _ => 201 };
        await using var provider = Provider(source);
        var round = new CandidateRound([Tag], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        var first = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(201, Assert.Single(first).Anime.ID);
        round.Consume([201]);
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.False(round.HasMore);
        var excluded = new CandidateRound([Tag], new HashSet<int> { 201 }, new(2026, 11, 12), TasteRanking.WithoutHistory());
        Assert.Empty(await provider.GetNextWindowAsync(excluded, 30, default));
        Assert.False(excluded.HasMore);
        var failed = new CandidateRound([Tag, new(new(RecommendationFeatureKind.Tag, "B", "B"), -2, null, [])], new HashSet<int>(),
            new(2026, 11, 12), TasteRanking.WithoutHistory());
        await provider.GetNextWindowAsync(failed, 30, default);
        failed.Exclude([101]);
        Assert.Contains(201, failed.ExcludedIds);
        Assert.Empty(failed.Pending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshNeverReturnsACanonicalHiddenOrBlockedWork(bool blocked)
    {
        await using var provider = Provider(new Source { Ids = [101], Canonical = _ => 201 });
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.SetFeaturePreferenceAsync(Tag.Feature, RecommendationAdjustment.Like);
        if (blocked) await new TrackingService(_db.Factory).SetStatusAsync(201, AnimeTrackingStatus.Blocked);
        else await service.HideAnimeAsync(201, "隐藏作品");
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.DoesNotContain(result.Snapshot.Items, item => item.Anime.ID == 201);
        Assert.False(result.Snapshot.HasMore);
    }

    [Fact]
    public async Task PopularFallbackPreservesTheTwoFailureLimit()
    {
        var source = new Source { Ids = [1], Popular = true, TagFailures = 2 };
        await using var provider = Provider(source);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.SetFeaturePreferenceAsync(Tag.Feature, RecommendationAdjustment.Like);
        await service.SetFeaturePreferenceAsync(new(RecommendationFeatureKind.Tag, "B", "B"), RecommendationAdjustment.Reduce);
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Empty(result.Snapshot.Items);
        Assert.Equal(2, source.Calls[(1, "tags")]);
    }

    [Theory]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    [InlineData(2, false, true)]
    public async Task StudioReadFailureDefersThenRequiresEvidenceOnlyForNegativeRules(
        int failures, bool hasNegativeStudio, bool accepted)
    {
        var source = new Source { StudioFailures = failures };
        await using var provider = Provider(source);
        RecommendationFeatureProfile studio = new(new(RecommendationFeatureKind.Studio, "42", "工作室"), 5, null, []);
        RecommendationFeatureProfile avoid = new(new(RecommendationFeatureKind.Studio, "9", "已减少"), -1, null, []);
        var round = new CandidateRound(hasNegativeStudio ? [studio, avoid] : [studio],
            new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());

        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.True(round.HasMore);
        var second = await provider.GetNextWindowAsync(round, 30, default);
        if (accepted)
        {
            var item = Assert.Single(second);
            Assert.DoesNotContain(item.Features, feature => feature.Kind == RecommendationFeatureKind.Studio);
            round.Consume([item.Anime.ID]);
        }
        else Assert.Empty(second);

        Assert.False(round.HasMore);
        Assert.Equal(2, source.Calls[(1, "studios")]);
        Assert.Equal(1, source.Calls[(1, "detail")]);
        Assert.Equal(1, source.Calls[(1, "tags")]);
        Assert.Equal(1, source.Calls[(1, "actors")]);
    }

    [Theory]
    [InlineData(RecommendationFeatureKind.VoiceActor)]
    [InlineData(RecommendationFeatureKind.Studio)]
    public async Task PersonSourceDoesNotOverrideSuccessfullyEmptyRelations(RecommendationFeatureKind kind)
    {
        await using var provider = Provider(new Source { Ids = [1] });
        RecommendationFeatureProfile profile = new(new(kind, "42", "某人"), 5, null, []);
        var round = new CandidateRound([profile], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        var window = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(8, round.Pending[1].Anime.Score);
        Assert.Equal(new DateOnly(2026, 1, 1), round.Pending[1].Anime.AirDate);
        Assert.DoesNotContain(Assert.Single(window).Features, feature => feature.Kind == kind);
        Assert.Empty(RecommendationScorer.Personalized(round.Taste).RankPage([profile], window, round.Today));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnrichmentPreservesBothAgeBandsAndKeepsStrongWorksWithinEach(bool scarceRecent)
    {
        var source = new Source();
        await using var provider = Provider(source);
        var round = new CandidateRound([Tag], new HashSet<int>(), new DateOnly(2026, 11, 12), TasteRanking.WithoutHistory());
        round.InitialFetchComplete = true;
        for (int i = 1; i <= 60; i++)
        {
            bool minority = i > 50;
            round.Add(Source.Anime(i) with
            {
                AirDate = minority == scarceRecent ? new DateOnly(2026, 1, 1) : new DateOnly(2010, 1, 1),
                Score = (minority ? 5 : 8) + i * 0.01,
            }, Tag);
        }

        var batch = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(30, batch.Count);
        Assert.Equal(30, source.Calls.Keys.Count(k => k.Item2 == "detail"));
        Assert.Equal(Enumerable.Range(56, 5), batch.Where(c => c.Anime.ID > 50).Select(c => c.Anime.ID));
        Assert.Contains(batch, c => c.Anime.ID == 50);
    }

    [Fact]
    public async Task APreferredEraCanEnterTheWindowBeforeDetailsAreAvailable()
    {
        var source = new Source();
        await using var provider = Provider(source);
        var taste = new TasteRanking(new([], 0, PremiereEffects: new() { [2010] = 0.1 }));
        var round = new CandidateRound([Tag], new HashSet<int>(), new DateOnly(2026, 11, 12), taste);
        round.InitialFetchComplete = true;
        for (int i = 1; i <= 60; i++)
            round.Add(Source.Anime(i) with
            {
                AirDate = new DateOnly(i > 30 ? 2010 : 2000, 1, 1), Score = i > 30 ? 8 : 8.05,
            }, Tag);

        var first = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(Enumerable.Range(31, 30), first.Select(c => c.Anime.ID));
        Assert.Equal(30, source.Calls.Keys.Count(k => k.Item2 == "detail"));
        round.Consume(first.Take(20).Select(c => c.Anime.ID));
        var second = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(30, second.Count);
        Assert.Equal(10, second.Count(c => c.Anime.ID > 50));
        Assert.All(source.Calls.Where(c => c.Key.Item2 == "detail"), c => Assert.Equal(1, c.Value));
        Assert.Equal(50, source.Calls.Keys.Count(k => k.Item2 == "detail"));
    }

    [Fact]
    public async Task ManualSourcesShareTheWindowBeforeAnySourceTakesItsThirdPlace()
    {
        await using var provider = Provider(new Source());
        var sources = Enumerable.Range(1, 14).Select(i =>
        {
            var kind = i <= 6 ? RecommendationFeatureKind.Tag :
                i <= 9 ? RecommendationFeatureKind.Studio : RecommendationFeatureKind.VoiceActor;
            return new RecommendationFeatureProfile(new(kind, $"{i}", $"来源{i}"), 0, RecommendationAdjustment.Like, []);
        }).ToArray();
        var round = new CandidateRound(sources, new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        round.InitialFetchComplete = true;
        for (int i = 0; i < sources.Length; i++)
            for (int j = 1; j <= 4; j++)
                round.Add(Source.Anime(i * 10 + j) with { Score = 9 - j * 0.25 }, sources[i]);

        var window = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(30, window.Count);
        var counts = window.GroupBy(c => c.Anime.ID / 10).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(14, counts.Count);
        Assert.All(counts.Values, count => Assert.InRange(count, 2, 3));
    }

    [Fact]
    public async Task FailureAfterRankingKeepsTheUnpublishedBatchAndEnrichment()
    {
        var source = new Source { Ids = [1] };
        source.AfterActors = async () =>
        {
            await ExecuteAsync("ALTER TABLE anime_archives RENAME TO paused_archives;");
            source.AfterActors = null;
        };
        await using var provider = Provider(source);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        var snapshot = new RecommendationSnapshot(RecommendationSnapshot.CurrentSchemaVersion, DateTimeOffset.UtcNow, true, [], [Tag], true);
        try { await Assert.ThrowsAsync<SqliteException>(() => service.LoadMoreAsync(snapshot, new HashSet<int>())); }
        finally { await ExecuteAsync("ALTER TABLE paused_archives RENAME TO anime_archives;"); }
        var retry = await service.LoadMoreAsync(snapshot, new HashSet<int>());
        Assert.Equal(1, Assert.Single(retry.Items).Anime.ID);
        Assert.False(retry.Snapshot.HasMore);
        Assert.Equal(1, source.Calls[(1, "detail")]);
        Assert.Equal(1, source.Calls[(1, "actors")]);
    }

    [Fact]
    public async Task SuccessfulBatchCanBeRecoveredFromAnOlderInMemorySnapshot()
    {
        await using var provider = Provider(new Source { Ids = [1, 2] });
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        var snapshot = new RecommendationSnapshot(RecommendationSnapshot.CurrentSchemaVersion, DateTimeOffset.UtcNow, true, [], [Tag], true);
        var page = await service.LoadMoreAsync(snapshot, new HashSet<int>());
        Assert.Equal(2, page.Items.Count);
        var restored = await service.FilterRatedItemsAsync(snapshot);
        Assert.Equal(page.Snapshot.Items.Select(item => item.Anime.ID), restored.Items.Select(item => item.Anime.ID));
        Assert.False(restored.HasMore);
    }

    private async Task ExecuteAsync(string sql)
    {
        using var connection = await _db.Factory.OpenAsync();
        using var command = connection.CreateCommand(); command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task CancellationAtSnapshotCommitKeepsCandidatesForRetry()
    {
        var source = new Source { Ids = [1] };
        await using var provider = Provider(source);
        using var cacheDb = new PersonalDatabaseFixture();
        await cacheDb.InitializeAsync();
        var cache = new CacheService(cacheDb.Factory);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        using var store = new RecommendationSnapshotStore(cache);
        var snapshot = new RecommendationSnapshot(
            RecommendationSnapshot.CurrentSchemaVersion, DateTimeOffset.UtcNow, true, [], [Tag], true);
        Assert.True(await store.TryCommitAsync(snapshot, store.CaptureVersion(), default));

        // 过期清理先占住缓存库，让失效操作等候写入。续页仍能从热缓存核对轮次，
        // 但必须等失效操作结束才能提交。只在这个窗口取消，不打断候选读取。
        using var hold = await cacheDb.LockExclusiveAsync();
        var cleanup = cache.CleanExpiredAsync();
        var invalidating = service.ClearFeaturePreferencesAsync();
        try
        {
            await RecommendationTestServices.WaitForPauseAsync(invalidating, () => service.Activity.WritingSnapshot);
            using var cancellation = new CancellationTokenSource();
            var loading = service.LoadMoreAsync(snapshot, new HashSet<int>(), cancellation.Token);
            await RecommendationTestServices.WaitForPauseAsync(loading, () => service.Activity.WaitingSnapshots == 1);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(0, service.Activity.WaitingSnapshots);
        }
        finally
        {
            hold.Dispose();
            await Task.WhenAll(cleanup, invalidating);
        }

        Assert.Null(await store.ReadAsync(true, default));
        Assert.True(await store.TryCommitAsync(snapshot, store.CaptureVersion(), default));
        var retry = await service.LoadMoreAsync(snapshot, new HashSet<int>());
        Assert.Equal(1, Assert.Single(retry.Items).Anime.ID);
        Assert.Equal(1, Assert.Single((await store.ReadAsync(true, default))!.Items).Anime.ID);
        Assert.Equal(1, source.Calls[(1, "detail")]);
    }

    [Fact]
    public async Task GenerationAcrossMidnightKeepsTheRoundStartDateAfterRestart()
    {
        var clock = new Clock(new DateTimeOffset(2026, 11, 12, 23, 59, 0, TimeSpan.Zero));
        var started = clock.Now;
        var source = new Source { Ids = Enumerable.Range(1, 25).ToArray(), AfterActors = () => { clock.Now = started.AddMinutes(2); return Task.CompletedTask; } };
        await using var provider = Provider(source);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        service.Clock = clock;
        await service.SetFeaturePreferenceAsync(Tag.Feature, RecommendationAdjustment.Like);
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(started, first.Snapshot.GeneratedAt);
        Assert.Contains(source.Ranges, range => range.From == "2023-11-12");
        var restartedSource = new Source { Ids = Enumerable.Range(1, 25).ToArray() };
        await using var restartedProvider = Provider(restartedSource);
        await using var restarted = RecommendationTestServices.CreateService(_db.Factory, restartedProvider);
        restarted.Clock = clock;
        await restarted.LoadMoreAsync(first.Snapshot, new HashSet<int>());
        Assert.Contains(restartedSource.Ranges, range => range.From == "2023-11-12");
    }

    [Fact]
    public void DiscoveryLookaheadKeepsTheRawCursorAndNeverSkipsOrRepeatsAWork()
    {
        var ranked = Enumerable.Range(1, 85)
            .Select(i => new RankedTagWork(i, i > 65 ? 6.9 : 8, i is > 25 and < 55 or > 65 ? 1000 : 5000))
            .ToArray();
        var seen = new HashSet<int> { 3, 27, 28 };
        var page = RecommendationTagPage.Select(ranked, 0, seen.Contains);
        Assert.Equal(21, page.NextOffset);
        Assert.Equal(30, page.Ids.Count);
        Assert.Equal(10, page.Discoveries.Count);
        Assert.Contains(26, page.Discoveries);
        while (true)
        {
            Assert.All(page.Ids, id => Assert.True(seen.Add(id)));
            Assert.DoesNotContain(page.Discoveries, id => id > 65);
            if (page.NextOffset >= ranked.Length) break;
            var offset = page.NextOffset;
            page = RecommendationTagPage.Select(ranked, offset, seen.Contains);
            Assert.True(page.NextOffset > offset);
        }
        Assert.Equal(Enumerable.Range(1, 85), seen.Order());
    }

    [Fact]
    public void DiscoveryRequiresComparableRatingsAndNeverPromotesMissingVoteCounts()
    {
        var thin = Enumerable.Range(1, 5).Select(i => new RankedTagWork(i, 8, i == 5 ? 500 : 10000)).ToArray();
        Assert.Empty(RecommendationTagPage.Select(thin, 0, _ => false).Discoveries);
        var lane = thin.Concat([new(6, 8, 0), new(7, 8, 10000), new(8, 7.8, 7500), new(9, 6.8, 500)]).ToArray();
        Assert.Equal(5, Assert.Single(RecommendationTagPage.Select(lane, 0, _ => false).Discoveries));
    }

    [Fact]
    public async Task OneMetadataReadSuppliesTagsStudioAndVoiceWithoutReobservingAMergedWork()
    {
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (request.RequestUri!.AbsolutePath != "/v1/vocab") throw new InvalidOperationException();
            return Json(new { items = new[] { new { category = "tag", code = "music", nameZh = "音乐" } } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var person = new { id = 5, mainNames = new { ja = "配音" } };
        var studio = new { id = 6, mainNames = new { ja = "制作" } };
        var data = new
        {
            id = 101, tags = new[] { "music" },
            staff = new[] { new { role = "animation-production", participants = new[] { studio } } },
            characters = new[] { new { character = person, role = "main", cv = new[] { person } } },
        };
        await cache.SetCacheAsync("metadata:detail:1", JsonSerializer.Serialize(new { data }), TimeSpan.FromHours(1));
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await metadata.GetCurrentDataVersionAsync(default);
        var observed = new ConcurrentBag<int>();
        metadata.MergedDetailObserved += observed.Add;
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        var round = SingleHit([Tag]);
        var work = Assert.Single(await provider.GetNextWindowAsync(round, 30, default));

        Assert.Equal(101, work.Anime.ID);
        Assert.Contains(work.Features, f => f.Kind == RecommendationFeatureKind.Tag && f.Key == "音乐");
        Assert.Contains(work.Features, f => f.Kind == RecommendationFeatureKind.Studio && f.Key == "6");
        Assert.Contains(work.Features, f => f.Kind == RecommendationFeatureKind.VoiceActor && f.Key == "5");
        Assert.Equal([1], observed);
        Assert.DoesNotContain(work.Features, f => f.Key == "A"); // 旧 ID 的来源不能成为新作的推荐理由。
    }

    [Fact]
    public async Task MissingVocabularyDefersReducedTagsAndRetriesOnlyTheMissingCategory()
    {
        int details = 0, vocab = 0;
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (request.RequestUri!.AbsolutePath == "/v1/vocab")
            {
                var reply = Json(new { items = new[] { new { category = "tag", code = "quiet", nameZh = "安静" } } });
                if (Interlocked.Increment(ref vocab) == 1) reply.StatusCode = HttpStatusCode.BadRequest;
                return reply;
            }
            Interlocked.Increment(ref details);
            return Json(new { data = new { id = 1, tags = new[] { "quiet" } } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        var reduce = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "安静", "安静"), 0,
            RecommendationAdjustment.Reduce, []);
        var round = SingleHit([Tag, reduce]);
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        var item = Assert.Single(await provider.GetNextWindowAsync(round, 30, default));
        Assert.Contains(item.Features, f => f.Key == "安静");
        Assert.Equal(1, details);
        Assert.Equal(1, round.Enriched[1].Categories[RecommendationFeatureKind.Studio].Attempts);
        Assert.Equal(2, round.Enriched[1].Categories[RecommendationFeatureKind.Tag].Attempts);
    }

    [Fact]
    public async Task BrokenVocabularyIsTriedOncePerWindowAcrossTagSearchesAndAllFailedTagRetries()
    {
        int vocab = 0, details = 0;
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (request.RequestUri!.AbsolutePath == "/v1/vocab")
            {
                Interlocked.Increment(ref vocab);
                var reply = Json(new { });
                reply.StatusCode = HttpStatusCode.BadRequest;
                return reply;
            }
            Interlocked.Increment(ref details);
            var id = int.Parse(request.RequestUri.Segments[^1]);
            return Json(new { data = new { id, tags = new[] { "quiet" } } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        var reduce = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "安静", "安静"), 0,
            RecommendationAdjustment.Reduce, []);
        var round = new CandidateRound([Tag, reduce], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        foreach (var id in Enumerable.Range(1, 4)) round.Add(Source.Anime(id), Tag);
        Assert.Empty(await provider.GetNextWindowAsync(round, 4, default));
        int first = vocab;
        Assert.Empty(await provider.GetNextWindowAsync(round, 4, default));
        Assert.Equal((1, 2, 4), (first, vocab, details));
        Assert.Empty(round.Pending);
        Assert.All(round.Cursors, cursor => Assert.False(cursor.Exhausted));
    }

    [Fact]
    public async Task FailedMetadataDetailDoesNotIssueThreeMoreRequestsForTheSameDocument()
    {
        int details = 0;
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (request.RequestUri!.AbsolutePath == "/v1/vocab") return Json(new { items = Array.Empty<int>() });
            if (Interlocked.Increment(ref details) > 1) return Json(new { data = new { id = 1 } });
            var error = Json(new { });
            error.StatusCode = HttpStatusCode.BadRequest;
            return error;
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        var round = SingleHit([Tag]);
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.Equal(1, details);
        Assert.True(round.HasMore);
        Assert.Single(await provider.GetNextWindowAsync(round, 30, default));
        Assert.Equal(2, details);
    }

    [Fact]
    public async Task PublicInterestUsesVotesAndWishesFromTheSameAvailableSource()
    {
        var today = new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero);
        object Work(int id) => new
        {
            id, firstDate = "2024-09-01", tags = new[] { "quiet" },
            ratings = new[]
            {
                new { platform = "mal", score = 8, votes = 80000, fetchedOn = "2026-12-18" },
                new { platform = "bangumi", score = 8, votes = 800, fetchedOn = "2026-12-18" },
                new { platform = "anilist", score = 80, votes = 20000, fetchedOn = id == 1 ? "2026-12-15" : "2026-10-20" },
            },
            collections = new[]
            {
                new { platform = "bangumi", breakdown = new { wish = 70 } },
                new { platform = "anilist", breakdown = new { wish = 9000 } },
            },
        };
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (request.RequestUri!.AbsolutePath == "/v1/vocab")
                return Json(new { items = new[] { new { category = "tag", code = "quiet", nameZh = "安静" } } });
            return Json(new { items = new[] { Work(1), Work(2) } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var source = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory), new Clock(today));
        var page = Assert.Single(await new MetadataDataSource.RecommendationWindow(source, default)
            .ReadTagPagesAsync("安静", [new(0, null, null)], _ => false, default));
        var recent = page.Summaries![1];
        var stale = page.Summaries[2];
        Assert.Equal((20000L, 9000L), (recent.Votes, recent.Wishes.GetValueOrDefault()));
        Assert.Equal((800L, 70L), (stale.Votes, stale.Wishes.GetValueOrDefault()));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 30)]
    public async Task ReducedTagsApplyToTheWholeSeasonBeforeSpendingAnyBudgetOnPeople(
        bool includeStudio, int expectedDetails)
    {
        int queries = 0, details = 0, vocabularies = 0;
        static object Work(int id) => new
        {
            id, tags = id <= 30 ? new[] { "avoid" } : Array.Empty<string>(),
            staff = new[] { new { role = "animation-production",
                participants = new[] { new { id = id == 51 ? 6 : 7, mainNames = new { ja = "制作" } } } } },
            ratings = new[] { new { platform = "bangumi", score = id <= 30 ? 9.0 : 7.2, votes = 15000 } },
        };
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (request.RequestUri!.AbsolutePath == "/v1/vocab")
            {
                Interlocked.Increment(ref vocabularies);
                return Json(new { items = new[] { new { category = "tag", code = "avoid", nameZh = "减少项" } } });
            }
            if (request.RequestUri.AbsolutePath == "/v1/works")
            {
                Interlocked.Increment(ref queries);
                int size = includeStudio ? 51 : 50;
                return Json(new { total = size, items = Enumerable.Range(1, size).Select(Work) });
            }
            Interlocked.Increment(ref details);
            return Json(new { data = Work(int.Parse(request.RequestUri.Segments[^1])) });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        var reduce = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "减少项", "减少项"), 0,
            RecommendationAdjustment.Reduce, []);
        var studio = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Studio, "6", "制作"), 0,
            RecommendationAdjustment.Reduce, []);
        var page = await provider.GetPopularAsync(new HashSet<int> { 50 }, default,
            includeStudio ? [reduce, studio] : [reduce]);
        Assert.Equal((1, 4, expectedDetails), (queries, vocabularies, details)); // 四个分类各读一次。
        Assert.Equal(20, page.Count);
        Assert.Equal(Enumerable.Range(31, 19), page.Take(19).Select(item => item.Anime.ID));
        Assert.DoesNotContain(page, item => item.Anime.ID == 50);
        Assert.All(page, item => Assert.False(item.IsPersonalized));
        Assert.Contains("减少推荐", page[^1].ReasonSummary);
    }

    [Fact]
    public async Task BatchTagsProtectManualChoicesBeforeTheThirtyDetailSlotsAreSpent()
    {
        var batches = new ConcurrentBag<int[]>();
        var details = new ConcurrentBag<int>();
        static object Work(int id, bool summary)
        {
            var source = id <= 20 ? "a" : "b";
            string[] tags = id switch
            {
                1 => [source, "avoid", "want"],
                2 => [source, "avoid"],
                3 when summary => [source, "want"],
                40 => [source, "want"],
                _ => [source],
            };
            return new
            {
                id, tags, firstDate = "2026-01-01",
                ratings = new[] { new { platform = "bangumi", score = id <= 2 ? 9.0 : id == 40 ? 7.4 : 8.0,
                    votes = id == 2 ? 2000 : 30000 } },
            };
        }
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (uri.AbsolutePath == "/v1/vocab")
                return Json(new { items = new[] { "a", "b", "avoid", "want" }.Select(code =>
                    new { category = "tag", code, nameZh = code.ToUpperInvariant() }) });
            if (uri.AbsolutePath == "/v1/brief")
            {
                int start = uri.Query switch { "?tag=a" => 1, "?tag=b" => 21, _ => 0 };
                return Json(new { items = Enumerable.Range(start, start == 0 ? 0 : 20).Select(id => Work(id, true)) });
            }
            if (uri.AbsolutePath == "/v1/works")
            {
                var ids = Uri.UnescapeDataString(uri.Query[5..]).Split(',').Select(int.Parse).ToArray();
                batches.Add(ids);
                return Json(new { items = ids.Select(id => Work(id, true)) });
            }
            int id = int.Parse(uri.Segments[^1]);
            details.Add(id);
            return Json(new { data = Work(id, false) });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await remote.GetCurrentDataVersionAsync(default);
        await using var provider = new RecommendationCandidateProvider(remote, NullLogger<RecommendationCandidateProvider>.Instance);
        RecommendationFeatureProfile[] profile = [Tag, new(new(RecommendationFeatureKind.Tag, "B", "B"), 1, null, []),
            new(new(RecommendationFeatureKind.Tag, "WANT", "WANT"), 0, RecommendationAdjustment.Like, []),
            new(new(RecommendationFeatureKind.Tag, "AVOID", "AVOID"), 0, RecommendationAdjustment.Reduce, [])];
        var round = new CandidateRound(profile, new HashSet<int>(), new(2026, 11, 12), new(new([], 0)));
        var window = await provider.GetNextWindowAsync(round, 30, default);

        Assert.Equal(2, batches.Count);
        Assert.Equal(30, details.Count);
        Assert.DoesNotContain(1, details); // 同时命中“喜欢”与“减少”时，减少在先。
        Assert.DoesNotContain(2, details); // 不能通过相对低票的探索位重新入围。
        Assert.Contains(40, details);
        Assert.DoesNotContain(window.Single(w => w.Anime.ID == 3).Features, f => f.Key == "WANT");
        round.Consume(window.Select(w => w.Anime.ID));
        var next = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Contains(next, w => w.Anime.ID == 1);
        Assert.Contains(next, w => w.Anime.ID == 2);
    }

    [Fact]
    public async Task AgeBandsShareOneSummaryBatchButKeepTheirOwnOffsets()
    {
        var requests = new ConcurrentQueue<int[]>();
        int rankings = 0, details = 0;
        static object Work(int id) => new
        {
            id, firstDate = id <= 25 ? "2023-11-12" : "2023-11-11", tags = new[] { "a" },
            ratings = new[] { new { platform = "bangumi", score = 8, votes = 2000 } },
        };
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/v1/vocab")
                return Json(new { items = new[] { new { category = "tag", code = "a", nameZh = "A" } } });
            if (uri.AbsolutePath == "/v1/brief")
            {
                Interlocked.Increment(ref rankings);
                return Json(new { items = Enumerable.Range(1, 50).Select(Work) });
            }
            if (uri.AbsolutePath == "/v1/works")
            {
                var ids = Uri.UnescapeDataString(uri.Query[5..]).Split(',').Select(int.Parse).ToArray();
                requests.Enqueue(ids);
                return Json(new { items = ids.Reverse().Where(id => id != 6).Select(Work) });
            }
            Interlocked.Increment(ref details);
            return Json(new { data = Work(int.Parse(uri.Segments[^1])) });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        var round = new CandidateRound([Tag], new HashSet<int> { 1 }, new(2026, 11, 12), TasteRanking.WithoutHistory());
        var first = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(30, first.Count);
        Assert.Equal(Enumerable.Range(2, 20).Concat(Enumerable.Range(26, 20)), Assert.Single(requests));
        Assert.Equal([20, 21], round.Cursors.Select(c => c.Offset).Order());
        round.Consume(first.Select(w => w.Anime.ID));
        var rest = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(2, requests.Count);
        Assert.Equal(Enumerable.Range(22, 4).Concat(Enumerable.Range(46, 5)), requests.Last());
        Assert.Equal(Enumerable.Range(2, 49).Where(id => id != 6), first.Concat(rest).Select(w => w.Anime.ID).Order());
        Assert.Equal((1, 48), (rankings, details));
    }

    [Theory]
    [InlineData("/v1/brief")]
    [InlineData("/v1/works")]
    public async Task AFailedAgePairRetriesInTheNextWindowWithoutConsumingEitherCursor(string failedPath)
    {
        int attempts = 0;
        bool recover = false;
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Head) return Json(new { });
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == failedPath && !recover)
            {
                Interlocked.Increment(ref attempts);
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
            if (uri.AbsolutePath == "/v1/vocab")
                return Json(new { items = new[] { new { category = "tag", code = "a", nameZh = "A" } } });
            var works = Enumerable.Range(1, 2).Select(id => new
            {
                id, firstDate = id == 1 ? "2026-01-01" : "2021-01-01", tags = new[] { "a" },
                ratings = new[] { new { platform = "bangumi", score = 8, votes = 15000 } },
            }).ToArray();
            if (uri.AbsolutePath is "/v1/brief" or "/v1/works") return Json(new { items = works });
            return Json(new { data = works[int.Parse(uri.Segments[^1]) - 1] });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        var round = new CandidateRound([Tag], new HashSet<int>(), new(2026, 11, 12), TasteRanking.WithoutHistory());
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetNextWindowAsync(round, 30, default));
        Assert.Equal(1, attempts);
        Assert.All(round.Cursors, c => Assert.True(!c.Exhausted && c.Offset == 0));
        recover = true;
        var results = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal([1, 2], results.Select(w => w.Anime.ID));
        Assert.All(round.Cursors, c => Assert.True(c.Exhausted));
    }

    [Fact]
    public async Task DiscoveryCanReachPastTheFirstTwentyWithoutExtraPagesOrAnExtraDetailBudget()
    {
        var batches = new ConcurrentBag<int[]>();
        var details = new ConcurrentBag<int>();
        static object Work(int id)
        {
            bool quieter = id is >= 31 and <= 40;
            return new
            {
                id, firstDate = "2026-01-01", tags = new[] { id > 100 ? "b" : "a" },
                ratings = new[] { new { platform = "bangumi", score = quieter ? 7.4 : 8.0,
                    votes = quieter ? 2000 : 30000 } },
            };
        }
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (uri.AbsolutePath == "/v1/vocab")
                return Json(new { items = new[] { "a", "b" }.Select(code => new
                    { category = "tag", code, nameZh = code.ToUpperInvariant() }) });
            if (uri.AbsolutePath == "/v1/brief")
                return Json(new { items = Enumerable.Range(uri.Query.EndsWith("=a", StringComparison.Ordinal) ? 1 : 101, 40)
                    .Select(Work) });
            if (uri.AbsolutePath == "/v1/works")
            {
                var ids = Uri.UnescapeDataString(uri.Query[5..]).Split(',').Select(int.Parse).ToArray();
                batches.Add(ids);
                return Json(new { items = ids.Select(Work) });
            }
            int id = int.Parse(uri.Segments[^1]);
            details.Add(id);
            return Json(new { data = Work(id) });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await remote.GetCurrentDataVersionAsync(default);
        remote.RememberMergedIdentity(32, 31);
        await using var provider = new RecommendationCandidateProvider(remote, NullLogger<RecommendationCandidateProvider>.Instance);
        RecommendationFeatureProfile[] profile = [Tag, new(new(RecommendationFeatureKind.Tag, "B", "B"), 1, null, [])];
        var taste = TasteRanking.WithoutHistory();
        var round = new CandidateRound(profile, new HashSet<int> { 31 }, new(2026, 11, 12), taste);
        var window = await provider.GetNextWindowAsync(round, 30, default);
        var page = RecommendationScorer.Personalized(taste).RankPage(profile, window, round.Today);

        Assert.Equal(2, batches.Count);
        Assert.DoesNotContain(batches.SelectMany(ids => ids), id => id is 31 or 32);
        Assert.Equal(30, details.Count);
        Assert.Equal(20, page.Count);
        Assert.Equal(4, page.Count(r => r.Anime.ID is >= 33 and <= 40));
        Assert.All(page.Take(10), item => Assert.Equal(8, item.Anime.Score));
        Assert.All(page.Where(item => item.Anime.ID is >= 33 and <= 40),
            item => Assert.Equal(7.4, item.Anime.Score!.Value, 8));
        Assert.Equal(20, page.Select(item => item.Anime.ID).Distinct().Count());
    }

    [Fact]
    public async Task MetadataSkipsConsumedAndAliasedIdsBeforeSpendingThePageBudget()
    {
        var requested = new ConcurrentBag<int[]>();
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (uri.AbsolutePath == "/v1/vocab")
                return Json(new { items = new[] { new { category = "tag", code = "a", nameZh = "A" } } });
            if (uri.AbsolutePath == "/v1/brief")
                return Json(new { items = Enumerable.Range(1, 251).Select(id => new
                {
                    id, firstDate = "2026-01-01", ratings = new[] { new { platform = "bangumi", score = 8, votes = 500 } },
                }) });
            if (uri.AbsolutePath == "/v1/works")
            {
                var ids = Uri.UnescapeDataString(uri.Query[5..]).Split(',').Select(int.Parse).ToArray();
                requested.Add(ids);
                return Json(new { items = ids.Select(id => new { id, firstDate = "2026-01-01" }) });
            }
            return Json(new { data = new { id = int.Parse(uri.Segments[^1]), firstDate = "2026-01-01", tags = new[] { "a" } } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await remote.GetCurrentDataVersionAsync(default);
        remote.RememberMergedIdentity(201, 1);
        await using var provider = new RecommendationCandidateProvider(remote, NullLogger<RecommendationCandidateProvider>.Instance);
        var round = new CandidateRound([Tag], Enumerable.Range(1, 200).ToHashSet(), new(2026, 11, 12), TasteRanking.WithoutHistory());

        var first = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(30, first.Count);
        Assert.Equal(2, requested.Count);
        Assert.All(requested, ids => Assert.Equal(20, ids.Length));
        round.Consume(first.Select(item => item.Anime.ID));
        var second = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Equal(20, second.Count);
        Assert.Equal(3, requested.Count);
        Assert.Equal(Enumerable.Range(202, 50), requested.SelectMany(p => p).Order());
        Assert.Equal(Enumerable.Range(202, 50), first.Concat(second).Select(c => c.Anime.ID).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProductionTagPagingAdvancesPastFilteredRawIds(bool partial)
    {
        var requested = new ConcurrentBag<int>();
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (uri.AbsolutePath == "/v1/vocab") return Json(new { items = new[] { new { category = "tag", code = "a", nameZh = "A" } } });
            if (uri.AbsolutePath == "/v1/brief") return Json(new { items = Enumerable.Range(1, 21).Select(id => new { id, firstDate = "2026-01-01", ratings = new[] { new { platform = "bangumi", score = 8, votes = 1000 } } }) });
            if (uri.AbsolutePath == "/v1/works")
            {
                var ids = Uri.UnescapeDataString(uri.Query[5..]).Split(',').Select(int.Parse).ToArray();
                foreach (var id in ids) requested.Add(id);
                return Json(new { items = ids.Where(id => partial ? id != 1 : id == 21).Select(id => new { id, firstDate = "2026-01-01" }) });
            }
            var workId = int.Parse(uri.Segments[^1]);
            return Json(new { data = new { id = workId, firstDate = "2026-01-01", tags = new[] { "a" } } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(new PersonalAnimeDataSource(remote, _db.Factory), NullLogger<RecommendationCandidateProvider>.Instance);
        var round = new CandidateRound([Tag], new HashSet<int>(), new DateOnly(2026, 11, 12), TasteRanking.WithoutHistory());
        var window = await provider.GetNextWindowAsync(round, 30, default);
        Assert.Contains(window, candidate => candidate.Anime.ID == 21);
        Assert.Equal(partial ? 20 : 1, window.Count);
        Assert.Equal(21, requested.Count);
        Assert.Equal(21, requested.Distinct().Count());
    }

    [Fact]
    public async Task ProductionAdapterUsesCanonicalIdentityOnlyForRecommendation()
    {
        using var client = new HttpClient(new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head) return Json(new { });
            if (uri.AbsolutePath == "/v1/vocab") return Json(new { items = new[] { new { category = "tag", code = "a", nameZh = "A" } } });
            if (uri.AbsolutePath == "/v1/brief") return Json(new { items = new[] { new { id = 101, firstDate = "2026-01-01", ratings = new[] { new { platform = "bangumi", score = 8, votes = 1000 } } } } });
            if (uri.AbsolutePath == "/v1/works") return Json(new { items = new[] { new { id = 101, firstDate = "2026-01-01" } } });
            if (uri.AbsolutePath == "/v1/works/101")
            {
                var response = Json(new { code = "merged", mergedInto = 201 }); response.StatusCode = HttpStatusCode.NotFound; return response;
            }
            return Json(new { data = new { id = 201, firstDate = "2026-01-01", tags = new[] { "a" } } });
        })) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var remote = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        var personal = new PersonalAnimeDataSource(remote, _db.Factory);
        Assert.Equal(101, (await personal.GetAnimeDetailAsync(101, default))!.ID);
        await using var provider = new RecommendationCandidateProvider(personal, NullLogger<RecommendationCandidateProvider>.Instance);
        var round = new CandidateRound([Tag], new HashSet<int> { 201 }, new DateOnly(2026, 11, 12), TasteRanking.WithoutHistory());
        Assert.Empty(await provider.GetNextWindowAsync(round, 30, default));
        Assert.False(round.HasMore);
    }

    private static HttpResponseMessage Json(object value)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };
        response.Headers.Add("X-Data-Version", "20261112.1"); return response;
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Source : StrictAnimeDataSource
    {
        public int[] Ids { get; init; } = [1];
        public Func<int, int> Canonical { get; init; } = id => id;
        public bool Popular { get; init; }
        public int TagFailures { get; init; }
        public int StudioFailures { get; init; }
        public int DetailFailures { get; init; }
        public bool MissingDetails { get; init; }
        public Func<int, int, bool>? FailTag { get; init; }
        public Func<Task>? AfterActors { get; set; }
        public ConcurrentDictionary<(int, string), int> Calls { get; } = new();
        public ConcurrentBag<(string? From, string? To)> Ranges { get; } = [];
        private int Count(int id, string kind) => Calls.AddOrUpdate((id, kind), 1, (_, n) => n + 1);
        internal static Anime Anime(int id) => new(id, $"作品{id}", null, [], new(2026, 1, 1), null, "", 2026, 1, Score: 8);
        public override Task<Anime?> GetAnimeDetailAsync(int id, CancellationToken ct)
        { if (Count(id, "detail") <= DetailFailures) throw new HttpRequestException("合成详情失败"); return Task.FromResult<Anime?>(MissingDetails ? null : Anime(Canonical(id))); }
        public override Task<List<Tag>> GetTagsAsync(int id, CancellationToken ct)
        { var attempt = Count(id, "tags"); if (attempt <= TagFailures || FailTag?.Invoke(id, attempt) == true) throw new HttpRequestException("合成失败"); return Task.FromResult(new List<Tag> { new("A") }); }
        public override Task<List<Studio>> GetStudioAsync(int id, CancellationToken ct)
        {
            if (Count(id, "studios") <= StudioFailures) throw new HttpRequestException("合成制作方查询失败");
            return Task.FromResult(new List<Studio>());
        }
        public override async Task<List<VoiceActor>> GetCVsAsync(int id, CancellationToken ct) { Count(id, "actors"); if (AfterActors is { } callback) await callback(); return []; }
        public override Task<List<PersonWork>> GetPersonWorksAsync(int id, CancellationToken ct) => Task.FromResult(Ids.Select(id => new PersonWork(id, $"作品{id}", "导演", null, 8, new(2026, 1, 1))).ToList());
        public override Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort, CancellationToken ct, string? airDateFrom = null, string? airDateTo = null)
        { Ranges.Add((airDateFrom, airDateTo)); return Task.FromResult((airDateFrom is null ? [] : Ids.Skip(offset).Take(20).Select(Anime).ToList(), airDateFrom is null ? 0 : Ids.Length)); }
        public override Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct) => Task.FromResult(Popular ? Ids.Select(Anime).ToList() : new List<Anime>());
    }
}
