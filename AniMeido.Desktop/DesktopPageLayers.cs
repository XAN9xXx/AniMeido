using AniMeido.App.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.App;

internal enum PageHandoff { Replace, Restore, Retain }

// 只选择两个现有 Frame 的用途，不改内容、层次或输入。切页中途 Active 不一定是占画面最多的一层。
internal readonly record struct DesktopPageLayers(Frame Active, Frame Other, Page Target)
{
    internal bool ReturnsToOther => ReferenceEquals(Other.Content, Target);
    internal bool BusinessPair => IsBusinessPage(Active.Content) && IsBusinessPage(Target);

    internal (Frame Next, Frame Lower, PageHandoff Handoff) Select(
        DesktopNavigationKind kind, DesktopVisualStyle style, bool animate, bool covered)
    {
        if (covered && ReturnsToOther)
            return (Other, Active, PageHandoff.Restore);

        var visible = covered ? Other : Active;
        if (Active.Content is Page && Active.IsLoaded && CanRetain(visible, kind, style, animate))
            return (covered ? Active : Other, visible, PageHandoff.Retain);

        return ReturnsToOther
            ? (Other, Active, PageHandoff.Replace)
            : (Active, Other, PageHandoff.Replace);
    }

    private bool CanRetain(Frame visible, DesktopNavigationKind kind, DesktopVisualStyle style, bool animate)
    {
        if (animate && (style == DesktopVisualStyle.Paper || kind == DesktopNavigationKind.TopLevel))
            return true;

        // 快速连跳时，仍占据画面的可能是两跳前的页面。减弱动态时只交接已经排版的业务页。
        if (!BusinessPair || visible != Active && !IsBusinessPage(visible.Content))
            return false;
        return animate || visible.Content is Page { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 };
    }

    // 只在这些内置业务页之间延后卸载，不改变设置页和外部插件的生命周期。
    private static bool IsBusinessPage(object? page) => page is TodayPage or CurrentSeasonPage or PastSeasonPage
        or SeasonGuidePage or GlobalSearchPage or TagSearchResultPage or PersonSearchResultPage
        or ManagementPage or RecommendationPage or AnimeDetailPage or ArchivePage;
}
