using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

internal static class RecommendationSources
{
    // 组合模型可让正反评价抵消的题材参与召回，但不能让手动减少的题材回到正向入口。
    internal static IEnumerable<RecommendationFeatureProfile> Eligible(
        IEnumerable<RecommendationFeatureProfile> profile, TasteRanking taste)
        => profile.Where(item => item.IsActiveForRecommendation || (taste.HasCombinations && item.HasPositiveExample));

    internal static IReadOnlyList<RecommendationFeatureProfile> Select(
        IEnumerable<RecommendationFeatureProfile> profile, TasteRanking taste)
        => Eligible(profile, taste)
            .GroupBy(item => item.Feature.Kind)
            .SelectMany(group => group
                .OrderByDescending(item => item.ExplicitPriority)
                .ThenByDescending(item => taste.HasCombinations && item.HasPositiveExample)
                // 只对已通过正匹配的入口比较支持量，不能用正向评分抵消手动减少。
                .ThenByDescending(item => item.EffectiveScore + item.RatingSupport)
                .ThenBy(item => item.Feature.Key, StringComparer.OrdinalIgnoreCase)
                .Take(group.Key switch
                {
                    RecommendationFeatureKind.Tag => 6,
                    RecommendationFeatureKind.Studio => 3,
                    RecommendationFeatureKind.VoiceActor => 5,
                    _ => 0,
                }))
            .ToArray();

    internal static HashSet<string> ReducedTagKeys(IEnumerable<RecommendationFeatureProfile> profile) =>
        profile.Where(p => p.Feature.Kind == RecommendationFeatureKind.Tag && p.Adjustment == RecommendationAdjustment.Reduce)
            .Select(p => p.Feature.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
