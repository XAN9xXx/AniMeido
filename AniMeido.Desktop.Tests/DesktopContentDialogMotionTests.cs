using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.System;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopContentDialogMotionTests
{
    [Theory]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task ThePopupMaskAndBodyAppearAndLeaveTogether(string style)
        => WithThemeAsync(style, () => true, async (root, dialog, theme) =>
        {
            var result = dialog.ShowAsync().AsTask();
            try
            {
                await WaitForAsync(() => dialog.IsLoaded);
                dialog.UpdateLayout();
                var (panel, body) = Parts(dialog);
                var pose = Assert.IsType<CompositeTransform>(body.RenderTransform);
                Assert.Equal(style == "Paper", pose.TranslateX > 0);
                Assert.Equal(style == "Fluent11", pose.TranslateY > 0);
                Assert.Equal(style == "Fluent10", pose.ScaleX < 1 && pose.ScaleY < 1);
                var initial = await SampleAsync(panel);
                await WaitForAsync(() => panel.Opacity == 1 && body.RenderTransform == null);
                var open = await SampleAsync(panel);
                Assert.True(initial.Edge < open.Edge && initial.Center < open.Center, $"弹窗入场 {initial}，静止 {open}");
                Assert.InRange(open.Edge, 1, 254);
                Assert.Equal(255, open.Center);
                Invoke(Descendants(body).OfType<Button>().Single(b => b.Name == "CloseButton"));
                Assert.False(result.IsCompleted);
                await WaitForAsync(() => panel.Opacity is > 0 and < .96);
                var leaving = await SampleAsync(panel);
                Assert.True(leaving.Edge < open.Edge && leaving.Center < open.Center, $"弹窗退场 {leaving}，静止 {open}");
                Assert.Equal(ContentDialogResult.None, await result);
                Assert.Null(body.RenderTransform);
                Assert.Equal(1, panel.Opacity);
            }
            finally { dialog.Hide(); await result; }
        });

    [Theory]
    [InlineData("Paper", VirtualKey.Space)]
    [InlineData("Fluent11", VirtualKey.Space)]
    [InlineData("Fluent10", VirtualKey.Space)]
    [InlineData("Fluent11", VirtualKey.Enter)]
    public Task LaunchAndEarlyEscapeShareOneOriginButLaterDialogsDoNotBorrowIt(string style, VirtualKey key)
        => WithThemeAsync(style, () => true, async (root, dialog, _) =>
        {
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(36), Content = "编辑", Width = 180, Height = 52,
            };
            root.Children.Add(button);
            await WaitForAsync(() => button.IsLoaded && button.ActualWidth > 0);
            var mouse = new DesktopTestMouse(root, 10);
            Task<ContentDialogResult>? result = null;
            button.Click += (_, _) => result = dialog.ShowAsync().AsTask();
            try
            {
                mouse.Click(button, 18);
                await WaitForAsync(() => dialog.IsLoaded);
                dialog.UpdateLayout();
                var (layer, body) = Parts(dialog);
                var pose = Assert.IsType<CompositeTransform>(body.RenderTransform);
                Assert.InRange(pose.TranslateX, -23, -1);
                Assert.InRange(pose.TranslateY, -23, -1);
                Assert.InRange(pose.ScaleX, .92, .9999);
                var x = pose.TranslateX;
                var opacity = layer.Opacity;
                mouse.Key(VirtualKey.Escape);
                Assert.InRange(Math.Abs(x - pose.TranslateX), 0, .1);
                Assert.True(layer.Opacity <= opacity);
                Assert.Equal(ContentDialogResult.None, await result!.WaitAsync(TimeSpan.FromSeconds(3)));
                Assert.Null(body.RenderTransform);

                button.HorizontalAlignment = HorizontalAlignment.Right;
                button.VerticalAlignment = VerticalAlignment.Bottom;
                root.UpdateLayout();
                Assert.True(button.Focus(FocusState.Keyboard));
                mouse.Key(key);
                await WaitForAsync(() => dialog.IsLoaded);
                dialog.UpdateLayout();
                (layer, body) = Parts(dialog);
                pose = Assert.IsType<CompositeTransform>(body.RenderTransform);
                Assert.InRange(pose.TranslateX, 1, 23);
                Assert.InRange(pose.TranslateY, 1, 23);
                await WaitForAsync(() => layer.Opacity == 1 && body.RenderTransform == null);
                mouse.Key(VirtualKey.Escape);
                pose = Assert.IsType<CompositeTransform>(body.RenderTransform);
                await WaitForAsync(() => layer.Opacity < .8);
                Assert.True(pose.TranslateX > 0 && pose.TranslateY > 0);
                Assert.Equal(ContentDialogResult.None, await result!.WaitAsync(TimeSpan.FromSeconds(3)));

                result = dialog.ShowAsync().AsTask();
                await WaitForAsync(() => dialog.IsLoaded);
                dialog.UpdateLayout();
                pose = Assert.IsType<CompositeTransform>(Parts(dialog).Body.RenderTransform);
                Assert.Equal(style == "Paper", pose.TranslateX > 0);
                Assert.Equal(style == "Fluent11", pose.TranslateY > 0);
            }
            finally
            {
                dialog.Hide();
                if (result != null) await result;
            }
        });

    [Fact]
    public Task CancelAndDeferredButtonValidationLeaveTheEditorUsableUntilEscape()
        => WithThemeAsync("Fluent11", () => true, async (root, dialog, theme) =>
        {
            bool reject = true;
            int attempts = 0, closeClicks = 0;
            dialog.CloseButtonClick += (_, _) => ++closeClicks;
            dialog.Closing += (_, args) => { ++attempts; args.Cancel = reject; };
            ContentDialogButtonClickDeferral? check = null;
            ContentDialogButtonClickEventArgs? validation = null;
            dialog.PrimaryButtonClick += (_, args) => { check = args.GetDeferral(); validation = args; };
            var result = dialog.ShowAsync().AsTask();
            try
            {
                await WaitForAsync(() => dialog.IsLoaded);
                var (panel, body) = Parts(dialog);
                await WaitForAsync(() => panel.Opacity == 1 && body.RenderTransform == null);
                Invoke(Descendants(body).OfType<Button>().Single(b => b.Name == "CloseButton"));
                Assert.Equal(1, attempts);
                Assert.Null(body.RenderTransform);
                Assert.False(result.IsCompleted);
                reject = false;
                var mouse = new DesktopTestMouse(root);
                var primary = Descendants(body).OfType<Button>().Single(b => b.Name == "PrimaryButton");
                Assert.True(primary.Focus(FocusState.Keyboard));
                mouse.Key(VirtualKey.Enter);
                Assert.NotNull(check);
                Assert.Equal(1, attempts);
                Assert.Null(body.RenderTransform);
                Assert.Equal(1, panel.Opacity);
                Assert.NotNull(validation);
                validation.Cancel = true;
                check.Complete();
                check = null;
                Assert.Equal(1, attempts);
                var editor = Assert.IsType<TextBox>(dialog.Content);
                Assert.Equal("原稿", editor.Text);
                Assert.True(editor.Focus(FocusState.Keyboard));
                mouse.Key(VirtualKey.Escape);
                await WaitForAsync(() => attempts == 2);
                Assert.Equal(2, closeClicks);
                Assert.True(dialog.IsLoaded);
                Assert.Equal(ContentDialogResult.None, await result.WaitAsync(TimeSpan.FromSeconds(3)));
            }
            finally
            {
                reject = false;
                check?.Complete();
                dialog.Hide();
                await result;
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SwitchingOffMotionSettlesAnyCurrentPhaseAndTheNextShowIsStillUsable(bool initiallyEnabled)
    {
        bool enabled = initiallyEnabled;
        return WithThemeAsync("Paper", () => enabled, async (root, dialog, theme) =>
        {
            var result = dialog.ShowAsync().AsTask();
            try
            {
                await WaitForAsync(() => dialog.IsLoaded);
                var (panel, body) = Parts(dialog);
                Assert.Equal(enabled, panel.Opacity < 1);
                enabled = false;
                theme.RefreshSystemMotionPreference();
                Assert.Equal(1, panel.Opacity);
                Assert.Null(body.RenderTransform);
                enabled = initiallyEnabled;
                theme.RefreshSystemMotionPreference();
                Assert.Equal(1, panel.Opacity);
                Invoke(Descendants(body).OfType<Button>().Single(b => b.Name == "CloseButton"));
                Assert.Equal(initiallyEnabled, dialog.IsLoaded);
                enabled = false;
                theme.RefreshSystemMotionPreference();
                Assert.False(dialog.IsLoaded);
                Assert.Equal(ContentDialogResult.None, await result);
                Assert.Equal(1, panel.Opacity);
                Assert.Null(body.RenderTransform);
                result = dialog.ShowAsync().AsTask();
                await WaitForAsync(() => dialog.IsLoaded);
                var primary = Descendants(dialog).OfType<Button>().Single(b => b.Name == "PrimaryButton");
                Assert.True(primary.Focus(FocusState.Keyboard));
                new DesktopTestMouse(root).Key(VirtualKey.Enter);
                Assert.Equal(ContentDialogResult.Primary, await result.WaitAsync(TimeSpan.FromSeconds(3)));
            }
            finally { dialog.Hide(); await result; }
        });
    }

    [Theory]
    [InlineData("PrimaryButton", ContentDialogResult.Primary)]
    [InlineData("SecondaryButton", ContentDialogResult.Secondary)]
    [InlineData("CloseButton", ContentDialogResult.None)]
    public Task ClosingDoesNotReplaceTheOriginalResultOrLeaveTheLayerBehind(string buttonName, ContentDialogResult expected)
        => WithThemeAsync("Fluent11", () => true, async (root, dialog, theme) =>
        {
            int closed = 0;
            dialog.Closed += (_, _) => ++closed;
            var result = dialog.ShowAsync().AsTask();
            try
            {
                await WaitForAsync(() => dialog.IsLoaded);
                var (panel, body) = Parts(dialog);
                await WaitForAsync(() => panel.Opacity == 1);
                var button = Descendants(body).OfType<Button>().Single(b => b.Name == buttonName);
                Invoke(button);
                Assert.Equal(expected == ContentDialogResult.None, dialog.IsLoaded);
                dialog.Hide();
                Assert.Equal(expected, await result.WaitAsync(TimeSpan.FromSeconds(3)));
                Assert.Equal(1, closed);
                Assert.False(panel.IsLoaded);
                Assert.Null(body.RenderTransform);
            }
            finally { dialog.Hide(); await result; }
        });

    [Theory]
    [Trait("Category", "Mechanism")]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task ASlowLayoutDoesNotSkipTheIntermediateFrameAtEitherEnd(string style)
        => WithThemeAsync(style, () => true, async (root, dialog, theme) =>
        {
            var result = dialog.ShowAsync().AsTask();
            try
            {
                await WaitForAsync(() => dialog.IsLoaded);
                var (panel, body) = Parts(dialog);
                var opening = panel.Opacity;
                var first = await AfterSlowFrameAsync();
                // 第一次构造编辑器会拖慢布局。不能一次跳过接近一半的位移和遮罩。
                Assert.InRange(first - opening, 0, .3);
                Assert.True(first is > .06 and < .82, $"弹窗慢入场 {first}");
                await WaitForAsync(() => panel.Opacity == 1);
                Invoke(Descendants(body).OfType<Button>().Single(b => b.Name == "CloseButton"));
                var leaving = await AfterSlowFrameAsync();
                Assert.True(leaving is > .45 and < 1, $"弹窗慢退场 {leaving}");
                Assert.Equal(ContentDialogResult.None, await result);

                async Task<double> AfterSlowFrameAsync()
                {
                    // 回拨一次采样时间来模拟 UI 忙碌，不阻塞测试线程。
                    body.GetType().GetField("_start", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .SetValue(body, System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency);
                    var observed = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var token = panel.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) => observed.TrySetResult(panel.Opacity));
                    try { return await observed.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
                    finally { panel.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, token); }
                }
            }
            finally { dialog.Hide(); await result; }
        });

    [Fact]
    public Task ProgrammaticHideDoesNotDelayPageOrWindowShutdown()
        => WithThemeAsync("Fluent11", () => true, async (root, dialog, theme) =>
        {
            int clicks = 0;
            dialog.CloseButtonClick += (_, _) => ++clicks;
            var result = dialog.ShowAsync().AsTask();
            await WaitForAsync(() => dialog.IsLoaded);
            dialog.Hide();
            Assert.Equal(0, clicks);
            Assert.False(dialog.IsLoaded);
            Assert.Equal(ContentDialogResult.None, await result);
        });

    [Fact]
    public Task ClosingDuringEntryNeverFlashesTheFullDialog()
        => WithThemeAsync("Fluent10", () => true, async (root, dialog, theme) =>
        {
            var result = dialog.ShowAsync().AsTask();
            try
            {
                await WaitForAsync(() => dialog.IsLoaded);
                var (panel, body) = Parts(dialog);
                var alpha = panel.Opacity;
                Assert.True(alpha < 1);
                Invoke(Descendants(body).OfType<Button>().Single(b => b.Name == "CloseButton"));
                await WaitForAsync(() =>
                {
                    if (!dialog.IsLoaded) return true;
                    Assert.True(panel.Opacity <= alpha);
                    alpha = panel.Opacity;
                    return false;
                });
                Assert.Null(body.RenderTransform);
                Assert.Equal(ContentDialogResult.None, await result);
            }
            finally { dialog.Hide(); await result; }
        });

    private static (Panel Panel, Border Body) Parts(ContentDialog dialog)
    {
        var body = Descendants(dialog).OfType<Border>().Single(b => b.Name == "Container");
        var panel = Descendants(VisualTreeHelper.GetParent(dialog)).OfType<Panel>().Single(p => p.Children.Contains(dialog));
        return (panel, body);
    }

    private static async Task<(byte Edge, byte Center)> SampleAsync(FrameworkElement panel)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(panel);
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        return (pixels[3], pixels[(bitmap.PixelWidth * (bitmap.PixelHeight / 2) + bitmap.PixelWidth / 2) * 4 + 3]);
    }

    private static Task WithThemeAsync(string style, Func<bool> enabled, Func<Grid, ContentDialog, ThemeService, Task> verify)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, enabled);
            await theme.InitializeThemeAsync(root);
            var dialog = new ContentDialog
            {
                XamlRoot = root.XamlRoot, Title = "保存", Content = new TextBox { Text = "原稿" },
                PrimaryButtonText = "保存", SecondaryButtonText = "另存", CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
            };
            await verify(root, dialog, theme);
        });
}
