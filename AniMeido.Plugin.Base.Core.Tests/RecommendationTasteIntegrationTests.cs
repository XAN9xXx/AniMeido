using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;

namespace AniMeido.Tests;

public sealed class RecommendationTasteIntegrationTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _db = new();
    private readonly Source _source = new();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[][] Pairs = [["科幻", "政治"], ["校园", "日常"], ["科幻", "日常"], ["校园", "政治"]];

    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    private RecommendationCandidateProvider Provider() => new(_source, NullLogger<RecommendationCandidateProvider>.Instance);

    private async Task SeedPairsAsync(RecommendationService service, int perPair = 4)
    {
        for (int i = 0; i < Pairs.Length; i++)
        {
            for (int j = 1; j <= perPair; j++)
            {
                var id = i * perPair + j;
                _source.Tags[id] = Pairs[i];
                await service.Preferences.SetWorkAsync(id, new(i < 2 ? WorkAttitude.Like : WorkAttitude.Dislike));
            }
        }
    }

    [Fact]
    public async Task CancellingSingleTagsStillFindPreferredCombinationsWithoutPromotingTheOpposite()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await SeedPairsAsync(service);
        // 候选 ID 和公共评分刻意更有利于相反的组合。
        _source.Add(101, 10, Pairs[2]);
        _source.Add(102, 7, Pairs[0]);
        _source.Add(103, 10, Pairs[3]);
        _source.Add(104, 7, Pairs[1]);

        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());

        Assert.True(result.Snapshot.IsPersonalized);
        Assert.Equal(new RecommendationOverview(0, 0, 0, 0, 16, 16, true), result.Snapshot.Overview);
        Assert.Equal(0, _source.PopularReads);
        Assert.Equal([102, 104], result.Snapshot.Items.Take(2).Select(i => i.Anime.ID));
        Assert.All(result.Snapshot.Items.Take(2), i =>
        {
            foreach (var tag in _source.Tags[i.Anime.ID]) Assert.Contains(tag, i.PrimaryReason);
            Assert.DoesNotContain("%", i.PrimaryReason);
        });
        Assert.All(result.Profile, p => Assert.Equal(0, p.InferredScore, 9));
        Assert.All(result.Profile, p =>
        {
            Assert.Contains("喜欢《作品", p.EvidenceText);
            Assert.Contains("不喜欢《作品", p.EvidenceText);
        });
        Assert.All(result.Snapshot.Items, i => Assert.DoesNotContain("你偏好的标签", i.PrimaryReason));
    }

    [Fact]
    public async Task EmptyPersonalizedSourcesKeepTheProfileButDoNotLabelThePopularFallbackAsPersonalized()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await SeedPairsAsync(service);
        _source.Add(101, 8, "体育");

        var popular = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(101, Assert.Single(popular.Snapshot.Items).Anime.ID);
        Assert.False(popular.Snapshot.IsPersonalized);
        Assert.False(popular.Snapshot.HasMore);
        Assert.Equal(new RecommendationOverview(0, 0, 0, 0, 16, 16, false), popular.Snapshot.Overview);
        Assert.Null(popular.Snapshot.RoundTaste);
        Assert.NotEmpty(popular.Profile);
        Assert.Equal(popular.Profile, popular.Snapshot.RoundProfile);
        Assert.Equal(1, _source.PopularReads);

        _source.Add(102, 8, Pairs[0]);
        var personalized = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        Assert.Equal(102, Assert.Single(personalized.Snapshot.Items).Anime.ID);
        Assert.True(personalized.Snapshot.IsPersonalized);
        Assert.True(personalized.Snapshot.Overview!.UsesCombinations);
        Assert.NotNull(personalized.Snapshot.RoundTaste);
        Assert.Equal(1, _source.PopularReads);
    }

    [Fact]
    public async Task ExhaustingTheOnlyPageKeepsItsOriginalRoundAndReasons()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        service.Clock = new Clock();
        await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));
        _source.Tags[1] = ["科幻"];
        _source.Add(101, 8, "科幻");
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        var item = Assert.Single(first.Snapshot.Items);

        service.Clock = new Clock(1);
        var again = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        Assert.Equal(first.Snapshot.GeneratedAt, again.Snapshot.GeneratedAt);
        var retained = Assert.Single(again.Snapshot.Items);
        Assert.Equal(item.Anime.ID, retained.Anime.ID);
        Assert.Equal(item.PrimaryReason, retained.PrimaryReason);
        Assert.True(again.Snapshot.IsPersonalized);
        var cached = await service.GetCachedSnapshotAsync(allowExpired: true);
        Assert.Equal(first.Snapshot.GeneratedAt, cached?.GeneratedAt);
    }

    [Fact]
    public async Task PopularCounterexamplesCannotCrowdKnownPositiveCombinationsOutOfTheFirstWindow()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await SeedPairsAsync(service);
        // 四个来源的首批各不超过 20 部。只按公共分会先补 29 个反例，第一屏只剩 1 部。
        for (int i = 0; i < 29; i++) _source.Add(100 + i, 9, Pairs[2 + i % 2]);
        for (int i = 0; i < 10; i++) _source.Add(200 + i, 7, Pairs[i % 2]);

        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(Enumerable.Range(200, 10), result.Snapshot.Items.Select(item => item.Anime.ID).Order());
        Assert.All(result.Snapshot.Items, item => Assert.Contains("组合", item.PrimaryReason));
        Assert.Equal(30, _source.FeatureReads.Count(id => id >= 100));
        Assert.Equal(0, _source.PopularReads);
    }

    [Fact]
    public async Task InconsistentCombinationsCannotStartRemoteTagSearches()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        for (int i = 0; i < 16; i++)
        {
            _source.Tags[i + 1] = Pairs[i / 4];
            await service.Preferences.SetWorkAsync(i + 1, new(i % 2 == 0 ? WorkAttitude.Like : WorkAttitude.Dislike));
        }
        _source.Add(101, 8, Pairs[0]);
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Empty(_source.Searches);
        Assert.False(result.Snapshot.IsPersonalized);
        Assert.Equal("本季推荐", Assert.Single(result.Snapshot.Items).PrimaryReason);
        // 本季推荐也要能恢复当时的判断依据，方便检查互相冲突的感受。
        await using var restarted = RecommendationTestServices.CreateService(_db.Factory, provider);
        var saved = Assert.IsType<RecommendationSnapshot>(await restarted.GetCachedSnapshotAsync(true));
        Assert.Equal(4, saved.RoundProfile?.Count);
        Assert.All(saved.RoundProfile!, p => Assert.Equal("感受不一", p.DirectionText));
    }

    [Fact]
    public async Task ManualReductionWinsAgainstMultipleLikesEvenBeforeThereIsAnyHistory()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        foreach (var name in new[] { "科幻", "政治", "日常", "校园" })
            await service.SetFeaturePreferenceAsync(new(RecommendationFeatureKind.Tag, name, name),
                name == "校园" ? RecommendationAdjustment.Reduce : RecommendationAdjustment.Like);
        _source.Add(101, 10, "科幻", "政治", "日常", "校园");
        _source.Add(102, 6, "日常");
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal([102, 101], first.Snapshot.Items.Select(item => item.Anime.ID));
        Assert.Contains("减少推荐", first.Snapshot.Items.Last().ReasonSummary);
        Assert.Null(first.Snapshot.RoundTaste);
    }

    [Fact]
    public async Task ReducingATagOverridesTheBestCombinationButNotItsStoredOpinion()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await SeedPairsAsync(service);
        _source.Add(101, 10, Pairs[0]);
        _source.Add(102, 6, Pairs[1]);
        var feature = new RecommendationFeature(RecommendationFeatureKind.Tag, "科幻", "科幻");
        await service.SetFeaturePreferenceAsync(feature, RecommendationAdjustment.Reduce);
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(102, result.Snapshot.Items.First().Anime.ID);
        Assert.Equal(WorkAttitude.Like, (await service.Preferences.GetWorkAsync(1)).Attitude);
        Assert.DoesNotContain("科幻", _source.Searches);
        Assert.DoesNotContain(result.Snapshot.Items, i => i.Anime.ID == 101 && !i.Reasons.Any(r => r.IsReduction));
    }

    [Fact]
    public async Task InconclusiveCompletionDoesNotTurnAllUnratedCompletionsIntoLikes()
    {
        var tracking = new TrackingService(_db.Factory);
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        for (var i = 1; i <= 6; i++)
        {
            await tracking.SetStatusAsync(i, AnimeTrackingStatus.Completed);
            _source.Tags[i] = [i <= 4 ? "科幻" : "运动"];
        }
        for (var i = 1; i <= 4; i++)
            await service.Preferences.SetWorkAsync(i, new(i <= 2 ? WorkAttitude.Like : WorkAttitude.Dislike));
        _source.Add(101, 8, "运动");
        await service.RefreshAsync();
        Assert.DoesNotContain("运动", _source.Searches);
        Assert.DoesNotContain(5, _source.FeatureReads);

        await service.Preferences.SetWorkAsync(3, new(WorkAttitude.Neutral));
        await service.Preferences.SetWorkAsync(4, new(WorkAttitude.Neutral));
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Contains("运动", _source.Searches);
        Assert.Equal(new RecommendationOverview(6, 2, 2, 0, 4, 4, false), result.Snapshot.Overview);
        Assert.Equal(101, Assert.Single(result.Snapshot.Items).Anime.ID);
        Assert.Null((await service.Preferences.GetWorkAsync(5)).Attitude);
        Assert.Contains(3, _source.FeatureReads);
        Assert.DoesNotContain(result.Profile.SelectMany(p => p.Evidence), e => e.AnimeId is 3 or 4);
    }

    [Fact]
    public async Task UnconfiguredRatingsCanRetrieveFavouritesBelowTheOldMidpointWithoutManufacturingOpinions()
    {
        var archive = new ArchiveService(_db.Factory);
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        foreach (int id in Enumerable.Range(1, 3))
        {
            await archive.SetPersonalRatingAsync(id, $"参考{id}", id);
            _source.Tags[id] = [$"题材{id}"];
            _source.Add(id + 100, 10 - id, $"题材{id}");
        }
        await archive.SetPersonalRatingAsync(99, "不参与", 10);
        await service.Preferences.SetWorkAsync(99, new(ExcludeFromLearning: true));
        var generation = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.True(generation.Snapshot.IsPersonalized);
        Assert.Equal(103, Assert.Single(generation.Snapshot.Items).Anime.ID);
        Assert.DoesNotContain(99, _source.FeatureReads);
        Assert.DoesNotContain(2, _source.FeatureReads);
        Assert.Contains("评过分", generation.Snapshot.Items[0].PrimaryReason);
        Assert.Null((await service.Preferences.GetWorkAsync(3)).Attitude);
        await service.Preferences.SetHabitsAsync(new(LikeFrom: 8, DislikeThrough: 4));
        var adjusted = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.False(adjusted.Snapshot.IsPersonalized);
        Assert.All(adjusted.Profile, f => Assert.True(f.InferredScore < 0));
    }

    [Fact]
    public async Task EligibilityIsIndependentOfPermissionToLearnEvenWhenAllWorksMatch()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        var tracking = new TrackingService(_db.Factory);
        for (int id = 1; id <= 6; id++) _source.Add(id, 9, "科幻");
        await service.HideAnimeAsync(1, "已隐藏");
        await tracking.SetStatusAsync(2, AnimeTrackingStatus.Blocked);
        await tracking.SetStatusAsync(3, AnimeTrackingStatus.NotInterested);
        await new ArchiveService(_db.Factory).SetPersonalRatingAsync(4, "已评分", 8);
        await service.Preferences.SetWorkAsync(5, new(WorkAttitude.Neutral));
        await service.Preferences.SetWorkAsync(6, new(ExcludeFromLearning: true));
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(6, Assert.Single(result.Snapshot.Items).Anime.ID);
        Assert.Equal(4, Assert.Single(Assert.Single(result.Profile).Evidence).AnimeId);
    }

    [Fact]
    public async Task CacheAndMemoryDropNewlyBlockedAndHiddenCandidatesWithoutARefresh()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        var tracking = new TrackingService(_db.Factory);
        _source.Add(101, 8, "日常");
        _source.Add(102, 7, "科幻");
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(2, first.Snapshot.Items.Count);
        await tracking.SetStatusAsync(101, AnimeTrackingStatus.Blocked);
        var cached = Assert.IsType<RecommendationSnapshot>(await service.GetCachedSnapshotAsync(true));
        Assert.Equal(102, Assert.Single(cached.Items).Anime.ID);
        await service.HideAnimeAsync(102, "临时隐藏");
        Assert.Empty((await service.FilterRatedItemsAsync(first.Snapshot)).Items);
    }

    [Fact]
    public async Task RepeatedOldViewsCannotOutrankRealRecentInterestOrFabricateALike()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        service.Clock = new Clock();
        _source.Tags[1] = ["运动"];
        _source.Tags[2] = ["科幻"];
        _source.Tags[3] = ["机战"];
        _source.Add(101, 9, "运动");
        _source.Add(102, 6, "科幻");
        _source.Add(103, 10, "机战");
        using (var conn = await _db.Factory.OpenAsync())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO browse_history(AnimeID,TitleSnapshot,LastViewedAt,ViewCount)
                VALUES(1,'以前多次浏览',@old,200),(2,'最近浏览',@today,1),(3,'时间错误',@future,20);
                """;
            cmd.Parameters.AddWithValue("@old", Now.AddDays(-120).ToString("O"));
            cmd.Parameters.AddWithValue("@today", Now.ToString("O"));
            cmd.Parameters.AddWithValue("@future", Now.AddDays(5).ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(102, result.Snapshot.Items.First().Anime.ID);
        Assert.Contains("浏览", result.Snapshot.Items.First().PrimaryReason);
        Assert.DoesNotContain("喜欢", result.Snapshot.Items.First().PrimaryReason);
        Assert.DoesNotContain(3, _source.FeatureReads);
    }

    [Fact]
    public async Task GeneralAttributesAreNotContentButManualSelectionsStillWork()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));
        _source.Tags[1] = ["日本", "TV", "漫画改", "科幻"];
        _source.Add(101, 9, "TV", "日本");
        _source.Add(102, 6, "科幻");
        var inferred = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(102, Assert.Single(inferred.Snapshot.Items).Anime.ID);
        Assert.Equal("科幻", Assert.Single(inferred.Profile).Feature.Key);
        await service.SetFeaturePreferenceAsync(new(RecommendationFeatureKind.Tag, "TV", "TV"), RecommendationAdjustment.Like);
        var adjusted = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(101, adjusted.Snapshot.Items.First().Anime.ID);
        Assert.Contains("设为了喜欢", adjusted.Snapshot.Items.First().PrimaryReason);
    }

    [Fact]
    public async Task NewestScoreTiesCannotCrowdAllTheOtherEvidenceOutOfTheThirtyLookups()
    {
        var archive = new ArchiveService(_db.Factory);
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.Preferences.SetHabitsAsync(new(LikeFrom: 8, DislikeThrough: 4));
        await archive.SetPersonalRatingAsync(1, "反例", 4);
        _source.Tags[1] = ["机战"];
        for (int i = 2; i <= 50; i++)
        {
            await archive.SetPersonalRatingAsync(i, "高分", 10);
            _source.Tags[i] = ["运动"];
        }
        _source.Tags[51] = ["日常"];
        await new BrowseHistoryService(_db.Factory).RecordAsync(51, "刚看过");
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(30, _source.FeatureReads.Count);
        Assert.Contains(1, _source.FeatureReads);
        Assert.Contains(51, _source.FeatureReads);
        Assert.Contains(result.Profile, x => x.Feature.Key == "机战" && x.InferredScore < 0);
    }

    [Fact]
    public async Task RefreshMustReplaceTheRoundWhenOnlyNeutralExamplesChange()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        _source.Tags[1] = ["科幻"];
        _source.Tags[2] = ["悬疑"];
        _source.Tags[3] = ["校园"];
        _source.Tags[4] = ["运动"];
        for (int i = 101; i <= 145; i++) _source.Add(i, 8, "科幻");
        await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));
        await service.Preferences.SetWorkAsync(2, new(WorkAttitude.Dislike));
        await service.Preferences.SetWorkAsync(3, new(WorkAttitude.Neutral));
        await service.Preferences.SetWorkAsync(4, new(WorkAttitude.Neutral, true));
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        await service.Preferences.SetWorkAsync(3, new(WorkAttitude.Neutral, true));
        await service.Preferences.SetWorkAsync(4, new(WorkAttitude.Neutral));
        var next = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        Assert.Equal(first.Snapshot.Overview, next.Snapshot.Overview);
        Assert.Equal(first.Profile.Select(x => x.EvidenceText), next.Profile.Select(x => x.EvidenceText));
        Assert.True(first.Snapshot.HasMore);
        Assert.Equal(101, next.Snapshot.Items[0].Anime.ID);
        var tags = next.Snapshot.RoundTaste!.Groups.SelectMany(g => g).SelectMany(p => p.Tags).ToArray();
        Assert.Contains("运动", tags);
        Assert.DoesNotContain("校园", tags);
    }

    [Fact]
    public async Task ChangingBatchesContinuesPastTwoPagesUntilThisRoundRunsOut()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));
        _source.Tags[1] = ["科幻"];
        for (int i = 101; i <= 165; i++) _source.Add(i, 8, "科幻");

        var shown = new HashSet<int>();
        foreach (var count in new[] { 20, 20, 20, 5 })
        {
            var batch = Assert.IsType<RecommendationGeneration>(
                await service.RefreshAsync(preferNewBatch: shown.Count != 0));
            Assert.Equal(count, batch.Snapshot.Items.Count);
            Assert.All(batch.Snapshot.Items, item => Assert.True(shown.Add(item.Anime.ID)));
            Assert.Equal(shown.Count < 65, batch.Snapshot.HasMore);
        }
        // 一次空的经典查询和四页近作，不必为换批反复请求前几页。
        Assert.Equal(5, _source.Searches.Count);
        Assert.Equal(0, _source.PopularReads);
        var next = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        Assert.Equal(20, next.Snapshot.Items.Count);
        Assert.All(next.Snapshot.Items, item => Assert.InRange(item.Anime.ID, 101, 120));
    }

    [Fact]
    public async Task ChangingBatchAndScrollingShareProgressButAnOrdinaryRefreshStartsOver()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));
        _source.Tags[1] = ["科幻"];
        for (int i = 101; i <= 190; i++) _source.Add(i, 8, "科幻");

        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        var second = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        var more = await service.LoadMoreAsync(second.Snapshot, new HashSet<int>());
        var next = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        var views = first.Snapshot.Items.Concat(more.Snapshot.Items).Concat(next.Snapshot.Items);
        Assert.Equal(80, views.Select(item => item.Anime.ID).Distinct().Count());

        var fresh = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(first.Snapshot.Items.Select(item => item.Anime.ID),
            fresh.Snapshot.Items.Select(item => item.Anime.ID));
    }

    [Fact]
    public async Task ChangingBatchAfterMidnightRefreshesSourcesButSkipsTheVisiblePage()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        service.Clock = new Clock();
        await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));
        _source.Tags[1] = ["科幻"];
        for (int i = 101; i <= 165; i++) _source.Add(i, 8, "科幻");

        await service.RefreshAsync();
        var second = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        var visible = second.Snapshot.Items.Select(item => item.Anime.ID).ToHashSet();
        service.Clock = new Clock(1);
        var next = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        Assert.Equal(20, next.Snapshot.Items.Count);
        Assert.All(next.Snapshot.Items, item => Assert.DoesNotContain(item.Anime.ID, visible));
        Assert.Contains(next.Snapshot.Items, item => item.Anime.ID == 101);
    }

    [Fact]
    public async Task ElapsedSecondsBetweenRefreshesDoNotBreakChangingBatchWithRecentActivity()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await new BrowseHistoryService(_db.Factory).RecordAsync(1, "刚看过");
        _source.Tags[1] = ["科幻"];
        for (int i = 101; i <= 125; i++) _source.Add(i, 8, "科幻");
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        var next = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync(preferNewBatch: true));
        Assert.Equal(20, first.Snapshot.Items.Count);
        Assert.Equal(5, next.Snapshot.Items.Count);
        Assert.Empty(first.Snapshot.Items.Select(i => i.Anime.ID).Intersect(next.Snapshot.Items.Select(i => i.Anime.ID)));
    }

    [Fact]
    public async Task FrozenCombinationRoundContinuesAfterRestartWithoutReadingHistoryOrNewOpinions()
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await SeedPairsAsync(service);
        for (int i = 0; i < 46; i++)
            _source.Add(100 + i, 8, Pairs[i % 2]);
        var first = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(20, first.Snapshot.Items.Count);
        Assert.True(first.Snapshot.HasMore);
        _source.FeatureReads.Clear();
        for (int i = 1; i <= 16; i++)
            await service.Preferences.SetWorkAsync(i, new(i <= 8 ? WorkAttitude.Dislike : WorkAttitude.Like));

        await using var restarted = RecommendationTestServices.CreateService(_db.Factory, provider);
        var saved = Assert.IsType<RecommendationSnapshot>(await restarted.GetCachedSnapshotAsync(true));
        var batch = await restarted.LoadMoreAsync(saved, new HashSet<int>());
        Assert.Equal(20, batch.Items.Count);
        Assert.All(batch.Items, item => Assert.Contains("组合", item.PrimaryReason));
        Assert.Equal(40, batch.Snapshot.Items.Select(i => i.Anime.ID).Distinct().Count());
        Assert.DoesNotContain(_source.FeatureReads, id => id <= 16);
    }

    [Theory]
    [InlineData(9, 6, 101)]
    [InlineData(8, 7.95, 102)]
    public async Task LowConfidenceSimilarityOnlySwapsCloseScoresAndDoesNotClaimACombination(
        double partialQuality, double fullQuality, int expected)
    {
        await using var provider = Provider();
        await using var service = RecommendationTestServices.CreateService(_db.Factory, provider);
        await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));
        _source.Tags[1] = Pairs[0];
        _source.Add(101, partialQuality, "政治", "家庭");
        _source.Add(102, fullQuality, Pairs[0]);
        var result = Assert.IsType<RecommendationGeneration>(await service.RefreshAsync());
        Assert.Equal(expected, result.Snapshot.Items.First().Anime.ID);
        Assert.DoesNotContain(result.Snapshot.Items, i => i.PrimaryReason.Contains("组合", StringComparison.Ordinal));
        Assert.Contains("作品1", result.Snapshot.Items.First().PrimaryReason);
    }

    private sealed class Clock(int days = 0) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now.AddDays(days);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Source : StrictAnimeDataSource
    {
        internal Dictionary<int, string[]> Tags { get; } = [];
        internal ConcurrentQueue<int> FeatureReads { get; } = new();
        internal ConcurrentQueue<string> Searches { get; } = new();
        internal int PopularReads { get; private set; }
        private readonly List<Anime> _pool = [];

        internal void Add(int id, double score, params string[] tags)
        {
            Tags[id] = tags;
            _pool.Add(Anime(id, score));
        }

        private static Anime Anime(int id, double score = 8) =>
            new(id, $"作品{id}", null, [], new(2026, 6, 1), null, "", 2026, 1, Score: score);

        public override Task<List<Tag>> GetTagsAsync(int id, CancellationToken ct)
        {
            FeatureReads.Enqueue(id);
            return Task.FromResult(Tags.GetValueOrDefault(id, []).Select(name => new Tag(name)).ToList());
        }

        public override Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort,
            CancellationToken ct, string? airDateFrom = null, string? airDateTo = null)
        {
            Searches.Enqueue(tag);
            List<Anime> hits = airDateFrom is null ? [] : _pool.Where(a => Tags[a.ID].Contains(tag)).ToList();
            return Task.FromResult((hits.Skip(offset).Take(20).ToList(), hits.Count));
        }

        public override Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
        {
            PopularReads++;
            return Task.FromResult(_pool.ToList());
        }

        public override Task<Anime?> GetAnimeDetailAsync(int id, CancellationToken ct) =>
            Task.FromResult<Anime?>(_pool.FirstOrDefault(a => a.ID == id) ?? Anime(id));
        public override Task<List<Studio>> GetStudioAsync(int id, CancellationToken ct) => Task.FromResult(new List<Studio>());
        public override Task<List<VoiceActor>> GetCVsAsync(int id, CancellationToken ct) => Task.FromResult(new List<VoiceActor>());
    }
}
