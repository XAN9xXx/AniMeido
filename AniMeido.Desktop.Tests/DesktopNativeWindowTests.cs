using AniMeido.App.Services;
using AniMeido.App.Themes;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using System.Runtime.InteropServices;
using Uno.UI.Hosting;
using Xunit;
using Xunit.Abstractions;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

// 同一个测试进程只能有一个 Uno 宿主。用场景名显式选择，再通过 --filter 在单独进程中执行。
public sealed class NativeWindowFactAttribute : FactAttribute
{
    public NativeWindowFactAttribute(string scenario)
    {
        if (Environment.GetEnvironmentVariable("ANIMEIDO_NATIVE_WINDOW_TEST") != scenario)
            Skip = $"独立 Win32 进程专用：ANIMEIDO_NATIVE_WINDOW_TEST={scenario}";
    }
}

public sealed class DesktopNativeWindowTests(ITestOutputHelper output)
{
    [DllImport("user32.dll")]
    private static extern nint SetActiveWindow(nint handle);

    [DllImport("user32.dll")]
    private static extern nint GetActiveWindow();

    private static void ActivateOnTestThread(Window window)
    {
        var handle = DesktopNativeWindow.GetHandle(window);
        _ = SetActiveWindow(handle);
        Assert.Equal(handle, GetActiveWindow());
    }

    [NativeWindowFact("capture")]
    public Task CapturingTheTestWindowAfterAnInterruptedReadReturnsItsNewFrame()
        => RunAsync(async (window, root, _) =>
        {
            Assert.True(new ForegroundWindowCaptureService().IsSupported);
            // 只交给捕获服务本进程合成窗口的句柄，绝不读取系统前台。
            var handle = DesktopNativeWindow.GetHandle(window);
            root.Background = new SolidColorBrush(Colors.IndianRed);
            await UnoVisualEvidence.NextFrameAsync();
            using var stop = new CancellationTokenSource();
            var interrupted = ForegroundWindowCaptureService.CaptureWindowAsync(handle, stop.Token);
            stop.Cancel();
            try
            {
                // 如果首帧在 StartCapture 返回前就到了，它仍然属于调用方。
                Assert.Equal(window.Title, (await interrupted).WindowTitle);
                output.WriteLine("First frame won the cancellation race.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                output.WriteLine("First capture was cancelled.");
            }

            root.Background = new SolidColorBrush(Colors.SteelBlue);
            await UnoVisualEvidence.NextFrameAsync();
            var frame = await ForegroundWindowCaptureService.CaptureWindowAsync(handle, CancellationToken.None);
            Assert.Equal(window.Title, frame.WindowTitle);
            using var image = SKBitmap.Decode(frame.PngData);
            Assert.Equal((frame.Width, frame.Height), (image.Width, image.Height));
            var center = image.GetPixel(image.Width / 2, image.Height / 2);
            Assert.True(center.Blue > center.Red, $"新帧中心应为蓝色，实际为 {center}。");
        });

    [NativeWindowFact("drag")]
    public Task SwitchingWindowsDuringADragCancelsTheUnreleasedPreview()
        => RunAsync(async (window, root, fixture) =>
        {
            var store = new PersonalFeatureStateStore(fixture.Factory);
            var page = new DragZoneSettingsPage(store, NullLogger<DragZoneSettingsPage>.Instance);
            await AttachAsync(root, page);
            await page.PendingActivation;
            root.UpdateLayout();
            await UnoVisualEvidence.NextFrameAsync();
            var canvas = (Canvas)page.FindName("PreviewCanvas");
            var zone = Find<Border>(canvas, border => Equals(border.Tag, "tl"));
            var previous = page.PendingOperation;
            var mouse = new DesktopTestMouse(root, 12);
            var other = new Window { Title = "AniMeido 隔离测试 · 切换目标", Content = new Grid() };
            try
            {
                other.Activate();
                Assert.NotEqual(DesktopNativeWindow.GetHandle(other), DesktopNativeWindow.GetHandle(window));
                ActivateOnTestThread(window);
                var deactivated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Activated += (_, args) =>
                {
                    if (args.WindowActivationState == WindowActivationState.Deactivated) deactivated.TrySetResult();
                };
                mouse.MoveTo(zone);
                mouse.Press();
                try
                {
                    mouse.MoveTo(canvas, canvas.ActualWidth / 2, canvas.ActualHeight / 2);
                    Assert.True(Canvas.GetLeft(zone) > 0);
                    Assert.Single(zone.PointerCaptures);
                    ActivateOnTestThread(other);
                    await deactivated.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await UnoVisualEvidence.WaitForAsync(() => Canvas.GetLeft(zone) == 0 && Canvas.GetTop(zone) == 0);
                    Assert.Empty(zone.PointerCaptures);
                }
                finally { mouse.Release(); }
                Assert.Same(previous, page.PendingOperation);
            }
            finally
            {
                other.Close();
                await DetachAsync(root, page);
                await page.PendingOperation;
            }
        });

#pragma warning disable CA1031 // 把独立消息循环和 UI 回调的异常交回 xUnit。
    private static async Task RunAsync(Func<Window, Grid, Fixture, Task> check)
    {
        Assert.Null(Application.Current);
        await using var fixture = await Fixture.CreateAsync();
        Environment.SetEnvironmentVariable("ANIMEIDO_DATA_ROOT", Path.GetDirectoryName(fixture.DatabasePath));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                UnoPlatformHostBuilder.Create().FontProvider(DesktopFontProvider.Shared)
                    .App(() => new TestApplication((window, root) => check(window, root, fixture), finished))
                    .UseWin32().Build().Run();
            }
            catch (Exception error) { finished.TrySetException(error); }
        }) { IsBackground = true, Name = "Isolated Uno Win32 test" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(40)); }
        finally { Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Win32 测试消息循环未退出。"); }
    }

    private sealed class TestApplication(Func<Window, Grid, Task> check, TaskCompletionSource finished) : Application
    {
        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            Window? window = null;
            try
            {
                Resources = UnoHeadlessTestHost.CreateResources();
                var root = new Grid();
                window = new Window { Title = "AniMeido 隔离窗口测试", Content = root };
                window.Activate();
                await UnoVisualEvidence.WaitForAsync(() => root.IsLoaded && root.ActualWidth > 0);
                await check(window, root);
                finished.TrySetResult();
            }
            catch (Exception error) { finished.TrySetException(error); }
            finally
            {
                window?.Close();
                Exit();
            }
        }
    }
#pragma warning restore CA1031
}
