using System.Diagnostics;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Xunit.Abstractions;

namespace AniMeido.Tests;

public sealed class RecommendationRankingEvaluationTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(2, true)]
    [InlineData(6, true)]
    [InlineData(6, false)]
    public void CompareExplicitTagVisibilityWithTheSameHistoryAndCandidates(int historyCount, bool likeMystery)
    {
        var today = new DateOnly(2026, 11, 25);
        var daily = new RecommendationFeature(RecommendationFeatureKind.Tag, "DAILY", "日常");
        var mystery = new RecommendationFeature(RecommendationFeatureKind.Tag, "MYSTERY", "推理");
        var seeds = Enumerable.Range(1, historyCount)
            .Select(i => new RecommendationSeed(i, $"参考作品{i}", 2)).ToArray();
        var history = seeds.ToDictionary(s => s.AnimeId, s => (IReadOnlyList<RecommendationFeature>)[daily,
            new(RecommendationFeatureKind.Tag, $"OTHER-{s.AnimeId}", $"其他题材{s.AnimeId}")]);
        var profile = RecommendationScorer.BuildProfile(seeds, history, likeMystery
            ? [new(mystery.Kind, mystery.Key, mystery.DisplayName, RecommendationAdjustment.Like, DateTimeOffset.UnixEpoch)] : []);
        // 同年代、同评分、单标签。只改变历史作品数和是否点过喜欢。
        var candidates = Enumerable.Range(0, 24).Select(i => new RecommendationCandidate(
            new Anime(100 + i, $"候选{i}", null, [], new(2026, 1, 1), null, "", 2026, 1, Score: 8),
            [i % 2 == 0 ? daily : mystery])).ToArray();
        var mysteryIds = candidates.Where(c => c.Features.Contains(mystery)).Select(c => c.Anime.ID).ToHashSet();
        var baseline = RecommendationScorer.FeatureBaseline.RankPage(profile, candidates, today);
        var model = new PersonalTasteModel(history.Select(row =>
            new TasteObservation(row.Key, row.Value, Status: AnimeTrackingStatus.Completed)), DateTimeOffset.UnixEpoch);
        var page = RecommendationScorer.Personalized(model.Ranking).RankPage(profile, candidates, today);

        Assert.Equal(likeMystery ? 20 : 12, page.Count);
        Assert.Equal(page.Count, baseline.Count);
        Assert.All(page, item => Assert.True(item.IsPersonalized));
        if (likeMystery)
        {
            Assert.Contains(page[0].Anime.ID, mysteryIds);
            Assert.Contains("喜欢", page[0].PrimaryReason);
        }
        else
        {
            Assert.DoesNotContain(page, item => mysteryIds.Contains(item.Anime.ID));
        }
        output.WriteLine("历史 {0} 部，手动喜欢推理 {1}；单项基线 / 个性化组页：前三推理数 {2} / {3}。",
            historyCount, likeMystery, baseline.Take(3).Count(item => mysteryIds.Contains(item.Anime.ID)),
            page.Take(3).Count(item => mysteryIds.Contains(item.Anime.ID)));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(120)]
    [InlineData(1000)]
    [Trait("Category", "Performance")]
    public void PersonalizedPagesKeepQuotasAndStableOrderAcrossPoolSizes(int count)
    {
        var today = new DateOnly(2026, 11, 11);
        var features = Enumerable.Range(0, 8)
            .Select(i => new RecommendationFeature(RecommendationFeatureKind.Tag, $"TAG-{i}", $"题材{i}")).ToArray();
        var studios = Enumerable.Range(0, 7).Select(i => new RecommendationFeature(RecommendationFeatureKind.Studio, $"{i}", $"制作方{i}")).ToArray();
        var actors = Enumerable.Range(0, 5).Select(i => new RecommendationFeature(RecommendationFeatureKind.VoiceActor, $"{i}", $"声优{i}")).ToArray();
        var reduced = new RecommendationFeature(RecommendationFeatureKind.Tag, "REDUCE", "减少项");
        var profile = features.Select((feature, i) => new RecommendationFeatureProfile(
            feature, 4 - i * .1, null, [])).Concat(studios.Select(feature => new RecommendationFeatureProfile(feature, 1, null, [])))
            .Concat(actors.Select(feature => new RecommendationFeatureProfile(feature, 0.5, null, [])))
            .Append(new(reduced, 0, RecommendationAdjustment.Reduce, [])).ToArray();
        var candidates = Enumerable.Range(1, count).Select(id => new RecommendationCandidate(
            new Anime(id, $"合成作品{id}", null, [], id % 3 == 0 ? new(2010, 1, 1) : new(2026, 1, 1),
                null, "", 2026, 1, Score: 6 + id % 30 * .1),
            [features[id % 8], features[(id + 1) % 8], features[(id + 2) % 8], studios[id % 7], studios[(id + 1) % 7],
                actors[id % 5], actors[(id + 1) % 5], .. id % 5 == 0 ? new[] { reduced } : []])).ToArray();
        var history = Enumerable.Range(0, 32).Select(i => new TasteObservation(2000 + i,
            [features[i % 8], features[(i + 1) % 8]], new(i % 3 == 0 ? WorkAttitude.Dislike : WorkAttitude.Like)));
        var model = new PersonalTasteModel(history, DateTimeOffset.UnixEpoch);
        var scorer = RecommendationScorer.Personalized(model.Ranking);
        IReadOnlyList<RecommendationItem> Rank(IReadOnlyList<RecommendationCandidate> pool)
            => scorer.RankPage(profile, pool, today);

        var expected = Rank(candidates);
        Assert.Equal(20, expected.Count);
        Assert.Equal(14, expected.Count(item => item.IsRecent));
        Assert.Equal(6, expected.Count(item => !item.IsRecent));
        Assert.Equal(20, expected.Select(item => item.Anime.ID).Distinct().Count());
        Assert.Equal(expected.Select(item => item.Anime.ID), Rank(candidates.Reverse().ToArray()).Select(item => item.Anime.ID));
        for (var i = 0; i < 5; i++) Rank(candidates);

        const int rounds = 50;
        var durations = new double[rounds];
        var allocations = new long[rounds];
        for (var i = 0; i < rounds; i++)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            var actual = Rank(candidates);
            durations[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            allocations[i] = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.Equal(expected.Select(item => item.Anime.ID), actual.Select(item => item.Anime.ID));
        }
        output.WriteLine("Candidates={0}; Rounds={1}; MedianMs={2:F3}; P95Ms={3:F3}; MedianBytes={4}",
            count, rounds, durations.Order().ElementAt(25), durations.Order().ElementAt(47),
            allocations.Order().ElementAt(25));
        output.WriteLine("Synthetic data; personalized page (prediction + selection); warmed process; training, I/O and assertions excluded.");
    }
}
