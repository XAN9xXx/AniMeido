using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;
using static AniMeido.Desktop.Tests.UnoImageProbe;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopImageMemoryTests(ITestOutputHelper output)
{
    [Fact]
    public Task UnloadingOneImageKeepsTheOtherVisibleCopyOfTheSameFile()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var directory = Directory.CreateTempSubdirectory("AniMeido-shared-image-");
            var path = CreateImage(directory.FullName, "shared.jpg", SKColors.DarkBlue);
            var first = new Image { Width = 100, Height = 150 };
            var second = new Image { Width = 100, Height = 150 };
            try
            {
                root.Children.Add(first); root.Children.Add(second); root.UpdateLayout();
                ManagedImageLoader.ConfigureLocal(first, path, 100);
                ManagedImageLoader.ConfigureLocal(second, path, 100);
                var a = await WaitForBitmapAsync(first);
                var b = await WaitForBitmapAsync(second);
                Assert.NotSame(a, b);
                Assert.Same(Surface(a), Surface(b));
                root.Children.Remove(first);
                await Task.Delay(1500);
                Assert.Equal(0, Subscribers(a));
                Assert.Same(b, second.Source);
                Assert.True(DecodedBytes(b) > 0);
                Assert.Equal(100, b.PixelWidth);
            }
            finally { root.Children.Remove(first); root.Children.Remove(second); ManagedImageLoader.Cancel(first); ManagedImageLoader.Cancel(second); directory.Delete(true); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReuseDuringDecodeKeepsTheNewImageAfterTheOldReply(bool leaveAndReturn)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var directory = Directory.CreateTempSubdirectory("AniMeido-image-reuse-");
            var first = CreateImage(directory.FullName, "first.jpg", SKColors.DarkBlue);
            var second = CreateImage(directory.FullName, "second.jpg", SKColors.DarkRed);
            var image = new Image { Width = 100, Height = 150 };
            try
            {
                root.Children.Add(image); root.UpdateLayout();
                ManagedImageLoader.ConfigureLocal(image, first, 100);
                var old = Assert.IsType<BitmapImage>(image.Source);
                if (leaveAndReturn) { root.Children.Remove(image); root.Children.Add(image); root.UpdateLayout(); }
                ManagedImageLoader.ConfigureLocal(image, second, 100);
                var current = await WaitForBitmapAsync(image);
                await Task.Delay(50);
                Assert.NotSame(old, current);
                Assert.Same(current, image.Source);
                Assert.Equal(new Uri(second), Assert.IsType<BitmapImage>(current).UriSource);
                Assert.Equal(100, current.PixelWidth);
            }
            finally { root.Children.Remove(image); ManagedImageLoader.Cancel(image); directory.Delete(true); }
        });

    private static string CreateImage(string directory, string name, SKColor color)
    {
        var path = Path.Combine(directory, name);
        using var bitmap = new SKBitmap(1200, 1800);
        bitmap.Erase(color);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        using var file = File.Create(path);
        encoded.SaveTo(file);
        return path;
    }

    [Fact]
    public Task LeavingGalleryDropsTheDecodedDetailPreviewAndReopeningLoadsItAgain()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var path = CreateImage(Path.GetDirectoryName(fixture.DatabasePath)!, "gallery-preview.jpg", SKColors.Navy);
            var store = new ArchiveService(fixture.Factory);
            await store.ImportScreenshotsAsync([new AnimeScreenshot("preview", path, "", DateTimeOffset.UnixEpoch,
                "", "", 1200, 1800, null, null, null, null, "", true)]);
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync("preview");
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                var image = Assert.IsType<Image>(page.FindName("ScreenshotDetailImage"));
                var surface = Surface(await WaitForBitmapAsync(image))!;
                var before = SurfaceBytes(surface);
                Assert.True(before > 0);
                await DetachAsync(root, page);
                Assert.Null(image.Source);
                await UnoVisualEvidence.WaitForAsync(() => SurfaceBytes(surface) == 0);
                output.WriteLine($"gallery-detail decodedBytes={before}; afterLeave={SurfaceBytes(surface)}");
                await page.OnNavigatedToAsync("preview");
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                await WaitForBitmapAsync(image);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task ArchiveStripDecodesAtTheViewportWidthOnLoadResizeAndReentry()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = fixture.Archives(new Source());
            var directory = Directory.CreateTempSubdirectory("AniMeido-archive-strip-");
            await AttachAsync(root, archive);
            var item = Assert.IsType<Border>(((ItemsControl)archive.FindName("ArchiveScreenshotStrip")).ItemTemplate.LoadContent());
            var image = Assert.IsType<Image>(item.Child);
            using var trace = new ImageReloadTrace(image);
            try
            {
                var path = CreateImage(directory.FullName, "portrait.jpg", SKColors.DarkBlue);
                item.DataContext = new AnimeScreenshot("test", path, "", DateTimeOffset.UnixEpoch,
                    "", "", 1200, 1800, null, null, null, null, "", true);
                root.Children.Add(item);
                await CheckWidthAsync(180);
                item.Width = 250;
                await CheckWidthAsync(250);
                root.Children.Remove(item);
                root.UpdateLayout();
                Assert.Null(image.Source);
                root.Children.Add(item);
                await CheckWidthAsync(250);
            }
            finally
            {
                root.Children.Remove(item);
                await DetachAsync(root, archive);
                directory.Delete(true);
            }

            async Task CheckWidthAsync(int expected)
            {
                root.UpdateLayout();
                var bitmap = await WaitForBitmapAsync(image, expected);
                await UnoVisualEvidence.NextFrameAsync();
                Assert.Equal(expected, bitmap.PixelWidth);
                Assert.Equal(new[] { expected }, trace.Widths);
                trace.Widths.Clear();
            }
        });

    [Fact]
    [Trait("Category", "PerformanceDiagnostic")]
    public Task RepeatedArchiveGalleryVisitsReleaseImageOwnersAndBoundDecodedSurfaces()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = fixture.Archives(new Source());
            await AttachAsync(root, archive);
            await archive.PendingActivation;
            // 回顾面板首次选择时才创建。先经真实入口挂载，复用带有卸载处理的截图模板。
            var review = (Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)archive.FindName("ReviewSectionButton");
            Assert.True(review.Focus(FocusState.Keyboard));
            new DesktopTestMouse(root).Key(Windows.System.VirtualKey.Space);
            Assert.True(review.IsChecked);
            await archive.PendingRead;
            var template = Assert.IsType<ItemsControl>(archive.FindName("ReviewScreenshots")).ItemTemplate;
            var directory = Directory.CreateTempSubdirectory("AniMeido-gallery-memory-");
            using var pixels = new SKBitmap(1200, 1800);
            pixels.Erase(SKColors.DarkBlue);
            using var encoded = pixels.Encode(SKEncodedImageFormat.Jpeg, 90);
            var unloaded = new List<Image>();
            var trace = new DecodedImageTrace();
            Sample("empty");
            try
            {
                for (var visit = 0; visit < 10; visit++)
                {
                    var gallery = new StackPanel { Orientation = Orientation.Horizontal };
                    var thumbnails = new List<Image>();
                    for (var index = 0; index < 20; index++)
                    {
                        var path = Path.Combine(directory.FullName, $"{visit}-{index}.jpg");
                        using (var file = File.Create(path)) encoded.SaveTo(file);
                        // 使用档案截图真实模板；裸 Image 没有页面负责取消加载的 Unloaded 处理。
                        var item = Assert.IsAssignableFrom<FrameworkElement>(template.LoadContent());
                        var image = Assert.Single(UnoVisualEvidence.Descendants(item).OfType<Image>());
                        image.Width = 300;
                        image.Height = 450;
                        item.DataContext = new AnimeScreenshot($"{visit}-{index}", path, "", DateTimeOffset.UnixEpoch,
                            "", "", 1200, 1800, null, null, null, null, "", true);
                        thumbnails.Add(image);
                        gallery.Children.Add(item);
                    }
                    root.Children.Add(gallery);
                    root.UpdateLayout();
                    await UnoVisualEvidence.WaitForLoadAsync(() => thumbnails.All(image =>
                        image.Source is BitmapSource { PixelWidth: 300 } bitmap && DecodedBytes(bitmap) > 0));
                    trace.Observe(thumbnails);
                    root.Children.Remove(gallery);
                    unloaded.AddRange(thumbnails);
                    await Task.Delay(300);
                    Sample($"unloaded-{visit + 1}");
                }
                await Task.Delay(1500);
                root.InvalidateMeasure();
                root.UpdateLayout();
                Sample("idle");
                var idle = trace.Sample();
                output.WriteLine($"visibleImages=0; unloadedImages={unloaded.Count}; retainedSources={unloaded.Count(image => image.Source is not null)}; sourceDecodedBytes={idle.SourceBytes}; uniqueSurfaces={idle.Count}; uniqueDecodedBytes={idle.Bytes}");
                Assert.All(unloaded, image => Assert.Null(image.Source));
                Assert.Equal(0, idle.Count);
                Assert.Equal(0L, idle.SourceBytes);
                Assert.Equal(0, idle.Subscriptions);
            }
            finally
            {
                foreach (var image in unloaded) ManagedImageLoader.Cancel(image);
                await DetachAsync(root, archive);
                directory.Delete(true);
            }
        });

    private void Sample(string name)
    {
        using var process = Process.GetCurrentProcess(); process.Refresh();
        output.WriteLine($"{name}: workingMiB={process.WorkingSet64 / 1048576d:F1}; privateMiB={process.PrivateMemorySize64 / 1048576d:F1}; heapMiB={GC.GetTotalMemory(false) / 1048576d:F1}; skiaResourceMiB={SKGraphics.GetResourceCacheTotalBytesUsed() / 1048576d:F1}; fontMiB={SKGraphics.GetFontCacheUsed() / 1048576d:F1}");
    }

    [Fact]
    public Task LargeLocalImagesDecodeToTheirDisplaySizeAndUnloadEndsTheSubscription()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var directory = Directory.CreateTempSubdirectory("AniMeido-image-memory-");
            var path = Path.Combine(directory.FullName, "large.jpg");
            using (var pixels = new SKBitmap(1200, 1800))
            {
                pixels.Erase(SKColors.DarkBlue);
                using var encoded = pixels.Encode(SKEncodedImageFormat.Jpeg, 90);
                using var file = File.Create(path);
                encoded.SaveTo(file);
            }
            var image = new Image { Width = 100, Height = 150 };
            try
            {
                root.Children.Add(image);
                root.UpdateLayout();
                ManagedImageLoader.ConfigureLocal(image, path, 100);
                var bitmap = await WaitForBitmapAsync(image);
                using var process = Process.GetCurrentProcess(); process.Refresh();
                output.WriteLine($"decoded={bitmap.PixelWidth}x{bitmap.PixelHeight}; workingMiB={process.WorkingSet64 / 1048576d:F1}; privateMiB={process.PrivateMemorySize64 / 1048576d:F1}; heapMiB={GC.GetTotalMemory(false) / 1048576d:F1}; skiaResourceMiB={SKGraphics.GetResourceCacheTotalBytesUsed() / 1048576d:F1}; fontMiB={SKGraphics.GetFontCacheUsed() / 1048576d:F1}");
                Assert.InRange(bitmap.PixelWidth, 1, 100);
                Assert.InRange(bitmap.PixelHeight, 1, 150);
                output.WriteLine(Describe(bitmap));
                Assert.True(DecodedBytes(bitmap) > 0);
                root.Children.Remove(image);
                await UnoVisualEvidence.WaitForLoadAsync(() => Subscribers(bitmap) == 0);
                root.Children.Add(image);
                root.UpdateLayout();
                Assert.Equal(100, (await WaitForBitmapAsync(image)).PixelWidth);
            }
            finally { root.Children.Remove(image); ManagedImageLoader.Cancel(image); directory.Delete(true); }
        });
}
