using AniMeido.App;
using AniMeido.App.Controls;
using AniMeido.App.Services;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Reflection;
using Windows.Foundation;
using Xunit;
using Xunit.Abstractions;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using AniMeido.Plugin.Base.Views.Controls;
using static AniMeido.Desktop.Tests.DesktopBackNavigationTests;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed partial class DesktopFluentPageTransitionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", false)]
    [InlineData("Light", true)]
    [InlineData("Dark", true)]
    public Task ExpandedPaperKeepsTheCoverAndBackgroundAcrossOverlayRemoval(string appearance, bool slow)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var cache = new DesktopManagedImageLifetimeTests.CachedImage(false, 240, 360);
            var item = Item(cache.Id) with { CoverURL = cache.Url };
            var reply = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!slow) reply.SetResult(item);
            var source = new Source { Seasonal = _ => Task.FromResult(new List<Anime> { item }), Detail = (_, _) => reply.Task };
            await RunShellAsync(root, DesktopVisualStyle.Paper, true, async scene =>
            {
                var host = (Grid)scene.Shell.FindName("PageHost");
                scene.Navigation.NavigateTopLevel(typeof(PastSeasonPage));
                var catalog = (PastSeasonPage)scene.Frame.Content;
                AnimeCard? Card() => UnoVisualEvidence.Descendants(catalog).OfType<AnimeCard>().FirstOrDefault(c => c.IsLoaded && c.Anime?.ID == cache.Id
                    && c.DisplayedCover is BitmapSource { PixelWidth: > 0 });
                await UnoVisualEvidence.WaitForAsync(() => Card() is not null && scene.AtRest);
                new DesktopTestMouse(scene.Shell).Click(Card()!);
                var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
                var layer = (Canvas)detail.FindName("PaperMotionLayer");
                var cover = (Border)detail.FindName("CoverSection");
                var loader = (Grid)detail.FindName("LoadingOverlay");
                var synopsis = (StackPanel)detail.FindName("SynopsisSection");
                // 纸面铺满后会立即清掉缩放。按渲染帧捕获交接点，避免轮询跨过最后一帧。
                var expanded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Observe(object? sender, object args)
                {
                    if (layer.Children.FirstOrDefault()?.RenderTransform is CompositeTransform { ScaleX: > .98 })
                        expanded.TrySetResult();
                }
                CompositionTarget.Rendering += Observe;
                try { await expanded.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
                finally { CompositionTarget.Rendering -= Observe; }
                var backdrop = ((SolidColorBrush)((Border)detail.FindName("DetailBackdrop")).Background).Color;
                var samples = new List<(int B, int G, int R)>();
                var elapsed = Stopwatch.StartNew();
                bool sawBodyFade = false;
                bool removed;
                do
                {
                    if (slow && loader.Visibility == Visibility.Visible) reply.TrySetResult(item);
                    sawBodyFade |= synopsis.Opacity is > 0 and < 1;
                    removed = layer.Children.Count == 0;
                    var bitmap = new RenderTargetBitmap();
                    await bitmap.RenderAsync(host);
                    var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                    int i = (bitmap.PixelWidth * 16 + bitmap.PixelWidth / 2) * 4;
                    Assert.InRange(Math.Abs(pixels[i] - backdrop.B) + Math.Abs(pixels[i + 1] - backdrop.G) + Math.Abs(pixels[i + 2] - backdrop.R), 0, 6);
                    var p = cover.TransformToVisual(host).TransformPoint(new(cover.ActualWidth / 2, cover.ActualHeight / 2));
                    i = (bitmap.PixelWidth * (int)p.Y + (int)p.X) * 4;
                    samples.Add((pixels[i], pixels[i + 1], pixels[i + 2]));
                    await Task.Delay(12);
                } while (!removed && elapsed.Elapsed < TimeSpan.FromSeconds(3));
                Assert.True(removed && sawBodyFade);
                Assert.Equal(1, synopsis.Opacity);
                // 测试封面是纯深蓝；同一张图在两层交接时也应保持深蓝。
                Assert.True(samples.All(s => s.R <= 5 && s.G <= 5 && Math.Abs(s.B - 139) <= 5),
                    $"封面中心逐帧 BGR：{string.Join(", ", samples)}");
            }, source, appearance);
        });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task NewPageCompositesAboveTheOldInBothFrameOrders(string appearance)
        => InShellAsync(DesktopVisualStyle.Fluent11, true, async scene =>
        {
            var host = (Grid)scene.Shell.FindName("PageHost");
            var veil = (Border)scene.Shell.FindName("PageVeil");
            var paper = ((SolidColorBrush)veil.Background).Color;
            Paint(Microsoft.UI.Colors.Red);
            foreach (int index in new[] { 1, 0 })
            {
                scene.ClickSidebar(index);
                Paint(index == 1 ? Microsoft.UI.Colors.Blue : Microsoft.UI.Colors.Red);
                await UnoVisualEvidence.WaitForAsync(() => scene.Frame.Opacity is > .2 and < .7);
                Assert.False(veil.IsHitTestVisible);
                var next = scene.Frame.Opacity;
                var neutral = (1 - next) * veil.Opacity;
                var previous = 1 - next - neutral;
                var image = new RenderTargetBitmap();
                await image.RenderAsync(host);
                var pixels = (await image.GetPixelsAsync()).ToArray();
                var i = (image.PixelWidth * (image.PixelHeight / 2) + image.PixelWidth / 2) * 4;
                // 两页之间现在有一层主题底色。验证三层实际合成结果，交换 Frame 后顺序也不变。
                Assert.InRange(Math.Abs(pixels[i] - (paper.B * neutral + 255 * (index == 1 ? next : previous))), 0, 4);
                Assert.InRange(Math.Abs(pixels[i+1] - paper.G * neutral), 0, 4);
                Assert.InRange(Math.Abs(pixels[i+2] - (paper.R * neutral + 255 * (index == 1 ? previous : next))), 0, 4);
                await scene.UntilRestAsync();
                Assert.Equal(Visibility.Collapsed, veil.Visibility);
            }
            void Paint(Windows.UI.Color color) => ((Page)scene.Frame.Content).Content = new Border { Background = new SolidColorBrush(color) };
        }, appearance: appearance);

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task PaperSidebarRevealsSolidNewPageFromTheSidebarWithoutMovingItsContents(string appearance)
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var host = (Grid)scene.Shell.FindName("PageHost");
            Paint(Microsoft.UI.Colors.Red);
            foreach (int index in new[] { 1, 0 })
            {
                scene.ClickSidebar(index);
                Paint(index == 1 ? Microsoft.UI.Colors.Blue : Microsoft.UI.Colors.Red);
                await scene.UntilPaperRevealAsync();
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(host);
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                var row = bitmap.PixelWidth * (bitmap.PixelHeight / 2);
                AssertPixel(row + bitmap.PixelWidth / 12, index == 1);
                AssertPixel(row + bitmap.PixelWidth * 11 / 12, index == 0);
                await scene.UntilRestAsync();

                void AssertPixel(int pixel, bool blue)
                {
                    Assert.Equal(blue ? 255 : 0, pixels[pixel * 4]);
                    Assert.Equal(blue ? 0 : 255, pixels[pixel * 4 + 2]);
                }
            }
            void Paint(Windows.UI.Color color) => ((Page)scene.Frame.Content).Content = new Border { Background = new SolidColorBrush(color) };
        }, appearance: appearance);

    [Fact]
    public void PaperEdgeBrakesAtTheSamePlaceRegardlessOfFrameRate()
    {
        var half = PaperTravel.Start.Advance(160, opening: true);
        Assert.Equal(.5, half.Coverage, 6);
        var still = half.Advance(12, opening: false);
        Assert.Equal(0, still.Speed, 6);
        Assert.InRange(still.Coverage, .50, .53);
        Assert.Equal(.5, still.Advance(12, opening: false).Coverage, 6);
        Assert.Equal(half.Advance(40, false).Coverage, half.Advance(8, false).Advance(8, false).Advance(24, false).Coverage, 6);
        var stopped = half.Advance(12, false).Advance(6, true).Advance(6, false);
        Assert.Equal(0, stopped.Speed, 6);
        Assert.Equal(0, stopped.Advance(500, false).Coverage);
        Assert.Equal(1, stopped.Advance(500, true).Coverage);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task PaperShadowFollowsTheEdgeAndDisappearsWhenMotionIsDisabled(string appearance)
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var host = (Grid)scene.Shell.FindName("PageHost");
            var shadow = Assert.IsType<Border>(scene.Shell.FindName("PaperEdge"));
            Assert.False(shadow.IsHitTestVisible);
            Assert.Equal(Visibility.Collapsed, shadow.Visibility);
            PaintWhite();
            scene.ClickSidebar(1);
            PaintWhite();
            await UnoVisualEvidence.WaitForAsync(() => scene.Frame.Clip is { } edge && scene.Frame.ActualWidth > 0
                && edge.Rect.Width / scene.Frame.ActualWidth is > .035 and < .18);
            var rising = shadow.Opacity;
            await scene.UntilPaperRevealAsync();
            Assert.InRange(rising, .001, shadow.Opacity - .001);
            var sheet = scene.Frame;
            var offset = Assert.IsType<TranslateTransform>(shadow.RenderTransform);
            Assert.Equal(sheet.Clip.Rect.Width, offset.X, 2);
            var image = new RenderTargetBitmap();
            await image.RenderAsync(host);
            var pixels = (await image.GetPixelsAsync()).ToArray();
            int row = image.PixelWidth * (image.PixelHeight / 2) * 4;
            var stripe = Enumerable.Range(0, image.PixelWidth).Where(x => pixels[row + x * 4] < 252).ToArray();
            Assert.InRange(stripe.Length, 1, 24);
            Assert.True(stripe[0] > 0 && stripe[^1] < image.PixelWidth - 1);
            scene.ClickSidebar(0);
            Assert.Equal(sheet.Clip.Rect.Width, offset.X, 2);
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.Equal(Visibility.Collapsed, shadow.Visibility);
            Assert.Null(sheet.Content);
            Assert.True(scene.AtRest && scene.Frame.IsHitTestVisible);
            void PaintWhite() => ((Page)scene.Frame.Content).Content = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White) };
        }, appearance: appearance);

    [Fact]
    public Task PaperReturnPreservesScrollWithoutSendingANewArrival()
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            scene.Navigation.NavigateTopLevel(typeof(VisitPage));
            await scene.UntilRestAsync();
            var first = Assert.IsType<VisitPage>(scene.Frame.Content);
            first.View.ChangeView(null, 145, null, true);
            await UnoVisualEvidence.WaitForAsync(() => first.View.VerticalOffset > 0);
            var scroll = first.View.VerticalOffset;
            scene.ClickSidebar(1);
            await scene.UntilPaperRevealAsync();
            scene.Navigation.NavigateTopLevel(typeof(VisitPage));
            await scene.UntilRestAsync();
            Assert.Same(first, scene.Frame.Content);
            Assert.Equal(1, first.Visits);
            Assert.Equal(scroll, first.View.VerticalOffset);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task SidebarResumesAfterAnExpensiveFrameWithoutSkippingTheReveal(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(1);
            var layer = scene.Frame;
            await UnoVisualEvidence.WaitForAsync(() => layer.Clip != null || layer.RenderTransform != null);
            double Visible() => layer.Clip == null ? layer.Opacity : layer.Clip.Rect.Width / layer.ActualWidth;
            var before = Visible();
            var first = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(object? sender, object args) => first.TrySetResult(Visible());
            CompositionTarget.Rendering += Observe;
            try
            {
                // 一批本地封面解码占用一帧时，恢复后不能一帧就把旧页面换完。
                Thread.Sleep(140);
                var after = await first.Task.WaitAsync(TimeSpan.FromSeconds(2));
                Assert.InRange(after - before, 0, style == DesktopVisualStyle.Paper ? .16 : .38);
            }
            finally { CompositionTarget.Rendering -= Observe; }
            await scene.UntilRestAsync();
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task FirstCatalogLayoutDoesNotSpendThePendingContentGracePeriod(DesktopVisualStyle style)
    {
        var data = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        return InShellAsync(style, true, async scene =>
        {
            try
            {
                scene.ClickSidebar(2);
                var catalog = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
                // 模拟首次创建模板时 UI 线程被占用。调度器恢复后，资料尚未就绪，不应先展开空工具栏。
                Thread.Sleep(220);
                await UnoVisualEvidence.WaitForAsync(() => catalog.IsLoaded && catalog.ActualWidth > 0);
                await Task.Delay(50);
                Assert.Null(catalog.LoadSurface.ReadyTarget);
                Assert.Equal(0, scene.Frame.Opacity);
                data.SetResult([Item(42)]);
                await UnoVisualEvidence.WaitForAsync(() => catalog.LoadSurface.ReadyTarget != null);
                await scene.UntilRestAsync();
                Assert.Same(catalog, scene.Frame.Content);
            }
            finally { data.TrySetResult([]); }
        }, new Source { Seasonal = _ => data.Task });
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task SidebarReturnKeepsTheRealCatalogFilterAndScrollPosition(DesktopVisualStyle style)
    {
        var calls = 0;
        var source = new Source { Seasonal = _ =>
        {
            calls++;
            return Task.FromResult(Enumerable.Range(1, 64).Select(i => Item(i) with
                { Title = i % 2 == 0 ? $"群星 {i}" : $"远行 {i}" }).ToList());
        } };
        return InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(2);
            var page = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
            await scene.UntilRestAsync();
            var search = (AutoSuggestBox)page.FindName("FilterBox");
            var scroll = (ScrollViewer)page.FindName("CatalogScroller");
            var toggle = (ToggleSwitch)page.FindName("HideCompletedSwitch");
            search.Text = "群星";
            toggle.IsOn = true;
            await UnoVisualEvidence.WaitForAsync(() => page.ViewModel.Query == "群星"
                && page.ViewModel.Entries.Count == 32 && scroll.ScrollableHeight > 500);
            scroll.ChangeView(null, 480, null, true);
            await UnoVisualEvidence.WaitForAsync(() => scroll.VerticalOffset > 400);
            var before = scroll.VerticalOffset;
            var requests = calls;
            scene.ClickSidebar(1);
            if (style == DesktopVisualStyle.Paper) await scene.UntilPaperRevealAsync();
            else await scene.UntilMovingAsync(_ => true);
            scene.ClickSidebar(2);
            await scene.UntilRestAsync();
            Assert.Same(page, scene.Frame.Content);
            Assert.Equal("群星", search.Text);
            Assert.True(toggle.IsOn && page.ViewModel.HideCompleted);
            Assert.Equal(32, page.ViewModel.Entries.Count);
            Assert.InRange(Math.Abs(scroll.VerticalOffset - before), 0, .5);
            Assert.Equal(requests, calls);
        }, source);
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    public Task OnlyAnActualTopLevelCanReverseAfterComingBackFromDetails(DesktopVisualStyle style, bool topLevel)
        => InShellAsync(style, true, async scene =>
        {
            if (topLevel) scene.ClickSidebar(1);
            else
            {
                scene.Navigation.Navigate(typeof(SearchStatePage), 32);
                scene.Navigation.ClearBackStack(); // 清空历史也不能把同类型的详情变成顶层。
            }
            await scene.UntilRestAsync();
            var first = Assert.IsType<SearchStatePage>(scene.Frame.Content);
            first.Query.Text = "回到原页";
            scene.Navigation.Navigate(typeof(VisitPage), 99);
            await scene.UntilRestAsync();
            await scene.BackToAsync(first);
            await scene.UntilRestAsync();
            Assert.False(scene.Navigation.CanGoBack);

            scene.ClickSidebar(0);
            if (style == DesktopVisualStyle.Paper) await scene.UntilPaperRevealAsync();
            else await scene.UntilMovingAsync(_ => true);
            scene.ClickSidebar(1);
            await scene.UntilRestAsync();
            var result = Assert.IsType<SearchStatePage>(scene.Frame.Content);
            Assert.Equal(topLevel, ReferenceEquals(first, result));
            Assert.Equal(topLevel ? "回到原页" : "", result.Query.Text);
            Assert.False(scene.Navigation.CanGoBack);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, .25)]
    [InlineData(DesktopVisualStyle.Paper, .61)]
    [InlineData(DesktopVisualStyle.Fluent11, .28)]
    [InlineData(DesktopVisualStyle.Fluent10, .56)]
    public Task ThirdSidebarDestinationStartsWithTheVisibleFrameInsteadOfFlashingOnePage(DesktopVisualStyle style, double fraction)
        => InShellAsync(style, true, async scene =>
        {
            var host = (Grid)scene.Shell.FindName("PageHost");
            Paint(Microsoft.UI.Colors.Red);
            scene.ClickSidebar(1);
            Paint(Microsoft.UI.Colors.Blue);
            await UnoVisualEvidence.WaitForAsync(() => scene.Frame.Clip is { } clip
                ? clip.Rect.Width > scene.Frame.ActualWidth * fraction
                : style != DesktopVisualStyle.Paper && scene.Frame.Opacity > fraction && scene.Frame.Opacity < .95);
            var before = await SampleAsync();
            Assert.True(before.Left.B > 20 && before.Right.R > 10);
            scene.Navigation.NavigateTopLevel(typeof(VisitPage));
            Paint(Microsoft.UI.Colors.Lime);
            var still = Assert.Single(host.Children.OfType<DesktopStillFrame>());
            Assert.False(still.IsHitTestVisible);
            Assert.Equal(host.ActualWidth, still.ActualWidth);
            Assert.Equal(host.ActualHeight, still.ActualHeight);
            var first = await SampleAsync();
            Assert.Equal(before, first);
            Assert.False(scene.Navigation.CanGoBack);
            await scene.UntilRestAsync();
            var last = await SampleAsync();
            Assert.Equal(Microsoft.UI.Colors.Lime, last.Left);
            Assert.Equal(Microsoft.UI.Colors.Lime, last.Right);
            Assert.Single(host.Children.OfType<Frame>(), f => f.Content != null);
            Assert.Empty(host.Children.OfType<DesktopStillFrame>());

            void Paint(Windows.UI.Color color)
            {
                ((Page)scene.Frame.Content).Content = new Border { Background = new SolidColorBrush(color) };
                scene.Shell.UpdateLayout();
            }

            async Task<(Windows.UI.Color Left, Windows.UI.Color Right)> SampleAsync()
            {
                using var frame = new RenderTargetBitmap();
                await frame.RenderAsync(host);
                var pixels = (await frame.GetPixelsAsync()).ToArray();
                var row = frame.PixelWidth * (frame.PixelHeight / 2);
                return (Read(row + frame.PixelWidth / 10), Read(row + frame.PixelWidth * 9 / 10));
                Windows.UI.Color Read(int i)
                    => Windows.UI.Color.FromArgb(pixels[i * 4 + 3], pixels[i * 4 + 2], pixels[i * 4 + 1], pixels[i * 4]);
            }
        });

    [Fact]
    public Task InterruptingTheThirdSheetReusesTheRealPageAndNeverStacksStillFrames()
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var host = (Grid)scene.Shell.FindName("PageHost");
            scene.ClickSidebar(1);
            await scene.UntilPaperRevealAsync();
            var middle = scene.Frame;
            var original = middle.Clip.Rect.Width >= middle.ActualWidth / 2
                ? middle.Content : host.Children.OfType<Frame>().Single(f => f != middle).Content;
            scene.Navigation.NavigateTopLevel(typeof(VisitPage));
            await scene.UntilPaperRevealAsync();
            Assert.Single(host.Children.OfType<DesktopStillFrame>());
            scene.Navigation.NavigateTopLevel(original.GetType());
            Assert.Same(original, scene.Frame.Content);
            await UnoVisualEvidence.WaitForAsync(() => !host.Children.OfType<DesktopStillFrame>().Any());
            Assert.True(scene.AtRest);
            Assert.False(scene.Navigation.CanGoBack);

            scene.Navigation.NavigateTopLevel(typeof(VisitPage));
            await scene.UntilPaperRevealAsync();
            scene.Navigation.NavigateTopLevel(original is SearchStatePage ? typeof(DetailStatePage) : typeof(SearchStatePage));
            await scene.UntilPaperRevealAsync();
            Assert.Single(host.Children.OfType<DesktopStillFrame>());
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.Empty(host.Children.OfType<DesktopStillFrame>());
            Assert.True(scene.AtRest);
            Assert.Single(host.Children.OfType<Frame>(), f => f.Content != null);
        });

    [Fact]
    public Task PaperRapidThirdDestinationCannotResumeAParameterizedDetailAsATopLevel()
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            scene.Navigation.Navigate(typeof(VisitPage), 32);
            await scene.UntilRestAsync();
            var detail = scene.Frame.Content;
            scene.ClickSidebar(1);
            scene.ClickSidebar(0);
            scene.Navigation.NavigateTopLevel(typeof(VisitPage));
            await scene.UntilRestAsync();
            Assert.NotSame(detail, scene.Frame.Content);
            Assert.Equal(1, Assert.IsType<VisitPage>(scene.Frame.Content).Visits);
            Assert.False(scene.Navigation.CanGoBack);
        });

    public sealed class VisitPage : Page, INavigationAware
    {
        public int Visits { get; private set; }
        public ScrollViewer View { get; } = new() { Height = 300, Content = new Border { Height = 2000 } };
        public VisitPage() => Content = View;
        public Task OnNavigatedToAsync(object? parameter)
        {
            Visits++;
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("Light", .15)]
    [InlineData("Dark", .65)]
    public Task PaperReturnKeepsBothPagesAndTheExactEdgeUntilItCloses(string appearance, double after)
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var home = scene.Frame;
            var original = Assert.IsType<DetailStatePage>(home.Content);
            var action = new Button { Content = "原页" };
            original.Content = action;
            scene.Shell.UpdateLayout();
            scene.ClickSidebar(1);
            var sheet = scene.Frame;
            var list = Assert.IsType<SearchStatePage>(sheet.Content);
            await UnoVisualEvidence.WaitForAsync(() => sheet.Clip is { } c && c.Rect.Width > sheet.ActualWidth * after);
            var clip = sheet.Clip;
            var edge = clip.Rect;

            scene.ClickSidebar(0);
            Assert.Same(home, scene.Frame);
            Assert.Same(original, home.Content);
            Assert.Same(list, sheet.Content);
            Assert.Same(clip, sheet.Clip);
            Assert.Equal(edge, sheet.Clip.Rect);
            Assert.True(Canvas.GetZIndex(sheet) > Canvas.GetZIndex(home));
            Assert.False(sheet.IsHitTestVisible);
            Assert.True(list.Query.IsEnabled && action.IsEnabled);
            Assert.False(scene.Navigation.CanGoBack);
            await UnoVisualEvidence.WaitForAsync(() => sheet.Content == null);
            Assert.True(scene.AtRest && home.IsHitTestVisible);
            Assert.Null(sheet.Clip);
            Assert.Same(original, home.Content);

            scene.ClickSidebar(1);
            Assert.NotSame(list, scene.Frame.Content);
            await scene.UntilRestAsync();
        }, appearance: appearance);

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task PaperSelectionMovesBehindStationaryCaptionsAndTurnsFromItsVisiblePosition(string appearance)
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var pane = (Grid)scene.Shell.FindName("NavigationPane");
            var items = (StackPanel)scene.Shell.FindName("NavigationItems");
            var first = Assert.IsType<DesktopShellNavigationItem>(items.Children[0]);
            var next = Assert.IsType<DesktopShellNavigationItem>(items.Children[1]);
            var plate = Assert.IsType<Border>(scene.Shell.FindName("PaperSelectionPlate"));
            var firstCaption = Find<TextBlock>(first, t => t.Text == first.Caption);
            var nextCaption = Find<TextBlock>(next, t => t.Text == next.Caption);
            double Center(FrameworkElement element)
                => element.TransformToVisual(pane).TransformPoint(new Point(0, element.ActualHeight / 2)).Y;
            var start = Center(first);
            var end = Center(next);
            var labels = (Center(firstCaption), Center(nextCaption));
            Assert.False(plate.IsHitTestVisible);
            Assert.Equal(Visibility.Collapsed, plate.Visibility);

            scene.ClickSidebar(1);
            scene.Shell.UpdateLayout();
            Assert.True(next.IsChecked);
            Assert.Equal(Visibility.Visible, plate.Visibility);
            // 从 Collapsed 切出时尚未安排首帧，先核对指定的矩形，排版后再看实际绘制。
            double RequestedCenter() => plate.TransformToVisual(pane).TransformPoint(new Point(0, plate.Height / 2)).Y;
            Assert.Equal(next.ActualHeight, plate.Height);
            Assert.InRange(Math.Abs(RequestedCenter() - start), 0, 1);
            await UnoVisualEvidence.WaitForAsync(() => plate.ActualHeight > 0 && Center(plate) > start + 7 && Center(plate) < end - 6);
            Assert.Equal(labels, (Center(firstCaption), Center(nextCaption)));
            Assert.Equal(0, next.SelectionIndicatorWidth);
            var fill = Assert.IsType<SolidColorBrush>(plate.Background).Color;
            Assert.True(fill.A > 0);
            var image = new RenderTargetBitmap();
            await image.RenderAsync(pane);
            var pixels = (await image.GetPixelsAsync()).ToArray();
            var y = (int)Center(plate);
            var x = (int)(pane.ActualWidth - 18);
            var offset = (y * image.PixelWidth + x) * 4;
            Assert.InRange(Math.Abs(pixels[offset] - fill.B), 0, 2);
            var turning = Center(plate);
            scene.ClickSidebar(0);
            scene.Shell.UpdateLayout();
            Assert.InRange(Math.Abs(RequestedCenter() - turning), 0, 1);
            Assert.True(first.IsChecked);
            Assert.Equal(labels, (Center(firstCaption), Center(nextCaption)));
            await UnoVisualEvidence.WaitForAsync(() => plate.Visibility == Visibility.Collapsed);
            var surface = Find<Border>(first, b => b.Name == "NavigationSurface");
            Assert.Same(DesktopButtonSurfaceMotion.GetFill(surface), surface.Background);
            Assert.Null(plate.RenderTransform);

            scene.ClickSidebar(1);
            Assert.Equal(Visibility.Visible, plate.Visibility);
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.Equal(Visibility.Collapsed, plate.Visibility);
            Assert.Null(plate.RenderTransform);
            surface = Find<Border>(next, b => b.Name == "NavigationSurface");
            Assert.Same(DesktopButtonSurfaceMotion.GetFill(surface), surface.Background);
            scene.ClickSidebar(0);
            Assert.Equal(Visibility.Collapsed, plate.Visibility);
        }, appearance: appearance);

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, "Light")]
    [InlineData(DesktopVisualStyle.Fluent11, "Dark")]
    public Task FluentIndicatorGlidesFromItsVisiblePositionAndStopsWhenMotionIsDisabled(DesktopVisualStyle style, string appearance)
        => InShellAsync(style, true, async scene =>
        {
            var pane = (Grid)scene.Shell.FindName("NavigationPane");
            var items = (StackPanel)scene.Shell.FindName("NavigationItems");
            var first = Find<Border>(items.Children[0], b => b.Name == "SelectionIndicator");
            var next = Find<Border>(items.Children[1], b => b.Name == "SelectionIndicator");
            double Center(Border b) => b.TransformToVisual(pane).TransformPoint(new Point(0, b.ActualHeight / 2)).Y;
            var start = Center(first);
            var end = Center(next);
            Assert.True(end > start + 24);
            scene.ClickSidebar(1);
            Assert.InRange(Math.Abs(Center(next) - start), 0, 1);
            await UnoVisualEvidence.WaitForAsync(() => Center(next) > start + 5 && Center(next) < end - 5);
            await CheckPaintedMarkerAsync();
            await UnoVisualEvidence.WaitForAsync(() => Center(next) > end - 5);
            var turning = Center(next);
            scene.ClickSidebar(0);
            Assert.InRange(Math.Abs(Center(first) - turning), 0, 1);
            // 向上返回时，下方按键的悬停底色还在淡出，不能把正经过它的标记盖掉。
            Find<Border>(items.Children[1], b => b.Name == "NavigationSurface").Background =
                new SolidColorBrush(Microsoft.UI.Colors.Gray);
            await CheckPaintedMarkerAsync();
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.Equal(start, Center(first), 1);
            Assert.Null(first.RenderTransform);
            Assert.Null(next.RenderTransform);
            scene.ClickSidebar(1);
            Assert.Equal(end, Center(next), 1);
            Assert.Null(next.RenderTransform);

            async Task CheckPaintedMarkerAsync()
            {
                var image = new RenderTargetBitmap();
                await image.RenderAsync(pane);
                var pixels = (await image.GetPixelsAsync()).ToArray();
                var accent = ((SolidColorBrush)Application.Current.Resources["DesktopAccentBrush"]).Color;
                var count = 0;
                for (var y = 0; y < image.PixelHeight; y++)
                    for (var x = 0; x < 16; x++)
                    {
                        var i = (y * image.PixelWidth + x) * 4;
                        if (pixels[i] == accent.B && pixels[i + 1] == accent.G && pixels[i + 2] == accent.R) count++;
                    }
                Assert.True(count >= 12, $"标记跨过两行的间隙时不能被裁掉，实际仅 {count} 个强调色像素。");
            }
        }, appearance: appearance);

    [Fact]
    public void FluentMotionPreservesVelocityAcrossReversalsAndSkippedFrames()
    {
        var opening = default(FluentTravel).Advance(80, true);
        Assert.InRange(opening.Movement, .55, .85);
        Assert.True(opening.Opacity > .9);
        Assert.Equal(opening, opening.Advance(0, false));
        var turning = opening.Advance(.01, false);
        Assert.True(turning.Movement > opening.Movement);
        var continuous = opening.Advance(44, false);
        var sampled = opening;
        foreach (var ms in new[] { 7, 9, 16, 12 }) sampled = sampled.Advance(ms, false);
        Assert.Equal(continuous.Movement, sampled.Movement, 10);
        Assert.Equal(continuous.Opacity, sampled.Opacity, 10);
        Assert.True(continuous.Movement < opening.Movement);
        Assert.True(continuous.Opacity < .5);
        Assert.True(continuous.Advance(150, false).Opacity < .002);
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task FluentReversalKeepsThePhysicalLayersAndResumesTheirMotion(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            var home = scene.Frame;
            var original = home.Content;
            scene.ClickSidebar(1);
            var layer = scene.Frame;
            var page = Assert.IsType<SearchStatePage>(layer.Content);
            page.Query.Text = "留在这里";
            await scene.UntilMovingAsync(_ => layer.Opacity > .5);
            var transform = Assert.IsType<CompositeTransform>(layer.RenderTransform);
            var before = Read();
            scene.ClickSidebar(0);
            Assert.Same(home, scene.Frame);
            Assert.Same(original, home.Content);
            Assert.Same(page, layer.Content);
            Assert.Equal(before, Read());
            Assert.Same(transform, layer.RenderTransform);
            Assert.False(layer.IsHitTestVisible);
            Assert.True(Canvas.GetZIndex(layer) > Canvas.GetZIndex(home));
            await UnoVisualEvidence.WaitForAsync(() => layer.Opacity < before.Opacity * .8);
            var turning = Read();
            scene.ClickSidebar(1);
            Assert.Same(layer, scene.Frame);
            Assert.Equal(turning, Read());
            Assert.Equal("留在这里", page.Query.Text);
            await scene.UntilRestAsync();
            Assert.Null(home.Content);
            Assert.Null(layer.RenderTransform);
            Assert.True(layer.IsHitTestVisible && layer.IsEnabled);
            Assert.False(scene.Navigation.CanGoBack);

            (double Opacity, double Scale, double Y) Read() => (layer.Opacity, transform.ScaleX, transform.TranslateY);
        }, appearance: "Dark");

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task FluentMidReturnReleasesTheTopLayerWhenMotionStops(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            var home = scene.Frame;
            scene.ClickSidebar(1);
            var layer = scene.Frame;
            await scene.UntilMovingAsync(_ => layer.Opacity > .7);
            scene.ClickSidebar(0);
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.Same(home, scene.Frame);
            Assert.Null(layer.Content);
            Assert.Null(layer.RenderTransform);
            Assert.True(scene.AtRest && home.IsHitTestVisible);
            await Task.Delay(310);
            Assert.True(scene.AtRest);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task SidebarEarlyReturnCancelsPendingEntryWithoutRecreatingThePage(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            var original = scene.Frame.Content;
            scene.ClickSidebar(1);
            var pending = scene.Frame;
            scene.ClickSidebar(0);
            Assert.Same(original, scene.Frame.Content);
            Assert.Null(pending.Content);
            Assert.True(scene.AtRest && scene.Frame.IsHitTestVisible);
            await Task.Delay(220);
            Assert.Same(original, scene.Frame.Content);
            Assert.True(scene.AtRest);
        });

    [Fact]
    public Task PaperReopeningWhileClosingPreservesTheFieldAndHonorsReducedMotion()
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var home = scene.Frame;
            scene.ClickSidebar(1);
            var sheet = scene.Frame;
            var list = Assert.IsType<SearchStatePage>(sheet.Content);
            list.Query.Text = "星空";
            await UnoVisualEvidence.WaitForAsync(() => sheet.Clip is { } clip && clip.Rect.Width > sheet.ActualWidth * .55);
            var edge = sheet.Clip.Rect.Width;
            scene.ClickSidebar(0);
            await UnoVisualEvidence.WaitForAsync(() => sheet.Clip is { } clip && clip.Rect.Width < edge * .8);
            var closing = sheet.Clip.Rect;
            scene.ClickSidebar(1);
            Assert.Same(sheet, scene.Frame);
            Assert.Equal(closing, sheet.Clip.Rect);
            Assert.Same(list, sheet.Content);
            Assert.Equal("星空", list.Query.Text);
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.True(scene.AtRest && sheet.IsHitTestVisible && sheet.IsEnabled);
            Assert.Null(home.Content);
            Assert.Same(list, sheet.Content);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task SidebarUnderlayRemainsFullColorButRejectsFocusAndPointerInput(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(1);
            var sheet = scene.Frame;
            var query = Assert.IsType<SearchStatePage>(sheet.Content).Query;
            if (style == DesktopVisualStyle.Paper) await scene.UntilPaperRevealAsync();
            else await scene.UntilMovingAsync(_ => true);
            await scene.UntilRestAsync();
            Assert.True(query.Focus(FocusState.Keyboard));
            scene.ClickSidebar(0);
            Assert.True(query.IsEnabled);
            Assert.False(sheet.IsHitTestVisible);
            Assert.NotSame(query, Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(scene.Shell.XamlRoot!));
            query.Focus(FocusState.Keyboard);
            Assert.NotSame(query, Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(scene.Shell.XamlRoot!));
            await scene.UntilRestAsync();
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    public async Task LibraryDetailHandoffReleasesTheListEvenBeforeDataAndBackRestoresTheCard(DesktopVisualStyle style, bool earlyBack)
    {
        var reply = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source { Seasonal = _ => Task.FromResult(new List<Anime> { Item(42) }), Detail = (_, _) => reply.Task };
        await InShellAsync(style, true, async scene =>
        {
            scene.Navigation.NavigateTopLevel(typeof(PastSeasonPage));
            var catalog = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
            AnimeCard? Card() => UnoVisualEvidence.Descendants(catalog).OfType<AnimeCard>().FirstOrDefault(c => c.IsLoaded && c.ActualWidth > 0 && c.Anime?.ID == 42);
            await UnoVisualEvidence.WaitForAsync(() => Card() is not null && scene.AtRest);
            var input = new DesktopTestMouse(scene.Shell);
            input.Click(Card()!);
            var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            try
            {
                Assert.True(catalog.IsLoaded);
                if (!earlyBack)
                {
                    if (style == DesktopVisualStyle.Paper)
                        await UnoVisualEvidence.WaitForAsync(() => catalog.IsLoaded && detail.IsPaperCardOpening && scene.Frame.Opacity == 1);
                    await UnoVisualEvidence.WaitForAsync(() => !catalog.IsLoaded);
                    Assert.False(reply.Task.IsCompleted);
                    await UnoVisualEvidence.WaitForAsync(() => ((Grid)detail.FindName("LoadingOverlay")).Visibility == Visibility.Visible);
                    reply.SetResult(Item(42));
                    await detail.PendingActivation;
                }
                if (style == DesktopVisualStyle.Paper)
                    ((Border)detail.FindName("DetailBackdrop")).Background = new SolidColorBrush(Microsoft.UI.Colors.Magenta);
                await scene.BackToAsync(catalog);
                if (style == DesktopVisualStyle.Paper)
                {
                    var layer = (Canvas)catalog.FindName("PaperMotionLayer");
                    await UnoVisualEvidence.WaitForAsync(() => layer.Children.FirstOrDefault()?.RenderTransform is CompositeTransform { ScaleX: > 1 });
                    var host = (Grid)scene.Shell.FindName("PageHost");
                    var background = ((SolidColorBrush)((Grid)catalog.FindName("RootGrid")).Background).Color;
                    var clock = Stopwatch.StartNew();
                    bool sampledMargin = false;
                    do
                    {
                        Assert.Equal(1, scene.Frame.Opacity);
                        Assert.Equal(1, layer.Opacity);
                        Assert.False(detail.IsLoaded);
                        // 列表边缘的留白应该一直是纸色，即使旧详情铺着不同的底色。
                        if (layer.Children.FirstOrDefault() is Border sheet && PaperCardPose.Bounds(sheet, host).Right < host.ActualWidth - 12)
                        {
                            var bitmap = new RenderTargetBitmap();
                            await bitmap.RenderAsync(host);
                            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                            var i = (bitmap.PixelWidth * (bitmap.PixelHeight / 2) + bitmap.PixelWidth - 8) * 4;
                            Assert.InRange(Math.Abs(pixels[i] - background.B) + Math.Abs(pixels[i+1] - background.G)
                                + Math.Abs(pixels[i+2] - background.R), 0, 6);
                            sampledMargin = true;
                        }
                        await Task.Delay(12);
                    } while (layer.Children.Count > 0 && clock.Elapsed < TimeSpan.FromSeconds(3));
                    Assert.Empty(layer.Children);
                    Assert.True(sampledMargin);
                }
                if (earlyBack) Assert.Equal(1, scene.Frame.Opacity);
                await UnoVisualEvidence.WaitForAsync(() => Card() is not null && !detail.IsLoaded && scene.AtRest);
                Assert.False(scene.Navigation.CanGoBack);
            }
            finally { reply.TrySetResult(Item(42)); await detail.PendingActivation; }
        }, source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PaperMovesBetweenCalendarCatalogAndOrdinaryDetail(bool slowCalendar)
    {
        var schedule = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source { Seasonal = _ => Task.FromResult(new List<Anime> { Item(42) }),
            Schedule = (_, _) => slowCalendar ? schedule.Task : Task.FromResult(new List<Anime> { Item(42) }) };
        return InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            try
            {
                scene.ClickSidebar(2);
                await scene.UntilPaperRevealAsync();
                await scene.UntilRestAsync();
                scene.ClickSidebar(3);
                var calendar = Assert.IsType<CurrentSeasonPage>(scene.Frame.Content);
                await scene.UntilPaperRevealAsync();
                await scene.UntilRestAsync();
                schedule.TrySetResult([Item(42)]);
                await calendar.PendingActivation;
                scene.Navigation.Navigate(typeof(AnimeDetailPage), 42);
                await scene.UntilMovingAsync(t => t.TranslateX > 0);
                await scene.UntilRestAsync();
                await scene.BackToAsync(calendar);
                await scene.UntilMovingAsync(t => t.TranslateX < 0);
                await scene.UntilRestAsync();
            }
            finally { schedule.TrySetResult([]); }
        }, source);
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, "Light")]
    [InlineData(DesktopVisualStyle.Fluent10, "Dark")]
    [InlineData(DesktopVisualStyle.Fluent11, "Dark")]
    [InlineData(DesktopVisualStyle.Fluent11, "Light")]
    [InlineData(DesktopVisualStyle.Paper, "Light")]
    [InlineData(DesktopVisualStyle.Paper, "Dark")]
    public Task SidebarKeepsOnlyOneOutgoingPageUntilTheIncomingSurfaceIsVisible(DesktopVisualStyle style, string appearance)
        => InShellAsync(style, true, async scene =>
        {
            var first = (Page)scene.Frame.Content;
            scene.ClickSidebar(1);
            var frames = UnoVisualEvidence.Descendants((Border)scene.Shell.FindName("Workspace")).OfType<Frame>().ToArray();
            Assert.Equal(2, frames.Count(f => f.Content is Page));
            var old = Assert.Single(frames, f => ReferenceEquals(f.Content, first));
            Assert.True(first.IsLoaded);
            Assert.False(old.IsHitTestVisible);
            Assert.Equal(1, old.Opacity);
            var incoming = Assert.Single(frames, f => f.Content is SearchStatePage);
            Assert.Equal(0, incoming.Opacity);
            Assert.False(incoming.IsHitTestVisible);
            if (style == DesktopVisualStyle.Paper) await scene.UntilPaperRevealAsync();
            else await UnoVisualEvidence.WaitForAsync(() => incoming.Opacity is > 0 and < 1);
            Assert.Equal(1, old.Opacity);
            scene.ClickSidebar(0);
            scene.ClickSidebar(1);
            await UnoVisualEvidence.WaitForAsync(() => frames.Count(f => f.Content is Page) == 1);
            Assert.IsType<SearchStatePage>(Assert.Single(frames, f => f.Content is Page).Content);
            Assert.False(first.IsLoaded);
        }, appearance: appearance);

    [Fact]
    public Task DisablingMotionDuringAnUnarrangedSwitchImmediatelyReleasesTheOldPage()
        => InShellAsync(DesktopVisualStyle.Paper, true, async scene =>
        {
            var previous = (Page)scene.Frame.Content;
            scene.ClickSidebar(1);
            Assert.Equal(0, scene.Frame.Opacity);
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.True(scene.AtRest && scene.Frame.IsHitTestVisible);
            await UnoVisualEvidence.WaitForAsync(() => !previous.IsLoaded);
            await Task.Delay(220);
            Assert.True(scene.AtRest && scene.Frame.IsHitTestVisible);
        });

    [Fact]
    [Trait("Category", "PerformanceDiagnostic")]
    public Task CatalogSwitchesMeasurePeakMemoryAndUiThreadGaps()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            // 同一套封面、固定视口，同一进程内预热后再采样。每次比较使用新的测试宿主。
            var covers = Enumerable.Range(0, 48).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 360, 540)).ToArray();
            try
            {
                var entries = covers.Select(c => Item(c.Id) with { CoverURL = c.Url }).ToList();
                await RunShellAsync(root, DesktopVisualStyle.Paper, true, async scene =>
                {
                    await SwitchAsync(null);
                    using var process = Process.GetCurrentProcess();
                    long last = 0;
                    var gaps = new List<double>();
                    process.Refresh();
                    long baseline = process.PrivateMemorySize64, peak = baseline;
                    long navigationStart = 0;
                    string direction = "";
                    var slow = new List<(string Direction, double SinceClick, double Gap)>();
                    void Sample()
                    {
                        long now = Stopwatch.GetTimestamp();
                        double gap = Stopwatch.GetElapsedTime(last, now).TotalMilliseconds;
                        gaps.Add(gap);
                        if (gap >= 50)
                            slow.Add((direction, Stopwatch.GetElapsedTime(navigationStart, now).TotalMilliseconds, gap));
                        last = now;
                        process.Refresh();
                        peak = Math.Max(peak, process.PrivateMemorySize64);
                    }
                    for (int i = 0; i < 4; i++) await SwitchAsync(Sample);
                    gaps.Sort();
                    output.WriteLine($"catalog: peak={peak / 1048576d:F1} MiB; aboveWarm={(peak-baseline)/1048576d:F1} MiB; UI p95={gaps[(int)(gaps.Count*.95)]:F1} ms; max={gaps[^1]:F1} ms; samples={gaps.Count}");
                    output.WriteLine($"slow intervals >=50ms: {slow.Count}; " + string.Join("; ", slow.Select(s =>
                        $"{s.Direction} +{s.SinceClick:F0}ms: {s.Gap:F1}ms")));
                    async Task SwitchAsync(Action? sample)
                    {
                        foreach (var type in new[] { typeof(PastSeasonPage), typeof(SearchStatePage) })
                        {
                            direction = type == typeof(PastSeasonPage) ? "enter" : "leave";
                            last = navigationStart = Stopwatch.GetTimestamp();
                            scene.Navigation.NavigateTopLevel(type);
                            var mount = Stopwatch.GetElapsedTime(navigationStart).TotalMilliseconds;
                            for (int j = 0; j < 32; j++) { await Task.Delay(16); sample?.Invoke(); }
                            if (type == typeof(PastSeasonPage))
                            {
                                var cards = UnoVisualEvidence.Descendants(scene.Frame).OfType<AnimeCard>().Count(c => c.IsLoaded && c.Anime is not null);
                                Assert.True(cards > 0);
                                if (sample is not null) output.WriteLine($"catalog entry: mount={mount:F1}ms, realized={cards}");
                            }
                        }
                    }
                }, new Source { Seasonal = _ => Task.FromResult(entries) }, "Light");
            }
            finally { foreach (var cover in covers) cover.Dispose(); }
        });
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task SidebarDrillAndBackAnimateOnlyTheCurrentContent(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            Assert.IsType<DetailStatePage>(scene.Frame.Content);
            Assert.True(scene.AtRest);

            scene.ClickSidebar(1);
            Assert.InRange(scene.Frame.Opacity, 0, .15);
            var list = Assert.IsType<SearchStatePage>(scene.Frame.Content);
            list.Query.Text = "保留筛选词";
            await scene.UntilMovingAsync(t => style == DesktopVisualStyle.Fluent10
                ? t.ScaleX is > .94 and < 1 && t.ScaleX == t.ScaleY && t.TranslateX == 0 && t.TranslateY == 0
                : t.TranslateY is > 0 and < 38 && t.TranslateX == 0 && t.ScaleX == 1);
            Assert.Equal(new Point(.5, .5), scene.Frame.RenderTransformOrigin);
            await scene.UntilRestAsync();

            var contentCenter = scene.ContentCenter();
            scene.Navigation.Navigate(typeof(DetailStatePage), 42);
            // 在让出 UI 线程之前，新内容就应处于起点；第一帧不能先在终点显现。
            Assert.InRange(scene.Frame.Opacity, 0, .15);
            var start = Assert.IsType<CompositeTransform>(scene.Frame.RenderTransform);
            if (style == DesktopVisualStyle.Fluent10) Assert.InRange(start.ScaleX, .939, .95);
            else Assert.InRange(start.TranslateX, 48, 58);
            await CheckDepthAsync(forward: true);
            await scene.UntilRestAsync();
            await scene.BackToAsync(list);
            await CheckDepthAsync(forward: false);
            await scene.UntilRestAsync();
            Assert.Equal("保留筛选词", list.Query.Text);
            Assert.False(scene.Navigation.CanGoBack);

            async Task CheckDepthAsync(bool forward)
            {
                if (style == DesktopVisualStyle.Fluent10)
                {
                    await scene.UntilMovingAsync(t => t.ScaleX == t.ScaleY && t.TranslateX == 0 && t.TranslateY == 0
                        && (forward ? t.ScaleX is > .94 and < 1 : t.ScaleX is > 1 and < 1.06));
                    var during = scene.ContentCenter();
                    Assert.InRange(Math.Abs(contentCenter.X - during.X), 0, 1);
                    Assert.InRange(Math.Abs(contentCenter.Y - during.Y), 0, 1);
                }
                else
                {
                    await scene.UntilMovingAsync(t => t.ScaleX == 1 && t.TranslateY == 0
                        && (forward ? t.TranslateX is > 0 and < 58 : t.TranslateX is > -58 and < 0));
                }
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    public Task ReducedMotionShowsTheDestinationImmediately(DesktopVisualStyle style, bool motion)
        => InShellAsync(style, motion, async scene =>
        {
            scene.ClickSidebar(1);
            var list = Assert.IsType<SearchStatePage>(scene.Frame.Content);
            Assert.True(scene.AtRest);
            scene.Navigation.Navigate(typeof(DetailStatePage), 42);
            Assert.IsType<DetailStatePage>(scene.Frame.Content);
            Assert.True(scene.AtRest);
            await scene.BackToAsync(list);
            Assert.True(scene.AtRest);
            await Task.Delay(30);
            Assert.True(scene.AtRest);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task NewNavigationReplacesAMovingPageAndChangingPreferencesSettlesIt(bool reduceMotion)
        => InShellAsync(DesktopVisualStyle.Fluent11, true, async scene =>
        {
            scene.ClickSidebar(1);
            var list = Assert.IsType<SearchStatePage>(scene.Frame.Content);
            scene.Navigation.Navigate(typeof(DetailStatePage), 42);
            await scene.UntilMovingAsync(t => t.TranslateX > 0);
            await scene.BackToAsync(list);
            await scene.UntilMovingAsync(t => t.TranslateX < 0);

            if (reduceMotion)
            {
                scene.SystemMotion = false;
                scene.Theme.RefreshSystemMotionPreference();
            }
            else
                await scene.Theme.SetVisualStyleAsync(DesktopVisualStyle.Paper);

            Assert.True(scene.AtRest);
            await Task.Delay(320);
            Assert.True(scene.AtRest);
            Assert.Same(list, scene.Frame.Content);
            Assert.False(scene.Navigation.CanGoBack);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public async Task LateLibraryCardsFadeIntoTheSlotsWithoutSlidingOffTheSkeleton(DesktopVisualStyle style)
    {
        var data = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        await InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(2);
            var catalog = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
            var body = (ScrollViewer)catalog.FindName("CatalogScroller");
            var skeleton = (ItemsRepeater)catalog.FindName("SkeletonRepeater");
            try
            {
                await scene.UntilRestAsync();
                await UnoVisualEvidence.WaitForAsync(() => skeleton.Visibility == Visibility.Visible && skeleton.Opacity >= .99);
                data.SetResult([Item(42)]);
                await UnoVisualEvidence.WaitForAsync(() => body.Opacity is > 0 and < 1);
                Assert.True(body.RenderTransform is null or CompositeTransform { ScaleX: 1, ScaleY: 1, TranslateX: 0, TranslateY: 0 });
                await UnoVisualEvidence.WaitForAsync(() => skeleton.Visibility == Visibility.Collapsed && IsAtRest(body));
            }
            finally { data.TrySetResult([]); }
        }, new Source { Seasonal = _ => data.Task });
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task SlowDetailsKeepTheFrameStillAndAnimateTheBodyWhenItsDataArrives(DesktopVisualStyle style)
        => WithSlowDetailsAsync(style, true, async (scene, page, reply) =>
        {
            var layer = (Grid)page.FindName("LoadingOverlay");
            var ring = (ProgressRing)page.FindName("LoadingRing");
            var body = (ScrollViewer)page.FindName("ContentScrollViewer");
            Assert.True(scene.AtRest);
            await UnoVisualEvidence.WaitForAsync(() => layer.Visibility == Visibility.Visible && layer.Opacity is > 0 and < 1);
            await UnoVisualEvidence.WaitForAsync(() => layer.Opacity == 1 && ring.IsActive);
            // 比导航动画留得更久，正文仍未到达。
            await Task.Delay(320);
            Assert.True(scene.AtRest);
            Assert.False(page.PendingActivation.IsCompleted);

            reply.SetResult(Item(42));
            bool sawExit = false, sawEntry = false;
            await UnoVisualEvidence.WaitForAsync(() =>
            {
                if (layer.Visibility == Visibility.Visible && layer.Opacity is > 0 and < 1)
                {
                    Assert.False(layer.IsHitTestVisible);
                    sawExit = true;
                }
                if (body.Visibility == Visibility.Visible && body.Opacity is > 0 and < 1
                    && body.RenderTransform is CompositeTransform t)
                {
                    Assert.True(scene.AtRest);
                    Assert.InRange(Math.Abs(t.TranslateX), 0, 15);
                    Assert.InRange(Math.Abs(1 - t.ScaleX), 0, .016);
                    sawEntry |= style == DesktopVisualStyle.Fluent10
                        ? t.ScaleX is > .94 and < 1 && t.ScaleY == t.ScaleX && t.TranslateX == 0
                        : t.TranslateX is > 0 and < 58 && t.ScaleX == 1;
                }
                return sawExit && sawEntry;
            });
            await UnoVisualEvidence.WaitForAsync(() => layer.Visibility == Visibility.Collapsed && IsAtRest(body));
            Assert.False(ring.IsActive);
            Assert.Equal(42, page.ViewModel.AnimeDetail?.ID);
        });

    [Fact]
    public Task SlowDetailsWithMotionDisabledReplaceTheLoadingLayerImmediately()
        => WithSlowDetailsAsync(DesktopVisualStyle.Fluent11, false, async (scene, page, reply) =>
        {
            var layer = (Grid)page.FindName("LoadingOverlay");
            var body = (ScrollViewer)page.FindName("ContentScrollViewer");
            await UnoVisualEvidence.WaitForAsync(() => layer.Visibility == Visibility.Visible);
            Assert.Equal(1, layer.Opacity);
            reply.SetResult(Item(42));
            await UnoVisualEvidence.WaitForAsync(() => body.Visibility == Visibility.Visible);
            Assert.Equal(Visibility.Collapsed, layer.Visibility);
            Assert.True(scene.AtRest && IsAtRest(body));
        });

    [Fact]
    public Task LateDetailDataDoesNotMoveOrCoverTheNewSidebarPage()
        => WithSlowDetailsAsync(DesktopVisualStyle.Fluent11, true, async (scene, page, reply) =>
        {
            var layer = (Grid)page.FindName("LoadingOverlay");
            var previousBody = (ScrollViewer)page.FindName("ContentScrollViewer");
            await UnoVisualEvidence.WaitForAsync(() => layer.IsLoaded && layer.Visibility == Visibility.Visible);
            scene.ClickSidebar(1);
            var next = Assert.IsType<SearchStatePage>(scene.Frame.Content);
            next.Query.Text = "继续搜索";
            await scene.UntilRestAsync();
            reply.SetResult(Item(42));
            await page.PendingActivation;
            Assert.Same(next, scene.Frame.Content);
            Assert.Equal("继续搜索", next.Query.Text);
            Assert.True(scene.AtRest && IsAtRest(previousBody));
            Assert.False(layer.IsLoaded);
        });

    private static Task WithSlowDetailsAsync(DesktopVisualStyle style, bool motion,
        Func<Scene, AnimeDetailPage, TaskCompletionSource<Anime?>, Task> check)
    {
        var reply = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source { Detail = (_, _) => reply.Task };
        return InShellAsync(style, motion, async scene =>
        {
            scene.Navigation.Navigate(typeof(AnimeDetailPage), 42);
            var page = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            try { await check(scene, page, reply); }
            finally
            {
                reply.TrySetResult(Item(42));
                await page.PendingActivation;
            }
        }, source);
    }

    private static Task InShellAsync(DesktopVisualStyle style, bool motion, Func<Scene, Task> check, Source? details = null, string appearance = "System")
        => UnoHeadlessTestHost.RunAsync(root => RunShellAsync(root, style, motion, check, details, appearance));

    private static async Task RunShellAsync(Grid root, DesktopVisualStyle style, bool motion, Func<Scene, Task> check, Source? details, string appearance)
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style.ToString(), ThemeSetting = appearance, PrivacyAccepted = true, AnnouncementShown = true });
            var scene = new Scene { SystemMotion = motion };
            await using var theme = new ThemeService(settings, null, () => scene.SystemMotion);
            var services = new ServiceCollection();
            NavigationService? navigation = null;
            if (details is not null)
            {
                await new AniMeido.Plugin.Base.BasePlugin().InitializeAsync(services);
                services.AddSingleton(fixture.Factory);
                services.AddSingleton<AniMeido.Contracts.Desktop.IWindowHandleProvider, HeadlessWindow>();
                services.AddSingleton<AniMeido.Contracts.Desktop.IAppWindowActivationService, HeadlessWindow>();
                services.AddSingleton(sp => new ScreenshotArchiveService(sp.GetRequiredService<ArchiveService>(), null!, null!, null!));
                services.AddSingleton<IAnimeDataSource>(details);
                services.AddSingleton(new TrackingService(fixture.Factory));
                services.AddSingleton(new SavedTagService(fixture.Factory));
                services.AddSingleton(new BrowseHistoryService(fixture.Factory));
                services.AddSingleton(new ArchiveService(fixture.Factory));
                services.AddSingleton<IPluginNavigator>(_ => navigation!);
                services.AddSingleton(fixture.CreateRatingSource());
                services.AddSingleton<ILogger<AnimeDetailPage>>(NullLogger<AnimeDetailPage>.Instance);
                services.AddSingleton(new CacheService(fixture.Factory));
                services.AddSingleton(new DragDropService(new TrackingService(fixture.Factory), new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance));
                services.AddSingleton<ILogger<PastSeasonPage>>(NullLogger<PastSeasonPage>.Instance);
                services.AddSingleton(new PersonalFeatureStateStore(fixture.Factory));
                services.AddSingleton<ILogger<CurrentSeasonPage>>(NullLogger<CurrentSeasonPage>.Instance);
                services.AddSingleton<ILogger<TodayPage>>(NullLogger<TodayPage>.Instance);
                services.AddSingleton<AniMeido.Contracts.Playback.IAnimePlaybackLauncher, Playback>();
                services.AddSingleton<AniMeido.Contracts.Notifications.IAppNotificationService, Notifications>();
            }
            await using var provider = services.BuildServiceProvider();
            navigation = new NavigationService(new PageFactory(provider), NullLogger<NavigationService>.Instance);
            var items = new PluginContributionRegistry();
            items.SetBuiltInItems([
                PluginNavigationItem.CreatePage("首页", "", "Home", typeof(DetailStatePage)),
                PluginNavigationItem.CreatePage("列表", "", "List", typeof(SearchStatePage)),
                PluginNavigationItem.CreatePage("番剧库", "", "Catalog", typeof(PastSeasonPage)),
                PluginNavigationItem.CreatePage("放送日历", "", "Calendar", typeof(CurrentSeasonPage)),
            ]);
            var drag = new DragDropService(new TrackingService(fixture.Factory), new PersonalFeatureStateStore(fixture.Factory),
                NullLogger<DragDropService>.Instance);
            var window = new MainWindow(items, navigation, theme, new StartupDialogCoordinator(new PrivacyService(settings), settings),
                new MainWindowDragDropAdapter(drag));
            var shell = Assert.IsType<Grid>(window.Content);
            await theme.InitializeThemeAsync(shell, window.FeedbackSurface);
            scene.Shell = shell;
            scene.Navigation = navigation;
            scene.Theme = theme;
            root.Children.Add(shell);
            try
            {
                await UnoVisualEvidence.WaitForAsync(() => scene.Frame.IsLoaded && navigation.IsFirstNavigationCompleted);
                await window.WaitForStartupAsync();
                root.UpdateLayout();
                await check(scene);
            }
            finally { window.BeginShutdown(); root.Children.Remove(shell); window.Close(); }
        }

    private static bool IsAtRest(FrameworkElement element) => element.Opacity == 1 && (element.RenderTransform is null
        or CompositeTransform { ScaleX: 1, ScaleY: 1, TranslateX: 0, TranslateY: 0 });

    private sealed class Scene
    {
        internal bool SystemMotion { get; set; }
        internal Grid Shell { get; set; } = null!;
        internal NavigationService Navigation { get; set; } = null!;
        internal ThemeService Theme { get; set; } = null!;
        internal Frame Frame => Navigation.ActiveFrame!;
        internal bool AtRest => Frame.Clip is null && Frame.IsHitTestVisible && IsAtRest(Frame);

        internal void ClickSidebar(int index)
        {
            var buttons = (StackPanel)Shell.FindName("NavigationItems");
            var button = Assert.IsType<DesktopShellNavigationItem>(buttons.Children[index]);
            typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);
        }

        internal async Task BackToAsync(Page previous)
        {
            var button = (Button)Shell.FindName("BackButton");
            Assert.True(button.IsEnabled);
            Invoke(button);
            await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(previous, Frame.Content));
        }

        internal Point ContentCenter()
        {
            Assert.True(Frame.ActualWidth > 0 && Frame.ActualHeight > 0);
            return Frame.TransformToVisual((Border)Shell.FindName("Workspace"))
                .TransformPoint(new Point(Frame.ActualWidth / 2, Frame.ActualHeight / 2));
        }

        internal Task UntilRestAsync() => UnoVisualEvidence.WaitForAsync(() => AtRest);

        internal async Task UntilPaperRevealAsync()
        {
            await UnoVisualEvidence.WaitForAsync(() => Frame.Clip is { } clip && Frame.ActualWidth > 0
                && clip.Rect.Width / Frame.ActualWidth is > .2 and < .7);
            Assert.Equal(1, Frame.Opacity);
            Assert.Null(Frame.RenderTransform);
        }

        internal async Task UntilMovingAsync(Func<CompositeTransform, bool> direction)
        {
            await UnoVisualEvidence.WaitForAsync(() => Frame.Opacity is > 0 and < 1
                && Frame.RenderTransform is CompositeTransform t && direction(t));
            Assert.Equal(1, ((Grid)Shell.FindName("NavigationPane")).Opacity);
            Assert.Null(((Grid)Shell.FindName("ShellBody")).RenderTransform);
            Assert.Null(((Grid)Shell.FindName("TitleBarHost")).RenderTransform);
        }
    }
}
