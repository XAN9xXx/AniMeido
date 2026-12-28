using Microsoft.UI.Xaml;

namespace AniMeido.App.Themes;

// 原生控件和插件保留画刷引用。主题切换时只更新源画刷，别名只需绑定一次。
internal static class DesktopThemeAliases
{
    internal static void Bind(ResourceDictionary resources)
    {
        foreach (var (key, source) in SharedBrushes)
            resources[key] = resources[source];

        BindListItems(resources);
        BindComboBoxItems(resources);
        BindButtons(resources);
        BindCheckBoxes(resources);
    }

    private static readonly (string Key, string Source)[] SharedBrushes =
    [
        ("ApplicationPageBackgroundThemeBrush", "DesktopPageBrush"),
        ("TextFillColorPrimaryBrush", "DesktopTextBrush"),
        ("TextFillColorSecondaryBrush", "DesktopMutedBrush"),
        ("TextFillColorTertiaryBrush", "DesktopMutedBrush"),
        ("ContentDialogForeground", "DesktopTextBrush"),
        ("ContentDialogBackground", "DesktopDialogFooterBrush"),
        ("ContentDialogBorderBrush", "DesktopDialogEdgeBrush"),
        ("ContentDialogTopOverlay", "DesktopDialogBodyBrush"),
        ("ContentDialogSeparatorBorderBrush", "DesktopLineBrush"),
        ("AccentFillColorDefaultBrush", "DesktopAccentBrush"),

        ("ButtonBackground", "DesktopButtonBrush"),
        ("ButtonBackgroundPointerOver", "DesktopButtonHoverBrush"),
        ("ButtonBackgroundPressed", "DesktopButtonPressedBrush"),
        ("ButtonForeground", "DesktopTextBrush"),
        ("ButtonForegroundPointerOver", "DesktopTextBrush"),
        ("ButtonForegroundPressed", "DesktopTextBrush"),
        ("ButtonForegroundDisabled", "DesktopMutedBrush"),
        ("ButtonBorderBrush", "DesktopButtonEdgeBrush"),
        ("ButtonBorderBrushPointerOver", "DesktopButtonHoverEdgeBrush"),
        ("ButtonBorderBrushPressed", "DesktopButtonPressedEdgeBrush"),
        ("ToggleButtonBackground", "DesktopButtonBrush"),
        ("ToggleButtonBackgroundPointerOver", "DesktopButtonHoverBrush"),
        ("ToggleButtonBackgroundPressed", "DesktopButtonPressedBrush"),
        ("ToggleButtonForeground", "DesktopTextBrush"),
        ("ToggleButtonForegroundPointerOver", "DesktopTextBrush"),
        ("ToggleButtonForegroundPressed", "DesktopTextBrush"),
        ("ToggleButtonBorderBrush", "DesktopButtonEdgeBrush"),
        ("ToggleButtonBorderBrushPointerOver", "DesktopButtonHoverEdgeBrush"),
        ("ToggleButtonBorderBrushPressed", "DesktopButtonPressedEdgeBrush"),

        ("AniMeidoPageBackgroundBrush", "DesktopPageBrush"),
        ("AniMeidoSurfaceBrush", "DesktopSurfaceBrush"),
        ("AniMeidoCardBackgroundBrush", "DesktopCardBrush"),
        ("AniMeidoCardBorderBrush", "DesktopLineBrush"),
        ("AniMeidoPrimaryTextBrush", "DesktopTextBrush"),
        ("AniMeidoSecondaryTextBrush", "DesktopMutedBrush"),
        ("AniMeidoMutedTextBrush", "DesktopMutedBrush"),
        ("AniMeidoAccentBrush", "DesktopAccentBrush"),
        ("AniMeidoNavIndicatorBrush", "DesktopAccentBrush"),
        ("AniMeidoNavTextDefaultBrush", "DesktopTextBrush"),
        ("AniMeidoNavTextSelectedBrush", "DesktopAccentBrush"),
        ("AniMeidoNavItemSelectedBackgroundBrush", "DesktopSelectedBrush"),
        ("AniMeidoNavItemHoverBackgroundBrush", "DesktopSelectedBrush"),
        ("AniMeidoBadgeBackgroundBrush", "DesktopAccentBrush"),
        ("AniMeidoBadgeTextBrush", "DesktopOnAccentBrush"),
        ("AniMeidoTagBackgroundBrush", "DesktopSelectedBrush"),
        ("AniMeidoTagTextBrush", "DesktopTextBrush"),
        ("AniMeidoStatsCardTextBrush", "DesktopAccentBrush"),

        ("ComboBoxBackgroundBorderBrushFocused", "DesktopFieldFocusBrush"),
        ("ComboBoxBackground", "DesktopFieldBrush"),
        ("ComboBoxBackgroundUnfocused", "DesktopFieldBrush"),
        ("ComboBoxBackgroundFocused", "DesktopFieldFocusBackgroundBrush"),
        ("ComboBoxBackgroundPointerOver", "DesktopFieldHoverBrush"),
        ("ComboBoxBackgroundPressed", "DesktopButtonPressedBrush"),
        ("ComboBoxDropDownBackground", "DesktopOverlayBrush"),
        ("TextControlHeaderForeground", "DesktopTextBrush"),
        ("TextControlBackground", "DesktopFieldBrush"),
        ("TextControlBackgroundPointerOver", "DesktopFieldHoverBrush"),
        ("TextControlBackgroundFocused", "DesktopFieldFocusBackgroundBrush"),
        // 原生选择器的弹出内容在另一棵可视树里，默认底色跟随系统而非窗口。
        ("NumberBoxPopupBackground", "DesktopOverlayBrush"),
        ("CalendarDatePickerBackground", "DesktopFieldBrush"),
        ("CalendarDatePickerBackgroundPointerOver", "DesktopFieldHoverBrush"),
        ("CalendarDatePickerBackgroundPressed", "DesktopButtonPressedBrush"),
        ("CalendarViewBackground", "DesktopOverlayBrush"),
        ("CalendarViewBorderBrush", "DesktopLineBrush"),
        ("CalendarViewOutOfScopeBackground", "DesktopFieldBrush"),
        ("CalendarViewOutOfScopeForeground", "DesktopMutedBrush"),
        ("TimePickerButtonBackgroundPointerOver", "DesktopFieldHoverBrush"),
        ("TimePickerButtonBackgroundPressed", "DesktopButtonPressedBrush"),
        ("TimePickerFlyoutPresenterBackground", "DesktopOverlayBrush"),
        ("TimePickerFlyoutPresenterBorderBrush", "DesktopLineBrush"),
        ("FlyoutPresenterBackground", "DesktopOverlayBrush"),
        ("MenuFlyoutPresenterBackground", "DesktopOverlayBrush"),
        ("ComboBoxItemPillFillBrush", "DesktopChoiceIndicatorBrush"),

        ("ExpanderHeaderBackground", "DesktopFieldBrush"),
        ("ExpanderHeaderForeground", "DesktopTextBrush"),
        ("ExpanderHeaderForegroundPointerOver", "DesktopTextBrush"),
        ("ExpanderHeaderForegroundPressed", "DesktopTextBrush"),
        ("ExpanderHeaderBorderBrush", "DesktopLineBrush"),
        ("ExpanderHeaderBorderPointerOverBrush", "DesktopLineBrush"),
        ("ExpanderHeaderBorderPressedBrush", "DesktopLineBrush"),
        ("ExpanderContentBackground", "DesktopSurfaceBrush"),
        ("ExpanderContentBorderBrush", "DesktopLineBrush"),
        ("ListViewItemSelectionIndicatorBrush", "DesktopListIndicatorBrush"),
    ];

    private static void BindListItems(ResourceDictionary resources)
    {
        foreach (var prefix in new[] { "ListViewItem", "GridViewItem" })
        {
            foreach (var (state, surface) in new[]
            {
                ("", "DesktopTransparentBrush"), ("PointerOver", "DesktopCardHoverBrush"),
                ("Pressed", "DesktopCardPressedBrush"), ("Selected", "DesktopListSelectedBrush"),
                ("SelectedPointerOver", "DesktopSelectionHoverBrush"), ("SelectedPressed", "DesktopSelectionPressedBrush"),
            })
            {
                resources[$"{prefix}Background{state}"] = resources[surface];
                resources[$"{prefix}Foreground{state}"] = resources[state.StartsWith("Selected", StringComparison.Ordinal)
                    ? "DesktopListSelectedTextBrush" : "DesktopTextBrush"];
            }
            foreach (var state in new[] { "PointerOver", "Selected", "SelectedPointerOver", "SelectedPressed" })
                resources[$"{prefix}{state}BorderBrush"] = resources["DesktopTransparentBrush"];
        }
    }

    private static void BindComboBoxItems(ResourceDictionary resources)
    {
        foreach (var state in new[] { "Selected", "SelectedUnfocused", "SelectedPointerOver", "SelectedPressed" })
        {
            resources[$"ComboBoxItemBackground{state}"] = resources["DesktopChoiceSelectedBrush"];
            resources[$"ComboBoxItemBorderBrush{state}"] = resources["DesktopChoiceSelectedBrush"];
            resources[$"ComboBoxItemForeground{state}"] = resources["DesktopChoiceSelectedTextBrush"];
        }
    }

    private static void BindButtons(ResourceDictionary resources)
    {
        foreach (var (state, brush) in new[]
        {
            ("", ""), ("PointerOver", "Hover"), ("Pressed", "Pressed"), ("Disabled", "Disabled"),
        })
        {
            var disabled = state == "Disabled";
            resources[$"AccentButtonBackground{state}"] = resources[$"DesktopPrimaryButton{brush}Brush"];
            resources[$"AccentButtonForeground{state}"] = resources[disabled ? "DesktopMutedBrush" : "DesktopOnAccentBrush"];
            resources[$"AccentButtonBorderBrush{state}"] = resources[disabled ? "DesktopTransparentBrush"
                : state == "Pressed" ? "DesktopPrimaryButtonPressedEdgeBrush"
                : state == "PointerOver" ? "DesktopPrimaryButtonHoverEdgeBrush" : "DesktopPrimaryButtonEdgeBrush"];
            resources[$"ToggleButtonBackgroundChecked{state}"] = resources[$"DesktopCheckedButton{brush}Brush"];
            resources[$"ToggleButtonForegroundChecked{state}"] = resources[disabled ? "DesktopMutedBrush" : "DesktopCheckedButtonTextBrush"];
            resources[$"ToggleButtonBorderBrushChecked{state}"] = resources[disabled ? "DesktopTransparentBrush" : "DesktopCheckedButtonEdgeBrush"];
        }
    }

    private static void BindCheckBoxes(ResourceDictionary resources)
    {
        foreach (var state in new[] { "Checked", "Indeterminate" })
        {
            foreach (var (suffix, brush) in new[]
            {
                ("", "DesktopAccentBrush"), ("PointerOver", "DesktopPrimaryButtonHoverBrush"),
                ("Pressed", "DesktopPrimaryButtonPressedBrush"),
            })
            {
                resources[$"CheckBoxCheckBackgroundFill{state}{suffix}"] = resources[brush];
                resources[$"CheckBoxCheckBackgroundStroke{state}{suffix}"] = resources[brush];
                resources[$"CheckBoxCheckGlyphForeground{state}{suffix}"] = resources["DesktopOnAccentBrush"];
            }
        }
    }
}
