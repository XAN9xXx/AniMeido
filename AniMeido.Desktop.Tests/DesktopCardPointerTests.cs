using AniMeido.App.Services;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopCardPointerTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Paper, AnimeCardDisplayMode.Poster, .1, .14)]
    [InlineData(DesktopVisualStyle.Fluent10, AnimeCardDisplayMode.Compact, .86, .73)]
    [InlineData(DesktopVisualStyle.Fluent11, AnimeCardDisplayMode.Detailed, .92, .18)]
    public Task PressKeepsTheActualContactFixedWithoutMovingTheHitArea(
        DesktopVisualStyle style, AnimeCardDisplayMode mode, double x, double y)
        => WithCardAsync(style, async (root, card, mouse) =>
        {
            var surface = (Border)card.FindName("CardSurface");
            var start = PaperCardPose.Bounds(card, root);
            var at = new Point(x * surface.ActualWidth, y * surface.ActualHeight);
            var point = surface.TransformToVisual(root).TransformPoint(at);
            mouse.MoveTo(surface, at.X, at.Y);
            mouse.Press();
            try
            {
                await WaitForAsync(() => surface.RenderTransform is ScaleTransform { ScaleX: < .996 });
                await Task.Delay(90);
                Near(point, surface.TransformToVisual(root).TransformPoint(at));
                Assert.Equal(start, PaperCardPose.Bounds(card, root));
            }
            finally { mouse.Release(); }
            await WaitForAsync(() => surface.RenderTransform == null);
            Assert.Equal(new Point(.5, .5), surface.RenderTransformOrigin);
        }, mode);

    [Fact]
    public Task SecondPressRetargetsWithoutSnappingOnTheInputFrame()
        => WithCardAsync(DesktopVisualStyle.Paper, async (root, card, mouse) =>
        {
            var surface = (Border)card.FindName("CardSurface");
            var start = PaperCardPose.Bounds(surface, root);
            mouse.MoveTo(card, 14, 30);
            mouse.Press();
            try
            {
                await WaitForAsync(() => surface.RenderTransform is ScaleTransform { ScaleX: < .986 });
                mouse.Release();
                var at = new Point(start.Width - 18, start.Height - 45);
                mouse.MoveTo(card, at.X, at.Y);
                var midway = PaperCardPose.Bounds(surface, root);
                mouse.Press();
                Assert.Equal(midway, PaperCardPose.Bounds(surface, root));
                await Task.Delay(165);
                Near(new Point(start.X + at.X, start.Y + at.Y), surface.TransformToVisual(root).TransformPoint(at));
                card.Anime = Item(2);
                Assert.Null(surface.RenderTransform);
                Assert.Equal(new Point(.5, .5), surface.RenderTransformOrigin);
            }
            finally { mouse.Release(); }
        });

    [Fact]
    public Task PaperHandoffReleasesAroundTheSameCornerAsThePressedPoster()
        => WithCardAsync(DesktopVisualStyle.Paper, async (root, card, mouse) =>
        {
            var layer = new Canvas { IsHitTestVisible = false };
            root.Children.Add(layer);
            root.UpdateLayout();
            var rest = Assert.IsType<PaperCardPose>(card.MeasurePaperCard(layer));
            mouse.MoveTo(card, 14, 16);
            mouse.Press();
            PaperCardPose held;
            try
            {
                await WaitForAsync(() => card.MeasurePaperCard(layer)?.PressScale < .986);
                held = card.MeasurePaperCard(layer)!;
            }
            finally { mouse.Release(); }

            // 把目标放在原卡位置，单独观察展开代理接手后的回弹。中心回弹会在左上角漂移数像素。
            var sheet = new PaperCardMotion(layer, card);
            try
            {
                sheet.Hold(new(1, "灯塔", null, held), held);
                sheet.Play(held, rest, () => { });
                root.UpdateLayout();
                var poster = (FrameworkElement)layer.Children[1];
                await WaitForAsync(() => PaperCardPose.Bounds(poster, layer).Width > held.Cover.Width + 1.5);
                var box = PaperCardPose.Bounds(poster, layer);
                Near(new Point(rest.Sheet.X + 14, rest.Sheet.Y + 16),
                    new Point(box.X + 14 * box.Width / rest.Cover.Width, box.Y + 16 * box.Height / rest.Cover.Height));
            }
            finally { sheet.Stop(); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    public Task QuickActionsStartOnTheEnteredSideButOnlyBecomeClickableAtRest(DesktopVisualStyle style, bool right)
        => WithCardAsync(style, async (root, card, mouse) =>
        {
            card.ShowQuickActions = true;
            var tray = (Grid)card.FindName("QuickActions");
            var near = (Button)card.FindName(right ? "FollowActionButton" : "WatchActionButton");
            var far = (Button)card.FindName(right ? "WatchActionButton" : "FollowActionButton");
            mouse.MoveTo(card, right ? card.ActualWidth - 6 : 6, 26);
            await WaitForAsync(() => tray.Opacity is > .08 and < .92);
            Assert.True(near.Opacity > far.Opacity);
            var pose = Assert.IsType<TranslateTransform>(far.RenderTransform);
            Assert.InRange(Math.Abs(pose.Y), .01, 7);
            var y = pose.Y;
            var opacity = far.Opacity;
            Assert.False(tray.IsHitTestVisible);
            mouse.MoveTo(root, 8, 8);
            mouse.MoveTo(card, right ? 6 : card.ActualWidth - 6, 32);
            Assert.Equal(y, pose.Y);
            Assert.Equal(opacity, far.Opacity);
            await WaitForAsync(() => tray.IsHitTestVisible);
            Assert.All(new[] { near, far }, button =>
            {
                Assert.Equal(1, button.Opacity);
                Assert.Null(button.RenderTransform);
                Assert.True(button.IsTabStop);
            });
            mouse.MoveTo(root, 8, 8);
            await WaitForAsync(() => tray.Visibility == Visibility.Collapsed);
            card.ShowWatchAction = false;
            card.IsTrackingActionPending = true;
            mouse.MoveTo(card, 8, 58);
            await WaitForAsync(() => tray.IsHitTestVisible);
            var follow = (Button)card.FindName("FollowActionButton");
            Assert.Equal(2, Grid.GetColumnSpan(follow));
            Assert.Equal(.55, follow.Opacity);
            Assert.Null(follow.RenderTransform);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, AnimeCardDisplayMode.Poster)]
    [InlineData(DesktopVisualStyle.Fluent11, AnimeCardDisplayMode.Compact)]
    [InlineData(DesktopVisualStyle.Fluent10, AnimeCardDisplayMode.Detailed)]
    public Task TheNearRimFollowsThePointerWithoutMovingThePoster(DesktopVisualStyle style, AnimeCardDisplayMode mode)
        => WithCardAsync(style, async (root, card, mouse) =>
        {
            var cover = (Grid)card.FindName("CoverHost");
            var rect = PaperCardPose.Bounds(cover, root);
            var rest = await RestAsync(cover);
            mouse.MoveTo(cover, 5, rect.Height * .4);
            await Task.Delay(180);
            var left = await SampleAsync(cover);
            Assert.True(left.Left - rest.Left >= 48, $"{style}: {rest} -> {left}");
            Assert.InRange(Math.Abs(left.Right - rest.Right), 0, 2);
            if (style == DesktopVisualStyle.Fluent10) Assert.Equal(rest.Inside, left.Inside);
            else Assert.InRange(left.Inside - rest.Inside, 8, 100);

            // 同一帧密集反向，只认最后的位置，不拖出光带。
            for (var n = 0; n < 10; n++)
                mouse.MoveTo(cover, n % 2 == 0 ? 7 : rect.Width - 6, rect.Height * .4);
            await Task.Delay(80);
            var right = await SampleAsync(cover);
            Assert.True(right.Right - rest.Right >= 48, $"{style}: {rest} -> {right}");
            Assert.InRange(Math.Abs(right.Left - rest.Left), 0, 2);
            Assert.Equal(rect, PaperCardPose.Bounds(cover, root));
            Assert.Null(((Border)card.FindName("CardSurface")).RenderTransform);

            mouse.MoveTo(root, 8, 8);
            await Task.Delay(185);
            Assert.Equal(rest, await SampleAsync(cover));
        }, mode);

    [Fact]
    public Task TheNextPosterOnlyCatchesReflectedLightNeverTheHoverOrTheClick()
        => WithCardAsync(DesktopVisualStyle.Paper, async (root, card, mouse) =>
        {
            root.Children.Remove(card);
            var neighbor = new AnimeCard { Anime = card.Anime, ShowQuickActions = true };
            var far = new AnimeCard { Anime = card.Anime };
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Children = { card, neighbor, far }
            };
            root.Children.Add(row);
            await WaitForAsync(() => neighbor.DisplayedCover != null && far.DisplayedCover != null);
            root.UpdateLayout();
            var cover = (Grid)card.FindName("CoverHost");
            var next = (Grid)neighbor.FindName("CoverHost");
            var last = (Grid)far.FindName("CoverHost");
            var rest = await RestAsync(next);
            await RestAsync(last);
            var before = PaperCardPose.Bounds(neighbor, root);
            mouse.MoveTo(cover, cover.ActualWidth - 4, cover.ActualHeight * .4);
            await Task.Delay(180);
            var own = await SampleAsync(cover);
            var reflected = await SampleAsync(next);
            Assert.InRange(reflected.Left - rest.Left, 8, (own.Right - rest.Right) / 2);
            Assert.Equal(rest, await SampleAsync(last));
            Assert.Equal(Visibility.Collapsed, ((Grid)neighbor.FindName("QuickActions")).Visibility);
            Assert.Equal(before, PaperCardPose.Bounds(neighbor, root));
            var clicks = new List<AnimeCard>();
            card.CardClicked += (_, _) => clicks.Add(card);
            neighbor.CardClicked += (_, _) => clicks.Add(neighbor);
            mouse.Press();
            mouse.Release();
            Assert.Same(card, Assert.Single(clicks));
            mouse.MoveTo(card, 65, 45);
            await Task.Delay(180);
            Assert.Equal(rest, await SampleAsync(next));
        });

    [Fact]
    public Task AVisibleCardKeepsHoverAfterLocalSelection()
        => WithCardAsync(DesktopVisualStyle.Fluent11, async (root, card, mouse) =>
        {
            var face = (Border)card.FindName("CardSurface");
            card.CardClicked += (_, _) => card.IsSelected = true;
            mouse.Click(card, 60, 60);
            Assert.True(card.IsSelected);
            await Task.Delay(180);
            Assert.True(face.Background is SolidColorBrush { Color.A: > 0 });
            mouse.MoveTo(root, 6, 4);
            await WaitForAsync(() => face.Background is not SolidColorBrush { Color.A: > 0 });
        });

    [Fact]
    public Task KeyboardReducedMotionAndReusedPostersDoNotInheritThePreviousLight()
        => WithCardAsync(DesktopVisualStyle.Fluent11, async (root, card, mouse) =>
        {
            var cover = (Grid)card.FindName("CoverHost");
            var rest = await RestAsync(cover);
            Assert.True(card.Focus(FocusState.Keyboard));
            await Task.Delay(90);
            Assert.Equal(rest, await SampleAsync(cover));
            mouse.MoveTo(cover, 6, cover.ActualHeight * .4);
            await Task.Delay(145);
            Assert.NotEqual(rest, await SampleAsync(cover));
            card.Anime = card.Anime! with { Title = "第二张海报" };
            Assert.Equal(rest, await SampleAsync(cover));
            mouse.MoveTo(root, 8, 8);
            mouse.MoveTo(cover, 4, cover.ActualHeight * .4);
            await Task.Delay(150);
            Assert.NotEqual(rest, await SampleAsync(cover));
            Application.Current.Resources["DesktopMotionEnabled"] = false;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.Equal(rest, await SampleAsync(cover));
            mouse.MoveTo(cover, cover.ActualWidth - 5, cover.ActualHeight * .4);
            await Task.Delay(145);
            Assert.Equal(rest, await SampleAsync(cover));
        });

    // Image.Source 已赋值时，首帧还可能是占位色。以可见的合成封面为基线。
    private static async Task<(int Left, int Inside, int Right)> RestAsync(Grid cover)
    {
        for (var n = 0; n < 60; ++n)
        {
            if (await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(cover) > cover.ActualWidth * cover.ActualHeight / 2)
                return await SampleAsync(cover);
            await Task.Delay(16);
        }
        throw new TimeoutException("合成海报未显示。");
    }

    // 读取真实深蓝色缓存图上的两侧亮度和内侧采样点，避开边框、评分和文字。
    private static async Task<(int Left, int Inside, int Right)> SampleAsync(Grid cover)
    {
        var image = new RenderTargetBitmap();
        await image.RenderAsync(cover);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        int Ink(int x)
        {
            var offset = 4 * ((int)(image.PixelHeight * .4) * image.PixelWidth + x);
            return pixels[offset] + pixels[offset + 1] + pixels[offset + 2];
        }
        return (Ink(1), Ink(24), Ink(image.PixelWidth - 2));
    }

    private static void Near(Point expected, Point actual)
    {
        Assert.InRange(Math.Abs(expected.X - actual.X), 0, .125);
        Assert.InRange(Math.Abs(expected.Y - actual.Y), 0, .125);
    }

    private static Task WithCardAsync(DesktopVisualStyle style, Func<Grid, AnimeCard, DesktopTestMouse, Task> verify,
        AnimeCardDisplayMode mode = AnimeCardDisplayMode.Poster)
        => DesktopInteractionRenderTests.WithThemeAsync(style, style == DesktopVisualStyle.Fluent10, async root =>
        {
            var resources = Application.Current.Resources;
            var previous = resources["DesktopMotionEnabled"];
            var mouse = new DesktopTestMouse(root, 16);
            mouse.MoveTo(root, 8, 8);
            using var image = new DesktopManagedImageLifetimeTests.CachedImage(false, 176, 252);
            var card = new AnimeCard
            {
                Anime = Item(image.Id) with { Score = 8.5, CoverURL = image.Url }, DisplayMode = mode,
                Width = mode == AnimeCardDisplayMode.Detailed ? 530 : double.NaN,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            try
            {
                resources["DesktopMotionEnabled"] = true;
                root.Children.Add(card);
                await WaitForAsync(() => card.IsLoaded && card.DisplayedCover != null);
                root.UpdateLayout();
                await verify(root, card, mouse);
            }
            finally
            {
                root.Children.Remove(card);
                resources["DesktopMotionEnabled"] = previous;
                DesktopPresentationPreferences.NotifyAppearanceChanged();
            }
        });
}
