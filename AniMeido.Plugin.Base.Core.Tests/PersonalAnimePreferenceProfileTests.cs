using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class PersonalAnimePreferenceProfileTests
{
    [Fact]
    public void SnapshotRetainsEvidenceAndAddsOnlyUnrepresentedValidPreferences()
    {
        var tag = new RecommendationFeatureProfile(RecommendationFeature.FromTag("Drama"), 3,
            RecommendationAdjustment.Like, [new RecommendationEvidence(1, "作品甲", 3)], IsSavedTag: true);
        var manual = new RecommendationFeaturePreference(RecommendationFeatureKind.Tag, "drama", "重复标签",
            RecommendationAdjustment.Like, DateTimeOffset.UnixEpoch);

        var profile = PersonalAnimeContextReader.ProjectPreferences([tag],
        [
            manual,
            manual with { Kind = RecommendationFeatureKind.Studio, DisplayName = "同名制作方" },
            manual with { Key = "REMOVED", DisplayName = "失效", Invalid = true },
        ]);

        Assert.Collection(profile,
            entry =>
            {
                Assert.Equal("Drama", entry.DisplayName);
                Assert.Equal(3, entry.InferredScore);
                Assert.True(entry.IsSavedTag);
                Assert.Equal(1, entry.ManualAdjustment);
                Assert.Equal(["作品甲"], entry.EvidenceTitles);
            },
            entry =>
            {
                Assert.Equal("同名制作方", entry.DisplayName);
                Assert.False(entry.IsSavedTag);
                Assert.Empty(entry.EvidenceTitles);
            });
    }

    [Fact]
    public void SnapshotCapsTheCombinedProfileAfterRankingBothPositiveAndNegativeSignals()
    {
        var inferred = Enumerable.Range(1, 50)
            .Select(n => new RecommendationFeatureProfile(RecommendationFeature.FromTag($"类型{n}"), n, null, []))
            .ToArray();
        var reduced = new RecommendationFeaturePreference(RecommendationFeatureKind.Tag, "X", "减少",
            RecommendationAdjustment.Reduce, DateTimeOffset.UnixEpoch);

        var profile = PersonalAnimeContextReader.ProjectPreferences(inferred, [reduced]);

        Assert.Equal(50, profile.Count);
        Assert.Equal("类型50", profile[0].DisplayName);
        Assert.Contains(profile, item => item.ManualAdjustment == -1);
        Assert.DoesNotContain(profile, item => item.DisplayName == "类型1");
    }
}
