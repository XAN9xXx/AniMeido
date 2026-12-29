using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.Models;

internal readonly struct ArchiveListDisplay(ArchiveListItem item)
{
    internal bool Unavailable => item.Archive.AnimeId < 0 || item.Unavailable;
    internal string InitialMetadata => Unavailable ? "资料不可用" : "";
    internal string RatingText => item.Archive.PersonalRating is { } rating ? $"我的评分 {rating:0.0}" : "尚未评分";
    internal string StatusText => TrackingLabel(item.TrackingStatus) ?? "未标记状态";
    internal string TagsText => item.Tags.Count == 0 ? "尚无个人标签" : string.Join(" · ", item.Tags);

    public static string EntryCount(int count) => $"感想 {count}";
    public static string SidebarRating(double? rating) => rating is { } value ? $"{value:0.0} 分" : "";

    internal static string? TrackingLabel(AnimeTrackingStatus? status) => status switch
    {
        AnimeTrackingStatus.Watching => "追番中",
        AnimeTrackingStatus.PlanToWatch => "补番中",
        AnimeTrackingStatus.NotInterested => "不感兴趣",
        AnimeTrackingStatus.Following => "关注",
        AnimeTrackingStatus.Completed => "已看完",
        AnimeTrackingStatus.Dropped => "弃坑",
        AnimeTrackingStatus.Blocked => "屏蔽",
        _ => null,
    };
}
