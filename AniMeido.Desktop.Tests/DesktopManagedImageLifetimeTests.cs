using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using Xunit;
using Xunit.Abstractions;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopManagedImageLifetimeTests(ITestOutputHelper output)
{
    private static int _nextId = 1_000_000;

    [Fact]
    public Task PlaceholderAloneDoesNotHoldThePreviousResultsOrBlockInput()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var image = NewImage();
            image.Source = new BitmapImage(ImageCacheHelper.PlaceholderUri);
            var host = new Grid { Children = { image } };
            root.Children.Add(host);
            try
            {
                await UntilAsync(() => image.Source is BitmapImage { PixelWidth: > 0 });
                root.UpdateLayout();
                new DesktopImageHandoff().Hold(image);
                Assert.Single(host.Children);
            }
            finally { root.Children.Remove(host); }
        });

    [Fact]
    public Task AStandalonePreviewCanHandOffItsLoadedIllustrationToACachedPoster()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var image = NewImage();
            image.Source = new BitmapImage(ImageCacheHelper.PlaceholderUri);
            var poster = new Border { Child = image, Width = image.Width, Height = image.Height, VerticalAlignment = VerticalAlignment.Top };
            var host = new Grid { Width = 100, Height = 210, Children = { poster } };
            root.Children.Add(host);
            try
            {
                await UntilAsync(() => image.Source is BitmapImage { PixelWidth: > 0 });
                root.UpdateLayout();
                var handoff = new DesktopImageHandoff();
                handoff.Hold(poster);
                image.Source = null;
                root.UpdateLayout();
                Assert.Equal(2, host.Children.Count);
                Assert.Equal(poster.ActualHeight, ((FrameworkElement)host.Children[1]).ActualHeight);
                await UntilAsync(() => host.Children.Count == 1);
            }
            finally { root.Children.Remove(host); }
        });

    [Fact]
    public Task AResultHandoffLeavesItsToolbarClickableAndCropsWithoutMovingThePicture()
        => WithHandoffAsync(async (root, host, results, handoff) =>
        {
            var toolbar = new Button { Content = "再排序", Height = 36, VerticalAlignment = VerticalAlignment.Top };
            var clicks = 0;
            toolbar.Click += (_, _) => ++clicks;
            results.Children.Add(toolbar);
            root.UpdateLayout();
            await UntilAsync(() => toolbar.IsLoaded && toolbar.ActualWidth > 0);
            var mouse = new DesktopTestMouse(root);
            mouse.Click(toolbar);
            Assert.Equal(1, clicks);
            mouse.MoveTo(results, 150, 90);
            handoff.Hold(results, inset: new Thickness(0, 50, 12, 0));
            results.Children[0].Visibility = Visibility.Collapsed;
            root.UpdateLayout();
            var blue = await CachedImage.BluePixelsAsync(host);
            mouse.Click(toolbar);
            Assert.Equal(2, clicks);
            // 原图在 x=80..180、y=10..160，工具栏和滚动条之外只保留 100×110。
            Assert.InRange(blue, 10_650, 11_150);
        });

    [Fact]
    public Task NewKeyboardFocusRevealsTheActualTargetBeforeItCanBeInvoked()
        => WithHandoffAsync(async (root, host, results, handoff) =>
        {
            var target = new Button { Content = "操作新项" };
            var clicks = 0;
            target.Click += (_, _) => ++clicks;
            results.Children.Add(target);
            root.UpdateLayout();
            await UntilAsync(() => target.IsLoaded && target.ActualWidth > 0);
            handoff.Hold(results);
            root.UpdateLayout();
            var mouse = new DesktopTestMouse(root);
            // 新内容已经挂载但交接层还没触发 Loaded 的第一轮也不能点穿。
            mouse.Click(target);
            Assert.Equal(0, clicks);
            await Task.Yield();
            Assert.True(((FrameworkElement)host.Children[1]).IsLoaded);
            mouse.MoveTo(host, 4, 6);
            mouse.Click(target);
            Assert.Equal(0, clicks);
            Assert.True(target.Focus(FocusState.Keyboard));
            Assert.Single(host.Children);
            Assert.True(results.IsHitTestVisible);
            mouse.Key(Windows.System.VirtualKey.Enter);
            Assert.Equal(1, clicks);
            await Task.Yield();
            root.UpdateLayout();
            mouse.Click(target);
            Assert.Equal(2, clicks);
        });

    [Fact]
    public Task RepeatedTurnoversCannotExtendOneSnapshotsLifetimeIndefinitely()
        => WithHandoffAsync(async (root, host, results, handoff) =>
        {
            var calls = 0;
            void Repeat(object? sender, object args)
            {
                if (host.Children.Count > 1)
                {
                    ++calls;
                    handoff.Hold(results);
                }
            }

            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Repeat;
            try
            {
                handoff.Hold(results);
                Assert.Equal(2, host.Children.Count);
                results.Children.Clear();
                root.UpdateLayout();
                await Task.Delay(460);
                Assert.True(calls > 1);
                Assert.Single(host.Children);
            }
            finally { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Repeat; }
        });

    [Fact]
    public Task CrossingAResponsiveBreakpointRemovesTheOldHitArea()
        => WithHandoffAsync(async (root, host, results, handoff) =>
        {
            host.ColumnDefinitions.Add(new ColumnDefinition());
            host.ColumnDefinitions.Add(new ColumnDefinition());
            root.UpdateLayout();
            handoff.Hold(results);
            Assert.Equal(2, host.Children.Count);
            Grid.SetColumn(results, 1);
            root.UpdateLayout();
            await Task.Delay(45);
            Assert.Single(host.Children);
        });

    private static Task WithHandoffAsync(Func<Grid, Grid, Grid, DesktopImageHandoff, Task> run)
        => DesktopInteractionRenderTests.WithThemeAsync(AniMeido.App.Services.DesktopVisualStyle.Fluent11, false, async root =>
        {
            using var cached = new CachedImage(false, 96, 144);
            var image = NewImage();
            var results = new Grid { Children = { image } };
            var host = new Grid { Width = 260, Height = 170, Children = { results } };
            root.Children.Add(host);
            try
            {
                cached.Configure(image);
                await ReadyAsync(image);
                root.UpdateLayout();
                await run(root, host, results, new DesktopImageHandoff());
            }
            finally
            {
                root.Children.Remove(host);
                ManagedImageLoader.Cancel(image);
            }
        });

    [Theory]
    [InlineData(140)]
    [InlineData(220)]
    public Task AResultHandoffDissolvesPicturesAndTextTogetherAndLeavesNoLayer(int nextHeight)
        => DesktopInteractionRenderTests.WithThemeAsync(AniMeido.App.Services.DesktopVisualStyle.Fluent11, false, async root =>
        {
            using var cached = new CachedImage(false, 92, 140);
            var image = new Image { Width = 92, Height = 140, HorizontalAlignment = HorizontalAlignment.Left };
            var results = new Grid { Children = { image } };
            var host = new Grid { Width = 200, Height = 140, Children = { results } };
            var handoff = new DesktopImageHandoff();
            root.Children.Add(host);
            try
            {
                cached.Configure(image);
                await ReadyAsync(image);
                root.UpdateLayout();
                var white = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
                var area = await CachedImage.BluePixelsAsync(host);
                handoff.Hold(results, white);
                // 日历从横排改成网格时，新视口会变高；旧封面必须保持原始比例。
                host.Height = nextHeight;
                image.Visibility = Visibility.Collapsed;
                results.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Red);
                root.UpdateLayout();
                var firstPaint = await CachedImage.BluePixelsAsync(host);
                Assert.True(area > 5_000 && Math.Abs(area - firstPaint) < area * .03, $"原面积 {area} → {firstPaint}");
                var samples = new List<(int RedAtPoster, int GreenAtText)>();
                for (var i = 0; i < 48; i++)
                {
                    using var frame = new RenderTargetBitmap();
                    await frame.RenderAsync(host);
                    var data = (await frame.GetPixelsAsync()).ToArray();
                    var middle = frame.PixelHeight / 2 * frame.PixelWidth * 4;
                    samples.Add((data[middle + frame.PixelWidth + 2], data[middle + frame.PixelWidth * 3 + 1]));
                    if (host.Children.Count == 1) break;
                    await Task.Delay(8);
                }
                var trace = string.Join(", ", samples);
                Assert.True(samples[0] is (< 8, > 245) && samples[^1] is (> 245, < 8), trace);
                Assert.True(samples.Any(p => p.RedAtPoster is > 15 and < 240 && p.GreenAtText is > 15 and < 240), trace);
                Assert.Single(host.Children);
                image.Visibility = Visibility.Visible;
                root.UpdateLayout();
                await ReadyAsync(image);
                handoff.Hold(results, white);
                host.Children.Remove(results);
                await UnoVisualEvidence.WaitForAsync(() => host.Children.Count == 0);
            }
            finally
            {
                root.Children.Remove(host);
                ManagedImageLoader.Cancel(image);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CachedItemEnteringTheViewportShowsItsImageWithoutAnIntermediatePlaceholder(bool avatar)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var first = new CachedImage(avatar, 96, 144);
            using var next = new CachedImage(avatar, 96, 144);
            var image = NewImage();
            var placeholders = 0;
            var token = image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
            {
                if (image.Source is BitmapImage bitmap && bitmap.UriSource == ImageCacheHelper.PlaceholderUri)
                    placeholders++;
            });
            try
            {
                first.Configure(image);
                root.Children.Add(image);
                await ReadyAsync(image);
                root.Children.Remove(image);
                next.Configure(image);
                root.Children.Add(image);
                await ReadyAsync(image);
                Assert.Equal(new Uri(next.Path), Assert.IsType<BitmapImage>(image.Source).UriSource);
                Assert.Equal(0, placeholders);
            }
            finally
            {
                image.UnregisterPropertyChangedCallback(Image.SourceProperty, token);
                root.Children.Remove(image);
                ManagedImageLoader.Cancel(image);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EmptyCacheOnMountWaitsForTheReplacementInsteadOfDecodingAnEmptyFile(bool avatar)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(avatar, 96, 144);
            var image = NewImage();
            var states = new List<ManagedImageLoadState>();
            void Changed(ManagedImageLoadState state)
            {
                states.Add(state);
                // 另一份请求在下载器接手前完成，测试只读本地夹具。
                if (state == ManagedImageLoadState.Loading) entry.WriteImage();
            }
            if (avatar) ManagedImageLoader.ConfigureAvatar(image, entry.Url, image.Width, Changed);
            else ManagedImageLoader.ConfigureCover(image, entry.Id, entry.Url, image.Width, Changed);
            File.WriteAllBytes(entry.Path, []);
            root.Children.Add(image);
            try
            {
                await ReadyAsync(image);
                Assert.Equal([ManagedImageLoadState.Loading, ManagedImageLoadState.Loaded], states);
                Assert.Equal(new Uri(entry.Path), Assert.IsType<BitmapImage>(image.Source).UriSource);
            }
            finally
            {
                root.Children.Remove(image);
                ManagedImageLoader.Cancel(image);
            }
        });

    [Fact]
    public Task BindingACachedCoverBeforeMountingDoesNotStartTheDownloadIndicator()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(false, 96, 144);
            var states = new List<ManagedImageLoadState>();
            var image = NewImage();
            ManagedImageLoader.ConfigureCover(image, entry.Id, entry.Url, image.Width, states.Add);
            root.Children.Add(image);
            try
            {
                await ReadyAsync(image);
                Assert.Contains(ManagedImageLoadState.Loaded, states);
                Assert.DoesNotContain(ManagedImageLoadState.Loading, states);
            }
            finally
            {
                root.Children.Remove(image);
                ManagedImageLoader.Cancel(image);
            }
        });

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public Task DownloadingACardKeepsItsNeutralSlotAndRevealsOnlyTheNewCover(bool motion, bool recycle)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var delayed = new CachedImage(false, 96, 144, ready: false);
            using var local = new CachedImage(false, 96, 144);
            var image = NewImage();
            var resources = Application.Current.Resources;
            var enabled = resources["DesktopMotionEnabled"];
            var samples = new List<double>();
            var loading = false;
            var usedIllustration = false;
            void Change(ManagedImageLoadState state)
            {
                if (state != ManagedImageLoadState.Loading) return;
                loading = true;
                usedIllustration = image.Source is BitmapImage bitmap && bitmap.UriSource == ImageCacheHelper.PlaceholderUri;
                // 模拟另一个合并请求完成。下载器命中新文件，全程不访问网络。
                delayed.WriteImage();
            }
            void Observe(object? sender, object args)
            {
                if (image.Source is BitmapImage { PixelWidth: > 0 } bitmap && bitmap.UriSource == new Uri(delayed.Path))
                    samples.Add(image.Opacity);
            }
            try
            {
                resources["DesktopMotionEnabled"] = motion;
                root.Children.Add(image);
                root.UpdateLayout();
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Observe;
                ManagedImageLoader.ConfigureCover(image, delayed.Id, delayed.Url, image.Width, Change, cardPresentation: true);
                await ReadyAsync(image);
                Assert.True(loading);
                Assert.False(usedIllustration);
                if (motion) await UntilAsync(() => samples.Any(value => value is > 0 and < 1), "下载完成的封面没有过渡。");
                if (recycle)
                {
                    ManagedImageLoader.ConfigureCover(image, local.Id, local.Url, image.Width, Change, cardPresentation: true);
                    Assert.Equal(1, image.Opacity);
                    await ReadyAsync(image);
                    Assert.Equal(new Uri(local.Path), Assert.IsType<BitmapImage>(image.Source).UriSource);
                }
                else
                {
                    await UntilAsync(() => samples.Count > 3 && samples[^1] == 1);
                    Assert.Equal(motion, samples.Any(value => value is > 0 and < 1));
                }
            }
            finally
            {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Observe;
                root.Children.Remove(image);
                ManagedImageLoader.Cancel(image);
                resources["DesktopMotionEnabled"] = enabled;
            }
        });

    [Fact]
    public Task MissingCoverUsesTheRequestedDecodeWidth()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var image = new Image { Width = 120 };
            ManagedImageLoader.ConfigureCover(image, -1, null, 120);
            root.Children.Add(image);
            try
            {
                var bitmap = Assert.IsType<BitmapImage>(image.Source);
                Assert.Equal(120, bitmap.DecodePixelWidth);
                var deadline = Stopwatch.StartNew();
                while (bitmap.PixelWidth == 0 && deadline.Elapsed < TimeSpan.FromSeconds(5))
                    await Task.Delay(16);
                Assert.Equal(120, bitmap.PixelWidth);
            }
            finally { root.Children.Remove(image); }
        });

    [Theory]
    [InlineData(600, 600)]
    [InlineData(900, 600)]
    [InlineData(600, 900)]
    public Task ActualCardKeepsOneDecodeSizeAfterLayoutSettles(int pixelWidth, int pixelHeight)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(avatar: false, pixelWidth, pixelHeight);
            var card = new AnimeCard
            {
                Anime = new Anime(entry.Id, "真实卡片尺寸回归", null, [], new DateOnly(2026, 1, 1), entry.Url, "简介", 2026, 1),
                ShowQuickActions = true,
            };
            var image = (Image)card.FindName("CoverImage");
            using var trace = new ImageReloadTrace(image);
            try
            {
                using var work = new ImageWorkSample();
                root.Children.Add(card);
                for (var frame = 0; frame < 100; frame++)
                {
                    if (frame is 35 or 55)
                    {
                        typeof(AnimeCard).GetField("_pointerOver", Flags)!.SetValue(card, frame == 35);
                        typeof(AnimeCard).GetMethod("RefreshInteraction", Flags)!.Invoke(card, null);
                    }
                    root.UpdateLayout();
                    await Task.Delay(16);
                }
                output.WriteLine($"image={pixelWidth}x{pixelHeight}; {trace}; {work}");
                Assert.Equal(1, trace.Loaded);
                Assert.Equal(0, trace.Unloaded);
                Assert.InRange(trace.Widths.Count, 1, 3);
                Assert.True(Bytes(Surface(image)) > 0);
                card.CardWidth = 190;
                for (var frame = 0; frame < 30; frame++) { root.UpdateLayout(); await Task.Delay(16); }
                Assert.Equal(190, trace.Widths[^1]);
                var settled = trace.Widths.Count;
                using var idle = new ImageWorkSample();
                for (var frame = 0; frame < 40; frame++) { root.UpdateLayout(); await Task.Delay(16); }
                output.WriteLine($"afterResizeSources={trace.Widths.Count}; finalWidth={trace.Widths[^1]}; idleSourceChanges={trace.Widths.Count - settled}; idle: {idle}");
                Assert.Equal(settled, trace.Widths.Count);
            }
            finally
            {
                root.Children.Remove(card);
                ManagedImageLoader.Cancel(image);
                await Task.Delay(1500);
            }
        });

    [Theory]
    [InlineData(false, 100)]
    [InlineData(false, 180)]
    [InlineData(true, 100)]
    [InlineData(true, 180)]
    public Task UnloadingOneCopyKeepsTheOtherCopyVisible(bool avatar, int secondWidth)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(avatar);
            var first = NewImage();
            var second = NewImage(secondWidth);
            try
            {
                root.Children.Add(first);
                root.Children.Add(second);
                root.UpdateLayout();
                entry.Configure(first);
                entry.Configure(second);
                await ReadyAsync(first);
                await ReadyAsync(second);
                var visibleSource = second.Source;
                root.Children.Remove(first);
                await SettleAsync(root);
                Assert.Same(visibleSource, second.Source);
                Assert.True(Bytes(Surface(second)) > 0);
                Assert.Equal(secondWidth, Assert.IsAssignableFrom<BitmapSource>(second.Source).PixelWidth);
                Assert.Equal(0, Subscriptions(first));
            }
            finally { ManagedImageLoader.Cancel(first); ManagedImageLoader.Cancel(second); }
        });

    [Fact]
    public Task ActualCardReconfiguresOnceWhenTheRootDpiChangesAndThenSettles()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(false, 900, 600);
            var card = new AnimeCard
            {
                Anime = new Anime(entry.Id, "DPI 变化", null, [], new DateOnly(2026, 1, 1), entry.Url, "简介", 2026, 1),
                CardWidth = 150,
            };
            var image = (Image)card.FindName("CoverImage");
            var xamlRoot = root.XamlRoot!;
            using var trace = new ImageReloadTrace(image);
            try
            {
                root.Children.Add(card);
                root.UpdateLayout();
                await ReadyAsync(image);
                SetRootScale(xamlRoot, 2);
                for (var frame = 0; frame < 40; frame++) { root.UpdateLayout(); await Task.Delay(16); }
                output.WriteLine($"scale={xamlRoot.RasterizationScale}; {trace}");
                Assert.Equal(2, xamlRoot.RasterizationScale);
                Assert.Equal(300, Assert.IsType<BitmapImage>(image.Source).DecodePixelWidth);
                var settled = trace.Widths.Count;
                for (var frame = 0; frame < 40; frame++) { root.UpdateLayout(); await Task.Delay(16); }
                Assert.Equal(settled, trace.Widths.Count);
                SetRootScale(xamlRoot, 0);
                for (var frame = 0; frame < 40; frame++) { root.UpdateLayout(); await Task.Delay(16); }
                Assert.Equal(150, Assert.IsType<BitmapImage>(image.Source).DecodePixelWidth);
                output.WriteLine($"restoredScale={xamlRoot.RasterizationScale}; {trace}");
            }
            finally
            {
                root.Children.Remove(card);
                ManagedImageLoader.Cancel(image);
                SetRootScale(xamlRoot, 0);
                root.UpdateLayout();
                await Task.Delay(1500);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExplicitViewportWidthChangesReloadEvenWhenTheFilledImageWidthStaysTheSame(bool avatar)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(avatar, 600, 600);
            var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
            var viewport = new Border { Width = 100, Height = 225, Child = image };
            using var trace = new ImageReloadTrace(image);
            try
            {
                root.Children.Add(viewport);
                root.UpdateLayout();
                if (avatar) ManagedImageLoader.ConfigureAvatar(image, entry.Url, 200);
                else ManagedImageLoader.ConfigureCover(image, entry.Id, entry.Url, 200);
                await ReadyAsync(image);
                for (var frame = 0; frame < 10; frame++) { root.UpdateLayout(); await Task.Delay(16); }
                Assert.Equal(100, Assert.IsType<BitmapImage>(image.Source).DecodePixelWidth);
                var drawnWidth = image.ActualWidth;
                viewport.Width = 140;
                for (var frame = 0; frame < 40; frame++) { root.UpdateLayout(); await Task.Delay(16); }
                output.WriteLine($"avatar={avatar}; drawnWidth={drawnWidth}->{image.ActualWidth}; {trace}");
                Assert.Equal(drawnWidth, image.ActualWidth);
                Assert.Equal(140, Assert.IsType<BitmapImage>(image.Source).DecodePixelWidth);
                Assert.Equal(2, trace.Widths.Count);
            }
            finally
            {
                root.Children.Remove(viewport);
                ManagedImageLoader.Cancel(image);
                await Task.Delay(1500);
            }
        });

    [Fact]
    public Task RootSubscriptionsFollowFastReentryAndRootMovesWithoutRetainingAnUnloadedImage()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(false, 900, 600);
            var image = NewImage(150);
            var firstRoot = root.XamlRoot!;
            var otherContent = new Grid();
            var otherWindow = new Window { Content = otherContent };
            otherWindow.Activate();
            using var trace = new ImageReloadTrace(image);
            try
            {
                root.Children.Add(image);
                root.UpdateLayout();
                entry.Configure(image);
                await ReadyAsync(image);
                Assert.Equal(1, RootSubscriptions(firstRoot, image));
                SetRootScale(firstRoot, 2);
                // 同步发出根通知，使重配排进队列；随后先离页、重入，再搬到另一个根。
                typeof(XamlRoot).GetMethod("RaiseChangedEvent", Flags)!.Invoke(firstRoot, null);
                root.Children.Remove(image);
                Assert.Equal(0, RootSubscriptions(firstRoot, image));
                root.Children.Add(image);
                root.UpdateLayout();
                await UntilAsync(() => RootSubscriptions(firstRoot, image) == 1);
                root.Children.Remove(image);
                // Uno 保留离树元素的根；按公开 API 在重新挂载前指定目标窗口的根。
                image.XamlRoot = otherContent.XamlRoot;
                otherContent.Children.Add(image);
                otherContent.UpdateLayout();
                var secondRoot = otherContent.XamlRoot!;
                try { await UntilAsync(() => RootSubscriptions(secondRoot, image) == 1); }
                finally
                {
                    output.WriteLine($"move: imageLoaded={image.IsLoaded}; oldRoot={ReferenceEquals(image.XamlRoot, firstRoot)}; newRoot={ReferenceEquals(image.XamlRoot, secondRoot)}; oldSubscriptions={RootSubscriptions(firstRoot, image)}; newSubscriptions={RootSubscriptions(secondRoot, image)}; {trace}");
                }
                await ReadyAsync(image);
                Assert.NotSame(firstRoot, secondRoot);
                Assert.Equal(0, RootSubscriptions(firstRoot, image));
                Assert.Equal(1, RootSubscriptions(secondRoot, image));
                SetRootScale(firstRoot, 0);
                for (var frame = 0; frame < 30; frame++) { otherContent.UpdateLayout(); await Task.Delay(16); }
                Assert.Equal(150, Assert.IsType<BitmapImage>(image.Source).DecodePixelWidth);
                var settled = trace.Widths.Count;
                otherContent.Children.Remove(image);
                Assert.Equal(0, RootSubscriptions(secondRoot, image));
                SetRootScale(secondRoot, 2);
                typeof(XamlRoot).GetMethod("RaiseChangedEvent", Flags)!.Invoke(secondRoot, null);
                await Task.Delay(50);
                Assert.Equal(settled, trace.Widths.Count);
                SetRootScale(secondRoot, 0);
                otherContent.Children.Add(image);
                otherContent.UpdateLayout();
                ManagedImageLoader.Cancel(image);
                Assert.Equal(0, RootSubscriptions(secondRoot, image));
                output.WriteLine(trace.ToString());
            }
            finally
            {
                root.Children.Remove(image);
                otherContent.Children.Remove(image);
                ManagedImageLoader.Cancel(image);
                SetRootScale(firstRoot, 0);
                if (otherContent.XamlRoot is { } secondRoot) SetRootScale(secondRoot, 0);
                otherWindow.Close();
                await Task.Delay(1500);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OffscreenPixelsReleaseAndReturnWithTheSameRequest(bool avatar)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(avatar);
            var image = NewImage();
            try
            {
                root.Children.Add(image);
                root.UpdateLayout();
                entry.Configure(image);
                await ReadyAsync(image);
                var oldSurface = Surface(image);
                root.Children.Remove(image);
                await SettleAsync(root);
                await UntilAsync(() => Bytes(oldSurface) == 0, "离屏画面应在 5 秒内释放。");
                output.WriteLine($"offscreenBytes={Bytes(oldSurface)}; subscriptions={Subscriptions(image)}");
                Assert.Equal(0, Subscriptions(image));
                Assert.Equal(0, Bytes(oldSurface));
                root.Children.Add(image);
                root.UpdateLayout();
                await ReadyAsync(image);
                Assert.Equal(new Uri(entry.Path), Assert.IsType<BitmapImage>(image.Source).UriSource);
                Assert.True(Bytes(Surface(image)) > 0);
            }
            finally { ManagedImageLoader.Cancel(image); }
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ReconfigureDuringDecodeKeepsTheLatestRequest(bool avatar, bool leaveAndReturn)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var oldEntry = new CachedImage(avatar);
            using var newEntry = new CachedImage(avatar);
            var image = NewImage();
            try
            {
                root.Children.Add(image);
                root.UpdateLayout();
                oldEntry.Configure(image);
                var oldSource = image.Source;
                if (leaveAndReturn) { root.Children.Remove(image); root.Children.Add(image); root.UpdateLayout(); }
                newEntry.Configure(image);
                await ReadyAsync(image);
                await Task.Delay(100);
                Assert.NotSame(oldSource, image.Source);
                Assert.Equal(new Uri(newEntry.Path), Assert.IsType<BitmapImage>(image.Source).UriSource);
                Assert.True(Bytes(Surface(image)) > 0);
            }
            finally { ManagedImageLoader.Cancel(image); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ResizeUsesTheLatestDisplayWidth(bool avatar)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(avatar);
            var image = NewImage();
            try
            {
                root.Children.Add(image);
                root.UpdateLayout();
                entry.Configure(image);
                await ReadyAsync(image);
                var first = image.Source;
                image.Width = 180;
                image.Height = 270;
                image.InvalidateMeasure();
                root.InvalidateMeasure();
                root.UpdateLayout();
                try
                {
                    await UntilAsync(() => !ReferenceEquals(first, image.Source)
                        && image.Source is BitmapSource { PixelWidth: 180 } && Bytes(Surface(image)) > 0);
                }
                finally
                {
                    output.WriteLine($"width={image.Width}; actualWidth={image.ActualWidth}; decodeWidth={(image.Source as BitmapImage)?.DecodePixelWidth}; pixelWidth={(image.Source as BitmapSource)?.PixelWidth}; sameSource={ReferenceEquals(first, image.Source)}");
                }
                Assert.Equal(180, Assert.IsAssignableFrom<BitmapSource>(image.Source).PixelWidth);
            }
            finally { ManagedImageLoader.Cancel(image); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FailedCachedDecodeRetriesWithTheReplacementDiskEntry(bool avatar)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(avatar);
            File.WriteAllText(entry.Path, "invalid image");
            var image = NewImage();
            var replaced = false;
            // 自动重试清除损坏文件后，模拟合并下载已交付新文件；测试全程使用隔离磁盘缓存。
            var callback = image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
            {
                if (!replaced && image.Source is BitmapImage bitmap && bitmap.UriSource == ImageCacheHelper.PlaceholderUri)
                {
                    replaced = true;
                    entry.WriteImage();
                }
            });
            try
            {
                root.Children.Add(image);
                root.UpdateLayout();
                entry.Configure(image);
                await ReadyAsync(image);
                Assert.True(replaced);
                Assert.Equal(new Uri(entry.Path), Assert.IsType<BitmapImage>(image.Source).UriSource);
            }
            finally
            {
                image.UnregisterPropertyChangedCallback(Image.SourceProperty, callback);
                ManagedImageLoader.Cancel(image);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExplicitRetryRecoversAfterTheAutomaticRetryFails(bool avatar)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(avatar);
            File.WriteAllText(entry.Path, "invalid image");
            var image = NewImage();
            var placeholders = 0;
            var replacementReady = false;
            var callback = image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
            {
                if (image.Source is BitmapImage bitmap && bitmap.UriSource == ImageCacheHelper.PlaceholderUri)
                {
                    placeholders++;
                    if (replacementReady) entry.WriteImage();
                }
            });
            try
            {
                root.Children.Add(image);
                root.UpdateLayout();
                entry.Configure(image);
                // 损坏缓存触发一次自动重试；被禁止的测试域名使下载立即失败，无外网请求。
                await UntilAsync(() => placeholders >= 2 && !File.Exists(entry.Path));
                replacementReady = true;
                ManagedImageLoader.Retry(image);
                await ReadyAsync(image);
                Assert.Equal(new Uri(entry.Path), Assert.IsType<BitmapImage>(image.Source).UriSource);
            }
            finally
            {
                image.UnregisterPropertyChangedCallback(Image.SourceProperty, callback);
                ManagedImageLoader.Cancel(image);
            }
        });

    [Fact]
    [Trait("Category", "PerformanceDiagnostic")]
    public Task RepeatedCoverVisitsReleasePixelsAndMeasureRevisitCost() => MeasureGalleryAsync(avatar: false);

    [Fact]
    [Trait("Category", "PerformanceDiagnostic")]
    public Task RepeatedAvatarVisitsReleasePixelsAndMeasureRevisitCost() => MeasureGalleryAsync(avatar: true);

    private Task MeasureGalleryAsync(bool avatar)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var entries = Enumerable.Range(0, 200).Select(_ => new CachedImage(avatar)).ToArray();
            var pages = new List<StackPanel>();
            var surfaces = new List<WeakReference<object>>();
            var initialReady = new List<double>();
            using var memory = new MemorySample();
            var allocated = GC.GetTotalAllocatedBytes(precise: false);
            var elapsed = Stopwatch.StartNew();
            try
            {
                for (var visit = 0; visit < 10; visit++)
                {
                    var page = new StackPanel { Orientation = Orientation.Horizontal };
                    pages.Add(page);
                    for (var i = 0; i < 20; i++) page.Children.Add(NewImage(300));
                    var load = Stopwatch.StartNew();
                    root.Children.Add(page);
                    root.UpdateLayout();
                    for (var i = 0; i < 20; i++) entries[visit * 20 + i].Configure((Image)page.Children[i]);
                    await UntilAsync(() => page.Children.Cast<Image>().All(image => Bytes(Surface(image)) > 0));
                    initialReady.Add(load.Elapsed.TotalMilliseconds);
                    Observe(page, surfaces);
                    root.Children.Remove(page);
                    await SettleAsync(root);
                }
                var idle = memory.Current();
                var retained = UniqueBytes(surfaces);
                var beforeRevisit = surfaces.Count;
                var revisit = Stopwatch.StartNew();
                root.Children.Add(pages[0]);
                root.UpdateLayout();
                await UntilAsync(() => pages[0].Children.Cast<Image>().All(image => Bytes(Surface(image)) > 0));
                var revisitMs = revisit.Elapsed.TotalMilliseconds;
                Observe(pages[0], surfaces);
                var revisitDecodes = surfaces.Count - beforeRevisit;
                root.Children.Remove(pages[0]);
                await SettleAsync(root);
                var afterRevisit = UniqueBytes(surfaces);
                var final = memory.Current();
                var allocation = GC.GetTotalAllocatedBytes(precise: false) - allocated;
                output.WriteLine($"kind={(avatar ? "Avatar" : "Cover")}; initialDecodedSurfaces={beforeRevisit}; revisitNewSurfaces={revisitDecodes}; initialReadyMs=[{string.Join(",", initialReady.Select(ms => ms.ToString("F1")))}]; revisitReadyMs={revisitMs:F1}; elapsedMs={elapsed.Elapsed.TotalMilliseconds:F1}");
                output.WriteLine($"idleUniqueSurfaces={retained.Count}; idleDecodedBytes={retained.Bytes}; afterRevisitUniqueSurfaces={afterRevisit.Count}; afterRevisitDecodedBytes={afterRevisit.Bytes}; allocatedBytes={allocation}");
                output.WriteLine($"startPrivateMiB={memory.StartPrivate:F2}; peakPrivateMiB={memory.PeakPrivate:F2}; idlePrivateMiB={idle.Private:F2}; finalPrivateMiB={final.Private:F2}; peakWorkingMiB={memory.PeakWorking:F2}; finalWorkingMiB={final.Working:F2}");
                Assert.All(pages.SelectMany(page => page.Children.Cast<Image>()), image => Assert.Equal(0, Subscriptions(image)));
                Assert.Equal(0, retained.Bytes);
                Assert.Equal(0, afterRevisit.Bytes);
            }
            finally
            {
                root.Children.Clear();
                foreach (var image in pages.SelectMany(page => page.Children.Cast<Image>())) ManagedImageLoader.Cancel(image);
                foreach (var entry in entries) entry.Dispose();
            }
        });

    private static Image NewImage(double width = 100) => new() { Width = width, Height = width * 1.5 };
    private static Task ReadyAsync(Image image) => UntilAsync(() => image.Source is BitmapImage bitmap
        && bitmap.UriSource != ImageCacheHelper.PlaceholderUri && Bytes(Surface(image)) > 0);
    private static async Task UntilAsync(Func<bool> condition, string failure = "图片应在 5 秒内完成解码。")
    {
        var timeout = Stopwatch.StartNew();
        while (!condition() && timeout.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
        Assert.True(condition(), failure);
    }

    private static async Task SettleAsync(Grid root)
    {
        await Task.Delay(1500);
        root.InvalidateMeasure();
        root.UpdateLayout();
        await Task.Delay(50);
    }

    private static void Observe(StackPanel page, List<WeakReference<object>> surfaces)
    {
        foreach (var image in page.Children.Cast<Image>())
            if (Surface(image) is { } surface && !surfaces.Any(reference => reference.TryGetTarget(out var known) && ReferenceEquals(known, surface)))
                surfaces.Add(new(surface));
    }

    private static (int Count, long Bytes) UniqueBytes(List<WeakReference<object>> surfaces)
    {
        var unique = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var reference in surfaces)
            if (reference.TryGetTarget(out var surface) && Bytes(surface) > 0) unique.Add(surface);
        return (unique.Count, unique.Sum(Bytes));
    }

    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static void SetRootScale(XamlRoot root, float value)
    {
        var tree = typeof(XamlRoot).GetProperty("VisualTree", Flags)!.GetValue(root)!;
        var scale = tree.GetType().GetProperty("RootScale", Flags)!.GetValue(tree)!;
        scale.GetType().GetMethod("SetTestOverride", Flags)!.Invoke(scale, [value]);
        // Headless 没有原生 DPI 消息循环，按宿主路径发出已改变缩放的根通知。
        typeof(XamlRoot).GetMethod("RaiseChangedEvent", Flags)!.Invoke(root, null);
    }
    private static int RootSubscriptions(XamlRoot root, Image image)
        => (typeof(XamlRoot).GetField("Changed", Flags)!.GetValue(root) as Delegate)?.GetInvocationList().Count(handler =>
            handler.Target is { } target && target.GetType().DeclaringType == typeof(ManagedImageLoader)
                && ReferenceEquals(target.GetType().GetField("_image", Flags)!.GetValue(target), image)) ?? 0;
    private static object? Surface(Image image)
    {
        if (image.Source is not BitmapSource source) return null;
        var data = typeof(Microsoft.UI.Xaml.Media.ImageSource).GetField("_imageData", Flags)!.GetValue(source)!;
        return data.GetType().GetProperty("CompositionSurface", Flags)!.GetValue(data);
    }
    private static long Bytes(object? surface) => surface is null ? 0 : (long)surface.GetType().GetProperty("DecodedByteCount", Flags)!.GetValue(surface)!;
    private static int Subscriptions(Image image)
    {
        if (image.Source is not BitmapSource source) return 0;
        var subscriptions = typeof(Microsoft.UI.Xaml.Media.ImageSource).GetField("_subscriptions", Flags)!.GetValue(source)!;
        return (int)subscriptions.GetType().GetProperty("Count", Flags)!.GetValue(subscriptions)!;
    }

    internal sealed class CachedImage : IDisposable, IAsyncDisposable
    {
        private readonly bool _avatar;
        private readonly int _id = Interlocked.Increment(ref _nextId);
        private readonly string _url = $"https://example.invalid/{Guid.NewGuid():N}.jpg";
        private readonly int _pixelWidth;
        private readonly int _pixelHeight;
        internal int Id => _id;
        internal string Url => _url;
        internal string Path { get; }
        internal CachedImage(bool avatar, int pixelWidth = 1200, int pixelHeight = 1800, bool ready = true)
        {
            _avatar = avatar;
            _pixelWidth = pixelWidth;
            _pixelHeight = pixelHeight;
            Path = avatar ? ImageCacheHelper.GetAvatarLocalPath(_url) : ImageCacheHelper.GetLocalPath(_id);
            if (ready) WriteImage();
        }
        // 只用于交互前的基准帧，不能在过程中重试，否则会漏掉闪白帧。
        internal static async Task WaitForBlueAreaAsync(FrameworkElement target, int threshold, string style)
        {
            var pixels = await BluePixelsAsync(target);
            for (var i = 0; pixels <= threshold && i < 8; ++i)
            {
                await Task.Delay(16);
                pixels = await BluePixelsAsync(target);
            }
            Assert.True(pixels > threshold,
                $"{style} 初始封面面积 {pixels}，应大于 {threshold}，画面 {target.ActualWidth} × {target.ActualHeight}");
        }

        // 用缓存夹具实际绘出的深蓝色面积检查中间帧。Source 和解码宽度都有值时，画面仍可能是空的。
        internal static async Task<int> BluePixelsAsync(FrameworkElement target)
        {
            using var snapshot = new RenderTargetBitmap();
            await snapshot.RenderAsync(target);
            var pixels = (await snapshot.GetPixelsAsync()).ToArray();
            var count = 0;
            for (var i = 0; i < pixels.Length; i += 4)
                if (pixels[i] - pixels[i + 2] > 70 && pixels[i + 3] > 128) ++count;
            return count;
        }

        internal void WriteImage()
        {
            using var pixels = new SKBitmap(_pixelWidth, _pixelHeight);
            pixels.Erase(SKColors.DarkBlue);
            using var encoded = pixels.Encode(SKEncodedImageFormat.Jpeg, 90);
            using var file = File.Create(Path);
            encoded.SaveTo(file);
        }
        internal void Configure(Image image)
        {
            if (_avatar) ManagedImageLoader.ConfigureAvatar(image, _url, image.Width);
            else ManagedImageLoader.ConfigureCover(image, _id, _url, image.Width);
        }
        public void Dispose() => File.Delete(Path);

        // 有些场景刻意在解码中撤下图片。只在 Windows 读句柄尚未释放时让出 UI 线程，持续占用仍报错。
        public async ValueTask DisposeAsync()
        {
            const int sharingViolation = unchecked((int)0x80070020);
            var start = Stopwatch.GetTimestamp();
            while (true)
            {
                try { Dispose(); return; }
                catch (IOException error) when (error.HResult == sharingViolation
                    && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1))
                {
                    await Task.Delay(16);
                }
            }
        }
    }

    private sealed class MemorySample : IDisposable
    {
        private readonly object _gate = new();
        private readonly Timer _timer;
        internal double StartPrivate { get; }
        internal double PeakPrivate { get; private set; }
        internal double PeakWorking { get; private set; }
        internal MemorySample()
        {
            StartPrivate = Current().Private;
            _timer = new(_ => Current(), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(50));
        }
        internal (double Private, double Working) Current()
        {
            lock (_gate)
            {
                using var process = Process.GetCurrentProcess();
                var memory = (Private: process.PrivateMemorySize64 / 1048576d, Working: process.WorkingSet64 / 1048576d);
                PeakPrivate = Math.Max(PeakPrivate, memory.Private);
                PeakWorking = Math.Max(PeakWorking, memory.Working);
                return memory;
            }
        }
        public void Dispose() => _timer.Dispose();
    }

    internal sealed class ImageWorkSample : IDisposable
    {
        private readonly Process _process = Process.GetCurrentProcess();
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private readonly long _allocated = GC.GetTotalAllocatedBytes(precise: false);
        private readonly int _gen2 = GC.CollectionCount(2);
        private readonly TimeSpan _cpu;
        internal ImageWorkSample() => _cpu = _process.TotalProcessorTime;
        public override string ToString()
        {
            _process.Refresh();
            return $"observeMs={_elapsed.Elapsed.TotalMilliseconds:F1}; cpuMs={(_process.TotalProcessorTime - _cpu).TotalMilliseconds:F1}; allocatedBytes={GC.GetTotalAllocatedBytes(precise: false) - _allocated}; gen2={GC.CollectionCount(2) - _gen2}";
        }
        public void Dispose() => _process.Dispose();
    }

    internal sealed class ImageReloadTrace : IDisposable
    {
        private readonly Image _image;
        private readonly long _callback;
        private readonly List<double> _actualWidths = [];
        internal List<int> Widths { get; } = [];
        internal int Opened { get; private set; }
        internal int Loaded { get; private set; }
        internal int Unloaded { get; private set; }
        internal ImageReloadTrace(Image image)
        {
            _image = image;
            _callback = image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
            {
                // 占位图也按尺寸解码；这里只统计实际内容的重载次数。
                if (image.Source is BitmapImage { DecodePixelWidth: > 0 } bitmap &&
                    bitmap.UriSource != ImageCacheHelper.PlaceholderUri)
                {
                    Widths.Add(bitmap.DecodePixelWidth);
                    bitmap.ImageOpened += (_, _) => Opened++;
                }
            });
            image.Loaded += OnLoaded;
            image.Unloaded += OnUnloaded;
            image.SizeChanged += OnSizeChanged;
        }
        private void OnLoaded(object sender, RoutedEventArgs args) => Loaded++;
        private void OnUnloaded(object sender, RoutedEventArgs args) => Unloaded++;
        private void OnSizeChanged(object sender, SizeChangedEventArgs args)
        {
            if (_actualWidths.Count < 30) _actualWidths.Add(_image.ActualWidth);
        }
        public override string ToString() => $"sources={Widths.Count}; opened={Opened}; loaded={Loaded}; unloaded={Unloaded}; decodeWidths=[{string.Join(",", Widths.Take(30))}]; actualWidths=[{string.Join(",", _actualWidths)}]";
        public void Dispose()
        {
            _image.UnregisterPropertyChangedCallback(Image.SourceProperty, _callback);
            _image.Loaded -= OnLoaded;
            _image.Unloaded -= OnUnloaded;
            _image.SizeChanged -= OnSizeChanged;
        }
    }
}
