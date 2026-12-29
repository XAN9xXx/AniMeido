using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.Models;

public sealed record AnimeArchive(
    int AnimeId,
    string TitleSnapshot,
    double? PersonalRating,
    string SummaryNote,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ArchiveEntry(
    string EntryId,
    int AnimeId,
    DateTimeOffset OccurredAt,
    int? EpisodeNumber,
    string Body,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record AnnualReviewMoment(ArchiveEntry Entry, string AnimeTitle)
{
    public int AnimeId => Entry.AnimeId;
}

public sealed record ManualWatchEvent(
    string EventId,
    int AnimeId,
    string TitleSnapshot,
    DateTimeOffset OccurredAt,
    int EpisodeFrom,
    int EpisodeTo,
    int? DurationMinutes,
    string Note,
    DateTimeOffset CreatedAt);

public sealed record WatchHistoryItem(
    string EventId,
    int AnimeId,
    string Title,
    DateTimeOffset OccurredAt,
    int EpisodeFrom,
    int EpisodeTo,
    int? EstimatedMinutes,
    string Note,
    bool IsManual);

public sealed record AnimeScreenshot(
    string ScreenshotId,
    string FilePath,
    string Sha256,
    DateTimeOffset CapturedAt,
    string WindowTitle,
    string ProcessName,
    int Width,
    int Height,
    int? AnimeId,
    string? AnimeTitle,
    int? EpisodeNumber,
    double? PlaybackPositionSeconds,
    string ContextNote,
    bool FileExists);

public sealed record ArchiveListItem(
    AnimeArchive Archive,
    IReadOnlyList<string> Tags,
    int EntryCount,
    int ScreenshotCount,
    AnimeTrackingStatus? TrackingStatus,
    bool Unavailable = false)
{
    public string Title => Archive.TitleSnapshot;
}

public sealed record ArchiveTrackingChange(DateTimeOffset ChangedAt, AnimeTrackingStatus NewStatus);

public sealed record ArchiveStatistics(
    DateTimeOffset? RecordingStartedAt,
    int ArchiveCount,
    int RatedCount,
    int EntryCount,
    int ScreenshotCount,
    int TrackingChangeCount,
    int CompletedEpisodeCount,
    int EstimatedWatchMinutes,
    IReadOnlyDictionary<string, int> TagCounts);

public sealed record ScreenshotSettings(
    bool Enabled,
    string RootDirectory,
    bool SoundEnabled,
    bool PopupEnabled)
{
    public static ScreenshotSettings CreateDefault()
    {
        return new ScreenshotSettings(
            true,
            Path.Combine(AppDataRoots.Pictures, "Screenshots"),
            true,
            true);
    }
}
