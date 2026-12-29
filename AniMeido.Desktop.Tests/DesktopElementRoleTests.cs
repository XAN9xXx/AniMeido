using AniMeido.App.Services;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopElementRoleTests
{
    [Fact]
    public Task ATitleFollowsItsRoleUntilUnloadedAndResumesWhenLoadedAgain()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var title = new TextBlock { Text = "Title" };
            DesktopElementAppearance.SetRole(title, DesktopElementRole.Title);
            root.Children.Add(title);
            root.UpdateLayout();
            await UnoVisualEvidence.WaitForAsync(() => title.IsLoaded);
            Application.Current.Resources["DesktopTitleSize"] = 41d;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.Equal(41, title.FontSize);
            root.Children.Remove(title);
            await UnoVisualEvidence.WaitForAsync(() => !title.IsLoaded);
            Application.Current.Resources["DesktopTitleSize"] = 37d;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.Equal(41, title.FontSize);
            root.Children.Add(title);
            root.UpdateLayout();
            await UnoVisualEvidence.WaitForAsync(() => title.IsLoaded);
            Assert.Equal(37, title.FontSize);
        });

    [Fact]
    public Task ExplicitSizesStayFixedWhileTheirFontFamilyChanges()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var text = new TextBlock { Text = "Sized", FontSize = 19 };
            DesktopElementAppearance.SetRole(text, DesktopElementRole.Control);
            root.Children.Add(text);
            root.UpdateLayout();
            await UnoVisualEvidence.WaitForAsync(() => text.IsLoaded);
            Application.Current.Resources["DesktopUiFontFamily"] = new FontFamily("Segoe UI");
            Application.Current.Resources["DesktopControlTextSize"] = 22d;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.Equal(19, text.FontSize);
            Assert.Equal("Segoe UI", text.FontFamily.Source);
        });

    [Fact]
    public Task SwitchingFontsRestoresTheOriginalWeightAndPreservesLocalControlAndSymbolValues()
        => DesktopTestTheme.RunAsync(DesktopVisualStyle.Fluent11, false, async (root, theme) =>
        {
            var text = new TextBlock { Text = "原字重", FontWeight = FontWeights.Bold };
            var symbol = new TextBlock { Text = "A", FontSize = 18, FontWeight = FontWeights.Bold };
            var button = new Button { BorderThickness = new Thickness(5), FontSize = 21 };
            var poster = new AnimeCard { DisplayMode = AnimeCardDisplayMode.Poster };
            DesktopElementAppearance.SetRole(text, DesktopElementRole.Control);
            DesktopElementAppearance.SetRole(symbol, DesktopElementRole.Symbol);
            DesktopElementAppearance.SetRole(button, DesktopElementRole.CardControl);
            root.Children.Add(text);
            root.Children.Add(symbol);
            root.Children.Add(button);
            root.Children.Add(poster);
            await UnoVisualEvidence.WaitForAsync(() => text.IsLoaded && symbol.IsLoaded && button.IsLoaded && poster.IsLoaded);
            var caption = (TextBlock)poster.FindName("TitleText");

            Assert.Equal(FontWeights.Bold, text.FontWeight);
            Assert.Equal(FontWeights.SemiBold, caption.FontWeight);
            await theme.SetFontStyleAsync(DesktopFontStyle.Serif);
            Assert.Equal(FontWeights.Normal, text.FontWeight);
            Assert.Equal(FontWeights.Normal, caption.FontWeight);
            Assert.Equal(DesktopAppearanceFont.ForStyle(DesktopFontStyle.Serif).Family, text.FontFamily.Source);
            Assert.Equal(18, symbol.FontSize);
            Assert.Equal(FontWeights.Bold, symbol.FontWeight);
            Assert.Equal(21, button.FontSize);
            Assert.Equal(new Thickness(5), button.BorderThickness);

            await theme.SetFontStyleAsync(DesktopFontStyle.Classic);
            Assert.Equal(FontWeights.Bold, text.FontWeight);
            Assert.Equal(FontWeights.SemiBold, caption.FontWeight);
            Assert.Equal(new Thickness(5), button.BorderThickness);
            poster.DisplayMode = AnimeCardDisplayMode.Compact;
            Assert.Equal(FontWeights.Normal, caption.FontWeight);
        });

    [Fact]
    public Task ChangingTheRoleOfALoadedElementKeepsItsOriginalSizePolicyAndCanStopUpdates()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var text = new TextBlock { Text = "切换文字角色" };
            DesktopElementAppearance.SetRole(text, DesktopElementRole.Title);
            root.Children.Add(text);
            await UnoVisualEvidence.WaitForAsync(() => text.IsLoaded);
            var resources = Application.Current.Resources;
            DesktopElementAppearance.SetRole(text, DesktopElementRole.Reading);
            Assert.Equal(resources["DesktopBodySize"], text.FontSize);
            Assert.Equal(resources["DesktopBodyLineHeight"], text.LineHeight);

            DesktopElementAppearance.SetRole(text, DesktopElementRole.None);
            resources["DesktopBodySize"] = 29d;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.NotEqual(29d, text.FontSize);
            DesktopElementAppearance.SetRole(text, DesktopElementRole.Reading);
            Assert.Equal(29d, text.FontSize);
        });

    [Fact]
    public Task ContainerRolesLeaveTheContentPropertiesAlone()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var child = new TextBlock { Text = "Child", FontSize = 23 };
            var border = new Border { Child = child };
            DesktopElementAppearance.SetRole(border, DesktopElementRole.SectionSurface);
            root.Children.Add(border);
            root.UpdateLayout();
            await UnoVisualEvidence.WaitForAsync(() => border.IsLoaded);
            Application.Current.Resources["DesktopSectionRadius"] = new CornerRadius(9);
            Application.Current.Resources["DesktopControlTextSize"] = 14d;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.Equal(new CornerRadius(9), border.CornerRadius);
            Assert.Equal(23, child.FontSize);
        });
}
