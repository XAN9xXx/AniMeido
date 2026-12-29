using AniMeido.App;
using AniMeido.App.Services;
using Microsoft.UI.Xaml.Controls;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopPageLayersTests
{
    [Fact]
    public Task InterruptedTurnKeepsTheVisibleFrameAndReusesAnAlreadyVisibleTarget()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var active = new Frame { Content = new DetailStatePage() };
            var visible = new SearchStatePage();
            var other = new Frame { Content = visible };
            root.Children.Add(other);
            root.Children.Add(active);
            await UnoVisualEvidence.WaitForAsync(() => active.IsLoaded && visible.IsLoaded);

            var third = new DesktopPageLayers(active, other, new DetailStatePage());
            var previous = new DesktopPageLayers(active, other, visible);
            foreach (var style in Enum.GetValues<DesktopVisualStyle>())
            {
                Assert.Equal((active, other, PageHandoff.Retain),
                    third.Select(DesktopNavigationKind.TopLevel, style, animate: true, covered: true));
                Assert.Equal((other, active, PageHandoff.Retain),
                    third.Select(DesktopNavigationKind.TopLevel, style, animate: true, covered: false));
                Assert.Equal((other, active, PageHandoff.Restore),
                    previous.Select(DesktopNavigationKind.Back, style, animate: true, covered: true));
                Assert.Equal((other, active, PageHandoff.Replace),
                    previous.Select(DesktopNavigationKind.Back, style, animate: false, covered: false));
                Assert.Same(visible, other.Content);
            }
        });

    [Fact]
    public Task UnloadedOrNonBusinessFramesDoNotGainAnExtraLifetimeWithMotionOff()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var active = new Frame { Content = new DetailStatePage() };
            var other = new Frame();
            var layers = new DesktopPageLayers(active, other, new SearchStatePage());
            Assert.Equal((active, other, PageHandoff.Replace),
                layers.Select(DesktopNavigationKind.TopLevel, DesktopVisualStyle.Paper, animate: true, covered: false));

            root.Children.Add(active);
            await UnoVisualEvidence.WaitForAsync(() => active.IsLoaded);
            Assert.Equal((active, other, PageHandoff.Replace),
                layers.Select(DesktopNavigationKind.TopLevel, DesktopVisualStyle.Paper, animate: false, covered: false));
            Assert.Equal((active, other, PageHandoff.Replace),
                layers.Select(DesktopNavigationKind.Forward, DesktopVisualStyle.Fluent11, animate: true, covered: false));
            Assert.Equal((other, active, PageHandoff.Retain),
                layers.Select(DesktopNavigationKind.Forward, DesktopVisualStyle.Paper, animate: true, covered: false));
        });
}
