using AniMeido.App.Services;

namespace AniMeido.App.Themes;

internal readonly struct DesktopThemeMode(DesktopVisualStyle style, bool dark)
{
    internal DesktopVisualStyle Style { get; } = style;
    internal bool Dark { get; } = dark;
    internal bool Classic => Style == DesktopVisualStyle.Fluent10;
    internal bool Paper => Style == DesktopVisualStyle.Paper;
    internal bool Modern => Style == DesktopVisualStyle.Fluent11;
    internal DesktopAppearancePalette Colors { get; } = DesktopAppearancePalette.For(style, dark);
    internal DesktopAppearanceButtonColors Buttons { get; } = DesktopAppearanceButtonColors.For(style, dark);

    internal string Shade(string light, string dark) => Dark ? dark : light;

    internal string CardHover => Paper ? Shade("#F2F0E8", "#383835") : Shade("#EEEEEE", "#3B3B3B");
    internal string CardPressed => Paper ? Shade("#EAE8E1", "#3C3C38") : Shade("#E8E8E8", "#404040");

    internal string ItemSelected => Classic ? Colors.Accent : Colors.Selected;
    internal string ItemSelectedText => Classic ? "#FFFFFF" : Colors.Text;
    internal string NavigationHover => Paper ? Shade("#DDDDD8", "#464642") : Shade("#DEDEDE", "#474747");
    internal string NavigationPressed => Paper ? Shade("#D5D5D0", "#3C3C38") : Shade("#D0D0D0", "#3D3D3D");
    internal string SelectionHover => Classic ? Buttons.Hover : NavigationHover;
    internal string SelectionPressed => Style switch
    {
        DesktopVisualStyle.Fluent10 => Buttons.Pressed,
        DesktopVisualStyle.Paper => NavigationPressed,
        _ => Shade("#D8D8D8", "#3D3D3D"),
    };

    // 浅色 10 的卡片和输入底色都为白色；悬停不能借用卡片色。
    internal string FieldHover => Paper
        ? Shade(Colors.Card, "#40403D")
        : Shade("#EDEDED", Classic ? "#3B3B3B" : "#444444");
    internal string ClassicFieldEdge => Shade("#8A8A8A", "#858585");
    internal string ClassicFieldHoverEdge => Shade("#555555", "#B8B8B8");

    // 日历选中底上的小字需要独立强调色，按钮和指示条仍用原色。
    internal string AccentText => Style switch
    {
        DesktopVisualStyle.Fluent10 => Shade("#005A9E", "#76B9ED"),
        DesktopVisualStyle.Paper => Shade("#A04124", "#F3A58A"),
        _ => Colors.Accent,
    };

    internal (string Hover, string Pressed, string HoverEdge) ControlStates => Style switch
    {
        DesktopVisualStyle.Fluent10 =>
            (Shade("#CCCCCC", "#404040"), Shade("#999999", "#666666"), Shade("#7A7A7A", "#858585")),
        DesktopVisualStyle.Fluent11 =>
            (Shade("#F9F9F9", "#333333"), Shade("#F0F0F0", "#292929"), Shade("#DCDCDC", "#4F4F4F")),
        _ => (Shade("#F5F4EF", "#363636"), Shade("#EAE8E1", "#303030"), Colors.Line),
    };
}
