using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.Models;

// 枚举顺序对应页签从左到右的次序，用于确定切换方向。
public enum RecommendationSection { Feed, Profile, Hidden }

/// <summary>仅在本次运行中保留浏览状态，不持有页面或它的取消令牌。</summary>
public sealed class RecommendationBrowseState
{
    public RecommendationSnapshot? Snapshot { get; set; }
    public IReadOnlyList<RecommendationFeatureProfile> Profile { get; set; } = [];
    public int? SelectedAnimeId { get; set; }
    public RecommendationSection Section { get; set; } = RecommendationSection.Feed;
    public double HorizontalOffset { get; set; }
    public bool HasPendingPreferences { get; set; }
    public HashSet<int> SkippedIds { get; } = [];
    public HashSet<int> RemovedIds { get; } = [];
    public Dictionary<int, string> TrackingLabels { get; } = [];

    internal const string FollowPrompt = "+ 关注";

    internal string TrackingLabelFor(int? animeId) =>
        animeId is { } id && TrackingLabels.TryGetValue(id, out var label) ? label : FollowPrompt;

    internal string RememberTrackingStatus(int animeId, AnimeTrackingStatus? status)
    {
        if (status is null)
        {
            TrackingLabels.Remove(animeId);
            return FollowPrompt;
        }

        var label = status == AnimeTrackingStatus.Following ? "已关注" : "已有标记";
        TrackingLabels[animeId] = label;
        return label;
    }

    public IReadOnlyList<RecommendationItem> VisibleItems => Snapshot?.Items
        .Where(item => !SkippedIds.Contains(item.Anime.ID) && !RemovedIds.Contains(item.Anime.ID))
        .ToArray() ?? [];

    public void StartRound(RecommendationSnapshot snapshot)
    {
        Snapshot = snapshot;
        SkippedIds.Clear();
        RemovedIds.Clear();
        HasPendingPreferences = false;
        HorizontalOffset = 0;
    }

    public static int? SelectAfterRemoval(IReadOnlyList<RecommendationItem> items, int oldIndex)
        => items.Count == 0 ? null : items[Math.Clamp(oldIndex, 0, items.Count - 1)].Anime.ID;
}
