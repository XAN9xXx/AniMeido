namespace AniMeido.Plugin.Base.Models;

internal static class RecommendationProfileDisplay
{
    // 失效偏好只在编辑列表里显示，不能送回推荐计算。
    internal static IReadOnlyList<RecommendationFeatureProfile> ForRound(
        IReadOnlyList<RecommendationFeatureProfile> recorded,
        IReadOnlyList<RecommendationFeaturePreference> preferences) =>
        recorded.OrderByDescending(item => item.EffectiveScore)
            .Concat(preferences.Where(item => item.Invalid).Select(FromPreference))
            .ToArray();

    internal static IReadOnlyList<RecommendationFeatureProfile> FromPreferences(
        IReadOnlyList<RecommendationFeaturePreference> preferences) =>
        preferences.Select(FromPreference).ToArray();

    private static RecommendationFeatureProfile FromPreference(RecommendationFeaturePreference item) =>
        new(new(item.Kind, item.Key, item.StateDisplayName), 0, item.Adjustment, []);

    internal static IReadOnlyList<RecommendationFeatureProfile> WithAdjustment(
        IReadOnlyList<RecommendationFeatureProfile> current, RecommendationFeature feature,
        RecommendationAdjustment? adjustment)
    {
        var profile = current.ToList();
        var index = profile.FindIndex(item => item.Feature.Kind == feature.Kind && item.Feature.Key == feature.Key);
        if (index < 0)
        {
            if (adjustment is not null)
                profile.Add(new(feature, 0, adjustment, []));
            return profile;
        }

        // 不重排现有证据。撤销手动设置只移除原本没有其他依据的项。
        var existing = profile[index];
        if (adjustment is null && existing.Evidence.Count == 0 && !existing.IsSavedTag)
            profile.RemoveAt(index);
        else
            profile[index] = existing with { Adjustment = adjustment };
        return profile;
    }
}
