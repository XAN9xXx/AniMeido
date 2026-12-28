using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopThemeResourceTests
{
    [Fact]
    public Task NativeAndPluginControlsKeepTheSameBrushesAcrossLiveThemeChanges()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = "Fluent11", ThemeSetting = "Light" });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var resources = Application.Current.Resources;
            (string Key, string Source)[] aliases =
            [
                ("ComboBoxBackgroundFocused", "DesktopFieldFocusBackgroundBrush"),
                ("ExpanderHeaderBackground", "DesktopFieldBrush"),
                ("AniMeidoCardBackgroundBrush", "DesktopCardBrush"),
                ("ApplicationPageBackgroundThemeBrush", "DesktopPageBrush"),
                ("ListViewItemBackgroundPointerOver", "DesktopCardHoverBrush"),
                ("GridViewItemBackgroundPressed", "DesktopCardPressedBrush"),
                ("ListViewItemBackgroundSelectedPointerOver", "DesktopSelectionHoverBrush"),
                ("GridViewItemBackgroundSelectedPressed", "DesktopSelectionPressedBrush"),
                ("ComboBoxItemBackgroundSelectedUnfocused", "DesktopChoiceSelectedBrush"),
                ("ToggleButtonBackgroundCheckedPressed", "DesktopCheckedButtonPressedBrush"),
                ("AccentButtonBorderBrushPointerOver", "DesktopPrimaryButtonHoverEdgeBrush"),
                ("CheckBoxCheckGlyphForegroundIndeterminatePressed", "DesktopOnAccentBrush"),
            ];
            var originals = aliases.ToDictionary(pair => pair.Key, pair => resources[pair.Source]);

            void CheckBindings()
            {
                foreach (var (key, source) in aliases)
                {
                    Assert.Same(originals[key], resources[key]);
                    Assert.Same(originals[key], resources[source]);
                }
                Assert.NotSame(resources["DesktopSettingRowBrush"], resources["ExpanderHeaderBackground"]);
            }

            CheckBindings();
            await theme.SetVisualStyleAsync(DesktopVisualStyle.Paper);
            await theme.SetThemeAsync(ElementTheme.Dark);
            CheckBindings();
            Assert.Equal("#1F1F1F", ColorOf("ApplicationPageBackgroundThemeBrush"));

            await theme.SetVisualStyleAsync(DesktopVisualStyle.Fluent10);
            await theme.SetThemeAsync(ElementTheme.Light);
            CheckBindings();
            Assert.Equal("#FFFFFF", ColorOf("ApplicationPageBackgroundThemeBrush"));
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false, "#EEEEEE", "#E8E8E8", "#006CBE", "#005A9E", "#005A9E")]
    [InlineData(DesktopVisualStyle.Fluent10, true, "#3B3B3B", "#404040", "#1084E0", "#005A9E", "#76B9ED")]
    [InlineData(DesktopVisualStyle.Fluent11, false, "#EEEEEE", "#E8E8E8", "#DEDEDE", "#D8D8D8", "#005FB8")]
    [InlineData(DesktopVisualStyle.Fluent11, true, "#3B3B3B", "#404040", "#474747", "#3D3D3D", "#60CDFF")]
    [InlineData(DesktopVisualStyle.Paper, false, "#F2F0E8", "#EAE8E1", "#DDDDD8", "#D5D5D0", "#A04124")]
    [InlineData(DesktopVisualStyle.Paper, true, "#383835", "#3C3C38", "#464642", "#3C3C38", "#F3A58A")]
    public Task InteractiveSurfacesUseTheirOwnStateColors(
        DesktopVisualStyle style, bool dark, string hover, string pressed,
        string selectedHover, string selectedPressed, string accentText)
        => WithThemeAsync(style, dark, () =>
        {
            Assert.Equal(hover, ColorOf("DesktopCardHoverBrush"));
            Assert.Equal(pressed, ColorOf("DesktopCardPressedBrush"));
            Assert.Equal(selectedHover, ColorOf("DesktopSelectionHoverBrush"));
            Assert.Equal(selectedPressed, ColorOf("DesktopSelectionPressedBrush"));
            Assert.Equal(accentText, ColorOf("DesktopAccentTextBrush"));
            var palette = DesktopAppearancePalette.For(style, dark);
            Assert.Equal(palette.Overlay, ColorOf("ComboBoxBackgroundFocused"));
            Assert.Equal(palette.Field, ColorOf("ExpanderHeaderBackground"));
            Assert.Equal(palette.Accent, ColorOf("DesktopAccentBrush"));
            Assert.Equal(style == DesktopVisualStyle.Fluent10 ? palette.Accent : palette.Selected,
                ColorOf("ListViewItemBackgroundSelected"));
            Assert.Equal(style == DesktopVisualStyle.Paper ? 0 : 1, Brush("DesktopListIndicatorBrush").Opacity);

            var background = Brush("DesktopSubtleButtonBackgroundBrush").Color;
            var target = Brush("ButtonBackgroundPointerOver").Color;
            Assert.Equal(0, background.A);
            Assert.Equal((target.R, target.G, target.B), (background.R, background.G, background.B));
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false, "#EDEDED", "#CCCCCC", "#999999", "#DEDEDE", "#D0D0D0")]
    [InlineData(DesktopVisualStyle.Fluent10, true, "#3B3B3B", "#404040", "#666666", "#474747", "#3D3D3D")]
    [InlineData(DesktopVisualStyle.Fluent11, false, "#EDEDED", "#F9F9F9", "#F0F0F0", "#DEDEDE", "#D0D0D0")]
    [InlineData(DesktopVisualStyle.Fluent11, true, "#444444", "#333333", "#292929", "#474747", "#3D3D3D")]
    [InlineData(DesktopVisualStyle.Paper, false, "#FFFFFF", "#F5F4EF", "#EAE8E1", "#DDDDD8", "#D5D5D0")]
    [InlineData(DesktopVisualStyle.Paper, true, "#40403D", "#363636", "#303030", "#464642", "#3C3C38")]
    public Task FieldsButtonsAndNavigationUseDifferentInteractionSurfaces(
        DesktopVisualStyle style, bool dark, string fieldHover, string buttonHover, string buttonPressed,
        string navigationHover, string navigationPressed)
        => WithThemeAsync(style, dark, () =>
        {
            Assert.Equal(fieldHover, ColorOf("ComboBoxBackgroundPointerOver"));
            Assert.Equal(buttonHover, ColorOf("ButtonBackgroundPointerOver"));
            Assert.Equal(buttonPressed, ColorOf("ButtonBackgroundPressed"));
            Assert.Equal(navigationHover, ColorOf("DesktopNavigationSelectedPointerOverBrush"));
            Assert.Equal(navigationPressed, ColorOf("DesktopNavigationSelectedPressedBrush"));
            Assert.Equal(ColorOf("DesktopListSelectedBrush"), ColorOf("DesktopChoiceSelectedBrush"));
            Assert.Equal(ColorOf("DesktopListSelectedTextBrush"), ColorOf("DesktopChoiceSelectedTextBrush"));
            var foreground = style == DesktopVisualStyle.Paper ? "DesktopTextBrush" : "DesktopOnAccentBrush";
            Assert.Equal(ColorOf(foreground), ColorOf("DesktopCheckedButtonTextBrush"));
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, 0, 0, 2, 2)]
    [InlineData(DesktopVisualStyle.Fluent11, 4, 8, 1, 2)]
    [InlineData(DesktopVisualStyle.Paper, 6, 6, 1, 1)]
    public Task GeometryButtonEdgesAndMotionFollowTheVisualStyle(
        DesktopVisualStyle style, double radius, double dialogRadius, double fieldInset, double fieldBottom)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style.ToString(), ThemeSetting = "Light" });
            var animationsEnabled = true;
            await using var theme = new ThemeService(store, null, () => animationsEnabled);
            await theme.InitializeThemeAsync(root);
            var resources = Application.Current.Resources;

            Assert.Equal(new CornerRadius(radius), resources["ControlCornerRadius"]);
            Assert.Equal(new CornerRadius(dialogRadius), resources["DesktopDialogRadius"]);
            Assert.Equal(new Thickness(fieldInset, fieldInset, fieldInset, fieldBottom),
                resources["DesktopTextFieldFocusThickness"]);
            var edge = Assert.IsType<LinearGradientBrush>(resources["ButtonBorderBrush"]);
            Assert.Equal(style == DesktopVisualStyle.Fluent10 ? 0 : 1, edge.Opacity);
            var colors = DesktopAppearanceButtonColors.For(style, dark: false);
            Assert.Equal(colors.ControlBottomEdge, Hex(edge.GradientStops[0].Color));
            Assert.Equal(colors.ControlEdge, Hex(edge.GradientStops[1].Color));
            Assert.Equal(style == DesktopVisualStyle.Paper, resources["DesktopPaperCardMotionEnabled"]);
            Assert.Equal(style != DesktopVisualStyle.Paper, resources["DesktopFluentPageMotionEnabled"]);

            animationsEnabled = false;
            theme.RefreshSystemMotionPreference();
            Assert.Equal(false, resources["DesktopMotionEnabled"]);
            Assert.Equal(false, resources["DesktopPaperCardMotionEnabled"]);
            Assert.Equal(false, resources["DesktopFluentPageMotionEnabled"]);
            Assert.Same(edge, resources["ButtonBorderBrush"]);
        });

    [Fact]
    public Task SwitchingBackFromPaperRestoresTheNativeSwitchAndKeepsTheChosenFont()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = "Fluent11", FontStyle = "System" });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var resources = Application.Current.Resources;
            Style? SwitchBase() => Assert.IsType<Style>(resources["DesktopToggleSwitchStyle"]).BasedOn;
            var native = SwitchBase();
            Assert.NotNull(native);

            await theme.SetVisualStyleAsync(DesktopVisualStyle.Paper);
            await theme.SetFontStyleAsync(DesktopFontStyle.Serif);
            Assert.Same(resources["DesktopPaperToggleSwitchStyle"], SwitchBase());
            var font = DesktopAppearanceFont.ForStyle(DesktopFontStyle.Serif);
            await theme.SetVisualStyleAsync(DesktopVisualStyle.Fluent10);

            Assert.Same(native, SwitchBase());
            Assert.Equal(font.TitleSize, resources["DesktopTitleSize"]);
            Assert.Equal(font.BodySize * font.BodyLineHeight, resources["DesktopBodyLineHeight"]);
            Assert.Equal(font.Family, Assert.IsType<FontFamily>(resources["ContentControlThemeFontFamily"]).Source);
            Assert.Equal(font.TitleWeight, Assert.IsType<Windows.UI.Text.FontWeight>(resources["DesktopTitleWeight"]).Weight);
        });

    private static Task WithThemeAsync(DesktopVisualStyle style, bool dark, Action check)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings
            {
                VisualStyle = style.ToString(),
                ThemeSetting = dark ? "Dark" : "Light",
            });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            check();
        });

    private static SolidColorBrush Brush(string key)
        => Assert.IsType<SolidColorBrush>(Application.Current.Resources[key]);

    private static string ColorOf(string key) => Hex(Brush(key).Color);

    private static string Hex(Windows.UI.Color color)
    {
        Assert.Equal(255, color.A);
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }
}
