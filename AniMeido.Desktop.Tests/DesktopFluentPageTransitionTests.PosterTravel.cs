using AniMeido.App;
using AniMeido.App.Controls;
using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.System;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;
using CachedImage = AniMeido.Desktop.Tests.DesktopManagedImageLifetimeTests.CachedImage;

namespace AniMeido.Desktop.Tests;

public sealed partial class DesktopFluentPageTransitionTests
{
    [Theory]
    [InlineData(VirtualKey.Enter)]
    [InlineData(VirtualKey.Space)]
    public Task KeyboardOpensAtTheFocusedPosterBeforeTheClickHandlerReturns(VirtualKey key)
        => DesktopInteractionRenderTests.WithThemeAsync(DesktopVisualStyle.Fluent11, false, async root =>
        {
            // 单一离屏窗口让实际键盘输入与焦点归同一棵树，直接检查导航触发的时点。
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            using var cache = new CachedImage(false, 360, 540);
            var card = new AnimeCard
            {
                Anime = Item(cache.Id) with { CoverURL = cache.Url },
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            root.Children.Add(card);
            await WaitForAsync(() => card.IsLoaded && card.ActualWidth > 0 && card.ActualHeight > 0);
            var input = new DesktopTestMouse(root, 10);
            input.MoveTo(root, root.ActualWidth - 10, root.ActualHeight - 10);
            (FrameworkElement Source, Point Point)? contact = null;
            card.CardClicked += (_, _) => contact = DesktopInvocation.TakeContact(root);
            Assert.True(card.Focus(FocusState.Keyboard));
            input.Key(key);
            Assert.True(contact.HasValue);
            Assert.Same(card, contact.Value.Source);
            var center = new Point(card.ActualWidth / 2, card.ActualHeight / 2);
            Assert.Equal(card.TransformToVisual(root.XamlRoot!.Content).TransformPoint(center), contact.Value.Point);
            Assert.Null(DesktopInvocation.TakeContact(root));
            // 输入响应必须在上面同步断言。清理临时文件前才等后台解码结束。
            var uri = new Uri(cache.Path);
            await WaitForAsync(() => card.DisplayedCover is BitmapImage { PixelWidth: > 0 } bitmap && bitmap.UriSource == uri);
            root.Children.Remove(card);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task PosterFollowsTheActivatedCardAndReversesWithoutASecondCopy(DesktopVisualStyle style)
        => WithPosterAsync(style, async (scene, cache) =>
        {
            var card = await OpenCatalogAsync(scene, cache.Id);
            var host = (Grid)scene.Shell.FindName("PageHost");
            var cover = (Image)card.FindName("CoverImage");
            await WaitForAsync(() => cover.Source is BitmapSource { PixelWidth: > 0 });
            var start = PaperCardPose.Bounds(cover, host);
            var input = new DesktopTestMouse(scene.Shell, 9);
            var contact = new Point(27, 46);
            var point = card.TransformToVisual(host).TransformPoint(contact);
            input.Click(card, contact.X, contact.Y);
            var frame = scene.Frame;
            var detail = Assert.IsType<AnimeDetailPage>(frame.Content);
            var layer = Assert.IsType<Canvas>(scene.Shell.FindName("PosterTravelLayer"));
            await scene.UntilMovingAsync(_ => frame.Opacity > .18);
            Assert.False(layer.IsHitTestVisible);
            Assert.InRange(Math.Abs(frame.RenderTransformOrigin.X * frame.ActualWidth - point.X), 0, 2);
            Assert.InRange(Math.Abs(frame.RenderTransformOrigin.Y * frame.ActualHeight - point.Y), 0, 2);
            var poster = Assert.IsType<Border>(Assert.Single(layer.Children));
            var middle = PaperCardPose.Bounds(poster, host);
            var destination = (Border)detail.FindName("CoverSection");
            var end = PaperCardPose.Bounds(destination, host);
            Assert.InRange(middle.X, start.X + 1, end.X - 1);
            await AssertOneCoverAsync(host, middle);
            var visible = PaperCardPose.Bounds(poster, host);
            scene.Navigation.GoBack();
            Assert.Same(poster, Assert.Single(layer.Children));
            Assert.Equal(visible, PaperCardPose.Bounds(poster, host));
            Assert.False(scene.Frame.IsHitTestVisible);
            await scene.UntilRestAsync();
            Assert.Empty(layer.Children);
            Assert.True(card.IsLoaded);
            Assert.True(await CachedImage.BluePixelsAsync(cover) > 1000);
            Assert.Equal(new Point(.5, .5), frame.RenderTransformOrigin);
            Assert.False(scene.Navigation.CanGoBack);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    public Task TileCoverConnectsToTheDetailAndReleasesOnCompletionOrMotionChange(DesktopVisualStyle style, bool stop)
        => WithPosterAsync(style, async (scene, cache) =>
        {
            var button = await AddCoverTileAsync(scene, cache);
            var host = (Grid)scene.Shell.FindName("PageHost");
            new DesktopTestMouse(scene.Shell).Click(button, 147);
            var frame = scene.Frame;
            var detail = Assert.IsType<AnimeDetailPage>(frame.Content);
            var layer = Assert.IsType<Canvas>(scene.Shell.FindName("PosterTravelLayer"));
            await scene.UntilMovingAsync(_ => frame.Opacity > .25);
            var poster = Assert.IsType<Border>(Assert.Single(layer.Children));
            // 最后一帧可能落在两次轮询之间。封面离开动画层后，TransformToVisual 会返回原点。
            var last = PaperCardPose.Bounds(poster, host);
            void Observe(object? sender, object args)
            {
                if (layer.Children.Contains(poster)) last = PaperCardPose.Bounds(poster, host);
            }

            CompositionTarget.Rendering += Observe;
            try
            {
                Assert.True(await CachedImage.BluePixelsAsync(layer) > 400);
                if (stop)
                {
                    scene.SystemMotion = false;
                    scene.Theme.RefreshSystemMotionPreference();
                    Assert.Empty(layer.Children);
                }
                await scene.UntilRestAsync();
            }
            finally { CompositionTarget.Rendering -= Observe; }
            if (!stop)
            {
                var target = PaperCardPose.Bounds((Border)detail.FindName("CoverSection"), host);
                Assert.InRange(Math.Abs(last.X - target.X), 0, 38);
            }
            Assert.Empty(layer.Children);
            Assert.Equal(new Point(.5, .5), frame.RenderTransformOrigin);
            Assert.True(await CachedImage.BluePixelsAsync((Border)detail.FindName("CoverSection")) > 9000);
            Assert.False(button.IsLoaded);
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public Task LoadingOrUnrelatedDetailsDoNotBorrowAStalePoster(bool direct, bool slow)
        => WithPosterAsync(DesktopVisualStyle.Fluent11, async (scene, cache) =>
        {
            var button = await AddCoverTileAsync(scene, cache);
            var input = new DesktopTestMouse(scene.Shell, 10);
            if (!direct)
            {
                input.MoveTo(button);
                input.Press();
                input.MoveTo(scene.Shell, 2, 4);
                input.Release();
                await Task.Delay(60);
                scene.Navigation.Navigate(typeof(AnimeDetailPage), cache.Id);
            }
            else input.Click(button);
            await scene.UntilMovingAsync(_ => true);
            Assert.Empty(Assert.IsType<Canvas>(scene.Shell.FindName("PosterTravelLayer")).Children);
            Assert.Equal(new Point(.5, .5), scene.Frame.RenderTransformOrigin);
            await scene.UntilRestAsync();
        }, slow);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ANewDestinationDoesNotInheritAContactOrLeaveAnyPostersBehind(bool matching)
        => WithPosterAsync(DesktopVisualStyle.Fluent11, async (scene, cache) =>
        {
            using var other = new CachedImage(false, 200, 300);
            var button = await AddCoverTileAsync(scene, cache, matching ? cache : other);
            new DesktopTestMouse(scene.Shell).Click(button);
            var layer = (Canvas)scene.Shell.FindName("PosterTravelLayer");
            var frame = scene.Frame;
            await scene.UntilMovingAsync(_ => frame.Opacity > .2);
            if (matching) Assert.Single(layer.Children);
            else Assert.Empty(layer.Children);
            scene.ClickSidebar(2);
            Assert.Empty(layer.Children);
            Assert.Equal(new Point(.5, .5), frame.RenderTransformOrigin);
            await scene.UntilRestAsync();
            Assert.IsType<PastSeasonPage>(scene.Frame.Content);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ClickingBackDuringLiftDoesNotLeaveTheSourceCardHovered(DesktopVisualStyle style)
        => WithPosterAsync(style, async (scene, cache) =>
        {
            var card = await OpenCatalogAsync(scene, cache.Id);
            var face = (Border)card.FindName("CardSurface");
            var mouse = new DesktopTestMouse(scene.Shell, 12);
            bool Over() => face.Background is SolidColorBrush { Color.A: > 0 };
            mouse.MoveTo(card, 40, 50);
            await WaitForAsync(Over);
            mouse.Click(card, 40, 50);
            var back = (Button)scene.Shell.FindName("BackButton");
            await WaitForAsync(() => back.IsEnabled && scene.Frame.Content is AnimeDetailPage);
            mouse.Click(back);
            await scene.UntilRestAsync();
            Assert.True(card.IsLoaded);
            await Task.Delay(200);
            Assert.False(Over(), "指针已移到返回键，原卡却还停在悬停状态。");
            mouse.MoveTo(card, 60, 63);
            await WaitForAsync(Over);
            mouse.MoveTo(scene.Shell, 3, 6);
            await WaitForAsync(() => !Over());
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task BackDuringTileTravelDoesNotKeepThePreviousLight(DesktopVisualStyle style)
        => WithPosterAsync(style, async (scene, cache) =>
        {
            var button = await AddCoverTileAsync(scene, cache);
            button.Style = (Style)Application.Current.Resources["DesktopButtonStyle"];
            button.UpdateLayout();
            var mouse = new DesktopTestMouse(scene.Shell, 12);
            var rest = await TopEdgeAsync();
            mouse.MoveTo(button, 154, 18);
            await Task.Delay(180);
            Assert.NotEqual(rest, await TopEdgeAsync());
            mouse.Click(button, 154, 18);
            var back = (Button)scene.Shell.FindName("BackButton");
            await WaitForAsync(() => back.IsEnabled && scene.Frame.Content is AnimeDetailPage);
            mouse.Click(back);
            await scene.UntilRestAsync();
            await Task.Delay(310);
            Assert.True(button.IsLoaded);
            Assert.Equal(rest, await TopEdgeAsync());

            async Task<byte[]> TopEdgeAsync()
            {
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(button);
                var data = (await bitmap.GetPixelsAsync()).ToArray();
                // 顶边一条窄带，不取异步加载的封面和文字。
                return data[..(4 * bitmap.PixelWidth * 6)];
            }
        });

    [Fact]
    public void ALongFluentFlightDoesNotSkipAFifthOfItsPathInOneFrame()
    {
        var travel = default(FluentTravel);
        // 穿过整个工作区时，旧的平方曲线在限步边界会一次跳近两成。
        for (int i = 0; i < 15; i++)
        {
            var next = travel.Advance(20, true, carryingPoster: true);
            Assert.InRange(next.PosterProgress - travel.PosterProgress, 0, .17);
            travel = next;
        }
        Assert.InRange(travel.PosterProgress, .995, 1);
        for (int i = 0; i < 15 && travel.Opacity > .0019; i++) travel = travel.Advance(20, false, carryingPoster: true);
        Assert.InRange(travel.PosterProgress, 0, .002);
    }

    [Fact]
    public Task APartiallyScrolledPosterUncoversItsHiddenEdgeGradually()
        => WithPosterAsync(DesktopVisualStyle.Fluent11, async (scene, cache) =>
        {
            var button = await AddCoverTileAsync(scene, cache, cropped: true);
            var layer = (Canvas)scene.Shell.FindName("PosterTravelLayer");
            new DesktopTestMouse(scene.Shell).Click(button, 38, 23);
            await scene.UntilMovingAsync(_ => true);
            var poster = Assert.IsType<Border>(Assert.Single(layer.Children));
            var initial = poster.Clip.Rect;
            // 按钮下半截在滚动视口外，刚离开列表时不能突然覆盖下一行。
            Assert.InRange(initial.Bottom / poster.Height, .35, .68);
            await WaitForAsync(() => scene.Frame.Opacity > .9);
            Assert.InRange(poster.Clip.Rect.Bottom / poster.Height, .76, 1);
            await scene.UntilRestAsync();
        });

    private static async Task<Button> AddCoverTileAsync(Scene scene, CachedImage cache, CachedImage? poster = null, bool cropped = false)
    {
        scene.ClickSidebar(3);
        await scene.UntilRestAsync();
        var calendar = Assert.IsType<CurrentSeasonPage>(scene.Frame.Content);
        var picture = new Image { Width = 60, Height = 72, Stretch = Stretch.UniformToFill };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(picture);
        panel.Children.Add(new TextBlock { Text = "作品详情", VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = panel, Margin = new Thickness(100), Width = 200, Height = 90,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        FrameworkElement tile = button;
        if (cropped)
        {
            tile = new ScrollViewer { Content = button, Width = 220, Height = 45, Margin = button.Margin,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            button.Margin = new Thickness(0);
        }
        Grid.SetRowSpan(tile, 6);
        ((Grid)calendar.FindName("RootGrid")).Children.Add(tile);
        button.Click += (_, _) => scene.Navigation.Navigate(typeof(AnimeDetailPage), cache.Id);
        (poster ?? cache).Configure(picture);
        await WaitForAsync(() => picture.IsLoaded && picture.Source is BitmapSource { PixelWidth: > 0 });
        return button;
    }

    private static Task WithPosterAsync(DesktopVisualStyle style, Func<Scene, CachedImage, Task> check, bool slow = false)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var cache = new CachedImage(false, 360, 540);
            var entry = Item(cache.Id) with { CoverURL = cache.Url };
            var pending = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new Source
            {
                Seasonal = _ => Task.FromResult(new List<Anime> { entry }),
                Schedule = (_, _) => Task.FromResult(new List<Anime>()),
                Detail = (_, _) => slow ? pending.Task : Task.FromResult<Anime?>(entry),
            };
            try { await RunShellAsync(root, style, true, scene => check(scene, cache), source, "Light"); }
            finally { pending.TrySetResult(entry); }
        });

    private static async Task AssertOneCoverAsync(Grid host, Rect moving)
    {
        var image = new RenderTargetBitmap();
        await image.RenderAsync(host);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        int inside = 0, outside = 0;
        for (int y = 0; y < image.PixelHeight; y += 2)
        for (int x = 0; x < image.PixelWidth; x += 2)
        {
            var i = (y * image.PixelWidth + x) * 4;
            if (pixels[i] - pixels[i + 2] < 110 || pixels[i + 1] > 40) continue;
            if (x < moving.Left - 2 || x > moving.Right + 2 || y < moving.Top - 2 || y > moving.Bottom + 2) outside++;
            else inside++;
        }
        Assert.True(inside > 1800 && outside < 100, $"移动封面内外的深蓝采样数：{inside} / {outside}");
    }
}
