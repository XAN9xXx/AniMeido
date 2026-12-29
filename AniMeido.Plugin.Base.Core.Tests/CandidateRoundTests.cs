using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class CandidateRoundTests
{
    private static readonly DateOnly Today = new(2026, 11, 12);

    [Theory]
    [InlineData(RecommendationFeatureKind.Tag, 6)]
    [InlineData(RecommendationFeatureKind.Studio, 3)]
    [InlineData(RecommendationFeatureKind.VoiceActor, 5)]
    public void RoundLimitsEachSourceKindAfterManualPriorityAndStableTieBreaking(
        RecommendationFeatureKind kind, int limit)
    {
        var profile = Enumerable.Range(1, limit + 2).Reverse()
            .Select(id => new RecommendationFeatureProfile(new(kind, id.ToString(), $"来源{id}"),
                id == limit + 1 ? 4 : 2, id == limit + 2 ? RecommendationAdjustment.Like : null, []))
            .ToArray();
        var round = new CandidateRound(profile, new HashSet<int>(), Today, TasteRanking.WithoutHistory());

        var expected = new[] { limit + 2, limit + 1 }.Concat(Enumerable.Range(1, limit - 2));
        Assert.Equal(expected, round.Sources.Select(s => int.Parse(s.Feature.Key)));
        Assert.Equal(kind == RecommendationFeatureKind.Tag ? 2 * limit : limit, round.Cursors.Count);
    }

    [Fact]
    public void RoundCountsEachSourceOnceAndWillNotReadConsumedIdsThroughANewSource()
    {
        var tag = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "1", "题材"), 2, null, []);
        var studio = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Studio, "1", "制作方"), 3, null, []);
        var actor = new RecommendationFeatureProfile(new(RecommendationFeatureKind.VoiceActor, "1", "声优"), 1, null, []);
        var round = new CandidateRound([tag, studio, actor], new HashSet<int> { 7 }, Today, TasteRanking.WithoutHistory());
        var anime = new Anime(1, "作品", null, [], null, null, "", 0, 0);

        round.Add(anime with { ID = 7 }, tag);
        round.Add(anime, tag, discovery: true);
        round.Add(anime, tag, discovery: true);
        round.Add(anime, studio);
        var pending = Assert.Single(round.Pending).Value;
        Assert.Equal(5, pending.SourceScore);
        Assert.Equal(2, pending.DiscoverySupport);
        Assert.Equal([tag.Feature, studio.Feature], pending.SourceFeatures);
        Assert.False(round.AlreadyRead(1, actor.Feature));

        round.Consume([1]);
        Assert.True(round.AlreadyRead(1, actor.Feature));
        round.Add(anime, actor);
        Assert.Empty(round.Pending);
    }

    [Fact]
    public void SourceSelectionUsesPositiveRatingSupportWithoutAdmittingANegativeFeature()
    {
        // A 有三次正向评分，一次反例。B 的净分更高，但只有一个正例。
        var seeds = new List<RecommendationSeed>();
        var features = new Dictionary<int, IReadOnlyList<RecommendationFeature>>();
        void Add(string tag, double weight)
        {
            int id = seeds.Count + 1;
            seeds.Add(new(id, tag, weight, [new(RecommendationEvidenceSource.PersonalRating, weight)]));
            features[id] = [new(RecommendationFeatureKind.Tag, tag, tag)];
        }
        for (int i = 0; i < 5; i++) Add($"主题{i}", 3);
        for (int i = 0; i < 3; i++) Add("A", 1);
        Add("A", -2);
        Add("B", 1.5);
        Add("C", 3);
        Add("C", 2);
        Add("C", -6);
        var profile = RecommendationScorer.BuildProfile(seeds, features, []);
        var round = new CandidateRound(profile, new HashSet<int>(), Today, TasteRanking.WithoutHistory());
        Assert.Equal(6, round.Sources.Count);
        Assert.Contains(round.Sources, item => item.Feature.Key == "A");
        Assert.DoesNotContain(round.Sources, item => item.Feature.Key is "B" or "C");
        Assert.Equal(1, profile.Single(p => p.Feature.Key == "A").EffectiveScore);
    }

    [Fact]
    public void RepeatedSourcesKeepTheScoredTagSummaryRegardlessOfArrivalOrder()
    {
        var tag = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "A", "A"), 2, null, []);
        var person = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Studio, "1", "工作室"), 1, null, []);
        var anime = new Anime(1, "作品", null, [], null, null, "", 0, 0);
        foreach (var order in new[] { new[] { tag, person }, new[] { person, tag } })
        {
            var round = new CandidateRound(order, new HashSet<int>(), Today, TasteRanking.WithoutHistory());
            foreach (var item in order)
                round.Add(anime with
                {
                    AirDate = item == person ? new DateOnly(2024, 1, 1) : null,
                    Score = item == person ? null : 8.5,
                }, item);
            Assert.Equal(8.5, round.Pending[1].Anime.Score);
            Assert.Equal(new DateOnly(2024, 1, 1), round.Pending[1].Anime.AirDate);
            Assert.Equal(2, round.Pending[1].SourceFeatures.Count);
        }
    }
}
