using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.ViewModels;

internal sealed record ArchiveGalleryFilter(string Text = "", int? Year = null, bool UnassignedOnly = false);

/// <summary>档案页的筛选与时间线投影；不持有控件、选中项或页面生命周期。</summary>
internal static class ArchiveBrowse
{
    internal static IReadOnlyList<ArchiveListItem> FilterArchives(
        IEnumerable<ArchiveListItem> archives,
        string filter,
        AnimeTrackingStatus? status,
        double? minimumRating,
        int? year)
    {
        return archives.Where(item =>
            item.TrackingStatus
                != AnimeTrackingStatus.Blocked
            && (string.IsNullOrWhiteSpace(filter)
                || item.Archive.TitleSnapshot.Contains(
                    filter,
                    StringComparison.CurrentCultureIgnoreCase)
                || item.Tags.Any(tag => tag.Contains(
                    filter,
                    StringComparison.CurrentCultureIgnoreCase)))
            && (status is null || item.TrackingStatus == status)
            && (minimumRating is null
                || item.Archive.PersonalRating >= minimumRating)
            && (year is null
                || item.Archive.CreatedAt.ToLocalTime().Year == year))
            .ToList();
    }

    internal static IReadOnlyList<AnimeScreenshot> FilterScreenshots(
        IEnumerable<AnimeScreenshot> screenshots,
        IReadOnlyDictionary<string, IReadOnlyList<string>> tagsByScreenshot,
        ArchiveGalleryFilter criteria)
    {
        var filter = criteria.Text.Trim();
        return screenshots.Where(item =>
            (!criteria.UnassignedOnly || item.AnimeId is null)
            && (criteria.Year is null || item.CapturedAt.ToLocalTime().Year == criteria.Year)
            && (filter.Length == 0
                || (item.AnimeTitle?.Contains(
                    filter,
                    StringComparison.CurrentCultureIgnoreCase) ?? false)
                || item.ContextNote.Contains(
                    filter,
                    StringComparison.CurrentCultureIgnoreCase)
                || item.ProcessName.Contains(
                    filter,
                    StringComparison.CurrentCultureIgnoreCase)
                || (tagsByScreenshot.TryGetValue(
                        item.ScreenshotId,
                        out var tags)
                    && tags.Any(tag => tag.Contains(
                        filter,
                        StringComparison.CurrentCultureIgnoreCase)))))
            .ToArray();
    }

    internal static IReadOnlyList<ArchiveTimelineItem> BuildTimeline(
        IReadOnlyList<ArchiveEntry> entries,
        IReadOnlyList<WatchHistoryItem> history,
        IReadOnlyList<ArchiveTrackingChange> changes)
    {
        return entries.Select(entry => new ArchiveTimelineItem(
                entry.OccurredAt,
                ArchiveTimelineKind.Entry,
                entry.EpisodeNumber is { } episode ? $"第 {episode} 集" : "观看感想",
                entry.Body,
                entry))
            .Concat(history.Select(item => new ArchiveTimelineItem(
                item.OccurredAt,
                ArchiveTimelineKind.Watch,
                WatchHeading(item),
                item.Note)))
            .Concat(changes.Select(change => new ArchiveTimelineItem(
                change.ChangedAt,
                ArchiveTimelineKind.Tracking,
                $"标记为{ArchiveListDisplay.TrackingLabel(change.NewStatus) ?? "无标记"}",
                string.Empty)))
            .OrderByDescending(item => item.OccurredAt)
            .ToArray();
    }

    private static string WatchHeading(WatchHistoryItem item)
    {
        var episodes = item.EpisodeFrom == item.EpisodeTo
            ? $"第 {item.EpisodeFrom} 集"
            : $"第 {item.EpisodeFrom}–{item.EpisodeTo} 集";
        return $"{episodes} · {(item.IsManual ? "手工补录" : "播放器记录")}";
    }
}
