using AniMeido.App.Controls;
using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopWindowsSectionNavigationTests
{
    [Theory]
    [InlineData("DesktopFilledSectionTabStyle", false)]
    [InlineData("DesktopFilledSectionTabStyle", true)]
    [InlineData("DesktopUnderlinedSectionTabStyle", false)]
    [InlineData("DesktopUnderlinedSectionTabStyle", true)]
    [Trait("Category", "Mechanism")]
    public Task DisabledTabDimsItsRootKeepsItsSelectionAndIgnoresClicks(string style, bool selected)
        => DesktopTestTheme.RunAsync(DesktopVisualStyle.Fluent11, dark: false, async root =>
        {
            var tab = new ToggleButton
            {
                Style = (Style)Application.Current.Resources[style],
                IsChecked = selected,
                Content = "分区",
                Width = 156,
                Height = 48,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            root.Children.Add(tab);
            await UnoVisualEvidence.WaitForAsync(() => tab.IsLoaded && tab.ActualWidth > 0);
            var panel = Find<Grid>(tab, "LayoutRoot");
            var surface = Find<ContentPresenter>(panel, "ContentPresenter");
            var mouse = new DesktopTestMouse(root);
            mouse.MoveTo(root, 4, 4);
            var normal = Assert.IsType<SolidColorBrush>(DesktopButtonSurfaceMotion.GetFill(surface)).Color;
            Assert.Equal(1, panel.Opacity);

            tab.IsEnabled = false;
            await UnoVisualEvidence.WaitForAsync(() => panel.Opacity is > 0 and < 1);
            mouse.Click(tab);
            Assert.Equal(selected, tab.IsChecked);
            Assert.Equal(normal, Assert.IsType<SolidColorBrush>(DesktopButtonSurfaceMotion.GetFill(surface)).Color);
            if (style == "DesktopUnderlinedSectionTabStyle")
                Assert.Equal(selected ? 1 : 0, Find<Border>(panel, "SelectionMarker").Opacity);

            tab.IsEnabled = true;
            await UnoVisualEvidence.WaitForAsync(() => panel.Opacity == 1);
            mouse.Click(tab);
            Assert.Equal(!selected, tab.IsChecked);
        });
}
