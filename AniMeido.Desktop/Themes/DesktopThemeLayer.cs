using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Text;
using Windows.UI;

namespace AniMeido.App.Themes;

internal sealed class DesktopThemeLayer
{
    private readonly Style _nativeToggleSwitchStyle;

    internal DesktopThemeLayer(ResourceDictionary applicationResources)
    {
        var definitions = applicationResources.MergedDictionaries
            .FirstOrDefault(dictionary => dictionary.ContainsKey("DesktopPageBrush"))
            ?? new DesktopThemeResources();
        foreach (var entry in definitions)
            Resources[entry.Key] = entry.Value;
        _nativeToggleSwitchStyle = (Style)Resources["DesktopToggleSwitchStyle"];
        applicationResources.MergedDictionaries.Add(Resources);
        DesktopThemeAliases.Bind(Resources);
    }

    internal ResourceDictionary Resources { get; } = new();

    internal void ApplyMotion(DesktopVisualStyle style, bool enabled)
    {
        Resources["DesktopMotionEnabled"] = enabled;
        Resources["DesktopSectionMotionStyle"] = style.ToString();
        Resources["DesktopFluentPageMotionEnabled"] = enabled && style != DesktopVisualStyle.Paper;
        Resources["DesktopPaperCardMotionEnabled"] = enabled && style == DesktopVisualStyle.Paper;
    }

    internal void Apply(DesktopAppearance appearance, bool dark, bool animationsEnabled)
    {
        ApplyMotion(appearance.VisualStyle, animationsEnabled);
        DesktopFontProvider.Shared.UseSerif = appearance.FontStyle == DesktopFontStyle.Serif;
        var mode = new DesktopThemeMode(appearance.VisualStyle, dark);
        ApplySurfaces(mode);
        ApplyDialog(mode);
        ApplySelections(mode);
        ApplyButtons(mode);
        ApplyFieldsAndChoices(mode);
        ApplySegmentPalette(mode);
        ApplyLayout(mode);
        ApplyToggleSwitch(mode);
        ApplyTypography(appearance.FontStyle);
    }

    private void ApplySurfaces(DesktopThemeMode mode)
    {
        var colors = mode.Colors;
        SetBrush("DesktopPageBrush", colors.Page);
        SetBrush("DesktopNavigationBrush", colors.Navigation);
        SetBrush("DesktopSurfaceBrush", colors.Surface);
        SetBrush("DesktopCardBrush", colors.Card);
        SetBrush("DesktopCardHoverBrush", mode.CardHover);
        SetBrush("DesktopCardPressedBrush", mode.CardPressed);
        SetBrush("DesktopSelectionHoverBrush", mode.SelectionHover);
        SetBrush("DesktopSelectionPressedBrush", mode.SelectionPressed);
        SetBrush("DesktopListSelectedBrush", mode.ItemSelected);
        SetBrush("DesktopListSelectedTextBrush", mode.ItemSelectedText);
        SetBrush("DesktopListIndicatorBrush", colors.Accent);
        SetBrush("DesktopArchiveListIndicatorBrush", mode.Classic ? "#FFFFFF" : colors.Accent);
        Resources["DesktopArchiveListIndicatorWidth"] = mode.Paper ? 0d : mode.Classic ? 4d : 3d;
        ((Brush)Resources["DesktopListIndicatorBrush"]).Opacity = mode.Paper ? 0 : 1;
        SetBrush("DesktopFieldBrush", colors.Field);
        SetBrush("DesktopPlaceholderBrush", colors.Field);
        SetBrush("DesktopFailedOverlayBrush", colors.Surface);
        ((Brush)Resources["DesktopFailedOverlayBrush"]).Opacity = 0.92;
        SetBrush("DesktopFollowingBrush", "#F6B925");
        SetBrush("DesktopFieldHoverBrush", mode.FieldHover);
        SetBrush("DesktopFieldFocusBackgroundBrush", colors.Overlay);
        SetBrush("DesktopOverlayBrush", colors.Overlay);
        SetBrush("DesktopLineBrush", colors.Line);
        SetBrush("DesktopTitleRuleBrush", colors.Line);
        ((Brush)Resources["DesktopTitleRuleBrush"]).Opacity = mode.Paper ? 1 : 0;
        SetBrush("DesktopTextBrush", colors.Text);
        SetBrush("DesktopMutedBrush", colors.Muted);
    }

    private void ApplyDialog(DesktopThemeMode mode)
    {
        var colors = mode.Colors;
        SetBrush("DesktopDialogBodyBrush", colors.Overlay);
        SetBrush("DesktopDialogFooterBrush", mode.Modern ? colors.Page : colors.Overlay);
        SetBrush("DesktopDialogEdgeBrush", mode.Classic ? colors.Accent : colors.Line);
        Resources["DesktopDialogRadius"] = Resources[mode.Classic ? "DesktopClassicDialogRadius"
            : mode.Paper ? "DesktopPaperDialogRadius" : "DesktopModernDialogRadius"];
        Resources["DesktopDialogBorderThickness"] = Resources[mode.Classic
            ? "DesktopClassicDialogBorderThickness" : "DesktopStandardDialogBorderThickness"];
        Resources["ContentDialogBorderWidth"] = Resources["DesktopDialogBorderThickness"];
        Resources["DesktopDialogSeparatorThickness"] = new Thickness(0, 0, 0, mode.Modern ? 1 : 0);
        Resources["ContentDialogSeparatorThickness"] = Resources["DesktopDialogSeparatorThickness"];
    }

    private void ApplySelections(DesktopThemeMode mode)
    {
        var colors = mode.Colors;
        SetBrush("DesktopAccentBrush", colors.Accent);
        SetBrush("DesktopAccentTextBrush", mode.AccentText);
        SetBrush("DesktopNavigationIndicatorBrush", colors.Accent);
        ((Brush)Resources["DesktopNavigationIndicatorBrush"]).Opacity = mode.Paper ? 0 : 1;
        SetBrush("DesktopSelectedBrush", colors.Selected);
        SetBrush("DesktopNavigationSelectedPointerOverBrush", mode.NavigationHover);
        SetBrush("DesktopNavigationSelectedPressedBrush", mode.NavigationPressed);
        SetBrush("DesktopSectionSelectedBrush", mode.Paper ? colors.Selected : mode.Shade("#E7F0FB", "#283E53"));
        SetBrush("DesktopCalendarSelectedBrush", mode.Paper ? colors.Selected : colors.Accent);
        ((SolidColorBrush)Resources["DesktopCalendarSelectedBrush"]).Opacity = mode.Paper ? 1 : 0.14;
        SetBrush("DesktopCalendarSelectedEdgeBrush", mode.Paper ? mode.Shade("#D4CFC4", "#514C42") : colors.Accent);
        SetBrush("DesktopSettingsSelectedBrush", colors.Selected);
        ((SolidColorBrush)Resources["DesktopSettingsSelectedBrush"]).Opacity = mode.Paper ? 1 : 0;
        SetBrush("DesktopSettingsIndicatorBrush", colors.Accent);
        ((SolidColorBrush)Resources["DesktopSettingsIndicatorBrush"]).Opacity = mode.Paper ? 0 : 1;
        SetBrush("DesktopSettingRowBrush", colors.Surface);
        ((SolidColorBrush)Resources["DesktopSettingRowBrush"]).Opacity = mode.Modern ? 1 : 0;
    }

    private void ApplyButtons(DesktopThemeMode mode)
    {
        var colors = mode.Colors;
        var states = mode.ControlStates;
        SetBrush("DesktopButtonBrush", mode.Classic ? mode.Shade("#CCCCCC", "#333333") : colors.Field);
        SetBrush("DesktopButtonHoverBrush", states.Hover);
        SetBrush("DesktopButtonPressedBrush", states.Pressed);
        var hover = ((SolidColorBrush)Resources["DesktopButtonHoverBrush"]).Color;
        // 透明白在 RGB/Alpha 分别插值时会闪白；只让同色底的 Alpha 渐变。
        ((SolidColorBrush)Resources["DesktopSubtleButtonBackgroundBrush"]).Color = Color.FromArgb(0, hover.R, hover.G, hover.B);
        ((SolidColorBrush)Resources["DesktopTransparentBrush"]).Color = Color.FromArgb(0, hover.R, hover.G, hover.B);
        var buttonColors = mode.Buttons;
        SetBrush("DesktopOnAccentBrush", buttonColors.OnPrimary);
        SetEdgeGradient("DesktopButtonEdgeBrush", buttonColors.ControlEdge, buttonColors.ControlBottomEdge, mode.Classic ? 0 : 1);
        SetEdgeGradient("DesktopButtonHoverEdgeBrush", states.HoverEdge, mode.Modern ? buttonColors.ControlBottomEdge : states.HoverEdge);
        SetBrush("DesktopButtonPressedEdgeBrush", colors.Line);
        var (primary, primaryHover, primaryPressed) = (buttonColors.Primary, buttonColors.Hover, buttonColors.Pressed);
        SetBrush("DesktopPrimaryButtonBrush", primary);
        SetBrush("DesktopPrimaryButtonHoverBrush", primaryHover);
        SetBrush("DesktopPrimaryButtonPressedBrush", primaryPressed);
        SetBrush("DesktopPrimaryButtonDisabledBrush", primary);
        SetEdgeGradient("DesktopPrimaryButtonEdgeBrush", buttonColors.PrimaryEdge, buttonColors.PrimaryBottomEdge, mode.Modern ? 1 : 0);
        SetEdgeGradient("DesktopPrimaryButtonHoverEdgeBrush", mode.Modern && mode.Dark ? "#78D5FF" : buttonColors.PrimaryEdge,
            buttonColors.PrimaryBottomEdge, mode.Modern ? 1 : 0);
        SetBrush("DesktopPrimaryButtonPressedEdgeBrush", buttonColors.PrimaryEdge);
        ((Brush)Resources["DesktopPrimaryButtonPressedEdgeBrush"]).Opacity = mode.Modern ? 1 : 0;
        SetBrush("DesktopCheckedButtonBrush", mode.Paper ? colors.Selected : primary);
        SetBrush("DesktopCheckedButtonHoverBrush", mode.Paper ? mode.Shade("#DEDEDE", "#454545") : primaryHover);
        SetBrush("DesktopCheckedButtonPressedBrush", mode.Paper ? mode.Shade("#D2D2D2", "#4D4D4D") : primaryPressed);
        SetBrush("DesktopCheckedButtonDisabledBrush", mode.Paper ? colors.Selected : primary);
        SetBrush("DesktopCheckedButtonTextBrush", mode.Paper ? colors.Text : buttonColors.OnPrimary);
        SetBrush("DesktopCheckedButtonEdgeBrush", mode.Paper ? mode.Shade("#D0D0D0", "#515151") : primary);
    }

    private void ApplyFieldsAndChoices(DesktopThemeMode mode)
    {
        var colors = mode.Colors;
        SetBrush("DesktopChoiceSelectedBrush", mode.ItemSelected);
        SetBrush("DesktopChoiceSelectedTextBrush", mode.ItemSelectedText);
        SetBrush("DesktopChoiceIndicatorBrush", mode.Paper ? "#237CE6" : colors.Accent);
        ((SolidColorBrush)Resources["DesktopChoiceIndicatorBrush"]).Opacity = mode.Classic ? 0 : 1;
        SetBrush("DesktopFieldFocusBrush", mode.Classic ? colors.Accent : colors.Text);
        SetBrush("DesktopClassicFieldEdgeBrush", mode.ClassicFieldEdge);
        SetBrush("DesktopClassicFieldHoverBrush", mode.ClassicFieldHoverEdge);
        SetBrush("DesktopTextFieldEdgeBrush", mode.Classic ? mode.ClassicFieldEdge : colors.Line);
        SetBrush("DesktopTextFieldHoverEdgeBrush", mode.Classic ? mode.ClassicFieldHoverEdge : colors.Muted);
        SetBrush("DesktopTextFieldFocusBrush", mode.Paper ? colors.Text : colors.Accent);
        Resources["DesktopTextFieldFocusThickness"] = mode.Classic ? new Thickness(2)
            : mode.Paper ? new Thickness(1) : new Thickness(1, 1, 1, 2);
        Resources["DesktopUseSegmentedChoices"] = mode.Paper;
        Resources["DesktopFocusMargin"] = Resources[mode.Classic ? "DesktopClassicFocusMargin"
            : mode.Paper ? "DesktopPaperFocusMargin" : "DesktopModernFocusMargin"];
        SetBrush("DesktopFocusVisualBrush", mode.Paper ? colors.Accent : colors.Text);
        Resources["DesktopButtonBorderThickness"] = new Thickness(mode.Classic ? 2 : 1);
        Resources["DesktopFieldBorderThickness"] = new Thickness(mode.Classic ? 2 : 1);
    }

    private void ApplySegmentPalette(DesktopThemeMode mode)
    {
        Resources["DesktopSegmentTrackRadius"] = new CornerRadius(mode.Classic ? 0 : mode.Paper ? 9 : 7);
        Resources["DesktopSegmentItemRadius"] = new CornerRadius(mode.Classic ? 0 : mode.Paper ? 7 : 4);
        SetBrush("DesktopSegmentTrackBrush", mode.Dark ? "#2B2B2B" : mode.Paper ? "#F0F0F0" : "#ECECEC");
        SetBrush("DesktopSegmentHoverBrush", mode.Shade("#E2E2E2", "#363636"));
        SetBrush("DesktopSegmentPressedBrush", mode.Shade("#D9D9D9", "#454545"));
        SetBrush("DesktopSegmentSelectedBrush", mode.Classic ? mode.Colors.Accent : mode.Shade("#FFFFFF", "#414141"));
        SetBrush("DesktopSegmentSelectedEdgeBrush", mode.Classic ? mode.Colors.Accent : mode.Shade("#DEDEDE", "#515151"));
        SetBrush("DesktopSegmentSelectedTextBrush", mode.ItemSelectedText);
        SetBrush("DesktopSegmentFocusBrush", mode.Colors.Text);
    }

    private void ApplyLayout(DesktopThemeMode mode)
    {
        var colors = mode.Colors;
        Resources["DesktopSettingRowBorderThickness"] = mode.Modern ? new Thickness(1) : new Thickness(0, 0, 0, 1);
        Resources["DesktopSettingRowPadding"] = mode.Modern ? new Thickness(20, 16, 20, 16) : new Thickness(0, 16, 0, 16);
        Resources["DesktopSettingRowMargin"] = mode.Modern ? new Thickness(0, 0, 0, 8) : new Thickness(0);
        Resources["ExpanderHeaderBorderThickness"] = new Thickness(mode.Modern ? 1 : 0);
        Resources["DesktopSymbolFontFamily"] = new FontFamily(mode.Classic
            ? "Segoe MDL2 Assets" : "Segoe Fluent Icons, Segoe MDL2 Assets");
        Resources["SymbolThemeFontFamily"] = Resources["DesktopSymbolFontFamily"];
        // 放送列表不是选中态：10 直接铺在页面上，11 使用分组底，暖纸浅色保留米色衬底。
        SetBrush("DesktopBroadcastBrush", mode.Classic ? colors.Page : mode.Paper && !mode.Dark ? colors.Navigation : colors.Surface);
        Resources["DesktopBroadcastPadding"] = mode.Classic ? new Thickness(0) : new Thickness(18, 17, 18, 17);
        var radius = mode.Style switch { DesktopVisualStyle.Fluent10 => 0, DesktopVisualStyle.Paper => 6, _ => 4 };
        Resources["DesktopControlRadius"] = new CornerRadius(radius);
        Resources["DesktopStatusSelectionMarkerHeight"] = mode.Paper ? 0d : 3d;
        Resources["DesktopScoreBadgeRadius"] = new CornerRadius(mode.Paper ? 6 : 0);
        Resources["DesktopDailyPickScoreBadgeRadius"] = mode.Paper ? new CornerRadius(6) : new CornerRadius(8, 0, 0, 0);
        Resources["GridViewItemCornerRadius"] = new CornerRadius(radius);
        Resources["ControlCornerRadius"] = Resources["DesktopControlRadius"];
        Resources["OverlayCornerRadius"] = new CornerRadius(mode.Classic ? 0 : mode.Paper ? 12 : 8);
        Resources["DesktopCoverRadius"] = new CornerRadius(mode.Style switch
        {
            DesktopVisualStyle.Fluent10 => 0, DesktopVisualStyle.Paper => 3, _ => 6,
        });
        Resources["DesktopSectionRadius"] = new CornerRadius(mode.Modern ? 6 : 0);
        Resources["DesktopNavigationRadius"] = new CornerRadius(mode.Classic ? 0 : 5);
        Resources["DesktopCardBorderThickness"] = new Thickness(mode.Modern ? 1 : 0);
    }

    private void ApplyToggleSwitch(DesktopThemeMode mode)
    {
        Resources["DesktopToggleSwitchStyle"] = new Style(typeof(ToggleSwitch))
        {
            BasedOn = mode.Paper
                ? (Style)Resources["DesktopPaperToggleSwitchStyle"]
                : _nativeToggleSwitchStyle,
        };
        SetBrush("DesktopSwitchOffBrush", mode.Shade("#D0D0D0", "#343434"));
        SetBrush("DesktopSwitchOffHoverBrush", mode.Shade("#AAAAAA", "#484848"));
    }

    private void ApplyTypography(DesktopFontStyle fontStyle)
    {
        var font = DesktopAppearanceFont.ForStyle(fontStyle);
        Resources["DesktopTitleSize"] = font.TitleSize;
        Resources["DesktopSectionSize"] = font.SectionSize;
        Resources["DesktopTitleWeight"] = new Windows.UI.Text.FontWeight { Weight = font.TitleWeight };
        Resources["DesktopSectionWeight"] = new Windows.UI.Text.FontWeight { Weight = font.SectionWeight };
        var regularOnly = fontStyle == DesktopFontStyle.Serif;
        Resources["DesktopForceRegularWeight"] = regularOnly;
        Resources["DesktopEmphasisWeight"] = regularOnly ? FontWeights.Normal : FontWeights.SemiBold;
        Resources["DesktopUiFontFamily"] = new FontFamily(font.Family);
        Resources["DesktopReadingFontFamily"] = new FontFamily(font.ReadingFamily);
        Resources["ContentControlThemeFontFamily"] = Resources["DesktopUiFontFamily"];
        Resources["DesktopBodySize"] = font.BodySize;
        Resources["DesktopBodyLineHeight"] = font.BodySize * font.BodyLineHeight;
        Resources["DesktopControlTextSize"] = font.ControlSize;
        Resources["DesktopDataTextSize"] = font.DataSize;
    }

    private void SetBrush(string key, string hex)
    {
        var color = ParseColor(hex);
        if (Resources.TryGetValue(key, out var value) && value is SolidColorBrush brush)
            brush.Color = color;
        else
            Resources[key] = new SolidColorBrush(color);
    }

    private void SetEdgeGradient(string key, string top, string bottom, double opacity = 1)
    {
        var brush = (LinearGradientBrush)Resources[key];
        brush.GradientStops[0].Color = ParseColor(bottom);
        brush.GradientStops[1].Color = ParseColor(top);
        brush.Opacity = opacity;
    }

    private static Color ParseColor(string hex) => Color.FromArgb(255,
        Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16),
        Convert.ToByte(hex.Substring(5, 2), 16));
}
