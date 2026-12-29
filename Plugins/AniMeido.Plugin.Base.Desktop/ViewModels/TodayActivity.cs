using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Plugin.Base.ViewModels;

public sealed record TodayAnimeEntry(
    Anime Anime,
    string Subtitle)
{
    public string DisplaySubtitle => PersonalAnimeDataSource.IsUnavailable(Anime) ? Subtitle + " · 资料不可用" : Subtitle;
    public double ProgressPercent { get; init; }
    public bool HasProgress { get; init; }
    public bool CanPlay { get; init; }

    /// <summary>个人状态徽标，例如“追番中”；为空时不显示。</summary>
    public string Badge { get; init; } = "";
    public bool HasBadge => Badge.Length > 0;

    /// <summary>行尾的时间说明，例如“昨天 21:30”；为空时不显示。</summary>
    public string Trailing { get; init; } = "";
    public bool HasTrailing => Trailing.Length > 0;
}

public sealed record TodayBrowseEntry(
    Anime Anime,
    string Subtitle)
{
    public string DisplaySubtitle => PersonalAnimeDataSource.IsUnavailable(Anime) ? Subtitle + " · 资料不可用" : Subtitle;
}

internal sealed class TodayActivity(
    IReadOnlyDictionary<int, AnimeTrackingStatus> statuses, IEnumerable<AnimePlan> activePlans)
{
    private readonly HashSet<int> _planned = activePlans.Select(plan => plan.AnimeId).ToHashSet();

    // 刷新标记时只从现有卡片里剔除，不重新查询播放进度或作品详情。
    internal bool CanRemainUnstarted(int id)
        => statuses.GetValueOrDefault(id) is AnimeTrackingStatus.Watching or AnimeTrackingStatus.PlanToWatch
            && !_planned.Contains(id);

    internal IReadOnlyList<int> UnstartedIds(IReadOnlyDictionary<int, AnimeProgressSnapshot> progress)
        => statuses.Keys.Where(id => !progress.ContainsKey(id) && CanRemainUnstarted(id)).ToArray();

    internal IReadOnlyList<AnimeProgressSnapshot> Recent(IReadOnlyDictionary<int, AnimeProgressSnapshot> progress)
        => progress
            .Where(pair => statuses.GetValueOrDefault(pair.Key) != AnimeTrackingStatus.Blocked)
            .Select(pair => pair.Value)
            .OrderByDescending(item => item.LastWatchedAt)
            .Take(8)
            .ToArray();

    internal static TodayAnimeEntry PlaybackEntry(
        Anime anime, AnimeProgressSnapshot progress, bool canPlay, DateTime now)
    {
        static string Clock(double seconds) => double.IsFinite(seconds) && seconds >= 0
            ? $"{(long)(seconds / 60):00}:{(long)(seconds % 60):00}" : "—";

        var position = progress.PositionSeconds;
        var duration = progress.DurationSeconds;
        var hasProgress = double.IsFinite(duration) && duration > 0 && double.IsFinite(position);
        return new TodayAnimeEntry(anime, $"第 {progress.CurrentEpisode} 集 · {Clock(position)} / {Clock(duration)}")
        {
            CanPlay = canPlay,
            Trailing = FormatRelativeTime(progress.LastWatchedAt.ToLocalTime().DateTime, now),
            HasProgress = hasProgress,
            ProgressPercent = hasProgress ? Math.Clamp(position / duration * 100, 0, 100) : 0,
        };
    }

    /// <summary>当天与前一天显示“今天 / 昨天”，更早的显示日期。</summary>
    internal static string FormatRelativeTime(DateTime localTime, DateTime now)
        => (now.Date - localTime.Date).Days switch
        {
            0 => $"今天 {localTime:HH:mm}",
            1 => $"昨天 {localTime:HH:mm}",
            _ => $"{localTime:M月d日 HH:mm}",
        };
}
