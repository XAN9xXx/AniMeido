using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopCardDragTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReleasingBeforeTheDragImageIsReadyCannotLeaveAnOverlay(bool defer)
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            DragOperationDeferral? hold = null;
            DragStartingEventArgs? started = null;
            int overs = 0, clicks = 0;
            card.DragStarting += (_, args) =>
            {
                started = args;
                if (defer) hold = args.GetDeferral();
            };
            card.CardClicked += (_, _) => ++clicks;
            root.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, _) => ++overs), true);
            StartDrag(card, mouse);
            mouse.Release();
            try
            {
                if (defer) await NextFrameAsync();
                Assert.NotNull(started);
            }
            finally { hold?.Complete(); }
            await NextFrameAsync();
            Assert.True(started.Cancel && overlay.Visibility == Visibility.Collapsed && overlay.Children.Count == 0,
                $"取消 {started.Cancel}，经过 {overs}，遮罩 {overlay.Visibility}/{overlay.Children.Count}");
            mouse.Click(card, 28, 30);
            Assert.Equal(1, clicks);
            Assert.Null(await new TrackingService(fixture.Factory).GetStatusAsync(42));
        });

    [Fact]
    public Task LeavingThePageDuringImagePreparationCancelsAndReleasesInput()
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            Assert.True(card.Focus(FocusState.Keyboard));
            DragOperationDeferral? hold = null;
            DragStartingEventArgs? started = null;
            card.DragStarting += (_, args) =>
            {
                started = args;
                hold = args.GetDeferral();
            };
            StartDrag(card, mouse);
            try
            {
                Assert.IsType<DragDropService.DragHost>(drag.ActiveHost).Lease.Dispose();
                Assert.True(Assert.IsType<DragStartingEventArgs>(started).Cancel);
            }
            finally
            {
                mouse.Release();
                hold?.Complete();
            }
            await NextFrameAsync();
            Assert.Equal(Visibility.Collapsed, overlay.Visibility);
            Assert.Empty(overlay.Children);
            KeyRoutedEventArgs? escape = null;
            card.KeyDown += (_, args) => escape = args;
            mouse.Key(VirtualKey.Escape);
            Assert.False(Assert.IsType<KeyRoutedEventArgs>(escape).Handled);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ACardStartsOnlyAtItsNearestHostAndOnlyWhileThatHostIsActive(bool innerActive)
        => WithCardAsync(async (outer, card, outerOverlay, drag, mouse, fixture) =>
        {
            outer.Children.Remove(card);
            var innerOverlay = new Canvas { Visibility = Visibility.Collapsed };
            var inner = new Grid { Children = { card, innerOverlay } };
            await AttachAsync(outer, inner);
            using var registration = drag.AttachStandardDragHost(inner, innerOverlay);
            using var replacement = innerActive ? null : drag.AttachStandardDragHost(outer, outerOverlay);
            outer.UpdateLayout();

            DragOperationDeferral? hold = null;
            card.DragStarting += (_, args) => hold = args.GetDeferral();
            try
            {
                StartDrag(card, mouse);
                Assert.NotNull(hold);
                Assert.Equal(innerActive, drag.IsDraggingFrom(innerOverlay));
                Assert.False(drag.IsDraggingFrom(outerOverlay));
            }
            finally
            {
                mouse.Release();
                hold?.Complete();
            }
            await NextFrameAsync();
            Assert.False(drag.IsDraggingFrom(innerOverlay));
            Assert.False(drag.IsDraggingFrom(outerOverlay));
            Assert.Null(await new TrackingService(fixture.Factory).GetStatusAsync(42));
        });

    [Fact]
    public Task ARegularCardDragCanStillCommitAnAction()
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            StartDrag(card, mouse);
            try
            {
                await WaitForAsync(() => overlay.Visibility == Visibility.Visible);
                Assert.True(drag.IsDraggingFrom(overlay));
                root.UpdateLayout();
                mouse.MoveTo(root, 60, 70);
                await NextFrameAsync();
                mouse.MoveTo(root, 70, 60);
                await NextFrameAsync();
            }
            finally { mouse.Release(); }
            await WaitForAsync(() => overlay.Visibility == Visibility.Collapsed);
            Assert.False(drag.IsDraggingFrom(overlay));
            Assert.Empty(overlay.Children);
            Assert.Equal(AnimeTrackingStatus.NotInterested, await new TrackingService(fixture.Factory).GetStatusAsync(42));
        });

    [Fact]
    public Task EscapeClearsAnActiveOverlayAndReleaseInAZoneDoesNotWrite()
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            Assert.True(card.Focus(FocusState.Keyboard));
            StartDrag(card, mouse);
            try
            {
                await WaitForAsync(() => overlay.Visibility == Visibility.Visible);
                mouse.MoveTo(root, 60, 70);
                await NextFrameAsync();
                mouse.Key(VirtualKey.Escape);
                await NextFrameAsync();
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.Empty(overlay.Children);
                mouse.MoveTo(root, 80, 80);
                await NextFrameAsync();
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
            }
            finally { mouse.Release(); }
            await NextFrameAsync();
            Assert.Null(await new TrackingService(fixture.Factory).GetStatusAsync(42));
        });

    [Fact]
    public Task UnloadingTheSourceCancelsTheOverlay()
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            StartDrag(card, mouse);
            try
            {
                await WaitForAsync(() => overlay.Visibility == Visibility.Visible);
                root.Children.Remove(card);
                await NextFrameAsync();
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.Empty(overlay.Children);
            }
            finally { mouse.Release(); }
        });

    [Fact]
    public Task CompletingOverAnotherTargetDismissesTheOriginalOverlay()
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            var outside = new Border
            {
                AllowDrop = true, Width = 120, Height = 120, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            ((Grid)root.Parent).Children.Add(outside);
            outside.DragOver += (_, args) => args.AcceptedOperation = DataPackageOperation.Copy;
            outside.Drop += (_, args) => args.AcceptedOperation = DataPackageOperation.Copy;
            DataPackageOperation? result = null;
            card.DropCompleted += (_, args) => result = args.DropResult;
            root.UpdateLayout();
            StartDrag(card, mouse);
            try
            {
                await WaitForAsync(() => overlay.Visibility == Visibility.Visible);
                mouse.MoveTo(outside, 35, 45);
                await NextFrameAsync();
            }
            finally { mouse.Release(); }
            await WaitForAsync(() => result != null);
            Assert.Equal(DataPackageOperation.Copy, result);
            Assert.Equal(Visibility.Collapsed, overlay.Visibility);
            Assert.Empty(overlay.Children);
            Assert.Null(await new TrackingService(fixture.Factory).GetStatusAsync(42));
        });

    [Theory]
    [Trait("Category", "Mechanism")]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task DragHintsRemainInsideTopCornersWithoutCoveringTheToken(string style)
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, () => false);
            await theme.InitializeThemeAsync(root);
            var gesture = new DesktopTestDrag(mouse, root);
            Move(450, 360);
            foreach (var x in new[] { root.ActualWidth - 4, root.ActualWidth - 42, 5d, 61d })
            {
                Move(x, 8);
                var panel = Assert.Single(overlay.Children.OfType<Grid>());
                var pill = Assert.IsType<Border>(Assert.Single(panel.Children));
                var hint = Assert.IsType<TextBlock>(pill.Child);
                var offset = ElementCompositionPreview.GetElementVisual(panel).Offset;
                Assert.InRange(offset.X, 0, overlay.ActualWidth - panel.ActualWidth);
                Assert.InRange(offset.Y, 0, overlay.ActualHeight - panel.ActualHeight);
                var left = hint.TransformToVisual(panel).TransformPoint(default).X + offset.X;
                Assert.True(x > root.ActualWidth / 2 ? left + hint.ActualWidth <= x - 36 : left >= x + 36,
                    $"提示文字 {left}..{left + hint.ActualWidth}，图标中心 {x}");
                Assert.True(hint.ActualWidth > 0 && hint.ActualHeight > 0);
            }

            void Move(double x, double y)
            {
                drag.HandleStandardDragOver(gesture.At(x, y));
                root.UpdateLayout();
            }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task ReducingMotionSettlesTheCurrentHintAndStopsItsAnimationImmediately()
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            bool enabled = true;
            var settings = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(settings, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            drag.HandleStandardDragOver(new DesktopTestDrag(mouse, root).At(20, 8));
            var panel = Assert.Single(overlay.Children.OfType<Grid>());
            var pill = Assert.IsType<Border>(Assert.Single(panel.Children));
            var surface = ElementCompositionPreview.GetElementVisual(pill);
            var label = ElementCompositionPreview.GetElementVisual(pill.Child);
            (float, float, float) State() => (surface.Scale.X, surface.Opacity, label.Opacity);
            Assert.NotEqual((1f, 1f, 1f), State());
            enabled = false;
            theme.RefreshSystemMotionPreference();
            Assert.Equal((1f, 1f, 1f), State());
            await NextFrameAsync();
            Assert.Equal((1f, 1f, 1f), State());
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task HintIsReusedBetweenZonesOnlyWithinTheSameDrag()
        => WithCardAsync(async (root, card, overlay, drag, mouse, fixture) =>
        {
            await using var theme = new ThemeService(new DesktopSettingsStore(fixture), null, () => false);
            await theme.InitializeThemeAsync(root);
            var gesture = new DesktopTestDrag(mouse, root);
            drag.HandleStandardDragOver(gesture.At(20));
            var panel = Assert.Single(overlay.Children.OfType<Grid>());
            var hint = Assert.IsType<TextBlock>(Assert.IsType<Border>(Assert.Single(panel.Children)).Child);
            Assert.Equal("释放以设为不感兴趣", hint.Text);

            drag.HandleStandardDragOver(gesture.At(root.ActualWidth / 2, root.ActualHeight / 2));
            Assert.Equal(Visibility.Collapsed, panel.Visibility);

            drag.HandleStandardDragOver(gesture.At(root.ActualWidth - 20));
            Assert.Same(panel, Assert.Single(overlay.Children.OfType<Grid>()));
            Assert.Equal(Visibility.Visible, panel.Visibility);
            Assert.Equal("释放以标记为追番", hint.Text);
            Assert.Equal(HorizontalAlignment.Right, hint.HorizontalAlignment);

            drag.CancelStandardDrag();
            Assert.Empty(overlay.Children);
            drag.HandleStandardDragOver(new DesktopTestDrag(mouse, root).At(15));
            Assert.NotSame(panel, Assert.Single(overlay.Children.OfType<Grid>()));
        });

    private static void StartDrag(AnimeCard card, DesktopTestMouse mouse)
    {
        mouse.MoveTo(card, 18, 20);
        mouse.Press();
        mouse.MoveTo(card, 115, 70);
    }

    private static Task WithCardAsync(Func<Grid, AnimeCard, Canvas, DragDropService, DesktopTestMouse, Fixture, Task> verify)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var drag = new DragDropService(new TrackingService(fixture.Factory),
                new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance);
            var overlay = new Canvas { Visibility = Visibility.Collapsed, AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            var card = new AnimeCard { Anime = Item(42), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var host = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { card, overlay } };
            root.Children.Add(host);
            await WaitForAsync(() => host.IsLoaded && overlay.IsLoaded && card.IsLoaded);
            root.UpdateLayout();
            using var lease = drag.AttachStandardDragHost(host, overlay, DragAction.PlanToWatch);
            try { await verify(host, card, overlay, drag, new DesktopTestMouse(root), fixture); }
            finally { drag.PrepareForWindowClose(); }
        });
}
