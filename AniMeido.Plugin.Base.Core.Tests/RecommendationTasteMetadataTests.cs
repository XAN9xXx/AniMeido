using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Contracts.Models;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace AniMeido.Tests;

public sealed class RecommendationTasteMetadataTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _db = new();
    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task ColdFullAndLightweightReferencesUseTheSameQualityThresholdAsCandidates()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        var tags = new Dictionary<string, string> { ["sf"] = "科幻" };
        var cold = await metadata.FetchReferenceAsync(1, true, tags, default);
        Assert.Equal(7.25, cold!.PublicScore);
        foreach (var id in new[] { 2, 3 })
            await cache.SetCacheAsync($"metadata:detail:{id}",
                JsonSerializer.Serialize(Handler.Work(id)), TimeSpan.FromDays(1));
        var cached = await metadata.ReadCachedReferencesAsync([1, 2, 3], new HashSet<int> { 1 }, tags, default);
        Assert.Equal(cold.PublicScore, cached[1].PublicScore);
        Assert.Equal(cold.PublicScore, cached[2].PublicScore);
        Assert.Null(cached[3].PublicScore);
        Assert.Equal([1], handler.Requested);
    }

    [Fact]
    public async Task MissingVocabularyAndOneFailedWork_DoNotDiscardOtherReferencesOrPoisonTheNextRead()
    {
        var handler = new Handler { FailVocabularyAndFirstWork = true };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(_db.Factory));
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        RecommendationSeed[] seeds = [new(1, "", 1), new(2, "", 1)];

        var partial = await provider.ReadReferencesAsync(seeds, [], default);
        Assert.Equal(2, Assert.Single(partial).Key);
        Assert.Equal("作品2", partial[2].Title);
        Assert.Equal(7.25, partial[2].PublicScore);
        Assert.Empty(partial[2].Features);

        handler.FailVocabularyAndFirstWork = false;
        var recovered = await provider.ReadReferencesAsync(seeds, [], default);
        Assert.Equal([1, 2], recovered.Keys.Order());
        Assert.All(recovered.Values, item => Assert.Equal("科幻", Assert.Single(item.Features).DisplayName));
        Assert.Equal(1, handler.Requested.Count(id => id == 2));
    }

    [Fact]
    public async Task AChangedPublicReferenceReranksTheSameCandidatesOnRefreshEvenWhenPersonalScoresAreUnchanged()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        var archive = new ArchiveService(_db.Factory);

        await PutAsync(cache, archive, 1, "sf", 9, 9);
        await PutAsync(cache, archive, 2, "music", 6, 8);
        await PutAsync(cache, archive, 3, "sports", 5, 5);
        await PutAsync(cache, archive, 4, "sports", 4, 4);
        await PutAsync(cache, archive, 101, "sf", 8.05);
        await PutAsync(cache, archive, 102, "music", 8);

        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal([102, 101], first.Snapshot.Items.Select(item => item.Anime.ID));
        Assert.Equal(8, first.Snapshot.Items[0].Anime.Score);
        Assert.Equal(0, first.Snapshot.Overview!.Labels);

        await PutAsync(cache, archive, 2, "music", 9);
        var second = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        Assert.Equal([101, 102], second.Snapshot.Items.Select(item => item.Anime.ID));
        Assert.Empty(handler.Requested);
    }

    private static async Task PutAsync(CacheService cache, ArchiveService archive, int id, string tag,
        double score, double? personal = null, string firstDate = "2010-01-01", object[]? links = null)
    {
        var data = new
        {
            id, firstDate, tags = new[] { tag },
            relatedWorks = links ?? [],
            names = new[] { new { kind = "main", lang = "zh-Hans", text = $"作品{id}" } },
            ratings = new[] { new { platform = "mal", score, votes = 600 } },
        };
        var ttl = TimeSpan.FromDays(1);
        await cache.SetCacheAsync($"metadata:detail:{id}", JsonSerializer.Serialize(new { data }), ttl);
        if (personal is { } rating)
            await archive.SetPersonalRatingAsync(id, $"作品{id}", rating);
        if (id < 100) return;
        var page = JsonSerializer.Serialize(new { items = new[] { data }, total = 1 });
        await cache.SetCacheAsync($"metadata:brief:tag={tag}:data:20261201.1", page, ttl);
        await cache.SetCacheAsync($"metadata:works:{id}:data:20261201.1", page, ttl);
    }

    [Theory]
    [InlineData("prequel", 1, false, 102)]
    [InlineData("prequel", 1, true, 101)]
    [InlineData("prequel", 51, true, 101)]
    [InlineData("prequel", 99, true, 102)]
    [InlineData("prequel", 101, false, 101)]
    [InlineData("prequel", 0, false, 101)]
    [InlineData("sequel", 1, false, 101)]
    [InlineData("side-story", 1, false, 101)]
    public async Task EntryPriorityUsesOnlyKnownDirectPrequelsAndCompletedStatus(
        string relation, int linkedId, bool completed, int expected)
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await metadata.GetContentVocabularyAsync(default); // 先确认资料版本，旧版本的 ID 映射会被清空。
        metadata.RememberMergedIdentity(51, 1);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        var tracking = new TrackingService(_db.Factory);
        var archive = new ArchiveService(_db.Factory);
        await PutAsync(cache, archive, 1, "sf", 7);
        await PutAsync(cache, archive, 2, "music", 7);
        await tracking.SetStatusAsync(1, completed ? AnimeTrackingStatus.Completed : AnimeTrackingStatus.Following);
        await tracking.SetStatusAsync(2, completed ? AnimeTrackingStatus.Completed : AnimeTrackingStatus.Following);
        await PutAsync(cache, archive, 101, "sf", 8.1, links: [new { id = linkedId, relation, title = "关联" }]);
        await PutAsync(cache, archive, 102, "music", 8);

        var batch = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(expected, batch.Snapshot.Items[0].Anime.ID);
        var continuation = Assert.Single(batch.Snapshot.Items, x => x.Anime.ID == 101);
        Assert.Equal(8.1, continuation.Anime.Score!.Value, 8);
        Assert.Equal(0, batch.Snapshot.Overview!.Labels);
        Assert.Empty(handler.Requested);
    }

    [Fact]
    public async Task ReusingAnUnshownDetailPicksUpAConfirmedPrequelRedirect()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await PutAsync(cache, new ArchiveService(_db.Factory), 101, "sf", 8,
            links: [new { id = 51, relation = "prequel", title = "前作" }]);
        var feature = new RecommendationFeature(RecommendationFeatureKind.Tag, "科幻", "科幻");
        var round = new CandidateRound([new(feature, 2, null, [])], new HashSet<int>(), new(2026, 12, 1),
            TasteRanking.WithoutHistory());
        var first = Assert.Single(await provider.GetNextWindowAsync(round, 30, default));
        Assert.Equal([51], first.PrequelIds);
        metadata.RememberMergedIdentity(51, 1);
        var later = Assert.Single(await provider.GetNextWindowAsync(round, 30, default));
        Assert.Equal([1], later.PrequelIds);
        Assert.Empty(handler.Requested);
    }

    [Theory]
    [InlineData(AnimeTrackingStatus.Completed, 121)]
    [InlineData(AnimeTrackingStatus.Following, 122)]
    public async Task LoadingMoreUsesTheSameCompletionRuleAfterARestart(AnimeTrackingStatus status, int expected)
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        await PutAsync(cache, new ArchiveService(_db.Factory), 1, "sf", 7);
        await new TrackingService(_db.Factory).SetStatusAsync(1, status);

        var rows = Enumerable.Range(101, 22).Select(id => new
        {
            id, firstDate = "2010-01-01", tags = new[] { "sf" },
            names = new[] { new { kind = "main", lang = "zh-Hans", text = $"作品{id}" } },
            ratings = new[] { new { platform = "mal", score = id <= 120 ? 9 : id == 121 ? 8.1 : 8, votes = 600 } },
            relatedWorks = id == 121 ? [new { id = 1, relation = "prequel", title = "作品1" }] : Array.Empty<object>(),
        }).ToArray();
        var ttl = TimeSpan.FromDays(1);
        foreach (var data in rows)
            await cache.SetCacheAsync($"metadata:detail:{data.id}", JsonSerializer.Serialize(new { data }), ttl);
        await cache.SetCacheAsync("metadata:brief:tag=sf:data:20261201.1",
            JsonSerializer.Serialize(new { items = rows, total = rows.Length }), ttl);
        foreach (var items in rows.Chunk(20))
        {
            var key = string.Join(',', items.Select(r => r.id));
            await cache.SetCacheAsync($"metadata:works:{key}:data:20261201.1",
                JsonSerializer.Serialize(new { items, total = items.Length }), ttl);
        }
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(20, first.Snapshot.Items.Count);
        await using var reopened = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        var restored = Assert.IsType<RecommendationSnapshot>(await reopened.GetCachedSnapshotAsync(true));
        var more = await reopened.LoadMoreAsync(restored, new HashSet<int>());
        Assert.Equal(2, more.Items.Count);
        Assert.Equal(expected, more.Items[0].Anime.ID);
        Assert.Empty(handler.Requested);
    }

    [Fact]
    public async Task CorrectedPremiereYearsRerankEvenWhenPersonalAndPublicScoresAreUnchanged()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        var archive = new ArchiveService(_db.Factory);
        await PutAsync(cache, archive, 101, "sf", 8, firstDate: "2000-01-01");
        await PutAsync(cache, archive, 102, "music", 8, firstDate: "2010-01-01");
        async Task SetYearsAsync(string preferred, string other)
        {
            await PutAsync(cache, archive, 1, "sf", 7, 9, preferred);
            await PutAsync(cache, archive, 2, "music", 7, 9, other);
            await PutAsync(cache, archive, 3, "sports", 7, 6, preferred);
            await PutAsync(cache, archive, 4, "sports", 7, 2, other);
        }

        await SetYearsAsync("2010", "2000-04");
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal([102, 101], first.Snapshot.Items.Select(item => item.Anime.ID));
        await SetYearsAsync("2000-04", "2010");
        var second = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        Assert.Equal([101, 102], second.Snapshot.Items.Select(item => item.Anime.ID));
        Assert.Empty(handler.Requested);
    }

    [Fact]
    public async Task FollowingSeveralSeriesCanChangeTheOrderWithoutAddingALabelOrAnotherLookup()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        var archive = new ArchiveService(_db.Factory);
        var tracking = new TrackingService(_db.Factory);
        await PutAsync(cache, archive, 101, "sf", 8, firstDate: "2000-01-01");
        await PutAsync(cache, archive, 102, "music", 7.96, firstDate: "2010-01-01");
        for (int id = 1; id <= 3; id++)
        {
            await PutAsync(cache, archive, id, id == 1 ? "sf" : "music", 7, firstDate: "2010");
            await tracking.SetStatusAsync(id, AniMeido.Contracts.Models.AnimeTrackingStatus.Following);
        }

        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal([102, 101], first.Snapshot.Items.Select(item => item.Anime.ID));
        Assert.Equal(0, first.Snapshot.Overview!.Labels);
        Assert.Equal(0, first.Snapshot.Overview.Completed);
        Assert.Equal(7.96, first.Snapshot.Items[0].Anime.Score!.Value, 8);
        await using var restarted = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        var saved = Assert.IsType<RecommendationSnapshot>(await restarted.GetCachedSnapshotAsync(true));
        Assert.True(TasteBasis.SameSignals(first.Snapshot.RoundTaste, saved.RoundTaste));
        await restarted.Preferences.SetWorkAsync(3, new(ExcludeFromLearning: true));
        var next = Assert.IsType<RecommendationGeneration>(await restarted.RefreshAsync(preferNewBatch: true));
        Assert.Equal([101, 102], next.Snapshot.Items.Select(item => item.Anime.ID));
        Assert.Empty(handler.Requested);
    }

    [Fact]
    public async Task EachRefreshReusesAllFreshDetailsAndFetchesAtMostThirtyMissingWorks()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        for (int i = 1; i <= 48; i++)
            await service.Preferences.SetWorkAsync(i, new(WorkAttitude.Like, i == 48));
        for (int i = 1; i <= 12; i++)
            await cache.SetCacheAsync($"metadata:detail:{i}", JsonSerializer.Serialize(Handler.Work(i)), TimeSpan.FromDays(1));
        await cache.SetCacheAsync("metadata:detail:13", "{wrong", TimeSpan.FromDays(1));
        await cache.SetCacheAsync("metadata:detail:14", JsonSerializer.Serialize(Handler.Work(14)), TimeSpan.FromDays(-1));

        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());

        Assert.Equal(30, handler.Requested.Count);
        Assert.All(handler.Requested, id => Assert.InRange(id, 13, 47));
        Assert.Equal(42 * 3, Assert.Single(first.Profile).InferredScore, 8);
        var second = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(35, handler.Requested.Count);
        Assert.Equal(35, handler.Requested.Distinct().Count());
        Assert.Equal(47 * 3, Assert.Single(second.Profile).InferredScore, 8);
        var cached = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(35, handler.Requested.Count);
        Assert.Equal("科幻", Assert.Single(cached.Profile).Feature.DisplayName);
        Assert.DoesNotContain(48, handler.Requested);
    }

    [Fact]
    public async Task FreshUnavailableEntriesDoNotStarveOtherWorksAndCachedNeutralOpinionsAreUsable()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        await service.Preferences.SetWorkAsync(100, new(WorkAttitude.Neutral));
        await service.Preferences.SetWorkAsync(101, new(WorkAttitude.Like));
        await cache.SetCacheAsync("metadata:detail:100", JsonSerializer.Serialize(Handler.Work(100)), TimeSpan.FromDays(1));
        var initial = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(2, initial.Snapshot.Overview!.WithContent);
        Assert.Equal(101, Assert.Single(handler.Requested));

        for (int i = 1; i <= 30; i++)
        {
            await service.Preferences.SetWorkAsync(i, new(WorkAttitude.Like));
            await cache.SetCacheAsync($"metadata:detail:{i}", """{"problem":{"code":"not_found"}}""", TimeSpan.FromDays(1));
        }
        await service.Preferences.SetWorkAsync(102, new(WorkAttitude.Like));
        var next = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal([101, 102], handler.Requested);
        Assert.Equal(3, next.Snapshot.Overview!.WithContent);
        Assert.Equal(6, Assert.Single(next.Profile).InferredScore);
    }

    [Fact]
    public async Task ARefusalOnAnAliasAlsoStopsTheCanonicalWorkFromTeachingTheModel()
    {
        var handler = new Handler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        metadata.RememberMergedIdentity(5, 4);
        var tracking = new TrackingService(_db.Factory);
        await tracking.SetStatusAsync(4, AniMeido.Contracts.Models.AnimeTrackingStatus.Completed);
        await tracking.SetStatusAsync(5, AniMeido.Contracts.Models.AnimeTrackingStatus.NotInterested);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        await service.Preferences.SetWorkAsync(4, new(WorkAttitude.Like));
        var next = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Empty(next.Profile);
        Assert.Empty(handler.Requested);
    }

    [Fact]
    public async Task OnlyConfirmedSequelEdgesJoinAGroupAndAliasesCannotMultiplyVotes()
    {
        using var client = new HttpClient(new Handler()) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var cache = new CacheService(_db.Factory);
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, cache);
        await using var provider = new RecommendationCandidateProvider(metadata, NullLogger<RecommendationCandidateProvider>.Instance);
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider, cache);
        for (int i = 1; i <= 5; i++)
        {
            await service.Preferences.SetWorkAsync(i, new(WorkAttitude.Like));
            object[] edges = i switch
            {
                1 => [new { id = 2, relation = "sequel", title = "第二季" }],
                3 => [new { id = 2, relation = "prequel", title = "第二季" }, new { id = 4, relation = "side-story", title = "番外" }],
                _ => [],
            };
            await cache.SetCacheAsync($"metadata:detail:{i}",
                JsonSerializer.Serialize(Handler.Work(i == 5 ? 4 : i, edges)), TimeSpan.FromDays(1));
        }

        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());

        // 1—2—3 是一组；番外 4 与它的旧 ID 5 合起来只算一部。
        var tag = Assert.Single(result.Profile);
        Assert.Equal("科幻", tag.Feature.DisplayName);
        Assert.Equal(6, tag.InferredScore, 8);
        Assert.DoesNotContain(tag.Evidence, e => e.AnimeId == 5);
        await service.Preferences.SetWorkAsync(5, new(WorkAttitude.Like, true));
        var excluded = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(3, Assert.Single(excluded.Profile).InferredScore, 8);
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal ConcurrentQueue<int> Requested { get; } = new();
        internal bool FailVocabularyAndFirstWork { get; set; }

        internal static object Work(int id, object[]? edges = null) => new
        {
            data = new
            {
                id, names = new[] { new { kind = "main", lang = "zh-Hans", text = $"作品{id}" } },
                tags = new[] { "sf" }, countries = new[] { "country-test" }, format = "rare-format",
                ratings = new[] { new { platform = "mal", score = 7.25, votes = id == 3 ? 299 : 300 } },
                relatedWorks = edges ?? []
            }
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            object payload = new { items = Array.Empty<int>(), total = 0 };
            if (request.Method != HttpMethod.Head)
            {
                if (FailVocabularyAndFirstWork && uri.AbsolutePath is "/v1/vocab" or "/v1/works/1")
                    throw new HttpRequestException("资料暂时不可用");

                if (uri.AbsolutePath == "/v1/vocab")
                {
                    payload = new
                    {
                        items = new[]
                        {
                            new { category = "tag", code = "sf", nameZh = "科幻" },
                            new { category = "tag", code = "music", nameZh = "音乐" },
                            new { category = "tag", code = "sports", nameZh = "运动" },
                            new { category = "country", code = "country-test", nameZh = "地区甲" },
                            new { category = "format", code = "rare-format", nameZh = "特殊形式" },
                        }
                    };
                }
                else if (uri.AbsolutePath.StartsWith("/v1/works/", StringComparison.Ordinal))
                {
                    var id = int.Parse(uri.Segments[^1]);
                    Requested.Enqueue(id);
                    payload = Work(id);
                }
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload))
            };
            response.Headers.Add("X-Data-Version", "20261201.1");
            return Task.FromResult(response);
        }
    }
}
