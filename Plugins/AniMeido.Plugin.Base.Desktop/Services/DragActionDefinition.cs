using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

internal readonly record struct DragActionDefinition(
    AnimeTrackingStatus Status, string Label, string Hint, string Glyph, string Prompt, string Confirmation)
{
    // 普通拖放、目录拖放和设置页使用同一个动作定义，提示必须与松手后真正写入的标记一致。
    public static DragActionDefinition For(DragAction action) => action switch
    {
        DragAction.Watching => new(AnimeTrackingStatus.Watching, "追番",
            "释放以标记为追番", "\uE768", "松开追番", "已追番"),
        DragAction.PlanToWatch => new(AnimeTrackingStatus.PlanToWatch, "补番",
            "释放以标记为补番", "\uE823", "松开补番", "已加入补番"),
        DragAction.NotInterested => new(AnimeTrackingStatus.NotInterested, "不感兴趣",
            "释放以设为不感兴趣", "\uE711", "松开设为不感兴趣", "已设为不感兴趣"),
        DragAction.Following => new(AnimeTrackingStatus.Following, "关注",
            "释放以加入关注", "\uE1CE", "松开关注", "已关注"),
        DragAction.Completed => new(AnimeTrackingStatus.Completed, "已看完",
            "释放以标记为已看完", "\uE930", "松开标记看完", "已标记看完"),
        DragAction.Dropped => new(AnimeTrackingStatus.Dropped, "已弃番",
            "释放以标记为已弃番", "\uE71A", "松开弃番", "已弃番"),
        DragAction.Blocked => new(AnimeTrackingStatus.Blocked, "屏蔽",
            "释放以加入屏蔽", "\uE25B", "松开屏蔽", "已屏蔽"),
        _ => new(AnimeTrackingStatus.None, "禁用", "释放至此区域", "", "禁用", "禁用"),
    };
}
