using AniMeido.App.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopTitleBarRegionTests
{
    [Theory]
    [InlineData(1, 8, 6, 40, 36)]
    [InlineData(1.25, 10, 7, 50, 46)]
    [InlineData(1.5, 12, 9, 60, 54)]
    [InlineData(2, 16, 12, 80, 72)]
    public void PassthroughUsesPhysicalPixelsAndRoundsOutward(double scale, int x, int y, int width, int height)
        => Assert.Equal(new RectInt32(x, y, width, height), DesktopTitleBarRegions.ToPhysicalBounds(new Rect(8, 6, 40, 36), scale));

    [Fact]
    public Task LiveStyleChangesUpdateTheWindowTitleBarAndBackButtonTogether()
        => DesktopTestShell.InShellAsync(DesktopVisualStyle.Fluent10, false, async scene =>
        {
            var back = Assert.IsType<Button>(scene.Shell.FindName("BackButton"));
            var bar = scene.Window.TitleBar;
            Assert.Equal((48d, 32d), (back.Width, back.Height));
            Assert.Equal(TitleBarHeightOption.Standard, bar.PreferredHeightOption);
            Assert.Equal(Colors.Black, bar.ButtonForegroundColor);
            Assert.Equal(Colors.Transparent, bar.ButtonBackgroundColor);

            await scene.Theme.SetVisualStyleAsync(DesktopVisualStyle.Paper);
            await scene.Theme.SetThemeAsync(ElementTheme.Dark);

            Assert.Equal((40d, 36d), (back.Width, back.Height));
            Assert.Equal(TitleBarHeightOption.Tall, bar.PreferredHeightOption);
            Assert.Equal(Colors.White, bar.ButtonForegroundColor);
            Assert.Equal(bar.ButtonForegroundColor, bar.ButtonHoverForegroundColor);
            Assert.Equal(Colors.Gray, bar.ButtonPressedForegroundColor);
            Assert.Equal(Colors.Transparent, bar.ButtonInactiveBackgroundColor);
        }, appearance: "Light");

    [Fact]
    public Task TheLoadedBackButtonPublishesItsBoundsAndTracksThemeSizeChanges()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var button = new Button { Width = 40, Height = 36, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 6, 0, 0) };
            RectInt32[] published = [];
            using var regions = new DesktopTitleBarRegions(root, button, value => published = value);
            root.Children.Add(button);
            root.UpdateLayout();
            await UnoVisualEvidence.WaitForAsync(() => published.Length != 0);
            Assert.Equal(new RectInt32(8, 6, 40, 36), Assert.Single(published));
            published = [];
            button.Width = 48; button.Height = 32; button.Margin = new Thickness(0);
            root.UpdateLayout();
            await UnoVisualEvidence.WaitForAsync(() => published.Length != 0);
            Assert.Equal(new RectInt32(0, 0, 48, 32), Assert.Single(published));
        });
}
