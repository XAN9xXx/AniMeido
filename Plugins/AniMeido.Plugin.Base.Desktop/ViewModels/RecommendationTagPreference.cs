using AniMeido.Plugin.Base.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AniMeido.Plugin.Base.ViewModels;

public partial class RecommendationTagPreference(RecommendationFeature feature,
    RecommendationAdjustment? adjustment) : ObservableObject
{
    public RecommendationFeature Feature { get; } = feature;
    public string Name => Feature.DisplayName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectionText))]
    [NotifyPropertyChangedFor(nameof(IsLiked))]
    [NotifyPropertyChangedFor(nameof(IsUnset))]
    [NotifyPropertyChangedFor(nameof(IsReduced))]
    private RecommendationAdjustment? _adjustment = adjustment;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    private bool _isSaving;

    public bool CanEdit => !IsSaving;
    public bool IsLiked => Adjustment == RecommendationAdjustment.Like;
    public bool IsUnset => Adjustment is null;
    public bool IsReduced => Adjustment == RecommendationAdjustment.Reduce;

    internal static IEnumerable<RecommendationTagPreference> FromReasons(
        RecommendationItem? item, IReadOnlyList<RecommendationFeatureProfile> profile)
    {
        if (item is null) return [];
        // 本季补位的正向理由是栏目名，不是可以配置的题材。
        return item.Reasons.Where(reason => reason.Feature.Kind == RecommendationFeatureKind.Tag
                && (item.IsPersonalized || reason.IsReduction))
            .Select(reason => reason.Feature)
            .DistinctBy(tag => tag.Key)
            .Select(tag => new RecommendationTagPreference(tag, profile.FirstOrDefault(entry =>
                entry.Feature.Kind == tag.Kind && entry.Feature.Key == tag.Key)?.Adjustment));
    }

    internal static IEnumerable<RecommendationTagPreference> FromPreview(
        RecommendationItem item, IReadOnlyList<RecommendationFeature> tags,
        IReadOnlyList<RecommendationFeaturePreference> preferences)
    {
        var reasonKeys = item.Reasons.Select(reason => reason.Feature.Key).ToHashSet();
        return tags.OrderByDescending(tag => reasonKeys.Contains(tag.Key))
            .ThenBy(tag => tag.DisplayName, StringComparer.Ordinal)
            .Select(tag => new RecommendationTagPreference(tag, preferences.FirstOrDefault(entry =>
                entry.Kind == tag.Kind && entry.Key == tag.Key)?.Adjustment));
    }

    internal void RefreshSelection()
    {
        OnPropertyChanged(nameof(IsLiked));
        OnPropertyChanged(nameof(IsUnset));
        OnPropertyChanged(nameof(IsReduced));
    }
    public string DirectionText => Adjustment switch
    {
        RecommendationAdjustment.Like => "喜欢",
        RecommendationAdjustment.Reduce => "减少推荐",
        _ => "未设置",
    };
}
