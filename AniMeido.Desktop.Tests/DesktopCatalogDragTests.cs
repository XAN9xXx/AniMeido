using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using VirtualKey = Windows.System.VirtualKey;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopCatalogDragTests
{
    [Theory]
    [InlineData("Paper", false)]
    [InlineData("Fluent11", true)]
    [InlineData("Fluent10", false)]
    public Task PosterKeepsItsGrabPointAndOnlyTheRealTargetOffersToMark(string style, bool dark)
        => WithCatalogAsync(style, dark, async scene =>
        {
            var card = scene.Card;
            var cover = Assert.IsType<Grid>(card.FindName("CoverHost"));
            await WaitForAsync(() => card.DisplayedCover != null);
            var input = scene.Input;
            scene.Begin(cover, .28, .68);
            try
            {
                await WaitForAsync(() => input.Visibility == Visibility.Visible && scene.Feedback.Children.Count > 0);
                var layer = scene.Feedback;
                Assert.False(layer.IsHitTestVisible);
                Assert.Empty(input.Children);
                var carried = Assert.Single(Descendants(layer).OfType<Image>());
                Assert.Same(card.DisplayedCover, carried.Source);
                await WaitForAsync(() => carried.ActualWidth > 0 && card.Opacity < 1);
                Assert.Contains(card.Anime!.Title, scene.Labels);
                Assert.Contains(scene.Labels, t => t.Contains("Esc"));
                Assert.Contains("不感兴趣", scene.Labels);
                Assert.Contains("追番", scene.Labels);
                Assert.DoesNotContain("补番", scene.Labels);
                Assert.DoesNotContain(scene.Labels, t => t.Contains("松开"));
                // 移动时指针和抓点同步走，只有倾角和边缘可滞后。
                await scene.MoveAsync(.6, .55);
                var grip = carried.TransformToVisual(layer).TransformPoint(new(.28 * carried.ActualWidth, .68 * carried.ActualHeight));
                Assert.InRange(Math.Abs(grip.X - layer.ActualWidth * .6), 0, 3);
                Assert.InRange(Math.Abs(grip.Y - layer.ActualHeight * .55), 0, 3);
                await scene.MoveAsync(.26, .17);
                Assert.DoesNotContain(scene.Labels, t => t.Contains("松开"));
                await scene.MoveAsync(.24, .17);
                Assert.Contains(scene.Labels, t => t.Contains("松开") && t.Contains("不感兴趣"));
                await scene.MoveAsync(.93, .06);
                Assert.Single(scene.Labels, t => t.Contains("松开") && t.Contains("追番"));
                Assert.DoesNotContain(scene.Labels, t => t.Contains("松开") && t.Contains("不感兴趣"));
                Assert.Null(await scene.Tracking.GetStatusAsync(card.Anime!.ID));
                scene.Mouse.Key(VirtualKey.Escape);
                Assert.Equal(Visibility.Collapsed, input.Visibility);
                Assert.NotEmpty(layer.Children);
                scene.Mouse.MoveTo(layer, 45, 48);
                await Task.Yield();
                Assert.Equal(Visibility.Collapsed, input.Visibility);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Feedback.Children.Count == 0);
            Assert.Equal(1, card.Opacity);
            Assert.Null(await scene.Tracking.GetStatusAsync(card.Anime!.ID));
        });

    [Fact]
    public Task DropAtFirstStopConfirmsOnlyTheConfiguredActionAndReleasesInput()
        => WithCatalogAsync("Paper", false, async scene =>
        {
            var card = scene.Card;
            var input = scene.Input;
            scene.Begin(card, .5, .36, .51, .19);
            try
            {
                await WaitForAsync(() => input.Visibility == Visibility.Visible && scene.Feedback.Children.Count > 0);
                Assert.Contains(scene.Labels, t => t.Contains("松开") && t.Contains("关注"));
                Assert.DoesNotContain(scene.Labels, t => t.Contains("追番"));
                Assert.DoesNotContain(scene.Labels, t => t.Contains("Esc"));
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => input.Visibility == Visibility.Collapsed);
            Assert.Empty(input.Children);
            await WaitForAsync(() => scene.Labels.Contains("已关注"));
            Assert.Equal(AnimeTrackingStatus.Following, await scene.Tracking.GetStatusAsync(card.Anime!.ID));
            await WaitForAsync(() => scene.Feedback.Children.Count == 0);
            Assert.Equal(1, card.Opacity);
            Assert.Equal(AnimeTrackingStatus.Following, Assert.Single(Assert.IsType<PastSeasonPage>(scene.Page).ViewModel.Entries).Status);
            Assert.Equal(AnimeTrackingStatus.Following, Assert.Single(Descendants(scene.Page).OfType<AnimeCard>()).TrackingStatus);
        }, [new() { Id = "middle", Action = DragAction.Following, XPercent = .40, YPercent = .1, WidthPercent = .22, HeightPercent = .2 }]);

    [Theory]
    [InlineData("Catalog", false)]
    [InlineData("Catalog", true)]
    [InlineData("Calendar", false)]
    [InlineData("Search", false)]
    [InlineData("Person", false)]
    [InlineData("Tag", false)]
    public Task MarkingInPlaceKeepsTheOriginalDecodedCoverOnScreen(string surface, bool detailed)
        => WithCatalogAsync("Paper", false, async scene =>
        {
            var card = scene.Card;
            var id = card.Anime!.ID;
            var image = Assert.IsType<Image>(card.FindName("CoverImage"));
            await WaitForAsync(() => ManagedImageLoader.DisplayedCoverId(image) == id);
            var decoded = image.Source;
            var detached = false;
            var replaced = false;
            void OnUnloaded(object sender, RoutedEventArgs args) => detached = true;
            card.Unloaded += OnUnloaded;
            var token = image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => replaced = true);
            try
            {
                scene.Begin(card, .42, .36, .83, .14);
                try { await WaitForAsync(() => card.Opacity < .39 && scene.Labels.Contains("松开关注")); }
                finally { scene.Mouse.Release(); }
                await WaitForAsync(() => scene.Feedback.Children.Count == 0);
                Assert.Equal(AnimeTrackingStatus.Following, await scene.Tracking.GetStatusAsync(id));
                if (scene.Page is PastSeasonPage or CurrentSeasonPage or GlobalSearchPage)
                    await WaitForAsync(() => Descendants(scene.Page).OfType<AnimeCard>()
                        .Any(c => c.Anime?.ID == id && c.TrackingStatus == AnimeTrackingStatus.Following));
                Assert.False(detached, "只更新标记，不应卸载原卡片。");
                Assert.False(replaced, "只更新标记，不应重新解码封面。");
                Assert.Same(card, Assert.Single(Descendants(scene.Page).OfType<AnimeCard>(), c => c.Anime?.ID == id));
                Assert.Same(decoded, card.DisplayedCover);
                Assert.Equal(1, card.Opacity);
            }
            finally
            {
                image.UnregisterPropertyChangedCallback(Image.SourceProperty, token);
                card.Unloaded -= OnUnloaded;
            }
        }, [new() { Action = DragAction.Following, XPercent = .72, WidthPercent = .24 }], detailed, surface);

    [Theory]
    [InlineData("Paper", .03, .63)]
    [InlineData("Fluent11", .78, .23)]
    [InlineData("Fluent10", .52, .46)]
    public Task PickupContinuesTheHeldPoseAndReturnsToTheUnpressedCover(string style, double x, double y)
        => WithCatalogAsync(style, false, async scene =>
        {
            var card = scene.Card;
            var layer = scene.Feedback;
            var cover = Assert.IsType<Grid>(card.FindName("CoverHost"));
            var surface = Assert.IsType<Border>(card.FindName("CardSurface"));
            await WaitForAsync(() => card.DisplayedCover != null);
            var rest = PaperCardPose.Bounds(cover, layer);
            Windows.Foundation.Rect? pickup = null;
            void Observe(UIElement sender, DragStartingEventArgs args) => pickup = PaperCardPose.Bounds(cover, layer);
            card.DragStarting += Observe;
            scene.Mouse.MoveTo(cover, x * rest.Width, y * rest.Height);
            scene.Mouse.Press();
            try
            {
                await WaitForAsync(() => surface.RenderTransform is ScaleTransform { ScaleX: < .99 });
                await Task.Delay(75);
                var held = PaperCardPose.Bounds(cover, layer);
                scene.Mouse.MoveTo(card, x * rest.Width + 16, y * rest.Height - 6);
                await WaitForAsync(() => pickup != null);
                Assert.InRange(Math.Abs(pickup!.Value.Width - held.Width), 0, .12);
                Assert.InRange(Math.Abs(pickup.Value.Y - held.Y), 0, .12);
                await WaitForAsync(() => surface.RenderTransform == null && card.Opacity < .39);
                Assert.Equal(rest, PaperCardPose.Bounds(cover, layer));
                var carried = Assert.Single(Descendants(layer).OfType<Image>());
                await scene.MoveAsync(.62, .51);
                var grip = carried.TransformToVisual(layer).TransformPoint(new(x * carried.ActualWidth, y * carried.ActualHeight));
                Assert.InRange(Math.Abs(grip.X - layer.ActualWidth * .62), 0, 3);
                Assert.InRange(Math.Abs(grip.Y - layer.ActualHeight * .51), 0, 3);
                scene.Mouse.Key(VirtualKey.Escape);
            }
            finally
            {
                card.DragStarting -= Observe;
                scene.Mouse.Release();
            }
            await WaitForAsync(() => layer.Children.Count == 0);
            Assert.Equal(rest, PaperCardPose.Bounds(cover, layer));
            Assert.Equal(1, card.Opacity);
            Assert.Null(await scene.Tracking.GetStatusAsync(card.Anime!.ID));
        });

    [Fact]
    public Task LiftAndReturnNeverBlendTwoMisalignedCovers()
        => WithCatalogAsync("Paper", false, async scene =>
        {
            var layer = scene.Feedback;
            var card = scene.Card;
            await WaitForAsync(() => card.DisplayedCover != null);
            var (cover, grip, _) = card.DragOrigin(layer);
            var feedback = new CatalogDragFeedback(layer, scene.Page, _ => Task.CompletedTask, [card]);
            var carry = new CatalogDragPreview(feedback, card, [], () => { });
            var poster = Assert.Single(layer.Children.OfType<Grid>());
            var worstOffset = 0d;
            void Observe(object? sender, object args)
            {
                if (poster.Opacity is <= .02 or >= .98 || !poster.IsLoaded) return;
                var bounds = PaperCardPose.Bounds(poster, layer);
                var dx = Math.Max(Math.Abs(cover.Left - bounds.Left), Math.Abs(cover.Right - bounds.Right));
                var dy = Math.Max(Math.Abs(cover.Top - bounds.Top), Math.Abs(cover.Bottom - bounds.Bottom));
                worstOffset = Math.Max(worstOffset, Math.Max(dx, dy));
            }
            try
            {
                carry.Move(new(grip.X + 12, grip.Y - 6), null);
                var firstOpacity = poster.Opacity;
                carry.Move(new(layer.ActualWidth * .93, layer.ActualHeight * .18), null);
                await WaitForAsync(() => card.Opacity < .39 && poster.ActualWidth > 0);
                CompositionTarget.Rendering += Observe;
                carry.Finish(false);
                await WaitForAsync(() => layer.Children.Count == 0);
                Assert.InRange(worstOffset, 0, 1);
                Assert.Equal(1, firstOpacity);
            }
            finally
            {
                CompositionTarget.Rendering -= Observe;
                carry.Stop();
            }
        });

    [Theory]
    [InlineData("Paper", false)]
    [InlineData("Fluent11", true)]
    [InlineData("Fluent10", false)]
    public Task ReturnedCoverDoesNotFlashBetweenLandingAndHandoff(string style, bool escape)
        => WithCatalogAsync(style, false, async scene =>
        {
            var card = scene.Card;
            var cover = Assert.IsType<Image>(card.FindName("CoverImage"));
            var id = card.Anime!.ID;
            await WaitForAsync(() => ManagedImageLoader.DisplayedCoverId(cover) == id
                && cover is { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0, Source: BitmapSource { PixelWidth: > 0 } });
            // 解码尺寸可能比首帧早到。只在按下前等封面本身画出来，页面中心点和归位后的颜色仍独立取样。
            await DesktopManagedImageLifetimeTests.CachedImage.WaitForBlueAreaAsync(
                cover, (int)(cover.ActualWidth * cover.ActualHeight / 2), style);
            var center = cover.TransformToVisual(scene.Page).TransformPoint(new(cover.ActualWidth / 2, cover.ActualHeight / 2));
            // 夹具封面是纯深蓝。归位后若有浅色底板从两张相同的图之间透出，红通道会短暂抬高。
            async Task<int> ReadRedAsync()
            {
                using var frame = new RenderTargetBitmap();
                await frame.RenderAsync(scene.Page, 240, 180);
                var data = (await frame.GetPixelsAsync()).ToArray();
                var x = (int)(center.X * frame.PixelWidth / scene.Page.ActualWidth);
                var y = (int)(center.Y * frame.PixelHeight / scene.Page.ActualHeight);
                return data[(y * frame.PixelWidth + x) * 4 + 2];
            }

            var original = await ReadRedAsync();
            Assert.InRange(original, 0, 8);
            scene.Begin(card, .46, .4, .62, .51);
            try
            {
                await WaitForAsync(() => card.Opacity < .39);
                if (escape) scene.Mouse.Key(VirtualKey.Escape);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => card.Opacity >= .995);
            var samples = new List<int>();
            for (var i = 0; i < 20; ++i)
            {
                samples.Add(await ReadRedAsync());
                if (scene.Feedback.Children.Count == 0) break;
                await Task.Delay(4);
            }
            Assert.Empty(scene.Feedback.Children);
            Assert.True(samples.Max() <= original + 6, $"归位后红通道：{string.Join(", ", samples)}");
            Assert.Null(await scene.Tracking.GetStatusAsync(card.Anime!.ID));
        });

    [Theory]
    [InlineData("Paper", 5)]
    [InlineData("Fluent11", 2.5)]
    [InlineData("Fluent10", 0)]
    public Task DirectionChangesKeepTheGripAndDoNotDependOnTheNumberOfPointerEvents(string style, double limit)
        => WithCatalogAsync(style, false, async scene =>
        {
            var feedback = new CatalogDragFeedback(scene.Feedback, scene.Page, _ => Task.CompletedTask, [scene.Card]);
            var carry = new CatalogDragPreview(feedback, scene.Card, [], () => { });
            try
            {
                var start = new Windows.Foundation.Point(345, 358);
                var right = new Windows.Foundation.Point(405, 358);
                carry.Move(start, null);
                await WaitForAsync(() => scene.Card.Opacity < .39);
                var poster = Assert.Single(scene.Feedback.Children.OfType<Grid>());
                var pose = Assert.IsType<CompositeTransform>(poster.RenderTransform);
                var x = pose.TranslateX;
                // 两次指针事件在同一帧里折返，没有净位移，海报不应向另一侧甩动。
                carry.Move(right, null);
                carry.Move(start, null);
                Assert.Equal(x, pose.TranslateX);
                Assert.Equal(0, pose.Rotation);
                for (var i = 1; i <= 10; ++i) carry.Move(new(start.X + i * 6, start.Y), null);
                Assert.Equal(x + 60, pose.TranslateX, 3);
                if (limit == 0)
                {
                    await Task.Delay(90);
                    Assert.Equal(0, pose.Rotation);
                    return;
                }
                await WaitForAsync(() => pose.Rotation > .2);
                Assert.InRange(pose.Rotation, .2, limit);
                var before = pose.Rotation;
                carry.Move(new(255, 358), null);
                Assert.Equal(x - 90, pose.TranslateX, 3);
                Assert.Equal(before, pose.Rotation);
                await WaitForAsync(() => pose.Rotation < -.2);
                Assert.InRange(pose.Rotation, -limit, -.2);
                await WaitForAsync(() => pose.Rotation == 0);
            }
            finally { carry.Stop(); }
        });

    [Fact]
    public Task ReducedMotionKeepsDirectFeedbackAndDroppingOutsideNeverCommits()
        => WithCatalogAsync("Fluent11", false, async scene =>
        {
            var card = scene.Card;
            var input = scene.Input;
            scene.Begin(card, .48, .31);
            try
            {
                await WaitForAsync(() => input.Visibility == Visibility.Visible && scene.Feedback.Children.Count > 0);
                await scene.MoveAsync(.16, .12);
                scene.ReduceMotion();
                Assert.Contains(scene.Labels, t => t.Contains("松开") && t.Contains("不感兴趣"));
                await scene.MoveAsync(.91, .14);
                Assert.Contains(scene.Labels, t => t.Contains("松开") && t.Contains("追番"));
                await scene.MoveAsync(.53, .58);
                Assert.DoesNotContain(scene.Labels, t => t.Contains("松开"));
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => input.Visibility == Visibility.Collapsed);
            Assert.Empty(scene.Feedback.Children);
            Assert.Equal(1, card.Opacity);
            Assert.Null(await scene.Tracking.GetStatusAsync(card.Anime!.ID));
        });

    [Fact]
    public Task RecyclingTheSourceStopsTheCarryBeforeItCanMarkAnotherCard()
        => WithCatalogAsync("Paper", true, async scene =>
        {
            var oldId = scene.Card.Anime!.ID;
            var replacement = Item(oldId + 1);
            scene.Begin(scene.Card, .36, .48, .13, .14);
            try
            {
                await WaitForAsync(() => scene.Card.Opacity < 1 && scene.Labels.Any(t => t.Contains("松开")));
                scene.Card.Anime = replacement;
                Assert.Equal(Visibility.Collapsed, scene.Input.Visibility);
                Assert.Empty(scene.Feedback.Children);
                Assert.Equal(1, scene.Card.Opacity);
                scene.Mouse.MoveTo(scene.Feedback, 52, 51);
                await Task.Yield();
                Assert.Equal(Visibility.Collapsed, scene.Input.Visibility);
            }
            finally { scene.Mouse.Release(); }
            Assert.Null(await scene.Tracking.GetStatusAsync(oldId));
            Assert.Null(await scene.Tracking.GetStatusAsync(replacement.ID));
        });

    [Fact]
    public Task FailedMarkReturnsDetailedCardAndNeverReportsSuccess()
        => WithCatalogAsync("Fluent11", true, async scene =>
        {
            var card = scene.Card;
            Assert.Equal(AnimeCardDisplayMode.Detailed, card.DisplayMode);
            using (var database = await scene.Fixture.Factory.OpenAsync())
            using (var reject = database.CreateCommand())
            {
                reject.CommandText = "CREATE TRIGGER reject_mark BEFORE INSERT ON tracking BEGIN SELECT RAISE(ABORT, 'fixture save rejected'); END";
                await reject.ExecuteNonQueryAsync();
            }
            scene.Begin(card, .46, .37, .88, .14);
            try { await WaitForAsync(() => scene.Labels.Any(t => t.Contains("松开"))); }
            finally { scene.Mouse.Release(); }
            ContentDialog? failure = null;
            await WaitForAsync(() => (failure = VisualTreeHelper.GetOpenPopupsForXamlRoot(scene.Page.XamlRoot)
                .Select(p => p.Child).OfType<ContentDialog>().SingleOrDefault()) is { IsLoaded: true });
            try
            {
                Assert.Equal("拖放未完成", failure!.Title);
                Assert.Equal(Visibility.Collapsed, scene.Input.Visibility);
                Assert.DoesNotContain("已追番", scene.Labels);
                await WaitForAsync(() => scene.Feedback.Children.Count == 0);
                Assert.Equal(1, card.Opacity);
            }
            finally { failure!.Hide(); }
            Assert.Null(await scene.Tracking.GetStatusAsync(card.Anime!.ID));
        }, detailed: true);

    [Fact]
    public Task DraggingFadesOnlyCoverBadgesClippedByTheDropSurface()
        => WithCatalogAsync("Paper", false, async scene =>
        {
            scene.Card.TrackingStatus = AnimeTrackingStatus.Watching;
            var status = Assert.IsType<Border>(scene.Card.FindName("StatusBadge"));
            var score = Assert.IsType<Border>(scene.Card.FindName("ScoreBadge"));
            await WaitForAsync(() => status.ActualWidth > 0 && score.ActualWidth > 0);
            status.Opacity = .75;
            scene.Begin(scene.Card, .45, .38);
            try
            {
                await WaitForAsync(() => scene.Card.Opacity < .4);
                Assert.InRange(status.Opacity, 0, .03);
                Assert.Equal(1, score.Opacity);
                scene.Mouse.Key(VirtualKey.Escape);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Feedback.Children.Count == 0);
            Assert.Equal(.75, status.Opacity);
            Assert.Equal(1, score.Opacity);
        }, [new() { Action = DragAction.NotInterested, WidthPercent = .26, HeightPercent = .37 }]);

    [Fact]
    public Task OverlappingZonesShowTheActualWinnerAboveTheOtherAction()
        => WithCatalogAsync("Paper", false, async scene =>
        {
            var layer = scene.Feedback;
            void AssertFront(string id, string action)
            {
                var pockets = layer.Children.OfType<CatalogDropPocket>().ToArray();
                var front = Assert.Single(pockets, p => p.Target.Id == id);
                var behind = Assert.Single(pockets, p => p != front);
                Assert.True(Canvas.GetZIndex(front) > Canvas.GetZIndex(behind));
                Assert.Single(scene.Labels, t => t.Contains("松开") && t.Contains(action));
            }
            scene.Begin(scene.Card, .4, .32, .54, .22);
            try
            {
                await WaitForAsync(() => scene.Labels.Any(t => t.Contains("松开")));
                AssertFront("one", "关注");
                await scene.MoveAsync(.7, .22);
                AssertFront("two", "屏蔽");
                await scene.MoveAsync(.54, .22);
                AssertFront("one", "关注");
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => layer.Children.Count == 0);
            Assert.Equal(AnimeTrackingStatus.Following, await scene.Tracking.GetStatusAsync(scene.Card.Anime!.ID));
        }, [
            new() { Id = "one", Action = DragAction.Following, XPercent = .3, YPercent = .08, WidthPercent = .3, HeightPercent = .25 },
            new() { Id = "two", Action = DragAction.Blocked, XPercent = .47, YPercent = .1, WidthPercent = .3, HeightPercent = .25 },
        ]);

    [Fact]
    public Task MinimumSizeZoneKeepsTheHintLegibleWithoutExpandingItsHitArea()
        => WithCatalogAsync("Fluent10", true, async scene =>
        {
            var layer = scene.Feedback;
            Border Caption(string phrase) => Descendants(layer).OfType<Border>()
                .Single(b => b.Child is StackPanel panel && panel.Children.OfType<TextBlock>().Any(t => t.Text == phrase));
            scene.Begin(scene.Card, .43, .3);
            try
            {
                await WaitForAsync(() => scene.Labels.Contains("不感兴趣"));
                Assert.True(Caption("不感兴趣").DesiredSize.Width <= .08 * layer.ActualWidth);
                await scene.MoveAsync(.13, .1);
                Assert.DoesNotContain(scene.Labels, t => t.Contains("松开"));
                await scene.MoveAsync(.085, .1);
                var hint = Caption("松开设为不感兴趣");
                Assert.NotNull(hint.Background);
                await scene.MoveAsync(.15, .1);
                Assert.DoesNotContain(scene.Labels, t => t.Contains("松开"));
                await scene.MoveAsync(.085, .1);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Labels.Contains("已设为不感兴趣"));
            Assert.NotNull(Caption("已设为不感兴趣").Background);
            await WaitForAsync(() => layer.Children.Count == 0);
            Assert.Equal(AnimeTrackingStatus.NotInterested, await scene.Tracking.GetStatusAsync(scene.Card.Anime!.ID));
        }, [new() { Action = DragAction.NotInterested, XPercent = .04, YPercent = .06, WidthPercent = .08, HeightPercent = .08 }]);

    [Fact]
    public Task ConfirmationIsLocalToTheDropAndNotTheMiddleOfTheZone()
        => WithCatalogAsync("Paper", false, async scene =>
        {
            scene.Begin(scene.Card, .42, .36, .94, .18);
            try { await WaitForAsync(() => scene.Labels.Contains("松开追番")); }
            finally { scene.Mouse.Release(); }
            var layer = scene.Feedback;
            bool ConfirmedNearPointer()
            {
                var text = Descendants(layer).OfType<TextBlock>().SingleOrDefault(t => t.Text == "已追番");
                if (text is not { ActualWidth: > 0 }) return false;
                var center = text.TransformToVisual(layer).TransformPoint(new(text.ActualWidth / 2, text.ActualHeight / 2));
                // 松手处上方留出系统指针的位置，不能把字画在箭头底下。
                var clearance = .18 * layer.ActualHeight - center.Y - text.ActualHeight / 2;
                return Math.Abs(center.X - .94 * layer.ActualWidth) < 24 && clearance is > 3 and < 22;
            }
            await WaitForAsync(() => ConfirmedNearPointer() || layer.Children.Count == 0);
            Assert.True(ConfirmedNearPointer());
            Assert.Equal(Visibility.Collapsed, scene.Input.Visibility);
            await WaitForAsync(() => layer.Children.Count == 0);
        });

    [Fact]
    public Task PendingSaveCannotConfirmEarlyOrDismissTheNextGesture()
        => WithCatalogAsync("Fluent11", false, async scene =>
        {
            using var database = await scene.Fixture.Factory.OpenAsync();
            try
            {
                using (database.BeginTransaction())
                {
                    scene.Begin(scene.Card, .42, .36, .89, .16);
                    try { await WaitForAsync(() => scene.Labels.Contains("松开追番")); }
                    finally { scene.Mouse.Release(); }
                    await WaitForAsync(() => scene.Labels.Contains("正在保存…") && scene.Card.Opacity == 1);
                    Assert.DoesNotContain(scene.Labels, t => t.Contains("Esc") || t.Contains("松开"));
                    Assert.Equal(Visibility.Collapsed, scene.Input.Visibility);
                    Assert.DoesNotContain("已追番", scene.Labels);
                    scene.Begin(scene.Card, .42, .36, .13, .11);
                    await WaitForAsync(() => scene.Labels.Any(t => t.Contains("松开") && t.Contains("不感兴趣")));
                }
                await WaitForAsync(() => Assert.IsType<PastSeasonPage>(scene.Page).ViewModel.Entries.Single().Status == AnimeTrackingStatus.Watching);
                // 等先前的集合变化有机会更新虚拟列表，不能只检查数据模型。
                var layout = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Assert.True(scene.Page.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => layout.TrySetResult()));
                await layout.Task.WaitAsync(TimeSpan.FromSeconds(2));
                Assert.True(scene.Card.IsLoaded);
                Assert.Contains(scene.Labels, t => t.Contains("松开") && t.Contains("不感兴趣"));
                Assert.Equal(Visibility.Visible, scene.Input.Visibility);
                scene.Mouse.Key(VirtualKey.Escape);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Feedback.Children.Count == 0);
            Assert.Equal(AnimeTrackingStatus.Watching, await scene.Tracking.GetStatusAsync(scene.Card.Anime!.ID));
            await WaitForAsync(() => Descendants(scene.Page).OfType<AnimeCard>().Any(c => c.TrackingStatus == AnimeTrackingStatus.Watching));
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FirstPickupCannotUseStaleZonesWhileThePageReadsSettings(bool releaseEarly)
        => WithCatalogAsync("Fluent11", false, async scene =>
        {
            await new PersonalFeatureStateStore(scene.Fixture.Factory).SaveDragZoneConfigAsync(
                [new() { Action = DragAction.Following, XPercent = .75 }]);
            using var connection = await scene.Fixture.Factory.OpenAsync();
            var released = false;
            try
            {
                Task read;
                using (var transaction = connection.BeginTransaction())
                {
                    using var edit = connection.CreateCommand();
                    edit.Transaction = transaction;
                    edit.CommandText = "UPDATE config SET Value=Value WHERE Key='drag_zones'";
                    Assert.Equal(1, await edit.ExecuteNonQueryAsync());
                    read = scene.Drag.ReloadConfigAsync();
                    scene.Begin(scene.Card, .5, .3, .86, .14);
                    await WaitForAsync(() => scene.Input.Visibility == Visibility.Visible);
                    // 给首个 DragOver 留出时间。即便制图已完成，也不能使用旧区域标记。
                    await Task.Delay(100);
                    Assert.False(read.IsCompleted);
                    if (releaseEarly)
                    {
                        scene.Mouse.Release();
                        released = true;
                    }
                    Assert.Empty(scene.Feedback.Children);
                }
                await read;
                if (!releaseEarly)
                {
                    await WaitForAsync(() => scene.Labels.Contains("松开关注"));
                    Assert.DoesNotContain(scene.Labels, text => text.Contains("追番"));
                }
            }
            finally { if (!released) scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Input.Visibility == Visibility.Collapsed && scene.Feedback.Children.Count == 0);
            var status = await scene.Tracking.GetStatusAsync(scene.Card.Anime!.ID);
            if (releaseEarly) Assert.Null(status);
            else Assert.Equal(AnimeTrackingStatus.Following, status);
        }, surface: "Search");

    [Fact]
    public Task ReleaseDuringPickupDoesNotLeaveAnInvisibleInputShield()
        => WithCatalogAsync("Fluent10", false, async scene =>
        {
            scene.Begin(scene.Card, .52, .38);
            scene.Mouse.Release();
            await WaitForAsync(() => scene.Input.Visibility == Visibility.Collapsed && scene.Feedback.Children.Count == 0);
            Assert.Equal(1, scene.Card.Opacity);
            Assert.Null(await scene.Tracking.GetStatusAsync(scene.Card.Anime!.ID));
        });

    [Fact]
    public Task CalendarPickupClearsTheActionTrayAndRestoresTheScoreOnCancel()
        => WithCatalogAsync("Paper", false, async scene =>
        {
            var card = scene.Card;
            var tray = (Grid)card.FindName("QuickActions");
            var score = (Border)card.FindName("ScoreBadge");
            scene.Mouse.MoveTo(card, 12, 62);
            await WaitForAsync(() => tray.IsHitTestVisible);
            scene.Begin(card, .28, .21, .51, .18);
            try
            {
                await WaitForAsync(() => scene.Labels.Any(t => t.Contains("松开")));
                Assert.False(tray.IsHitTestVisible);
                Assert.Equal(Visibility.Collapsed, tray.Visibility);
                Assert.Null(((Border)card.FindName("CardSurface")).RenderTransform);
                scene.Mouse.Key(VirtualKey.Escape);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Feedback.Children.Count == 0);
            Assert.Equal(Visibility.Visible, score.Visibility);
            Assert.Equal(1, score.Opacity);
            Assert.Null(await scene.Tracking.GetStatusAsync(card.Anime!.ID));
            scene.Mouse.MoveTo(card, 16, 46);
            await WaitForAsync(() => tray.IsHitTestVisible);
        }, [new() { Action = DragAction.Following, XPercent = .39, WidthPercent = .22 }], surface: "Calendar");

    [Theory]
    [InlineData("Calendar", "Paper", false)]
    [InlineData("Search", "Fluent11", true)]
    [InlineData("Person", "Fluent10", false)]
    [InlineData("Tag", "Paper", true)]
    public Task OtherCatalogsCarryThePosterAndOnlyConfirmTheConfiguredDrop(string surface, string style, bool dark)
        => WithCatalogAsync(style, dark, async scene =>
        {
            var card = scene.Card;
            var id = card.Anime!.ID;
            await WaitForAsync(() => card.DisplayedCover != null);
            var layer = scene.Feedback;
            Assert.False(layer.IsHitTestVisible);
            scene.Begin(card, .32, .34, .12, .12);
            try
            {
                await WaitForAsync(() => card.Opacity < 1);
                Assert.Empty(scene.Input.Children);
                Assert.Same(card.DisplayedCover, Assert.Single(Descendants(layer).OfType<Image>()).Source);
                Assert.DoesNotContain(scene.Labels, text => text.Contains("松开") || text.Contains("补番"));
                await scene.MoveAsync(.83, .14);
                Assert.Contains("松开关注", scene.Labels);
                scene.Mouse.Key(VirtualKey.Escape);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => layer.Children.Count == 0);
            Assert.Equal(1, card.Opacity);
            Assert.Null(await scene.Tracking.GetStatusAsync(id));

            scene.Begin(card, .52, .28, .83, .14);
            try { await WaitForAsync(() => scene.Labels.Contains("松开关注")); }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Labels.Contains("已关注"));
            Assert.Equal(Visibility.Collapsed, scene.Input.Visibility);
            Assert.Equal(AnimeTrackingStatus.Following, await scene.Tracking.GetStatusAsync(id));
            await WaitForAsync(() => layer.Children.Count == 0);
            if (scene.Page is CurrentSeasonPage or GlobalSearchPage)
                await WaitForAsync(() => Descendants(scene.Page).OfType<AnimeCard>()
                    .Any(c => c.Anime?.ID == id && c.TrackingStatus == AnimeTrackingStatus.Following));
        }, [
            new() { Action = DragAction.PlanToWatch },
            new() { Action = DragAction.Following, XPercent = .72, WidthPercent = .24 }
        ], surface: surface);

    [Theory]
    [InlineData("Person")]
    [InlineData("Tag")]
    public Task BlockingFromACreditOrTagListRemovesTheWorkWithoutReopeningThePage(string surface)
        => WithCatalogAsync("Fluent11", false, async scene =>
        {
            var id = scene.Card.Anime!.ID;
            scene.Begin(scene.Card, .36, .32, .85, .12);
            try { await WaitForAsync(() => scene.Labels.Any(text => text.Contains("松开") && text.Contains("屏蔽"))); }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Feedback.Children.Count == 0 && scene.Input.Visibility == Visibility.Collapsed);
            Assert.Equal(AnimeTrackingStatus.Blocked, await scene.Tracking.GetStatusAsync(id));
            if (scene.Page is PersonSearchResultPage person)
            {
                // ItemsRepeater 把旧行留在可视树外的回收池中。检查实际行和显示区域，而不是数模板。
                var rows = (ItemsRepeater)person.FindName("ResultRows");
                await WaitForAsync(() => person.ViewModel.Results.Count == 0 && rows.TryGetElement(0) == null);
                if (scene.Card.IsLoaded)
                {
                    var point = scene.Card.TransformToVisual(person).TransformPoint(default);
                    Assert.True(point.X + scene.Card.ActualWidth <= 0 || point.Y + scene.Card.ActualHeight <= 0);
                }
            }
            else
            {
                var tag = Assert.IsType<TagSearchResultPage>(scene.Page);
                var grid = (GridView)tag.FindName("ResultGrid");
                await WaitForAsync(() => tag.ViewModel.Items.Count == 0 && grid.ContainerFromIndex(0) == null);
            }
        }, [new() { Action = DragAction.Blocked, XPercent = .75 }], surface: surface);

    [Theory]
    [InlineData("Calendar", false)]
    [InlineData("Search", false)]
    [InlineData("Tag", false)]
    [InlineData("Tag", true)]
    public Task OnlyOverlappingFilterGroupsFadeAndReturnWithoutMovingTheList(string surface, bool below)
        => WithCatalogAsync("Paper", false, async scene =>
        {
            if (scene.Page is GlobalSearchPage or TagSearchResultPage)
            {
                var host = (FrameworkElement)scene.Page.FindName(surface == "Search" ? "SearchResultsLayout" : "ResultGrid");
                await WaitForAsync(() => host.ReadLocalValue(UIElement.RenderTransformProperty) == DependencyProperty.UnsetValue);
            }
            var control = scene.Page switch
            {
                CurrentSeasonPage day => Descendants(day).OfType<ItemsRepeater>()
                    .Single(panel => ReferenceEquals(panel.ItemsSource, day.ViewModel.Days)),
                GlobalSearchPage search => (FrameworkElement)search.FindName("SortComboBox"),
                _ => (FrameworkElement)scene.Page.FindName("TagFilterPanel")
            };
            await WaitForAsync(() => control.ActualWidth > 0 && control.IsLoaded);
            // 被遮挡的整行一起退场，不能只把下拉按钮的外壳藏起来。
            static double Opacity(DependencyObject? item) => item is UIElement element
                ? element.Opacity * Opacity(VisualTreeHelper.GetParent(element)) : 1;
            await WaitForAsync(() => Opacity(control) > .99);
            var layer = scene.Feedback;
            var start = scene.Card.TransformToVisual(layer).TransformPoint(default);
            scene.Begin(scene.Card, .42, .32);
            try
            {
                await WaitForAsync(() => scene.Card.Opacity < .39);
                if (below) Assert.Equal(1, Opacity(control), 2);
                else Assert.InRange(Opacity(control), 0, .03);
                Assert.Equal(start, scene.Card.TransformToVisual(layer).TransformPoint(default));
                scene.Mouse.Key(VirtualKey.Escape);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => layer.Children.Count == 0);
            Assert.Equal(1, Opacity(control), 2);
        }, [new()
        {
            Action = DragAction.Watching, XPercent = surface == "Search" ? .74 : 0, WidthPercent = .26,
            YPercent = below ? .84 : 0, HeightPercent = below ? .14 : .46
        }], surface: surface);

    [Fact]
    public Task DraggingAnotherPosterWhileActionsCloseHidesBothBadgesUntilTheDragReturns()
        => WithCatalogAsync("Paper", false, async scene =>
        {
            var other = Assert.Single(Descendants(scene.Page).OfType<AnimeCard>(),
                card => card != scene.Card && card.ActualWidth > 0 && card.Anime != null);
            other.ShowNotYetAiredBadge = true;
            var score = (Border)other.FindName("ScoreBadge");
            var upcoming = (Border)other.FindName("NotYetAiredBadge");
            scene.Mouse.MoveTo(other, 12, 62);
            var actions = (Grid)other.FindName("QuickActions");
            await WaitForAsync(() => actions.IsHitTestVisible);

            // 邻卡刚让出操作条，角标还没完全显现就被新落区盖住。
            scene.Mouse.MoveTo(scene.Card, 12, 62);
            scene.Page.UpdateLayout();
            Assert.Equal(Visibility.Visible, score.Visibility);
            Assert.Equal(0, score.Opacity);
            // 固定在退场首帧接管。真实拖放开始还需读取落区，首轮读取有时比整段动画还长。
            var overlay = scene.Feedback;
            var target = new DragTarget("area", DragAction.Following, new(0, 0, overlay.ActualWidth, overlay.ActualHeight));
            var preview = new CatalogDragPreview(new(overlay, scene.Page, _ => Task.CompletedTask, [scene.Card, other]),
                scene.Card, [target], () => { });
            var peak = 0d;
            void Sample(object? sender, object args) => peak = Math.Max(peak, Math.Max(score.Opacity, upcoming.Opacity));
            try
            {
                preview.Move(new(100, 60), target);
                CompositionTarget.Rendering += Sample;
                await WaitForAsync(() => scene.Card.Opacity < .39 && actions.Visibility == Visibility.Collapsed);
                CompositionTarget.Rendering -= Sample;
                Assert.InRange(peak, 0, .001);
                preview.Finish(saved: false);
                await WaitForAsync(() => overlay.Children.Count == 0);
                Assert.Equal(1, score.Opacity);
                Assert.Equal(1, upcoming.Opacity);
            }
            finally
            {
                CompositionTarget.Rendering -= Sample;
                preview.Stop();
            }
        }, surface: "Calendar", adjacent: true);

    [Theory]
    [InlineData("Calendar")]
    [InlineData("Search")]
    public Task EarlierListSaveDoesNotUnmountTheNewPickup(string surface)
        => WithCatalogAsync("Fluent11", false, async scene =>
        {
            var card = scene.Card;
            var id = card.Anime!.ID;
            using var database = await scene.Fixture.Factory.OpenAsync();
            try
            {
                using (database.BeginTransaction())
                {
                    scene.Begin(card, .42, .36, .89, .16);
                    try { await WaitForAsync(() => scene.Labels.Contains("松开追番")); }
                    finally { scene.Mouse.Release(); }
                    await WaitForAsync(() => scene.Labels.Contains("正在保存…"));
                    scene.Begin(card, .42, .36, .13, .11);
                    await WaitForAsync(() => scene.Labels.Contains("松开设为不感兴趣"));
                }
                // 等刷新请求进入当前手势的队列，不能只在保存任务恢复前检查一次。
                await WaitForAsync(() => scene.Drag.HasDeferredRefresh || !card.IsLoaded);
                Assert.Equal(AnimeTrackingStatus.Watching, await scene.Tracking.GetStatusAsync(id));
                Assert.True(card.IsLoaded);
                Assert.Contains("松开设为不感兴趣", scene.Labels);
                Assert.Equal(Visibility.Visible, scene.Input.Visibility);
                scene.Mouse.Key(VirtualKey.Escape);
            }
            finally { scene.Mouse.Release(); }
            await WaitForAsync(() => scene.Feedback.Children.Count == 0);
            Assert.Equal(AnimeTrackingStatus.Watching, await scene.Tracking.GetStatusAsync(id));
            await WaitForAsync(() => Descendants(scene.Page).OfType<AnimeCard>()
                .Any(c => c.Anime?.ID == id && c.TrackingStatus == AnimeTrackingStatus.Watching));
        }, surface: surface);

    private sealed record Scene(Page Page, AnimeCard Card,
        DesktopTestMouse Mouse, TrackingService Tracking, Action ReduceMotion, Fixture Fixture, DragDropService Drag)
    {
        public Canvas Input => Assert.IsType<Canvas>(Page.FindName("DragOverlay"));
        public Canvas Feedback => Assert.IsType<Canvas>(Page.FindName("DragFeedback"));
        public IEnumerable<string> Labels => Descendants(Feedback).OfType<TextBlock>()
            .Where(text => text.Visibility == Visibility.Visible).Select(text => text.Text);

        public void Begin(FrameworkElement from, double x, double y, double toX = .47, double toY = .52)
        {
            Assert.True(Card.Focus(FocusState.Keyboard));
            Mouse.MoveTo(from, x * from.ActualWidth, y * from.ActualHeight);
            Mouse.Press();
            var area = (Grid)Page.FindName("RootGrid");
            var padding = area.Padding;
            Mouse.MoveTo(area, padding.Left + toX * (area.ActualWidth - padding.Left - padding.Right),
                padding.Top + toY * (area.ActualHeight - padding.Top - padding.Bottom));
        }

        public async Task MoveAsync(double x, double y)
        {
            // 鼠标注入并不等于 DragOver 已派发。等待本次移动到达页面，不等动画结束。
            var root = (Grid)Page.FindName("RootGrid");
            var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnOver(object sender, DragEventArgs args) => moved.TrySetResult();
            root.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnOver), true);
            try
            {
                Mouse.MoveTo(Feedback, x * Feedback.ActualWidth, y * Feedback.ActualHeight);
                await moved.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally { root.RemoveHandler(UIElement.DragOverEvent, new DragEventHandler(OnOver)); }
        }
    }

    private static Task WithCatalogAsync(string style, bool dark, Func<Scene, Task> verify,
        List<DragZoneConfig>? zones = null, bool detailed = false, string surface = "Catalog", bool adjacent = false)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings
            {
                VisualStyle = style,
                ThemeSetting = dark ? "Dark" : "Light",
                CatalogCardStyle = detailed ? "Detailed" : "Cover",
            });
            bool motion = true;
            await using var theme = new ThemeService(store, null, () => motion);
            await theme.InitializeThemeAsync(root);
            using var image = new DesktopManagedImageLifetimeTests.CachedImage(false, 176, 252);
            using var second = adjacent ? new DesktopManagedImageLifetimeTests.CachedImage(false, 176, 252) : null;
            var work = Item(image.Id) with
            {
                CoverURL = image.Url, Score = 8.4, MediaFormat = AnimeMediaFormat.Television,
                AirDate = DateOnly.FromDateTime(DateTime.Today.AddDays(-14)),
            };
            if (surface == "Catalog") work = work with { SeasonYear = 2025, SeasonMonth = 4, AirDate = new DateOnly(2025, 4, 1) };
            var source = new Source
            {
                Seasonal = _ => Task.FromResult(new List<Anime> { work }),
                Schedule = (_, _) => Task.FromResult<List<Anime>>(second is null
                    ? [work] : [work, work with { ID = second.Id, CoverURL = second.Url }]),
                KeywordSearch = (_, _, _) => Task.FromResult((new List<Anime> { work }, 1, 1)),
                Works = (_, _) => Task.FromResult(new List<PersonWork> { new(work.ID, work.Title, "配音") }),
                Detail = (_, _) => Task.FromResult<Anime?>(work),
            };
            var tracking = new TrackingService(fixture.Factory);
            var state = new PersonalFeatureStateStore(fixture.Factory);
            var drag = new DragDropService(tracking, state, NullLogger<DragDropService>.Instance);
            if (zones != null) await state.SaveDragZoneConfigAsync(zones);
            Page page = surface switch
            {
                "Catalog" => new PastSeasonPage(source, new CacheService(fixture.Factory), drag, tracking,
                    fixture.Navigation, NullLogger<PastSeasonPage>.Instance),
                "Calendar" => new CurrentSeasonPage(source, drag, tracking, state,
                    fixture.Navigation, NullLogger<CurrentSeasonPage>.Instance),
                "Search" => new GlobalSearchPage(drag, source, tracking, state, Fixture.LocalSearch(tracking, source),
                    new SavedTagService(fixture.Factory), fixture.Navigation, NullLogger<GlobalSearchPage>.Instance),
                "Person" => new PersonSearchResultPage(source, tracking, drag, fixture.Navigation, NullLogger<PersonSearchResultPage>.Instance),
                "Tag" => new TagSearchResultPage(new TagSearchResultsViewModel((_, _, _, _) => Task.FromResult(new List<Anime> { work }),
                    tracking.GetBlockedAnimeIdsAsync, NullLogger.Instance), drag, new SavedTagService(fixture.Factory),
                    fixture.Navigation, NullLogger<TagSearchResultPage>.Instance),
                _ => throw new ArgumentOutOfRangeException(nameof(surface)),
            };
            try
            {
                if (page is PastSeasonPage catalog) await catalog.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
                await AttachAsync(root, page);
                switch (page)
                {
                    case CurrentSeasonPage calendar: await calendar.PendingActivation; break;
                    case GlobalSearchPage search: await search.PendingActivation; await search.SearchAsync(work.Title); break;
                    case PersonSearchResultPage person: await person.OnNavigatedToAsync((7, "人物")); break;
                    case TagSearchResultPage tag: await tag.OnNavigatedToAsync("日常"); break;
                }
                AnimeCard? card = null;
                await WaitForAsync(() => (card = Descendants(page).OfType<AnimeCard>()
                    .FirstOrDefault(c => c.Anime?.ID == work.ID && c.ActualWidth > 0)) != null);
                // 每次移动都推进输入时间，避免 Uno 将整段拖动合并为同一输入帧。
                await verify(new(page, card!, new DesktopTestMouse(root, 16), tracking,
                    () => { motion = false; theme.RefreshSystemMotionPreference(); }, fixture, drag));
            }
            finally { drag.PrepareForWindowClose(); await DetachAsync(root, page); }
        });
}
