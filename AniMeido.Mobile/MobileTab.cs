using AniMeido.Contracts.Models;

namespace AniMeido.Mobile;

// Android 菜单使用这四个固定 ID，标题不参与页面判断。
internal enum MobileTab { Calendar = 1, Today = 2, Shelf = 3, Search = 4 }

internal static class MobileTabRules
{
    internal static string Title(this MobileTab tab) => tab switch
    {
        MobileTab.Calendar => "放送日历",
        MobileTab.Today => "今天",
        MobileTab.Shelf => "我的番剧",
        MobileTab.Search => "搜索",
        _ => throw new ArgumentOutOfRangeException(nameof(tab)),
    };

    internal static bool NeedsDateRefresh(this MobileTab tab, DateOnly today, DateOnly? todayShown, DateOnly? calendarStart)
    {
        var shown = tab switch { MobileTab.Today => todayShown, MobileTab.Calendar => calendarStart, _ => null };
        return shown is { } day && day != today;
    }

    // 书架可能正在离线显示编号；改标记不能把临时标题写回展示缓存。
    internal static bool KeepCachedTitle(this MobileTab tab, AnimeTrackingStatus before, AnimeTrackingStatus after)
        => tab == MobileTab.Shelf && before != AnimeTrackingStatus.None && after != AnimeTrackingStatus.None;

    internal static bool RefreshMarkOnly(this MobileTab tab, AnimeTrackingStatus before, AnimeTrackingStatus after)
        => tab == MobileTab.Search && before != AnimeTrackingStatus.Blocked && after != AnimeTrackingStatus.Blocked;
}
