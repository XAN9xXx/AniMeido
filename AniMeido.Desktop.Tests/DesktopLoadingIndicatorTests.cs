using System.Runtime.InteropServices.WindowsRuntime;
using AniMeido.App.Controls;
using AniMeido.App.Services;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopLoadingIndicatorTests
{
    [Fact]
    public Task LoadingColorMotionAndReattachmentKeepOneSelectionUntilTheNextOperation()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var choices = 0;
            var brush = new SolidColorBrush(Colors.Orange);
            var indicator = new DesktopLoadingIndicator(() => { choices++; return DesktopLoadingAnimation.ClaudeNodes; })
            {
                Width = 32, Height = 32, Foreground = brush, IsActive = true,
            };
            Assert.False(indicator.HasFrameSubscription);
            await AttachAsync(root, indicator);
            Assert.True(indicator.HasFrameSubscription);
            Assert.Equal(1, choices);
            Application.Current.Resources["DesktopMotionEnabled"] = false;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.False(indicator.HasFrameSubscription);
            Assert.Equal(1, choices);
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.True(indicator.HasFrameSubscription);
            Assert.Equal(Colors.Orange, indicator.RenderedColor);

            brush.Color = Colors.Blue;
            Assert.Equal(Colors.Blue, indicator.RenderedColor);
            Assert.Equal(1, choices);
            indicator.MotionEnabled = false;
            Assert.False(indicator.HasFrameSubscription);
            indicator.MotionEnabled = true;
            Assert.True(indicator.HasFrameSubscription);

            await DetachAsync(root, indicator);
            Assert.False(indicator.HasFrameSubscription);
            brush.Color = Colors.Red;
            await AttachAsync(root, indicator);
            Assert.Equal(Colors.Red, indicator.RenderedColor);
            Assert.Equal(1, choices);
            indicator.IsActive = false;
            Assert.False(indicator.HasFrameSubscription);
            indicator.IsActive = true;
            Assert.Equal(2, choices);
            await DetachAsync(root, indicator);
        });

    [Fact]
    public Task HiddenIndicatorAndHiddenAncestorsPauseOneLoadingSession()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var choices = 0;
            var indicator = new DesktopLoadingIndicator(() => { choices++; return DesktopLoadingAnimation.FiveDots; })
            {
                Width = 32, Height = 32, IsActive = true,
            };
            var parent = new Grid { Children = { new Border { Child = indicator } } };
            await AttachAsync(root, parent);
            Assert.True(indicator.HasFrameSubscription);
            parent.Visibility = Visibility.Collapsed;
            Assert.False(indicator.HasFrameSubscription);
            var frames = indicator.RenderedFrameCount;
            indicator.Visibility = Visibility.Collapsed;
            parent.Visibility = Visibility.Visible;
            await Task.Delay(60);
            Assert.Equal(frames, indicator.RenderedFrameCount);
            indicator.Visibility = Visibility.Visible;
            Assert.True(indicator.HasFrameSubscription);
            indicator.Visibility = Visibility.Collapsed;
            Assert.False(indicator.HasFrameSubscription);
            indicator.MotionEnabled = false;
            indicator.Visibility = Visibility.Visible;
            Assert.False(indicator.HasFrameSubscription);
            indicator.MotionEnabled = true;
            Assert.True(indicator.HasFrameSubscription);
            await DetachAsync(root, parent);
            parent.Visibility = Visibility.Collapsed;
            await AttachAsync(root, parent);
            Assert.False(indicator.HasFrameSubscription);
            parent.Visibility = Visibility.Visible;
            Assert.True(indicator.HasFrameSubscription);
            Assert.Equal(1, choices);
            await DetachAsync(root, parent);
        });

    [Theory]
    [InlineData(DesktopLoadingAnimation.FiveDots, 3885, 4305)]
    [InlineData(DesktopLoadingAnimation.ClaudeQuiet, 0, 200)]
    [InlineData(DesktopLoadingAnimation.ClaudeQuiet, 1980, 2090)]
    public Task LoadingDoesNotVanishBetweenDotWaves(DesktopLoadingAnimation animation, int startMs, int endMs)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            Application.Current.Resources["DesktopMotionEnabled"] = false;
            var indicator = new DesktopLoadingIndicator(() => animation)
            {
                Width = 32, Height = 32, IsActive = true, Foreground = new SolidColorBrush(Colors.Red),
            };
            await AttachAsync(root, indicator);
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap();
            double? previousAngle = null;
            for (var ms = startMs; ms <= endMs; ms += 10)
            {
                indicator.DrawFrame(ms / 1000d, still: false);
                await bitmap.RenderAsync(indicator);
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                double mass = 0, x = 0, y = 0;
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    var red = Math.Max(0, pixels[i + 2] - pixels[i + 1]);
                    mass += red;
                    x += red * (i / 4 % bitmap.PixelWidth + .5 - bitmap.PixelWidth / 2d);
                    y += red * (i / 4 / bitmap.PixelWidth + .5 - bitmap.PixelHeight / 2d);
                }
                Assert.True(mass >= 255, $"{animation} at {ms}ms: only {mass / 255:F2} visible pixels");
                if (animation != DesktopLoadingAnimation.FiveDots) continue;
                // 仅剩末点到下一轮首点期间，沿圆周向前，不能倒转或提前画出复位点。
                var angle = Math.Atan2(y, x);
                Assert.InRange(Math.Sqrt(x * x + y * y) / mass, 13, 15);
                if (previousAngle is double previous)
                    Assert.InRange(angle - previous, -.01, .05);
                previousAngle = angle;
            }
            await DetachAsync(root, indicator);
        });

    [Fact]
    public Task FrameUpdatesKeepXamlMeasurementsUnchanged()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            Application.Current.Resources["DesktopMotionEnabled"] = false;
            var indicator = new DesktopLoadingIndicator(() => DesktopLoadingAnimation.ClaudeNodes)
            {
                Width = 32, Height = 32, IsActive = true, MotionEnabled = false,
            };
            await AttachAsync(root, indicator);
            root.UpdateLayout();
            var measures = indicator.MeasureCount;
            for (var frame = 0; frame < 120; frame++)
                indicator.DrawFrame(frame / 60d, still: false);
            root.UpdateLayout();
            Assert.Equal(measures, indicator.MeasureCount);
            Assert.False(indicator.HasFrameSubscription);
            await DetachAsync(root, indicator);
        });

    private static async Task AttachAsync(Grid root, FrameworkElement element)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Loaded(object sender, RoutedEventArgs args) => ready.TrySetResult();
        element.Loaded += Loaded;
        try
        {
            root.Children.Add(element);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally { element.Loaded -= Loaded; }
    }

    private static async Task DetachAsync(Grid root, FrameworkElement element)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Unloaded(object sender, RoutedEventArgs args) => ready.TrySetResult();
        element.Unloaded += Unloaded;
        try
        {
            root.Children.Remove(element);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally { element.Unloaded -= Unloaded; }
    }
}
