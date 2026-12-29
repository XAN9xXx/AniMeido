namespace AniMeido.Plugin.Base.ViewModels;

internal readonly record struct DesktopCalendarLayout(double Width, bool HasDailyPick)
{
    private const double PanelSpacing = 22;
    internal const double PanelHeight = 272;

    internal bool StackPanels => HasDailyPick && Width < 860;
    internal double RowSpacing => StackPanels ? PanelSpacing : 0;
    internal double ColumnSpacing => HasDailyPick && !StackPanels ? PanelSpacing : 0;
    internal double DailyPickWidth => !HasDailyPick ? 0 : StackPanels ? Width : Math.Min(440, (Width - PanelSpacing) * 0.4);
    internal double DiscoverWidth => StackPanels ? Width : Width - DailyPickWidth - ColumnSpacing;

    // 标题换行、按钮转竖排、卡片列数都只看时光机最终分到的宽度。
    internal bool WrapHeader => DiscoverWidth < 700;
    internal bool StackActions => DiscoverWidth < 360;
    internal int Columns => DiscoverWidth >= 490 ? 2 : 1;
    internal int Capacity => Columns * 2;

    // UniformGridLayout 的 Fill 模式计算列数时，最后一列也会计入一次间距。
    internal double MinimumItemWidth => Math.Max(0, Math.Floor((DiscoverWidth - 34) / Columns) - 10);
}
