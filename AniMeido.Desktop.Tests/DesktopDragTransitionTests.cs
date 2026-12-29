using AniMeido.App.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.DesktopTestShell;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopDragTransitionTests
{
    [Fact]
    public Task StandardDragUsesTheRetainedCanvasAndItsOwnExclusionsAfterReversal()
        => WithDragAsync(async (root, drag) =>
        {
            var (first, canvas) = await MountAsync(root);
            using var original = drag.AttachStandardDragHost(first, canvas, DragAction.Watching);
            var mouse = new DesktopTestMouse(root);
            await CheckDragAsync(10);
            var (next, overlay) = await MountAsync(root);
            using var incoming = drag.AttachStandardDragHost(next, overlay, DragAction.NotInterested);
            incoming.Dispose();
            root.Children.Remove(next);
            root.UpdateLayout();
            await CheckDragAsync(30);
            Assert.Empty(overlay.Children);

            async Task CheckDragAsync(int x)
            {
                var args = new DesktopTestDrag(mouse, first).At(x);
                drag.HandleStandardDragOver(args);
                // 一次移动就进入左上角并松手，首个 DragOver 和 Drop 之间没有布局帧。
                Assert.Equal(Visibility.Visible, canvas.Visibility);
                // 默认只有上方两个落区启用；原宿主排除右上角的“追番”。
                var topLeft = Assert.Single(canvas.Children.OfType<Border>());
                Assert.Equal("tl", topLeft.Tag);
                var hint = Assert.Single(UnoVisualEvidence.Descendants(topLeft).OfType<TextBlock>(),
                    text => text.Text == "释放以设为不感兴趣");
                Assert.Equal(Visibility.Visible, hint.Visibility);
                Assert.True(await drag.HandleStandardDropAsync(args, first));
                Assert.Equal(Visibility.Collapsed, canvas.Visibility);
                Assert.Empty(canvas.Children);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public Task EnteringDropZonesRespectsTheMotionPreferenceForTheCurrentHint(bool animate)
        => WithDragAsync(async (root, drag) =>
        {
            var (host, overlay) = await MountAsync(root);
            using var registration = drag.AttachStandardDragHost(host, overlay);
            var gesture = new DesktopTestDrag(new DesktopTestMouse(root), host);
            var resources = Application.Current.Resources;
            var previous = resources["DesktopMotionEnabled"];
            resources["DesktopMotionEnabled"] = animate;
            try
            {
                foreach (var (x, expected) in new[]
                {
                    (20d, "释放以设为不感兴趣"),
                    (host.ActualWidth - 20, "释放以标记为追番"),
                })
                {
                    drag.HandleStandardDragOver(gesture.At(x));
                    var panel = Assert.Single(overlay.Children.OfType<Grid>());
                    var pill = Assert.IsType<Border>(Assert.Single(panel.Children));
                    var hint = Assert.IsType<TextBlock>(pill.Child);
                    Assert.Equal(expected, hint.Text);
                    var surface = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(pill);
                    var label = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(hint);
                    bool FullyShown() => surface.Scale.X == 1f && surface.Opacity == 1f && label.Opacity == 1f;
                    if (animate)
                    {
                        Assert.False(FullyShown());
                        await UnoVisualEvidence.WaitForAsync(FullyShown);
                    }
                    else Assert.True(FullyShown(), $"提示未立即展开：宽度比例 {surface.Scale.X}，底板和文字的不透明度 {surface.Opacity}/{label.Opacity}");
                }
            }
            finally
            {
                resources["DesktopMotionEnabled"] = previous;
                drag.CancelStandardDrag();
            }
        });

    [Fact]
    public Task MiddleAndLowerLeasesMayLeaveInAnyOrderWithoutStealingTheTopHost()
        => WithDragAsync(async (root, drag) =>
        {
            var (first, a) = await MountAsync(root);
            var (second, b) = await MountAsync(root);
            var (third, c) = await MountAsync(root);
            using var one = drag.AttachStandardDragHost(first, a, DragAction.Blocked);
            using var two = drag.AttachStandardDragHost(second, b, DragAction.Completed);
            using var three = drag.AttachStandardDragHost(third, c, DragAction.Watching);
            two.Dispose();
            AssertHost(drag, third, c, DragAction.Watching);
            three.Dispose();
            AssertHost(drag, first, a, DragAction.Blocked);
            using var latest = drag.AttachStandardDragHost(second, b, DragAction.Dropped);
            one.Dispose();
            AssertHost(drag, second, b, DragAction.Dropped);
            latest.Dispose();
            Assert.Null(drag.ActiveHost);
        });

    [Fact]
    public Task ReturningPastAnUnavailableHostRestoresTheMostRecentInteractiveCanvas()
        => WithDragAsync(async (root, drag) =>
        {
            var (first, canvas) = await MountAsync(root);
            var (middle, hidden) = await MountAsync(root);
            var (top, overlay) = await MountAsync(root);
            using var retained = drag.AttachStandardDragHost(first, canvas, DragAction.Completed);
            using var paused = drag.AttachStandardDragHost(middle, hidden, DragAction.Blocked);
            using var incoming = drag.AttachStandardDragHost(top, overlay, DragAction.Dropped);
            middle.IsHitTestVisible = false;

            incoming.Dispose();
            root.Children.Remove(top);
            root.UpdateLayout();

            AssertHost(drag, first, canvas, DragAction.Completed);
            var gesture = new DesktopTestDrag(new DesktopTestMouse(root), first);
            drag.HandleStandardDragOver(gesture.At(20));
            Assert.Equal(Visibility.Visible, canvas.Visibility);
            Assert.Empty(hidden.Children);
            Assert.Empty(overlay.Children);
            paused.Dispose();
            Assert.Equal(Visibility.Visible, canvas.Visibility);
            retained.Dispose();
            Assert.Empty(canvas.Children);
            Assert.Null(drag.ActiveHost);
        });

    [Fact]
    public Task DuplicateAndPreCloseLeasesCannotDetachAReplacementOnTheSameRoot()
        => WithDragAsync(async (root, drag) =>
        {
            var (host, old) = await MountAsync(root);
            var replacement = new Canvas { Visibility = Visibility.Collapsed };
            host.Children.Add(replacement);
            using var stale = drag.AttachStandardDragHost(host, old, DragAction.NotInterested);
            using var current = drag.AttachStandardDragHost(host, replacement, DragAction.Watching);
            stale.Dispose();
            stale.Dispose();
            AssertHost(drag, host, replacement, DragAction.Watching);
            var (other, overlay) = await MountAsync(root);
            using var incoming = drag.AttachStandardDragHost(other, overlay);
            drag.PrepareForWindowClose();
            Assert.Null(drag.ActiveHost);
            Assert.Empty(drag.RegisteredHosts);
            using var reopened = drag.AttachStandardDragHost(host, old, DragAction.PlanToWatch);
            current.Dispose();
            incoming.Dispose();
            AssertHost(drag, host, old, DragAction.PlanToWatch);
            reopened.Dispose();
            Assert.Null(drag.ActiveHost);
            using var superseded = drag.AttachStandardDragHost(host, old);
            using var newest = drag.AttachStandardDragHost(host, replacement);
            Assert.Single(drag.RegisteredHosts);
            newest.Dispose();
            Assert.Null(drag.ActiveHost);
            Assert.Empty(drag.RegisteredHosts);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ChangingTheHostClearsItsOldZonesAndCannotReviveAnUnavailableHost(bool detached)
        => WithDragAsync(async (root, drag) =>
        {
            var (first, old) = await MountAsync(root);
            using var original = drag.AttachStandardDragHost(first, old);
            drag.HandleStandardDragOver(new DesktopTestDrag(new DesktopTestMouse(root), first).At(10));
            Assert.Equal(Visibility.Visible, old.Visibility);
            Assert.NotEmpty(old.Children);
            var (other, overlay) = await MountAsync(root);
            using var incoming = drag.AttachStandardDragHost(other, overlay);
            Assert.Empty(old.Children);
            Assert.Equal(Visibility.Collapsed, old.Visibility);
            if (detached) root.Children.Remove(first);
            else first.IsHitTestVisible = false;
            incoming.Dispose();
            Assert.Null(drag.ActiveHost);
        });

    private static Task WithDragAsync(Func<Grid, DragDropService, Task> run)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var drag = new DragDropService(new TrackingService(fixture.Factory),
                new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance);
            try { await run(root, drag); }
            finally { drag.PrepareForWindowClose(); }
        });

    private static async Task<(Grid Host, Canvas Overlay)> MountAsync(Grid root)
    {
        var overlay = new Canvas { Visibility = Visibility.Collapsed, AllowDrop = true };
        var host = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { overlay } };
        root.Children.Add(host);
        await UnoVisualEvidence.WaitForAsync(() => host.IsLoaded && overlay.IsLoaded);
        root.UpdateLayout();
        return (host, overlay);
    }

    private static void AssertHost(DragDropService drag, UIElement root, Panel overlay, params DragAction[] excluded)
    {
        var host = Assert.IsType<DragDropService.DragHost>(drag.ActiveHost);
        Assert.Contains(host, drag.RegisteredHosts);
        Assert.Same(root, host.Root);
        Assert.Same(overlay, host.Overlay);
        Assert.Equal(excluded, host.Excluded);
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task DesktopDragTransitionRestoresTheRealSidebarAndDrillInHosts(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            await OpenCatalogAsync(scene);
            var library = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
            var drag = scene.Drag;
            Check(library);
            scene.ClickSidebar(3);
            if (style == DesktopVisualStyle.Paper) await scene.UntilPaperRevealAsync();
            else await scene.UntilMovingAsync(_ => true);
            Check(Assert.IsType<CurrentSeasonPage>(scene.Frame.Content));
            scene.ClickSidebar(2);
            await scene.UntilRestAsync();
            Assert.Same(library, scene.Frame.Content);
            Check(library);

            scene.Navigation.NavigateTopLevel(typeof(GlobalSearchPage));
            if (style == DesktopVisualStyle.Paper) await scene.UntilPaperRevealAsync();
            else await scene.UntilMovingAsync(_ => true);
            Check(Assert.IsType<GlobalSearchPage>(scene.Frame.Content));
            scene.ClickSidebar(2);
            await scene.UntilRestAsync();
            Assert.Same(library, scene.Frame.Content);
            Check(library);
            Assert.Single(drag.RegisteredHosts);

            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var calendar = Assert.IsType<CurrentSeasonPage>(scene.Frame.Content);
            scene.Navigation.Navigate(typeof(PastSeasonPage));
            await scene.UntilMovingAsync(_ => true);
            Check(Assert.IsType<PastSeasonPage>(scene.Frame.Content));
            scene.Navigation.GoBack();
            await scene.UntilRestAsync();
            Assert.Same(calendar, scene.Frame.Content);
            Check(calendar);

            scene.Navigation.NavigateTopLevel(typeof(GlobalSearchPage));
            await scene.UntilRestAsync();
            var search = Assert.IsType<GlobalSearchPage>(scene.Frame.Content);
            await search.PendingActivation;
            scene.Navigation.Navigate(typeof(TagSearchResultPage), "原创");
            await scene.UntilMovingAsync(_ => true);
            var tag = Assert.IsType<TagSearchResultPage>(scene.Frame.Content);
            Check(tag);
            scene.Navigation.GoBack();
            await scene.UntilRestAsync();
            Assert.Same(search, scene.Frame.Content);
            Check(search);
            Assert.Single(drag.RegisteredHosts);
            await Task.WhenAll(tag.PendingActivation, tag.PendingFavorite);

            scene.ClickSidebar(0);
            await scene.UntilRestAsync();
            Assert.Null(drag.ActiveHost);
            Assert.Empty(drag.RegisteredHosts);

            void Check(Page page) => AssertHost(drag, (Grid)page.FindName("RootGrid"),
                (Canvas)page.FindName("DragOverlay"), DragAction.PlanToWatch);
        }, CatalogSource());
}
