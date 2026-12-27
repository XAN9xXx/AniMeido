using AniMeido.App;
using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopBackNavigationTests;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

public sealed partial class DesktopFluentPageTransitionTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    public Task PosterPressMovesTheCoverWithoutMovingItsHitAreaAndResetsOnRecycle(DesktopVisualStyle style, bool motion)
        => InShellAsync(style, motion, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var surface = (Border)card.FindName("CardSurface");
            var bounds = PaperCardPose.Bounds(card, scene.Shell);
            var mouse = new DesktopTestMouse(scene.Shell);
            mouse.MoveTo(card);
            mouse.Press();
            try
            {
                await Task.Delay(120);
                if (motion)
                    Assert.InRange(PaperCardPose.Bounds(surface, scene.Shell).Width / surface.ActualWidth, .95, .995);
                else Assert.Null(surface.RenderTransform);
                Assert.Equal(bounds, PaperCardPose.Bounds(card, scene.Shell));
                card.Anime = Item(43);
                Assert.Null(surface.RenderTransform);
            }
            finally { mouse.Release(); }
            Assert.IsType<PastSeasonPage>(scene.Frame.Content);
        }, CatalogSource());

    [Fact]
    public Task FastDetailsShowDuringThePaperTravelWithoutDisablingTheCatalog()
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var original = scene.Frame;
            new DesktopTestMouse(scene.Shell).Click(card);
            var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            var layer = (Canvas)detail.FindName("PaperMotionLayer");
            var body = (ScrollViewer)detail.FindName("ContentScrollViewer");
            var synopsis = (StackPanel)detail.FindName("SynopsisSection");
            await UnoVisualEvidence.WaitForAsync(() => layer.Children.FirstOrDefault()?.RenderTransform is CompositeTransform { ScaleX: > .5 });
            Assert.False(original.IsHitTestVisible);
            Assert.True(original.IsEnabled);
            await UnoVisualEvidence.WaitForAsync(() => !detail.IsPaperCardOpening
                || body.Opacity is > 0 and < 1 && synopsis.Opacity > 0);
            Assert.True(detail.IsPaperCardOpening);
            Assert.True(Canvas.GetZIndex(body) <= Canvas.GetZIndex(layer), "正文不能浮到正在移动的封面上");
            await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
            Assert.True(body.IsHitTestVisible);
            Assert.Null(body.Clip);
            Assert.Equal(1, synopsis.Opacity);
        }, CatalogSource());

    [Fact]
    public Task ReversingAfterAPressLandsOnTheReleasedCover()
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var origin = card.MeasurePaperCard(scene.Shell)!.Cover;
            var mouse = new DesktopTestMouse(scene.Shell);
            mouse.MoveTo(card);
            mouse.Press();
            try { await UnoVisualEvidence.WaitForAsync(() => card.MeasurePaperCard(scene.Shell)!.Cover.Width < origin.Width * .98); }
            finally { mouse.Release(); }
            var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            var layer = (Canvas)detail.FindName("PaperMotionLayer");
            await UnoVisualEvidence.WaitForAsync(() => layer.Children.FirstOrDefault()?.RenderTransform is CompositeTransform { ScaleX: > .5 and < .93 });
            var sheet = (Border)layer.Children[0];
            var poster = (Border)layer.Children[1];
            // 底纸退到透明时，代理封面马上就会被移除。比较交接前后的四条边，不依赖采样帧率。
            Rect? last = null;
            var token = sheet.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) =>
            {
                if (sheet.Opacity == 0) last = PaperCardPose.Bounds(poster, scene.Shell);
            });
            try
            {
                scene.Navigation.GoBack();
                await UnoVisualEvidence.WaitForAsync(() => !detail.IsLoaded && scene.AtRest);
                var actual = card.MeasurePaperCard(scene.Shell)!.Cover;
                Assert.Equal(origin, actual);
                Assert.NotNull(last);
                Assert.Equal(actual.X, last.Value.X, 1);
                Assert.Equal(actual.Y, last.Value.Y, 1);
                Assert.Equal(actual.Width, last.Value.Width, 1);
                Assert.Equal(actual.Height, last.Value.Height, 1);
            }
            finally { sheet.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, token); }
        }, CatalogSource());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReducingMotionDuringPaperTravelReleasesTheOtherLayerAndRestoresInput(bool back)
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var list = scene.Frame;
            new DesktopTestMouse(scene.Shell).Click(card);
            var upper = scene.Frame;
            var detail = Assert.IsType<AnimeDetailPage>(upper.Content);
            var layer = (Canvas)detail.FindName("PaperMotionLayer");
            await UnoVisualEvidence.WaitForAsync(() => layer.Children.FirstOrDefault()?.RenderTransform is CompositeTransform { ScaleX: > .82 and < 1 });
            if (back) scene.Navigation.GoBack();
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.Same(back ? list : upper, scene.Frame);
            Assert.Null((back ? upper : list).Content);
            Assert.Empty(layer.Children);
            Assert.False(detail.IsPaperCardOpening);
            var body = (ScrollViewer)detail.FindName("ContentScrollViewer");
            Assert.Null(body.RenderTransform);
            Assert.Equal(1, body.Opacity);
            Assert.True(body.IsHitTestVisible && scene.AtRest);
            scene.ClickSidebar(1);
            await UnoVisualEvidence.WaitForAsync(() => scene.Frame.Content is SearchStatePage && scene.AtRest);
            Assert.False(detail.IsLoaded || card.IsLoaded);
        }, CatalogSource());

    [Fact]
    public Task PaperCardKeepsTheSamePageOriginFromTheListToTheDetail()
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var original = (PastSeasonPage)scene.Frame.Content;
            var listLayer = (Canvas)original.FindName("PaperMotionLayer");
            var origin = PaperCardPose.Bounds(listLayer, scene.Shell);
            new DesktopTestMouse(scene.Shell).Click(card);
            var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            var layer = (Canvas)detail.FindName("PaperMotionLayer");
            await UnoVisualEvidence.WaitForAsync(() => detail.IsLoaded && layer.Children.Count == 3 && layer.ActualHeight > 0);
            Assert.Equal(origin, PaperCardPose.Bounds(layer, scene.Shell));
            await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
        }, CatalogSource());

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public Task PaperReturnEasesOutTheDetailBodyWhileBothTitlesStillCoincide(bool reduceMotion, bool changePage, bool early)
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var list = scene.Frame;
            new DesktopTestMouse(scene.Shell).Click(card);
            var detail = (AnimeDetailPage)scene.Frame.Content;
            var layer = (Canvas)detail.FindName("PaperMotionLayer");
            await UnoVisualEvidence.WaitForAsync(() => list.Content == null &&
                (early ? layer.Opacity is > 0 and < 1 : layer.Children.Count == 0));
            var synopsis = (StackPanel)detail.FindName("SynopsisSection");
            var atRest = PaperCardPose.Bounds((TextBlock)detail.FindName("DetailTitle"), scene.Shell);
            scene.Navigation.GoBack();
            var listLayer = (Canvas)((PastSeasonPage)list.Content).FindName("PaperMotionLayer");
            await UnoVisualEvidence.WaitForAsync(() => !detail.IsLoaded ||
                listLayer.Children.LastOrDefault() is TextBlock { ActualWidth: > 0 } && synopsis.Opacity is > 0 and < 1);
            Assert.True(detail.IsLoaded && synopsis.Opacity is > 0 and < 1);
            Assert.Equal(0, list.Opacity);
            Assert.False(list.IsHitTestVisible);
            Assert.Equal(atRest, PaperCardPose.Bounds((TextBlock)listLayer.Children[2], scene.Shell));
            if (reduceMotion)
            {
                scene.SystemMotion = false;
                scene.Theme.RefreshSystemMotionPreference();
            }
            if (changePage) scene.ClickSidebar(1);
            await UnoVisualEvidence.WaitForAsync(() => scene.AtRest && !detail.IsLoaded && listLayer.Children.Count == 0);
            Assert.Equal(1, synopsis.Opacity);
            if (changePage) Assert.IsType<SearchStatePage>(scene.Frame.Content);
            else Assert.IsType<PastSeasonPage>(scene.Frame.Content);
        }, CatalogSource());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PaperReturnWithoutTheCoverInViewUsesTheNormalBackTransition(bool titleInView)
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var catalog = (PastSeasonPage)scene.Frame.Content;
            new DesktopTestMouse(scene.Shell).Click(card);
            var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            var layer = (Canvas)detail.FindName("PaperMotionLayer");
            var body = (ScrollViewer)detail.FindName("ContentScrollViewer");
            var cover = (Border)detail.FindName("CoverSection");
            var title = (TextBlock)detail.FindName("DetailTitle");
            ((Grid)detail.FindName("DetailLayout")).MaxWidth = 620;
            await UnoVisualEvidence.WaitForAsync(() => !catalog.IsLoaded && layer.Children.Count == 0 && body.ScrollableHeight > 400);
            var offset = titleInView ? PaperCardPose.Bounds(cover, body).Bottom + 2 : body.ScrollableHeight;
            body.ChangeView(null, offset, null, true);
            await UnoVisualEvidence.WaitForAsync(() => PaperCardPose.Bounds(cover, body).Bottom <= 0);
            Assert.Equal(titleInView, PaperCardPose.Bounds(title, body).Bottom > 0);

            scene.Navigation.GoBack();
            await UnoVisualEvidence.WaitForAsync(() => catalog.IsLoaded && scene.Frame.Opacity > 0);
            Assert.Empty(((Canvas)catalog.FindName("PaperMotionLayer")).Children);
            await scene.UntilMovingAsync(t => t.TranslateX < 0);
            await scene.UntilRestAsync();
            Assert.Same(catalog, scene.Frame.Content);
            Assert.False(detail.IsLoaded);
            Assert.True(card.IsLoaded);
        }, CatalogSource(Task.FromResult<Anime?>(Item(42) with { Description = string.Join('\n', Enumerable.Repeat("合成简介", 36)) })));

    [Fact]
    public async Task PaperReturnKeepsCoverPixelsStableAndDoesNotExposeTheListWhileTheDetailFadesOut()
    {
        var source = CatalogSource();
        await InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            using var image = new DesktopManagedImageLifetimeTests.CachedImage(false, 144, 210);
            var anime = Item(image.Id) with { CoverURL = image.Url };
            source.Seasonal = _ => Task.FromResult(new List<Anime> { anime });
            source.Detail = (_, _) => Task.FromResult<Anime?>(anime);
            var card = await OpenCatalogAsync(scene, anime.ID);
            await UnoVisualEvidence.WaitForAsync(() => card.DisplayedCover is BitmapSource { PixelWidth: > 0 });
            var catalog = (PastSeasonPage)scene.Frame.Content;
            new DesktopTestMouse(scene.Shell).Click(card);
            var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            var layer = (Canvas)detail.FindName("PaperMotionLayer");
            var cover = (Image)detail.FindName("DetailCoverImage");
            await UnoVisualEvidence.WaitForAsync(() => !catalog.IsLoaded && layer.Children.Count == 0
                && cover.Source is BitmapSource { PixelWidth: > 0 });
            // 用洋红标出列表边缘，深蓝封面中央的绿色通道应始终接近零。
            ((Grid)catalog.FindName("RootGrid")).Background = new SolidColorBrush(Microsoft.UI.Colors.Magenta);
            var host = (Grid)scene.Shell.FindName("PageHost");
            var center = cover.TransformToVisual(host).TransformPoint(new Point(cover.ActualWidth / 2, cover.ActualHeight / 2));
            var samples = new List<Task<(int Edge, int Cover)>>();
            Task<(int Edge, int Cover)>? firstFold = null;
            void Capture(object? sender, object args)
            {
                if (!catalog.IsLoaded || !catalog.IsPaperCardReturning) return;
                if (detail.IsLoaded) samples.Add(PixelsAsync());
                else firstFold ??= PixelsAsync();
            }
            async Task<(int Edge, int Cover)> PixelsAsync()
            {
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(host);
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                var i = (bitmap.PixelWidth * (bitmap.PixelHeight / 2) + bitmap.PixelWidth - 8) * 4;
                var x = (int)(center.X * bitmap.PixelWidth / host.ActualWidth);
                var y = (int)(center.Y * bitmap.PixelHeight / host.ActualHeight);
                return (pixels[i + 2] - pixels[i + 1], pixels[(y * bitmap.PixelWidth + x) * 4 + 1]);
            }
            Assert.InRange((await PixelsAsync()).Cover, 0, 6);
            CompositionTarget.Rendering += Capture;
            try
            {
                scene.Navigation.GoBack();
                await UnoVisualEvidence.WaitForAsync(() => !detail.IsLoaded && !catalog.IsPaperCardReturning);
                var frames = await Task.WhenAll(samples);
                Assert.NotEmpty(frames);
                Assert.True(frames.All(p => p.Edge < 10 && p.Cover < 8), $"交接时（列表底色，封面亮度）：{string.Join(", ", frames)}");
                Assert.NotNull(firstFold);
                Assert.InRange((await firstFold).Cover, 0, 7);
                Assert.True((await PixelsAsync()).Edge > 220);
            }
            finally { CompositionTarget.Rendering -= Capture; }
        }, source, appearance: "Light");
    }

    [Fact]
    public void FluentBlendDoesNotEraseTheOutgoingImageInOneFrame()
    {
        var travel = default(FluentTravel);
        var previous = 1d;
        // 覆盖限步边界。不能只看头一层的透明度，底下那页也在被主题底色遮住。
        for (int i = 0; i < 15; i++)
        {
            travel = travel.Advance(20, true);
            var (incoming, veil) = travel.Blend;
            var remaining = (1 - incoming) * (1 - veil);
            Assert.InRange(previous - remaining, 0, .50);
            previous = remaining;
        }
        Assert.InRange(previous, 0, .001);
    }

    [Theory]
    [InlineData(1000d / 60, .27)]
    [InlineData(20, .31)]
    public void FluentBothSidesOfTheHandoffShareTheFrameBudget(double step, double limit)
    {
        // 旧字要在新字可读之前退开，但不能靠某一帧突然抹掉半页来做到。
        var travel = default(FluentTravel);
        foreach (bool opening in new[] { true, false })
        {
            for (int i = 0; i < 24; i++)
            {
                var before = travel.Blend;
                travel = travel.Advance(step, opening);
                var after = travel.Blend;
                Assert.InRange(Math.Abs(after.Foreground - before.Foreground), 0, limit);
                Assert.InRange(Math.Abs(OldInk(after) - OldInk(before)), 0, limit);
                if (after.Foreground >= .4) Assert.InRange(OldInk(after), 0, .2);
            }
            Assert.InRange(opening ? travel.Blend.Foreground : OldInk(travel.Blend), .995, 1);
        }

        static double OldInk((double Foreground, double Veil) mix) => (1 - mix.Foreground) * (1 - mix.Veil);
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task FluentRetiresThePreviousInkBeforeNewTextBecomesLegible(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            var host = (Grid)scene.Shell.FindName("PageHost");
            var old = (Page)scene.Frame.Content;
            old.Content = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Blue) };
            host.UpdateLayout();
            scene.ClickSidebar(1);
            var page = (Page)scene.Frame.Content;
            page.Content = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Red) };
            await scene.UntilMovingAsync(_ => scene.Frame.Opacity >= .4);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(host);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            int index = (bitmap.PixelWidth * (bitmap.PixelHeight / 2) + bitmap.PixelWidth / 2) * 4;
            // 蓝色代表旧页的字迹。扣去底纸的灰度，能看见新字时旧字最多只留两成。
            Assert.InRange(pixels[index] - pixels[index + 1], -20, 52);
            await scene.UntilRestAsync();
            Assert.Equal(1, old.Opacity);
        }, appearance: "Light");

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task FluentCardBackReversesTheSameTransformInsteadOfResettingIt(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var list = scene.Frame;
            new DesktopTestMouse(scene.Shell).Click(card);
            var details = scene.Frame;
            await scene.UntilMovingAsync(_ => details.Opacity > .35);
            var movement = Assert.IsType<CompositeTransform>(details.RenderTransform);
            var before = (movement.ScaleX, movement.TranslateX, details.Opacity);
            scene.Navigation.GoBack();
            Assert.Same(list, scene.Frame);
            Assert.Same(movement, details.RenderTransform);
            Assert.Equal(before, (movement.ScaleX, movement.TranslateX, details.Opacity));
            Assert.False(list.IsHitTestVisible);
            await UnoVisualEvidence.WaitForAsync(() => details.Opacity < before.Opacity * .8);
            await scene.UntilRestAsync();
            Assert.Null(details.Content);
            Assert.True(card.IsLoaded);
            Assert.Equal(1, list.Opacity);
        }, CatalogSource());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackMidExpansionFoldsTheSameSheetBeforeReleasingTheList(bool slow)
    {
        var data = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!slow) data.SetResult(Item(42));
        await InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var card = await OpenCatalogAsync(scene);
            var original = scene.Frame;
            var list = original.Content;
            new DesktopTestMouse(scene.Shell).Click(card);
            var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            var layer = (Canvas)detail.FindName("PaperMotionLayer");
            try
            {
                await UnoVisualEvidence.WaitForAsync(() => layer.Children.FirstOrDefault()?.RenderTransform is CompositeTransform { ScaleX: > .45 and < .93 });
                var sheet = (Border)layer.Children[0];
                var before = PaperCardPose.Bounds(sheet, scene.Shell);
                scene.Navigation.GoBack();
                Assert.Same(list, scene.Frame.Content);
                Assert.False(scene.Navigation.CanGoBack);
                Assert.Same(sheet, layer.Children.FirstOrDefault());
                Assert.Equal(before, PaperCardPose.Bounds(sheet, scene.Shell));
                Assert.False(original.IsHitTestVisible);
                // 折返后的第一帧可以继续前进一点，也可以停在这里，但不能直接全速向后跳。
                double? turningWidth = null;
                void NextFrame(object? sender, object args)
                    => turningWidth ??= PaperCardPose.Bounds(sheet, scene.Shell).Width;
                CompositionTarget.Rendering += NextFrame;
                try { await UnoVisualEvidence.WaitForAsync(() => turningWidth.HasValue); }
                finally { CompositionTarget.Rendering -= NextFrame; }
                Assert.InRange(turningWidth!.Value, before.Width - .1, before.Width + scene.Frame.ActualWidth * .03);
                data.TrySetResult(Item(42));
                await UnoVisualEvidence.WaitForAsync(() => !detail.IsLoaded || PaperCardPose.Bounds(sheet, scene.Shell).Width < before.Width - 5);
                Assert.True(detail.IsLoaded);
                await UnoVisualEvidence.WaitForAsync(() => !detail.IsLoaded && scene.AtRest);
                Assert.Empty(layer.Children);
                Assert.True(card.IsLoaded && original.IsEnabled);
                Assert.Empty(((Canvas)((PastSeasonPage)list).FindName("PaperMotionLayer")).Children);
            }
            finally { data.TrySetResult(Item(42)); await detail.PendingActivation; }
        }, CatalogSource(data.Task));
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task CalendarKeepsItsPixelsUntilTheDetailCanReplaceItInEitherDirection(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var lower = scene.Frame;
            var calendar = Assert.IsType<CurrentSeasonPage>(lower.Content);
            await calendar.PendingActivation;
            scene.Navigation.Navigate(typeof(AnimeDetailPage), 42);
            var upper = scene.Frame;
            var detail = Assert.IsType<AnimeDetailPage>(upper.Content);
            Assert.True(calendar.IsLoaded && lower.IsEnabled && !lower.IsHitTestVisible);
            Assert.Equal(1, lower.Opacity);
            Assert.Equal(0, upper.Opacity);
            Assert.True(scene.Navigation.CanGoBack);
            var veil = (Border)scene.Shell.FindName("PageVeil");
            await scene.UntilMovingAsync(_ => upper.Opacity > .4);
            Assert.Equal(Visibility.Visible, veil.Visibility);
            Assert.InRange((1 - veil.Opacity) * (1 - upper.Opacity), 0, .20);
            await scene.UntilRestAsync();
            Assert.False(calendar.IsLoaded);
            await scene.BackToAsync(calendar);
            Assert.True(detail.IsLoaded && !upper.IsHitTestVisible);
            await scene.UntilMovingAsync(t => style == DesktopVisualStyle.Fluent10 ? t.ScaleX > 1 : t.TranslateX < 0);
            await scene.UntilRestAsync();
            Assert.False(detail.IsLoaded);
            Assert.Equal(Visibility.Collapsed, veil.Visibility);
            Assert.False(scene.Navigation.CanGoBack);
        }, CatalogSource());

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task CalendarEarlyBackRetracesTheVisibleLayerWithoutLoadingTheScheduleAgain(DesktopVisualStyle style)
    {
        var reads = 0;
        var source = new Source
        {
            Schedule = (_, _) => { reads++; return Task.FromResult(new List<Anime> { Item(42) }); },
            Detail = (id, _) => Task.FromResult<Anime?>(Item(id)),
        };
        return InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var lower = scene.Frame;
            var calendar = Assert.IsType<CurrentSeasonPage>(lower.Content);
            await calendar.PendingActivation;
            var before = reads;
            scene.Navigation.Navigate(typeof(AnimeDetailPage), 42);
            var upper = scene.Frame;
            await scene.UntilMovingAsync(_ => upper.Opacity > .42);
            var t = (CompositeTransform)upper.RenderTransform;
            var pose = (upper.Opacity, t.TranslateX, t.ScaleX);
            scene.Navigation.GoBack();
            Assert.Same(calendar, scene.Frame.Content);
            Assert.False(scene.Navigation.CanGoBack);
            Assert.Same(t, upper.RenderTransform);
            Assert.Equal(pose, (upper.Opacity, t.TranslateX, t.ScaleX));
            Assert.False(lower.IsHitTestVisible || upper.IsHitTestVisible);
            await UnoVisualEvidence.WaitForAsync(() => upper.Opacity < pose.Opacity * .85);
            await scene.UntilRestAsync();
            Assert.Equal(before, reads);
            Assert.Null(upper.Content);
            Assert.Null(upper.RenderTransform);
        }, source);
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    public async Task CalendarDetailLoadingHasABoundedHandoffAndRespectsReducedMotion(DesktopVisualStyle style, bool reduced)
    {
        var data = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await InShellAsync(style, !reduced, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var calendar = (CurrentSeasonPage)scene.Frame.Content;
            await UnoVisualEvidence.WaitForAsync(() => calendar.IsLoaded && calendar.ActualWidth > 0);
            await calendar.PendingActivation;
            scene.Navigation.Navigate(typeof(AnimeDetailPage), 42);
            var detail = (AnimeDetailPage)scene.Frame.Content;
            try
            {
                Assert.True(calendar.IsLoaded);
                if (reduced)
                {
                    // 只等布局，不等远端详情返回；首次布局之后即可直接操作加载页。
                    await UnoVisualEvidence.WaitForAsync(() => detail.IsLoaded && detail.ActualWidth > 0);
                    Assert.False(calendar.IsLoaded);
                    Assert.True(scene.AtRest);
                }
                await UnoVisualEvidence.WaitForAsync(() => !calendar.IsLoaded && scene.AtRest && detail.IsLoaded
                    && ((Grid)detail.FindName("LoadingOverlay")).Visibility == Visibility.Visible);
                Assert.False(data.Task.IsCompleted);
                scene.ClickSidebar(1);
                data.SetResult(Item(42));
                await scene.UntilRestAsync();
                Assert.False(detail.IsLoaded);
                Assert.IsType<SearchStatePage>(scene.Frame.Content);
                Assert.Equal(Visibility.Collapsed, ((Border)scene.Shell.FindName("PageVeil")).Visibility);
            }
            finally { data.TrySetResult(Item(42)); await detail.PendingActivation; }
        }, CatalogSource(data.Task));
    }

    private static Source CatalogSource(Task<Anime?>? details = null) => new()
    {
        Seasonal = _ => Task.FromResult(new List<Anime> { Item(42) }),
        Schedule = (_, _) => Task.FromResult(new List<Anime> { Item(42) }),
        Detail = (_, _) => details ?? Task.FromResult<Anime?>(Item(42)),
    };

    private static async Task<AnimeCard> OpenCatalogAsync(Scene scene, int id = 42)
    {
        scene.Navigation.NavigateTopLevel(typeof(PastSeasonPage));
        var catalog = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
        AnimeCard? Card() => UnoVisualEvidence.Descendants(catalog).OfType<AnimeCard>()
            .FirstOrDefault(c => c.IsLoaded && c.ActualWidth > 0 && c.Anime?.ID == id);
        await UnoVisualEvidence.WaitForAsync(() => Card() != null && scene.AtRest);
        return Card()!;
    }
}
