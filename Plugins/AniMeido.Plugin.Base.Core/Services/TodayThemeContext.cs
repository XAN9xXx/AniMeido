using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

/// <summary>一次“今日主题”使用的个人状态与候选筛选规则。查询资料和补齐详情由服务负责。</summary>
/// <param name="ExcludedAnimeId">放送日历今日一抽当天抽中的作品，不再列出。</param>
internal sealed record TodayThemeContext(
    DateOnly Date,
    IReadOnlyDictionary<int, AnimeTrackingStatus> Statuses,
    int? ExcludedAnimeId)
{
    /// <summary>每部作品最近一次标记变化的时间；解析不了的没有。</summary>
    public IReadOnlyDictionary<int, DateTimeOffset> UpdatedAt { get; init; } =
        new Dictionary<int, DateTimeOffset>();

    // 本地主题要逐部补作品详情（有缓存），候选少取一些。
    internal const int LocalPoolSize = 12;
    // 超过这么多天没有动静，算作搁置。
    internal const int StalledDays = 30;
    // “一年前的今天”取前后这么多天。
    private const int OneYearAgoWindowDays = 7;

    internal bool CanDiscover(int animeId)
        => Statuses.GetValueOrDefault(animeId) == AnimeTrackingStatus.None && animeId != ExcludedAnimeId;

    internal (DateOnly From, DateOnly To) OneYearAgoWindow
    {
        get
        {
            var center = Date.AddYears(-1);
            return (center.AddDays(-OneYearAgoWindowDays), center.AddDays(OneYearAgoWindowDays));
        }
    }

    /// <summary>浏览过两次以上、没有任何标记、不是今日一抽那部的作品，最近看过的在前。</summary>
    internal IReadOnlyList<(int AnimeId, string? Title, DateTime LastViewed, int ViewCount)> SelectRevisited(
        IEnumerable<(int AnimeId, string? Title, DateTime LastViewed, int ViewCount)> history)
        => history
            .Where(item => item.ViewCount >= 2
                && CanDiscover(item.AnimeId))
            .DistinctBy(item => item.AnimeId)
            .OrderByDescending(item => item.LastViewed)
            .Take(LocalPoolSize)
            .ToList();

    /// <summary>本季作品里已看完或追番中、还没有个人评分的；看完的在前，各自按最近标记排列。</summary>
    internal IReadOnlyList<Anime> SelectUnrated(
        IEnumerable<Anime> seasonAnime,
        IReadOnlySet<int> rated)
        => seasonAnime
            .DistinctBy(anime => anime.ID)
            .Where(anime => Statuses.GetValueOrDefault(anime.ID)
                    is AnimeTrackingStatus.Completed or AnimeTrackingStatus.Watching
                && !rated.Contains(anime.ID))
            .OrderBy(anime => Statuses[anime.ID] == AnimeTrackingStatus.Completed ? 0 : 1)
            .ThenByDescending(anime => UpdatedAt.GetValueOrDefault(anime.ID))
            .Take(LocalPoolSize)
            .ToList();

    /// <summary>
    /// 一年前前后几天里变成追番、看完或补番的作品，每部取那几天里最近的一次；
    /// 现在已屏蔽的不列出。按当时的时间排列。
    /// </summary>
    internal IReadOnlyList<(int AnimeId, AnimeTrackingStatus NewStatus, DateTimeOffset ChangedAt)> SelectOneYearAgo(
        IEnumerable<(int AnimeId, AnimeTrackingStatus NewStatus, DateTimeOffset ChangedAt)> events)
    {
        var (from, to) = OneYearAgoWindow;
        return events
            .Where(item => item.NewStatus
                    is AnimeTrackingStatus.Watching
                    or AnimeTrackingStatus.Completed
                    or AnimeTrackingStatus.PlanToWatch
                && DateOnly.FromDateTime(item.ChangedAt.ToLocalTime().DateTime) is var day
                && day >= from
                && day <= to
                && Statuses.GetValueOrDefault(item.AnimeId) != AnimeTrackingStatus.Blocked)
            .GroupBy(item => item.AnimeId)
            .Select(group => group.MaxBy(item => item.ChangedAt))
            .OrderBy(item => item.ChangedAt)
            .Take(LocalPoolSize)
            .ToList();
    }

    /// <summary>
    /// 追番中或补番中、最后一次标记变化与最后一次播放都在 <see cref="StalledDays"/> 天前的作品；
    /// 两个时间都不知道的跳过。停得最久的在前。
    /// </summary>
    internal IReadOnlyList<(int AnimeId, int Days)> SelectStalled(
        IReadOnlyDictionary<int, AnimeProgressSnapshot> progress,
        IReadOnlySet<int> pendingPlans,
        DateTimeOffset now)
        => Statuses
            .Where(pair => pair.Value is AnimeTrackingStatus.Watching or AnimeTrackingStatus.PlanToWatch
                && !pendingPlans.Contains(pair.Key))
            .Select(pair => (AnimeId: pair.Key, Last: LastActivity(pair.Key, progress)))
            .Where(item => item.Last is not null)
            .Select(item => (item.AnimeId, Days: (int)(now - item.Last!.Value).TotalDays))
            .Where(item => item.Days >= StalledDays)
            .OrderByDescending(item => item.Days)
            .ThenBy(item => item.AnimeId)
            .Take(LocalPoolSize)
            .ToList();

    private DateTimeOffset? LastActivity(
        int animeId,
        IReadOnlyDictionary<int, AnimeProgressSnapshot> progress)
    {
        DateTimeOffset? marked = UpdatedAt.TryGetValue(animeId, out var updatedAt) ? updatedAt : null;
        DateTimeOffset? watched = progress.TryGetValue(animeId, out var item) ? item.LastWatchedAt : null;
        return marked is null ? watched
            : watched is null ? marked
            : marked > watched ? marked : watched;
    }
}
