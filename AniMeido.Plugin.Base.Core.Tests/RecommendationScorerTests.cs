using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public class RecommendationScorerTests
{
    private readonly RecommendationScorer _coldStart = RecommendationScorer.Personalized(TasteRanking.WithoutHistory());

    [Fact]
    public void BuildProfile_NormalizesFeaturesAndAppliesManualPreference()
    {
        var scienceFiction = Feature(
            RecommendationFeatureKind.Tag,
            "SCI-FI",
            "科幻");
        var adventure = Feature(
            RecommendationFeatureKind.Tag,
            "ADVENTURE",
            "冒险");
        var studio = Feature(
            RecommendationFeatureKind.Studio,
            "100",
            "测试制作方");
        var features = new Dictionary<
            int,
            IReadOnlyList<RecommendationFeature>>
        {
            [1] = [scienceFiction, adventure, studio],
        };
        var preferences = new[]
        {
            new RecommendationFeaturePreference(
                RecommendationFeatureKind.Tag,
                "sci-fi",
                "科幻",
                RecommendationAdjustment.Like,
                DateTimeOffset.UtcNow),
        };

        var profile = RecommendationScorer.BuildProfile(
            [new RecommendationSeed(1, "种子番剧", 4)],
            features,
            preferences);

        var tag = Assert.Single(profile, item => item.Feature.Key == "SCI-FI");
        Assert.Equal(4 / Math.Sqrt(2), tag.InferredScore, precision: 6);
        Assert.Equal(
            4 / Math.Sqrt(2) + 6,
            tag.EffectiveScore,
            precision: 6);
        Assert.Equal("种子番剧", Assert.Single(tag.Evidence).Title);
        Assert.Equal(
            4,
            Assert.Single(profile, item => item.Feature.Kind
                == RecommendationFeatureKind.Studio).InferredScore,
            precision: 6);
    }

    [Fact]
    public void SameCandidatesSeparateFeatureWeightsPersonalTiersAndPopularFallback()
    {
        var today = new DateOnly(2026, 11, 20);
        var inferred = Feature(RecommendationFeatureKind.Tag, "A", "冒险");
        var saved = Feature(RecommendationFeatureKind.Tag, "B", "校园");
        var liked = Feature(RecommendationFeatureKind.Tag, "C", "科幻");
        var reduced = Feature(RecommendationFeatureKind.Studio, "D", "制作方");
        RecommendationFeatureProfile[] profile =
        [
            new(inferred, 8, null, []),
            new(saved, 2.5, null, [], IsSavedTag: true),
            new(liked, 0, RecommendationAdjustment.Like, []),
            new(reduced, 0, RecommendationAdjustment.Reduce, []),
        ];
        RecommendationCandidate[] pool =
        [
            new(Anime(1, today, 9), [inferred]),
            new(Anime(2, today, 6), [saved]),
            new(Anime(3, today, 5), [liked]),
            new(Anime(4, today, 10), [inferred, reduced]),
            new(Anime(5, today, 9.5), []),
        ];

        var baseline = RecommendationScorer.FeatureBaseline.RankPage(profile, pool, today);
        Assert.Equal([3, 1, 2, 4], baseline.Select(item => item.Anime.ID));
        Assert.Equal([6, 9, 2.75, 3.25], baseline.Select(item => item.Score));

        // 即使没有历史，正式排序也会分开手动喜欢、收藏、推断和减少，分数本身仍在公共评分附近。
        var page = _coldStart.RankPage(profile, pool, today);
        Assert.Equal([3, 2, 1, 4], page.Select(item => item.Anime.ID));
        Assert.Equal([5d, 6, 9, 10], page.Select(item => item.Score));
        Assert.All(page, item => Assert.True(item.IsPersonalized));
        Assert.Contains("设为了喜欢", page[0].PrimaryReason);
        Assert.Contains("收藏了标签", page[1].PrimaryReason);
        Assert.Contains(page[^1].Reasons, reason => reason.IsReduction && reason.Feature == reduced);

        // 热门回退只传负向偏好，不要求正匹配；“减少”不能被高分抵消。
        var popular = RecommendationScorer.FeatureBaseline.TopByScore([profile[^1]], pool, today);
        Assert.Equal([5, 1, 2, 3, 4], popular.Select(item => item.Anime.ID));
        Assert.All(popular, item => Assert.False(item.IsPersonalized));
        Assert.Empty(popular[0].Reasons);
        Assert.True(Assert.Single(popular[^1].Reasons).IsReduction);
    }

    [Fact]
    public void Rank_UsesRecentClassicQuotaAndExplainsManualReduction()
    {
        var liked = Feature(
            RecommendationFeatureKind.Tag,
            "LIKED",
            "喜欢的标签");
        var reduced = Feature(
            RecommendationFeatureKind.Studio,
            "9",
            "降低的制作方");
        var profile = new[]
        {
            new RecommendationFeatureProfile(
                liked,
                2,
                null,
                [new RecommendationEvidence(1, "证据番剧", 2)]),
            new RecommendationFeatureProfile(
                reduced,
                0,
                RecommendationAdjustment.Reduce,
                []),
        };
        var today = new DateOnly(2026, 8, 1);
        var candidates = Enumerable.Range(1, 25)
            .Select(index => new RecommendationCandidate(
                Anime(
                    index,
                    index <= 14
                        ? today.AddYears(-1)
                        : today.AddYears(-8),
                    8),
                index == 1 ? [liked, reduced] : [liked]))
            .ToArray();

        var result = _coldStart.RankPage(
            profile,
            candidates,
            today);

        Assert.Equal(20, result.Count);
        Assert.Equal(13, result.Count(item => item.IsRecent));
        Assert.Equal(7, result.Count(item => !item.IsRecent));
        Assert.DoesNotContain(result, item => item.Anime.ID == 1);
        var first = Assert.Single(_coldStart.RankPage(profile, [candidates[0]], today));
        Assert.Contains(first.Reasons, reason => reason.IsReduction);
        Assert.Contains(first.Reasons, reason => reason.Text.Contains("证据番剧"));
    }

    [Fact]
    public void BuildProfile_IncludesSavedBangumiTagAsMediumSignal()
    {
        var profile = RecommendationScorer.BuildProfile(
            [],
            new Dictionary<int, IReadOnlyList<RecommendationFeature>>(),
            [],
            ["科幻"]);

        var savedTag = Assert.Single(profile);
        Assert.True(savedTag.IsSavedTag);
        Assert.Equal(2.5, savedTag.EffectiveScore);
        Assert.Equal("收藏的标签", savedTag.DirectionText);

        var result = _coldStart.RankPage(
            profile,
            [new RecommendationCandidate(
                Anime(99, new DateOnly(2026, 1, 1), 8),
                [savedTag.Feature])],
            new DateOnly(2026, 8, 1));
        Assert.Contains("收藏了标签", Assert.Single(result).ReasonSummary);
    }

    [Fact]
    public void FeatureBaseline_ExplainsOnlyTheStrongestScoredMatches()
    {
        var savedTag = new RecommendationFeatureProfile(
            Feature(RecommendationFeatureKind.Tag, "百合", "百合"),
            2.5,
            null,
            [],
            IsSavedTag: true);
        var inferred = new[] { 10d, 8d, 6d }
            .Select((score, index) => new RecommendationFeatureProfile(
                Feature(
                    RecommendationFeatureKind.Tag,
                    $"INFERRED-{index}",
                    $"推断 {index}"),
                score,
                null,
                [new RecommendationEvidence(1, "证据番剧", score)]))
            .ToArray();
        var profile = inferred.Append(savedTag).ToArray();
        var result = RecommendationScorer.FeatureBaseline.RankPage(
            profile,
            [new RecommendationCandidate(
                Anime(101, new DateOnly(2026, 1, 1), 8),
                profile.Select(item => item.Feature).ToArray())],
            new DateOnly(2026, 8, 1));

        var item = Assert.Single(result);
        Assert.DoesNotContain("收藏了标签“百合”", item.ReasonSummary);
        Assert.Equal(24.95, item.Score, 6);
    }

    [Fact]
    public void Rank_RejectsCandidateWithOnlyReducedFeatures()
    {
        var reduced = Feature(
            RecommendationFeatureKind.Tag,
            "REDUCED",
            "不喜欢的标签");
        var profile = new[]
        {
            new RecommendationFeatureProfile(
                reduced,
                0,
                RecommendationAdjustment.Reduce,
                []),
        };

        var result = _coldStart.RankPage(
            profile,
            [new RecommendationCandidate(
                Anime(1, new DateOnly(2026, 1, 1), 9),
                [reduced])],
            new DateOnly(2026, 8, 1));

        Assert.Empty(result);
    }

    [Fact]
    public void Rank_UsesStableIdOrderForEqualScores()
    {
        var feature = Feature(
            RecommendationFeatureKind.Tag,
            "日常",
            "日常");
        var profile = new[]
        {
            new RecommendationFeatureProfile(
                feature,
                5,
                null,
                [],
                IsSavedTag: true),
        };
        var candidates = Enumerable.Range(1, 2)
            .Select(id => new RecommendationCandidate(
                Anime(id, new DateOnly(2026, 1, 1), 8),
                [feature]))
            .Reverse().ToArray();

        var result = _coldStart.RankPage(
            profile,
            candidates,
            new DateOnly(2026, 8, 1));

        Assert.Equal([1, 2], result.Select(item => item.Anime.ID));
    }

    [Fact]
    public void Rank_DoesNotReturnDuplicateAnimeIds()
    {
        var feature = Feature(
            RecommendationFeatureKind.Tag,
            "日常",
            "日常");
        var profile = new[]
        {
            new RecommendationFeatureProfile(
                feature,
                5,
                null,
                []),
        };
        var anime = Anime(1, new DateOnly(2026, 1, 1), 8);

        var result = _coldStart.RankPage(
            profile,
            [
                new RecommendationCandidate(anime, [feature]),
                new RecommendationCandidate(anime, [feature]),
            ],
            new DateOnly(2026, 8, 1));

        Assert.Single(result);
    }

    [Fact]
    public void BuildProfile_PreservesBrowsingEvidenceWithoutCallingItALike()
    {
        var feature = Feature(RecommendationFeatureKind.Tag, "TRAVEL", "旅行");
        var profile = RecommendationScorer.BuildProfile(
            [new RecommendationSeed(1, "浏览的作品", 0.5,
                [new RecommendationSignal(RecommendationEvidenceSource.Browsing, 0.5)])],
            new Dictionary<int, IReadOnlyList<RecommendationFeature>>
            {
                [1] = [feature],
            }, []);
        var evidence = Assert.Single(Assert.Single(profile).Evidence);
        Assert.Equal(RecommendationEvidenceSource.Browsing, evidence.Source);
        var result = _coldStart.RankPage(profile,
            [new RecommendationCandidate(Anime(2, new DateOnly(2026, 1, 1), 8),
                [feature])], new DateOnly(2026, 8, 1));
        Assert.Contains("浏览过", Assert.Single(result).PrimaryReason);
        Assert.DoesNotContain("喜欢", result[0].PrimaryReason);
    }

    [Fact]
    public void ExplanationsKeepAWatchlistSeparateFromAnUnfavorableRatingOrAnExplicitDislike()
    {
        var genre = Feature(RecommendationFeatureKind.Tag, "M", "音乐");
        var other = Feature(RecommendationFeatureKind.Tag, "S", "校园");
        var today = new DateOnly(2026, 10, 1);
        RecommendationItem Explain(RecommendationEvidenceSource source) =>
            Assert.Single(_coldStart.RankPage([
                new(genre, 1, null, [new(1, "甲", 1, RecommendationEvidenceSource.Following)]),
                new(other, -2, null, [new(2, "乙", -2, source)]),
            ], [new(Anime(3, today, 8), [genre, other])], today));

        var rating = Explain(RecommendationEvidenceSource.PersonalRating);
        Assert.Equal(8, rating.Score);
        Assert.Contains("关注的《甲》", rating.PrimaryReason);
        Assert.Contains("《乙》", rating.ReasonSummary);
        Assert.Contains("评分", rating.ReasonSummary);
        Assert.DoesNotContain("喜欢", rating.ReasonSummary);
        Assert.DoesNotContain("减分", rating.ReasonSummary);
        var dislike = Explain(RecommendationEvidenceSource.ExplicitAttitude);
        Assert.Contains("不喜欢的《乙》", dislike.ReasonSummary);
        Assert.DoesNotContain("评分", dislike.ReasonSummary);
    }

    [Fact]
    public void ManualReduction_RemainsNegativeDespiteStrongInference()
    {
        var feature = Feature(RecommendationFeatureKind.Tag, "POPULAR", "常见标签");
        var profile = new RecommendationFeatureProfile(feature, 12,
            RecommendationAdjustment.Reduce, []);
        Assert.True(profile.EffectiveScore < 0);
        var result = _coldStart.RankPage([profile],
            [new RecommendationCandidate(Anime(1, new DateOnly(2026, 1, 1), 9),
                [feature])], new DateOnly(2026, 8, 1));
        Assert.Empty(result);
    }

    [Fact]
    public void WeakNeutralInference_DoesNotByItselfRecommendAWork()
    {
        var feature = Feature(RecommendationFeatureKind.Tag, "WEAK", "弱信号");
        var profile = new RecommendationFeatureProfile(feature, 0.2, null, []);
        Assert.False(profile.IsActiveForRecommendation);
        var result = _coldStart.RankPage([profile],
            [new RecommendationCandidate(Anime(1, new DateOnly(2026, 1, 1), 9),
                [feature])], new DateOnly(2026, 8, 1));
        Assert.Empty(result);
    }

    [Fact]
    public void Rank_DoesNotChangeScoreWithCandidateWindowComposition()
    {
        var common = Feature(RecommendationFeatureKind.Tag, "COMMON", "常见");
        var distinctive = Feature(RecommendationFeatureKind.Tag, "RARE", "独特");
        var profile = new[]
        {
            new RecommendationFeatureProfile(common, 4, null, []),
            new RecommendationFeatureProfile(distinctive, 3, null, []),
        };
        var candidates = Enumerable.Range(1, 20).Select(id =>
            new RecommendationCandidate(Anime(id, new DateOnly(2026, 1, 1), 8),
                id == 20 ? [distinctive] : [common])).ToArray();

        var today = new DateOnly(2026, 8, 1);
        var alone = _coldStart.RankPage(profile, [candidates[19]], today);
        var together = _coldStart.RankPage(profile, candidates, today);
        Assert.Equal(Assert.Single(alone).Score,
            Assert.Single(together, item => item.Anime.ID == 20).Score);
        Assert.Equal(1, together[0].Anime.ID);
    }

    [Fact]
    public void FeatureBaseline_RewardsMultiplePreferencesWithoutCountingAFourth()
    {
        var features = Enumerable.Range(1, 4)
            .Select(id => Feature(RecommendationFeatureKind.Tag, $"TAG-{id}", $"标签{id}"))
            .ToArray();
        var profile = features.Select(feature =>
            new RecommendationFeatureProfile(feature, 2, null, [])).ToArray();
        var candidates = Enumerable.Range(1, 4).Select(id =>
            new RecommendationCandidate(Anime(id, new DateOnly(2026, 1, 1), 8),
                features.Take(id).ToArray())).ToArray();

        var result = RecommendationScorer.FeatureBaseline.RankPage(profile, candidates,
            new DateOnly(2026, 8, 1)).ToDictionary(item => item.Anime.ID);
        Assert.Equal(result[1].Score + 2.1, result[2].Score, 6);
        Assert.Equal(result[2].Score + 2.1, result[3].Score, 6);
        Assert.Equal(result[3].Score, result[4].Score, 6);
    }

    [Fact]
    public void Rank_ManualLikeOutranksAWeakerInferredPreference()
    {
        var liked = Feature(RecommendationFeatureKind.Tag, "LIKED", "手动喜欢");
        var inferred = Feature(RecommendationFeatureKind.Tag, "INFERRED", "推断喜欢");
        var profile = new[]
        {
            new RecommendationFeatureProfile(liked, 0,
                RecommendationAdjustment.Like, []),
            new RecommendationFeatureProfile(inferred, 4, null, []),
        };
        var candidates = new[]
        {
            new RecommendationCandidate(Anime(1, new DateOnly(2026, 1, 1), 8),
                [liked]),
            new RecommendationCandidate(Anime(2, new DateOnly(2026, 1, 1), 8),
                [inferred]),
        };

        var result = _coldStart.RankPage(profile, candidates,
            new DateOnly(2026, 8, 1));
        Assert.Equal(1, result[0].Anime.ID);
    }

    [Fact]
    public void BuildProfile_UsesDistinctWorksForEvidenceSlots()
    {
        var feature = Feature(RecommendationFeatureKind.Tag, "SAME", "共同标签");
        var seeds = new[]
        {
            new RecommendationSeed(1, "作品一", 3,
                [new RecommendationSignal(RecommendationEvidenceSource.Completed, 2),
                    new RecommendationSignal(RecommendationEvidenceSource.PersonalRating, 1)]),
            new RecommendationSeed(2, "作品二", 1.5,
                [new RecommendationSignal(RecommendationEvidenceSource.Browsing, 1.5)]),
        };
        var profile = RecommendationScorer.BuildProfile(seeds,
            new Dictionary<int, IReadOnlyList<RecommendationFeature>>
            {
                [1] = [feature],
                [2] = [feature],
            }, []);

        Assert.Equal(2, Assert.Single(profile).Evidence.Select(item => item.AnimeId)
            .Distinct().Count());
    }

    [Fact]
    public void CachedExamplesKeepAnExplicitLikeEvenWhenLargerScoresHideItInTheTotal()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "科幻", "科幻");
        RecommendationSeed[] rows = [
            new(1, "喜欢的作品", 1, [new(RecommendationEvidenceSource.ExplicitAttitude, 1)]),
            new(2, "评分一", 3, [new(RecommendationEvidenceSource.PersonalRating, 3)]),
            new(3, "评分二", 3, [new(RecommendationEvidenceSource.PersonalRating, 3)]),
            new(4, "评分三", -3, [new(RecommendationEvidenceSource.PersonalRating, -3)]),
            new(5, "评分四", -3, [new(RecommendationEvidenceSource.PersonalRating, -3)]),
            new(6, "评分五", -1, [new(RecommendationEvidenceSource.PersonalRating, -1)]),
        ];
        var entry = Assert.Single(RecommendationScorer.BuildProfile(rows,
            rows.ToDictionary(r => r.AnimeId, _ => (IReadOnlyList<RecommendationFeature>)[tag]), []));
        Assert.False(entry.IsActiveForRecommendation);
        Assert.True(entry.HasPositiveExample);
        Assert.Contains("喜欢《喜欢的作品》", entry.EvidenceText);
        Assert.Contains("减分", entry.EvidenceText);
        Assert.Equal(3, entry.Evidence.Count);

        var weak = entry with { InferredScore = 0.1, Evidence = [new(1, "单部", 0.1, RecommendationEvidenceSource.ExplicitAttitude)] };
        Assert.NotEqual("感受不一", weak.DirectionText);
    }

    [Fact]
    public void EvidenceText_DescribesDisplayedExamplesRatherThanAllSources()
    {
        var feature = Feature(RecommendationFeatureKind.Tag, "SHARED", "共同标签");
        var seeds = Enumerable.Range(1, 6)
            .Select(id => new RecommendationSeed(id, $"作品{id}", 1))
            .ToArray();
        var features = seeds.ToDictionary(seed => seed.AnimeId,
            _ => (IReadOnlyList<RecommendationFeature>)[feature]);

        var profile = RecommendationScorer.BuildProfile(seeds, features, []);

        Assert.Equal(3, Assert.Single(profile).Evidence.Count);
        foreach (var example in profile[0].Evidence) Assert.Contains(example.Title, profile[0].EvidenceText);
        Assert.DoesNotContain("作品6", profile[0].EvidenceText);
        Assert.DoesNotContain("喜欢", profile[0].EvidenceText);
    }

    [Fact]
    public void ProfileMergesCaseVariantsAndCountsEachSavedTagOnce()
    {
        var upper = Feature(RecommendationFeatureKind.Tag, "SCI-FI", "科幻");
        var lower = upper with { Key = "sci-fi" };
        var profile = RecommendationScorer.BuildProfile(
            [new RecommendationSeed(1, "证据", 4)],
            new Dictionary<int, IReadOnlyList<RecommendationFeature>> { [1] = [upper, lower] },
            [new(RecommendationFeatureKind.Tag, "sci-fi", "科幻", RecommendationAdjustment.Like, DateTimeOffset.UtcNow)],
            ["SCI-FI", "sci-fi", " SCI-FI "]);
        var feature = Assert.Single(profile);
        Assert.Equal(6.5, feature.InferredScore);
        var item = Assert.Single(RecommendationScorer.FeatureBaseline.RankPage(profile,
            [new(Anime(2, new DateOnly(2026, 1, 1), 8), [upper, lower])], new(2026, 11, 11)));
        Assert.Equal(13.25, item.Score, 6);
    }

    [Theory]
    [InlineData(" 科 幻 ", "科 幻", "科 幻")]
    [InlineData(" Sci-Fi ", "SCI-FI", "Sci-Fi")]
    [InlineData("Cafe\u0301", "CAFÉ", "Cafe\u0301")]
    public void SavedTags_ShareCanonicalIdentityButKeepFirstDisplayName(string input, string key, string display)
    {
        var profile = RecommendationScorer.BuildProfile([], new Dictionary<int, IReadOnlyList<RecommendationFeature>>(),
            [], [" ", input, key]);

        var tag = Assert.Single(profile);
        Assert.Equal(new RecommendationFeature(RecommendationFeatureKind.Tag, key, display), tag.Feature);
        Assert.Equal(2.5, tag.EffectiveScore);
    }

    [Fact]
    public void SavedTags_KeepWidthVariantsDistinctEvenWhenTasteIgnoresThem()
    {
        var profile = RecommendationScorer.BuildProfile([], new Dictionary<int, IReadOnlyList<RecommendationFeature>>(),
            [], ["tv", "ＴＶ"]);

        Assert.Equal(["TV", "ＴＶ"], profile.Select(p => p.Feature.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Reasons_PreferManualThenSavedEvenWhenInferredMatchIsStronger()
    {
        DateOnly today = new(2026, 12, 1);
        var inferred = Feature(RecommendationFeatureKind.Tag, "A", "日常");
        var saved = Feature(RecommendationFeatureKind.Tag, "B", "音乐");
        var liked = Feature(RecommendationFeatureKind.Tag, "C", "奇幻");
        RecommendationFeatureProfile[] profile =
        [
            new(inferred, 12, null, []),
            new(saved, 8, null, [], IsSavedTag: true),
            new(liked, 0, RecommendationAdjustment.Like, []),
        ];

        var result = _coldStart.RankPage(profile,
            [new(Anime(1, today, 8), [inferred, saved, liked])], today);

        Assert.Equal([liked, saved], Assert.Single(result).Reasons.Select(reason => reason.Feature));
    }

    [Fact]
    public void ClassicSelectionSharesRecentFeatureAndStudioCounts()
    {
        var same = Feature(RecommendationFeatureKind.Tag, "SAME", "相同依据");
        var different = Feature(RecommendationFeatureKind.Tag, "OTHER", "另一依据");
        var studio = Feature(RecommendationFeatureKind.Studio, "1", "共同制作方");
        var profile = new RecommendationFeatureProfile[] { new(same, 6, null, []), new(different, 5.9, null, []) };
        var candidates = Enumerable.Range(1, 14).Select(id => new RecommendationCandidate(
            Anime(id, new(2026, 1, 1), 8), [same, studio])).ToList();
        candidates.Add(new(Anime(100, new(2010, 1, 1), 8), [same, studio]));
        candidates.AddRange(Enumerable.Range(101, 6).Select(id => new RecommendationCandidate(
            Anime(id, new(2010, 1, 1), 8), [different])));
        var items = RecommendationScorer.FeatureBaseline.RankPage(profile, candidates, new(2026, 11, 11));
        Assert.Equal(20, items.Count);
        Assert.Equal(14, items.Count(item => item.IsRecent));
        Assert.Equal(101, items.First(item => !item.IsRecent).Anime.ID);
    }

    [Fact]
    public void ExplorationDoesNotPromoteAnExplicitlyReducedCandidateOverAPositiveAlternative()
    {
        var first = Feature(RecommendationFeatureKind.Tag, "FIRST", "第一偏好");
        var second = Feature(RecommendationFeatureKind.Tag, "SECOND", "第二偏好");
        var reduced = Feature(RecommendationFeatureKind.Tag, "REDUCED", "减少的标签");
        var profile = new RecommendationFeatureProfile[]
        {
            new(first, 2, null, []), new(second, 2, null, []),
            new(reduced, 0, RecommendationAdjustment.Reduce, []),
        };
        var candidates = Enumerable.Range(1, 14).Select(id => new RecommendationCandidate(
            Anime(id, new(2026, 1, 1), 8), [first, second])).Append(
                new(Anime(99, new(2026, 1, 1), 8), [first, reduced])).ToArray();
        var items = _coldStart.RankPage(profile, candidates, new(2026, 11, 11));
        Assert.Equal(14, items[13].Anime.ID);
        Assert.Contains(items.Single(item => item.Anime.ID == 99).Reasons, reason => reason.IsReduction);
    }

    [Fact]
    public void DiscoveryKeepsExplicitPrioritiesAndRejectsPoorOrNegativeMatches()
    {
        var a = Feature(RecommendationFeatureKind.Tag, "A", "A");
        var b = Feature(RecommendationFeatureKind.Tag, "B", "B");
        var c = Feature(RecommendationFeatureKind.Tag, "C", "C");
        RecommendationFeatureProfile[] profile =
        [
            new(a, 2, null, []), new(b, 0, RecommendationAdjustment.Reduce, []), new(c, -5, null, []),
        ];
        var taste = TasteRanking.WithoutHistory();
        var today = new DateOnly(2026, 12, 21);
        var usual = Enumerable.Range(1, 20).Select(id => new RecommendationCandidate(Anime(id, today, 8), [a])
            { RatingCount = 10000 });
        RecommendationCandidate Other(int id, double score, params RecommendationFeature[] features)
            => new(Anime(id, today, score), features) { IsDiscovery = true, RatingCount = 2000 };
        RecommendationCandidate[] pool =
        [
            .. usual, Other(21, 7.5, a), Other(22, 7.1, a), Other(23, 7.8, a, b),
            Other(24, 7.9, a, c), Other(25, 7.8, c),
        ];
        var items = RecommendationScorer.Personalized(taste).RankPage(profile, pool, today);
        Assert.Equal(21, Assert.Single(items, i => i.Anime.ID > 20).Anime.ID);
        Assert.Equal(items.Select(i => i.Anime.ID),
            RecommendationScorer.Personalized(taste).RankPage(profile, pool.Reverse().ToArray(), today).Select(i => i.Anime.ID));
        var favorite = Feature(RecommendationFeatureKind.Tag, "D", "D");
        var preferred = usual.Select(i => i with { Features = [favorite] }).Append(Other(30, 7.9, a)).ToArray();
        var manual = RecommendationScorer.Personalized(taste).RankPage([.. profile, new(favorite, 1, RecommendationAdjustment.Like, [])],
            preferred, today);
        Assert.DoesNotContain(manual, item => item.Anime.ID == 30);
    }

    [Fact]
    public void LowerReachAloneCannotDisplaceAMuchBetterRatedAndMoreRelevantWork()
    {
        var a = Feature(RecommendationFeatureKind.Tag, "A", "A");
        var b = Feature(RecommendationFeatureKind.Tag, "B", "B");
        RecommendationFeatureProfile[] profile = [new(a, 5, null, []), new(b, 1, null, [])];
        var today = new DateOnly(2026, 12, 21);
        var usual = Enumerable.Range(1, 20).Select(id => new RecommendationCandidate(
            Anime(id, today, 8), [a, b]) { RatingCount = 10000 }).ToArray();
        // 两部的主要依据都是 A，探索候选少了一个本人喜欢的题材。
        var other = new RecommendationCandidate(Anime(21, today, 7.4), [a])
            { IsDiscovery = true, RatingCount = 500 };
        var result = _coldStart.RankPage(profile, [.. usual, other], today);
        Assert.DoesNotContain(result, item => item.Anime.ID == 21);
    }

    [Fact]
    public void DiscoveriesDoNotTakeAwayScarceRecentSlots()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "A", "A");
        var pool = Enumerable.Range(1, 30).Select(id => new RecommendationCandidate(
            Anime(id, new(id <= 8 ? 2026 : 2010, 1, 1), id <= 8 ? 8 : id <= 26 ? 8.5 : 7.8), [tag])
            { IsDiscovery = id > 26, RatingCount = id > 26 ? 2000 : 10000 }).ToArray();
        var page = _coldStart.RankPage([new(tag, 2, null, [])], pool,
            new(2026, 12, 21));
        Assert.Equal(8, page.Count(item => item.IsRecent));
    }

    [Fact]
    public void DiversityRemainsSoftWhenOnlyOnePreferenceHasCandidates()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "ONE", "唯一题材");
        var profile = new RecommendationFeatureProfile[] { new(tag, 4, null, []) };
        var items = _coldStart.RankPage(profile, Enumerable.Range(1, 30).Select(id =>
            new RecommendationCandidate(Anime(id, new(2026, 1, 1), 8), [tag])).ToArray(), new(2026, 11, 11));
        Assert.Equal(20, items.Count);
        Assert.Equal(Enumerable.Range(1, 20), items.Select(item => item.Anime.ID));
    }

    [Theory]
    [InlineData(2025, 1, true, "近三年")]
    [InlineData(2019, 4, false, "较早作品")]
    [InlineData(0, 0, false, "年代未知")]
    public void PartialSeasonKeepsItsAgeLabelAndCompetesWithoutAnInventedAirDate(
        int year, int quarter, bool recent, string label)
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "SF", "科幻");
        var partial = Anime(1, new(2025, 1, 1), 8) with { AirDate = null, SeasonYear = year, SeasonMonth = quarter };
        var full = Anime(2, new(2024, 1, 1), 7);
        var ranked = RecommendationScorer.FeatureBaseline.RankPage([new(tag, 1, null, [])],
            [new(partial, [tag]), new(full, [tag])], new(2026, 11, 20));

        var item = Assert.Single(ranked, x => x.Anime.ID == 1);
        Assert.Equal(recent, item.IsRecent);
        Assert.EndsWith(label, item.Metadata);
        Assert.Null(item.Anime.AirDate);
        Assert.Equal(1.75, item.Score);
        Assert.Equal(1, ranked[0].Anime.ID);
    }

    [Theory]
    [InlineData(2, 6, 6)]
    [InlineData(6, 2, 0)]
    [InlineData(4, 4, 3)]
    public void ColdStartUsesEvidenceToBreakQualityTiesAndInterleavesEqualHeads(int recentWeight, int olderWeight, int olderInTen)
    {
        var recent = Feature(RecommendationFeatureKind.Tag, "R", "轻科幻");
        var older = Feature(RecommendationFeatureKind.Tag, "C", "太空考古");
        RecommendationFeatureProfile[] profile = [new(recent, recentWeight, null, []), new(older, olderWeight, null, [])];
        var candidates = Enumerable.Range(1, 40).Select(id => id <= 20
            ? new RecommendationCandidate(Anime(id, new(2025, 1, 1), 8), [recent])
            : new RecommendationCandidate(Anime(id, new(2015, 1, 1), 8), [older])).ToArray();
        var today = new DateOnly(2026, 11, 20);
        var batch = _coldStart.RankPage(profile, candidates, today);
        Assert.Equal(Enumerable.Range(1, 14), batch.Where(x => x.IsRecent).Select(x => x.Anime.ID));
        Assert.Equal(Enumerable.Range(21, 6), batch.Where(x => !x.IsRecent).Select(x => x.Anime.ID));
        Assert.Equal(olderInTen, batch.Take(10).Count(x => !x.IsRecent));
        if (recentWeight == olderWeight)
            Assert.Equal([4, 7, 10, 14, 17, 20], batch.Select((x, i) => x.IsRecent ? 0 : i + 1).Where(i => i != 0));
        Assert.Equal(batch.Select(x => x.Anime.ID),
            _coldStart.RankPage(profile, candidates.Reverse().ToArray(), today).Select(x => x.Anime.ID));
    }

    [Fact]
    public void ADirectContinuationCanWaitIfAnEquallyGoodDifferentSeriesFitsThisPage()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        RecommendationFeatureProfile[] profile = [new(tag, 3, null, [])];
        DateOnly today = new(2026, 12, 1);
        var candidates = Enumerable.Range(1, 21).Select(id =>
            new RecommendationCandidate(Anime(id, today, id < 3 ? 8.5 : 8.25), [tag])
            { PrequelIds = id == 2 ? [1] : [] }).ToArray();
        var taste = TasteRanking.WithoutHistory();

        var page = RecommendationScorer.Personalized(taste).RankPage(profile, candidates, today, completed: new HashSet<int>());
        Assert.Equal(20, page.Count);
        Assert.Equal(1, page[0].Anime.ID);
        Assert.DoesNotContain(page, item => item.Anime.ID == 2);

        // 不足一页时照常展示，不改作品的分数和解释。
        var small = RecommendationScorer.Personalized(taste).RankPage(profile, candidates[..3], today, completed: new HashSet<int>());
        Assert.Equal([1, 3, 2], small.Select(item => item.Anime.ID));
        Assert.Equal(small[0].Score, small[2].Score);
        Assert.Equal(small[0].PrimaryReason, small[2].PrimaryReason);
    }

    [Fact]
    public void KnownSeasonChainSharesAPlaceEvenWhenItsMiddleSeasonMissesThePage()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        DateOnly today = new(2026, 12, 1);
        var pool = Enumerable.Range(1, 22).Select(id => new RecommendationCandidate(
            Anime(id, today, id switch { 1 => 8.9, 2 => 7, 3 => 8.8, _ => 8.35 }), [tag])
            { PrequelIds = id is 2 or 3 ? [id - 1] : [] }).ToArray();
        int[] Page() => _coldStart.RankPage([new(tag, 3, null, [])], pool, today, completed: new HashSet<int>()).Select(r => r.Anime.ID).ToArray();

        Assert.Equal([1, .. Enumerable.Range(4, 19)], Page());
        pool[1] = pool[1] with { PrequelIds = [] };
        Assert.Contains(3, Page()); // 没有完整的关系，不猜测第一季和第三季是否有关。
    }

    [Fact]
    public void ExtraRoomForSeriesDiversityCannotPromoteAHigherReachReplacement()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        DateOnly today = new(2026, 12, 1);
        var pool = Enumerable.Range(1, 21).Select(id => new RecommendationCandidate(
            Anime(id, today, id switch { 1 => 9, 2 => 8.8, _ => 8.25 }), [tag])
            { PrequelIds = id == 2 ? [1] : [], RatingCount = id == 2 ? 500 : 4000 }).ToArray();
        int[] Page() => _coldStart.RankPage([new(tag, 3, null, [])], pool, today, completed: new HashSet<int>()).Select(r => r.Anime.ID).ToArray();
        Assert.Contains(2, Page());
        pool[20] = pool[20] with { RatingCount = 400 };
        Assert.DoesNotContain(2, Page());
    }

    [Fact]
    public void AnEntryCanWinACloseLastPlaceWithoutChangingTheOrderOfTheOtherTitles()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        DateOnly today = new(2026, 12, 1);
        int Last(double score, long votes, bool completed = false, bool discovery = false)
        {
            var pool = Enumerable.Range(1, 21).Select(id => new RecommendationCandidate(
                Anime(id, today, id switch { 20 => 8.35, 21 => score, _ => 9 }), [tag])
                {
                    PrequelIds = id == 20 ? [42] : [], RatingCount = id == 21 ? votes : 1000,
                    IsDiscovery = id == 20 && discovery,
                }).ToArray();
            var page = _coldStart.RankPage([new(tag, 3, null, [])], pool, today, completed: completed ? new HashSet<int> { 42 } : new HashSet<int>());
            Assert.Equal(Enumerable.Range(1, 19), page.Take(19).Select(item => item.Anime.ID));
            return page[^1].Anime.ID;
        }
        Assert.Equal(21, Last(8.1, 500));
        Assert.Equal(21, Last(8.1, 1500));
        Assert.Equal(20, Last(8.1, 500, true));
        Assert.Equal(20, Last(8.1, 500, discovery: true));
        Assert.Equal(20, Last(8.1, 0));
        Assert.Equal(21, Last(8, 500));
        Assert.Equal(21, Last(7.95, 500));
        Assert.Equal(20, Last(7.9, 500));
    }

    [Fact]
    public void AnExtraEntryAtTheBackDoesNotDisplaceAnUnrelatedFrontRunner()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        DateOnly today = new(2026, 12, 1);
        var pool = Enumerable.Range(1, 21).Select(id => new RecommendationCandidate(
            Anime(id, today, id switch { 1 => 8.9, 2 => 8.35, 21 => 8, _ => 8.1 }), [tag])
            { PrequelIds = id == 2 ? [42] : [], RatingCount = 1000 }).ToArray();
        var page = _coldStart.RankPage([new(tag, 3, null, [])], pool, today, completed: new HashSet<int>());
        Assert.Equal(Enumerable.Range(1, 20), page.Select(item => item.Anime.ID));
    }

    [Fact]
    public void SeriesSpacingKeepsAnEntryPointAndWillNotSwapOneUnresolvedSequelForAnother()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        DateOnly today = new(2026, 12, 1);
        var pool = Enumerable.Range(1, 21).Select(id => new RecommendationCandidate(
            Anime(id, today, id switch { 1 => 9, 2 => 8.65, _ => 8.1 }), [tag])
            { PrequelIds = id switch { 2 => [1], 21 => [42], _ => [] } }).ToArray();
        int[] Page() => _coldStart.RankPage([new(tag, 3, null, [])], pool, today, completed: new HashSet<int>()).Select(r => r.Anime.ID).ToArray();
        Assert.Contains(2, Page());
        pool[0] = pool[0] with { PrequelIds = [2] };
        pool[1] = pool[1] with { PrequelIds = [] };
        pool[20] = pool[20] with { PrequelIds = [] };
        Assert.Contains(2, Page());
    }

    [Fact]
    public void AQuieterSequelCannotReintroduceADuplicateSeriesDuringDiscovery()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        DateOnly today = new(2026, 12, 1);
        var pool = Enumerable.Range(1, 21).Select(id => new RecommendationCandidate(
            Anime(id, today, id == 21 ? 7.9 : 8), [tag])
            {
                RatingCount = id == 21 ? 100 : 1000,
                IsDiscovery = id == 21,
                PrequelIds = id == 21 ? [1] : [],
            }).ToArray();
        int[] Page() => _coldStart.RankPage([new(tag, 3, null, [])], pool, today, completed: new HashSet<int>()).Select(r => r.Anime.ID).ToArray();
        Assert.Equal(Enumerable.Range(1, 20), Page());
        pool[20] = pool[20] with { PrequelIds = [] };
        Assert.Contains(21, Page());
    }

    [Fact]
    public void TheSameEntryGapAppliesToQuieterAndOtherSequels()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        DateOnly today = new(2026, 12, 1);
        var sequel = new RecommendationCandidate(Anime(2, today, 8.25), [tag])
            { PrequelIds = [1], RatingCount = 100 };
        var popular = new RecommendationCandidate(Anime(3, today, 8), [tag]) { RatingCount = 1500 };
        int First(bool quieter) => _coldStart.RankPage([new(tag, 3, null, [])],
            [sequel with { IsDiscovery = quieter }, popular], today,
            completed: new HashSet<int>())[0].Anime.ID;
        Assert.Equal(2, First(false));
        Assert.Equal(2, First(true));
    }

    [Fact]
    public void TheNextBatchCanDeferALinkedSequelButDoesNotCountSeeingACardAsACompletion()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        DateOnly today = new(2026, 12, 1);
        var pool = Enumerable.Range(2, 21).Select(id => new RecommendationCandidate(
            Anime(id, today, id == 2 ? 8.4 : 8), [tag])
            {
                PrequelIds = id == 2 ? [1] : [],
                RatingCount = id == 2 ? 100 : 1000,
                IsDiscovery = id == 2,
            }).ToArray();
        int[] Page(int shown, bool completed, int size = 21) => _coldStart.RankPage(
            [new(tag, 3, null, [])], pool[..size], today,
            completed: completed ? new HashSet<int> { 1 } : new HashSet<int>(),
            previous: new HashSet<int> { shown }).Select(item => item.Anime.ID).ToArray();

        Assert.Contains(2, Page(42, false));
        Assert.DoesNotContain(2, Page(1, false));
        Assert.Equal(2, Page(1, true)[0]);
        Assert.Contains(2, Page(1, false, 3));
    }

    [Fact]
    public void EntryOrderingCannotOverrideAManualChoiceOrDemoteASequelOfACompletedWork()
    {
        var tag = Feature(RecommendationFeatureKind.Tag, "T", "日常");
        var favorite = Feature(RecommendationFeatureKind.Tag, "M", "音乐");
        RecommendationFeatureProfile[] profile = [new(tag, 3, null, []),
            new(favorite, 0, RecommendationAdjustment.Like, [])];
        DateOnly today = new(2026, 12, 1);
        RecommendationCandidate[] candidates = [
            new(Anime(1, today, 7), [favorite]) { PrequelIds = [50] },
            new(Anime(2, today, 8.1), [tag]) { PrequelIds = [100, 101] },
            new(Anime(3, today, 8), [tag])];
        var taste = TasteRanking.WithoutHistory();
        var unknown = RecommendationScorer.Personalized(taste).RankPage(profile, candidates, today, completed: new HashSet<int>());
        var known = RecommendationScorer.Personalized(taste).RankPage(profile, candidates, today, completed: new HashSet<int> { 101 });
        Assert.Equal([1, 3, 2], unknown.Select(item => item.Anime.ID));
        Assert.Equal([1, 2, 3], known.Select(item => item.Anime.ID));
        Assert.Equal(known[1].Score, unknown[2].Score);
    }

    [Fact]
    public void InterleavingComparesOnlyQueueHeadsAndKeepsDiversityOrder()
    {
        var a = Feature(RecommendationFeatureKind.Tag, "A", "共同依据");
        var b = Feature(RecommendationFeatureKind.Tag, "B", "不同依据");
        var c = Feature(RecommendationFeatureKind.Tag, "C", "旧作依据");
        RecommendationFeatureProfile[] profile = [new(a, 6, null, []), new(b, 2, null, []), new(c, 4, null, [])];
        var candidates = Enumerable.Range(1, 5).Select(id =>
            new RecommendationCandidate(Anime(id, new(2025, 1, 1), 8), [id == 5 ? b : a]))
            .Append(new(Anime(6, new(2015, 1, 1), 8), [c])).ToArray();
        var batch = RecommendationScorer.FeatureBaseline.RankPage(profile, candidates, new(2026, 11, 20));
        // 同一依据已展示三次，低分的 5 号在近期组内排在 4 号之前，跨组比较不能破坏这个决定。
        Assert.Equal([1, 2, 3, 6, 5, 4], batch.Select(x => x.Anime.ID));
    }

    private static RecommendationFeature Feature(
        RecommendationFeatureKind kind,
        string key,
        string displayName)
        => new(kind, key, displayName);

    private static Anime Anime(int id, DateOnly airDate, double score)
        => new(
            id,
            $"番剧 {id}",
            null,
            [],
            airDate,
            null,
            string.Empty,
            airDate.Year,
            1,
            Score: score);
}
