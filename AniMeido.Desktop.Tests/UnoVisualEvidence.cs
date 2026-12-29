using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using AniMeido.Plugin.Base.Views;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using SkiaSharp;
using Xunit;

namespace AniMeido.Desktop.Tests;

internal static class UnoVisualEvidence
{
    // 界面条件、异步加载、下一次真正渲染是三种不同的等待，不能用一次延时替代。
    internal static async Task WaitForAsync(Func<bool> done,
        [CallerArgumentExpression(nameof(done))] string? condition = null)
    {
        for (var i = 0; i < 150; ++i)
        {
            if (done()) return;
            await Task.Delay(16);
        }
        Assert.True(done(), $"界面未达到预期状态：{condition}");
    }

    internal static async Task WaitForLoadAsync(Func<bool> done, string? failure = null,
        [CallerArgumentExpression(nameof(done))] string? condition = null)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (done()) return;
            await Task.Delay(10);
        }
        Assert.True(done(), failure ?? $"5 秒内未完成加载：{condition}");
    }

    internal static Task NextFrameAsync() => WaitForFrameAsync(() => true);

    // 动效中间态可能在两次定时轮询之间就结束。直接在渲染回调中检查，不依赖测试线程何时恢复。
    internal static async Task WaitForFrameAsync(Func<bool> done,
        [CallerArgumentExpression(nameof(done))] string? condition = null)
    {
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendering(object? sender, object args)
        {
            if (frame.Task.IsCompleted) return;
            // 条件里的断言失败要交还当前用例，不能让异常退出整个界面线程。
            var failure = Record.Exception(() =>
            {
                if (done()) frame.TrySetResult();
            });
            if (failure is not null) frame.TrySetException(failure);
        }
        CompositionTarget.Rendering += OnRendering;
        try { await frame.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) when (!frame.Task.IsCompleted)
        {
            Assert.Fail($"5 秒内没有观察到预期的渲染帧：{condition}");
        }
        finally { CompositionTarget.Rendering -= OnRendering; }
    }

    internal static Task AfterQueuedShowsAsync(FrameworkElement element)
    {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(element.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => turn.SetResult()));
        return turn.Task;
    }

    internal static ContentDialog? OpenDialog(FrameworkElement host)
        => VisualTreeHelper.GetOpenPopupsForXamlRoot(host.XamlRoot)
            .Where(popup => popup.IsOpen)
            .Select(popup => popup.Child)
            .OfType<ContentDialog>()
            .SingleOrDefault();

    // 等控件实际进入当前窗口，不等入场动画结束；测试有时需要观察动画的起点。
    internal static async Task<ContentDialog> WaitForDialogAsync(FrameworkElement host)
    {
        ContentDialog? dialog = null;
        await WaitForAsync(() => (dialog = OpenDialog(host)) is { IsLoaded: true });
        return dialog!;
    }

    internal static async Task WaitForArchiveInputAsync(ArchivePage page)
    {
        // 数据和缩略图可以先在加载层下就绪。等正文接收指针和焦点，不必等淡出结束。
        page.UpdateLayout();
        var loader = (FrameworkElement)page.FindName("LoadingOverlay");
        await WaitForAsync(() => page.LoadSurface.ReadyTarget != null && !loader.IsHitTestVisible);
        Assert.True(loader.Visibility == Visibility.Collapsed || loader.Opacity <= .5);
    }

    internal static async Task<Windows.Foundation.Point> OpeningPivotAsync(FrameworkElement panel)
    {
        var visual = ElementCompositionPreview.GetElementVisual(panel);
        await WaitForAsync(() => visual.Clip is Microsoft.UI.Composition.InsetClip || panel.Opacity == 1);
        var aperture = Assert.IsType<Microsoft.UI.Composition.InsetClip>(visual.Clip);
        Assert.Equal(Vector3.One, visual.Scale);
        Assert.True(aperture.LeftInset + aperture.RightInset > 0 && aperture.TopInset + aperture.BottomInset > 0);
        return new(panel.ActualWidth * aperture.LeftInset / (aperture.LeftInset + aperture.RightInset),
            panel.ActualHeight * aperture.TopInset / (aperture.TopInset + aperture.BottomInset));
    }

    internal static IEnumerable<T> DescendantsAndSelf<T>(DependencyObject root) where T : DependencyObject
        => Descendants(root).Prepend(root).OfType<T>();

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            yield return child;
            foreach (var next in Descendants(child)) yield return next;
        }
    }

    internal static double Contrast(string first, string second)
    {
        static double Luminance(string hex)
        {
            var linear = Enumerable.Range(0, 3).Select(index => Convert.ToByte(hex.Substring(index * 2 + 1, 2), 16) / 255d)
                .Select(value => value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4)).ToArray();
            return .2126 * linear[0] + .7152 * linear[1] + .0722 * linear[2];
        }
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    internal static async Task CaptureAsync(FrameworkElement element, string batch, string name)
    {
        if (Environment.GetEnvironmentVariable("ANIMEIDO_FINAL_VISUAL_DIR") is not { Length: > 0 } root) return;
        await RenderAsync(element, Path.Combine(root, batch), $"Skia-{name}");
    }

    internal static Task AssertRenderedAsync(FrameworkElement element, string name)
        => RenderAsync(element, Environment.GetEnvironmentVariable("ANIMEIDO_TEST_CAPTURE_DIR"), name);

    private static async Task RenderAsync(FrameworkElement element, string? directory, string name)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        Assert.True(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0);
        Assert.Contains(pixels, value => value != 0);
        if (string.IsNullOrEmpty(directory)) return;
        Directory.CreateDirectory(directory);
        using var image = SKImage.FromPixelCopy(new SKImageInfo(bitmap.PixelWidth, bitmap.PixelHeight,
            SKColorType.Bgra8888, SKAlphaType.Premul), pixels);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(Path.Combine(directory, $"{name}.png"));
        png.SaveTo(file);
    }

    internal static void SetScale(XamlRoot root, double scale)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var tree = typeof(XamlRoot).GetProperty("VisualTree", flags)!.GetValue(root)!;
        var engine = tree.GetType().GetProperty("RootScale", flags)!.GetValue(tree)!;
        engine.GetType().GetMethod("SetTestOverride", flags)!.Invoke(engine, [(float)scale]);
        // Headless 没有原生 DPI 消息循环，按宿主路径发出已改变缩放的根通知。
        typeof(XamlRoot).GetMethod("RaiseChangedEvent", flags)!.Invoke(root, null);
    }
}
