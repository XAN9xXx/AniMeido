namespace AniMeido.Plugin.Base.Models;

public enum ArchiveTimelineKind { Entry, Watch, Tracking }

public sealed record ArchiveTimelineItem(
    DateTimeOffset OccurredAt,
    ArchiveTimelineKind Kind,
    string Heading,
    string Body,
    ArchiveEntry? Entry = null)
{
    public string KindText => Kind switch
    {
        ArchiveTimelineKind.Entry => "感想",
        ArchiveTimelineKind.Watch => "观看记录",
        ArchiveTimelineKind.Tracking => "状态变更",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind)),
    };

    public string DisplayTime => OccurredAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
