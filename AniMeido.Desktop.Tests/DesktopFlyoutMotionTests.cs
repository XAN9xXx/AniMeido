using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Numerics;
using Windows.System;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopFlyoutMotionTests
{
    [Theory]
    [InlineData("Fluent10", false)]
    [InlineData("Fluent10", true)]
    [InlineData("Fluent11", false)]
    [InlineData("Fluent11", true)]
    [InlineData("Paper", false)]
    [InlineData("Paper", true)]
    public Task BothPresentersAnimateOnlyTheirOwnSurface(string style, bool menu)
        => WithThemeAsync(style, () => true, async (root, button, theme) =>
        {
            var flyout = Create(menu);
            button.Flyout = flyout;
            try
            {
                var presenter = await OpenAsync(button);
                Assert.True(menu ? presenter is MenuFlyoutPresenter : presenter is FlyoutPresenter);
                Assert.InRange(presenter.Opacity, .30, .66);
                var size = presenter.ActualSize;
                var first = await AlphaAsync(presenter);
                await WaitForAsync(() => presenter.Opacity == 1);
                Assert.Equal(size, presenter.ActualSize);
                var final = await AlphaAsync(presenter);
                Assert.True(first < final, $"菜单 {style}/{menu} 首帧 {first}，静止 {final}");
                Assert.Equal(1, button.Opacity);
                if (menu)
                {
                    Assert.True(Assert.IsType<ToggleMenuFlyoutItem>(((MenuFlyout)flyout).Items[1]).IsChecked);
                    var item = ((MenuFlyout)flyout).Items[0];
                    Assert.True(item.Focus(FocusState.Keyboard));
                }
                else Assert.True(Assert.IsType<Button>(((Flyout)flyout).Content).Focus(FocusState.Keyboard));
                new DesktopTestMouse(root).Key(VirtualKey.Escape);
                await WaitForAsync(() => !presenter.IsLoaded);
            }
            finally { flyout.Hide(); }
        });

    [Theory]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task TheSelectedGlyphIsAlreadyPaintedWhileTheMenuIsEntering(string style)
        => WithThemeAsync(style, () => true, async (root, button, theme) =>
        {
            var menu = (MenuFlyout)Create(true);
            button.Flyout = menu;
            try
            {
                var presenter = await OpenAsync(button);
                var current = Assert.Single(menu.Items.OfType<ToggleMenuFlyoutItem>());
                await WaitForAsync(() => presenter.Opacity > .72);
                var point = current.TransformToVisual(presenter).TransformPoint(default);
                var left = (int)Math.Round(point.X);
                var center = (int)Math.Round(point.Y + current.ActualHeight / 2);
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(presenter);
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                var ink = 0;
                for (var y = center - 6; y <= center + 6; y++)
                for (var x = left + 9; x <= left + 29; x++)
                {
                    int sample = (y * bitmap.PixelWidth + x) * 4;
                    int background = (y * bitmap.PixelWidth + left + 33) * 4;
                    if (Enumerable.Range(0, 3).Any(c => Math.Abs(pixels[sample + c] - pixels[background + c]) > 20))
                        ink++;
                }
                Assert.InRange(presenter.Opacity, .3, .99);
                Assert.True(ink >= 5, $"菜单 {style} 入场时勾选列只有 {ink} 个差异像素。");
            }
            finally { menu.Hide(); }
        });

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public Task HoverAndLeaveKeepIntermediateColorsForPlainAndToggleItems(int index, bool compact)
        => WithThemeAsync("Fluent11", () => true, async (root, button, theme) =>
        {
            var menu = (MenuFlyout)Create(true);
            // 今天的小封面右键菜单可能只有两个汉字宽。测底色的位置不应被居中高光覆盖。
            if (compact) foreach (var row in menu.Items) row.Width = 82;
            button.Flyout = menu;
            try
            {
                var presenter = await OpenAsync(button);
                await WaitForAsync(() => presenter.Opacity == 1);
                var item = menu.Items[index];
                var surface = Assert.IsType<Grid>(VisualTreeHelper.GetChild(item, 0));
                var input = Assert.IsType<InputInjector>(InputInjector.TryCreate());
                var center = item.TransformToVisual(root).TransformPoint(new(item.ActualWidth / 2, item.ActualHeight / 2));
                var initial = await AlphaAsync(surface);
                input.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)center.X, DeltaY = (int)center.Y }]);
                var hovered = Assert.IsType<SolidColorBrush>(surface.Background).Color.A;
                Assert.True(hovered > initial);
                await AssertTransitionAsync(surface, initial, hovered);
                await Task.Delay(230);
                Assert.Equal(hovered, await AlphaAsync(surface));
                Assert.True(await AlphaAsync(surface, top: true) > hovered + 10);
                input.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = -260 }]);
                await AssertTransitionAsync(surface, hovered, initial);
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                while (await AlphaAsync(surface, top: true) != initial && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds < 2)
                    await NextFrameAsync();
                Assert.Equal(initial, await AlphaAsync(surface, top: true));
            }
            finally { menu.Hide(); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ClosingAndReopeningDuringEntryDoesNotCarryOpacityOrDelayInput(bool menu)
        => WithThemeAsync("Paper", () => true, async (root, button, theme) =>
        {
            var flyout = Create(menu);
            button.Flyout = flyout;
            try
            {
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                flyout.Closed += (_, _) => closed.TrySetResult();
                var first = await OpenAsync(button);
                Assert.True(first.Opacity < 1);
                flyout.Hide();
                Assert.False(first.IsLoaded);
                Assert.Equal(1, first.Opacity);
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var next = await OpenAsync(button);
                Assert.True(next.Opacity < 1);
                if (menu)
                {
                    int clicks = 0;
                    var item = (MenuFlyoutItem)((MenuFlyout)flyout).Items[0];
                    item.Click += (_, _) => ++clicks;
                    Assert.True(item.Focus(FocusState.Keyboard));
                    new DesktopTestMouse(root).Key(VirtualKey.Enter);
                    await WaitForAsync(() => !next.IsLoaded);
                    Assert.Equal(1, clicks);
                }
                else
                {
                    var input = Assert.IsType<InputInjector>(InputInjector.TryCreate());
                    input.InjectMouseInput([
                        new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = 5, DeltaY = 5 },
                        new() { MouseOptions = InjectedInputMouseOptions.LeftDown },
                        new() { MouseOptions = InjectedInputMouseOptions.LeftUp, TimeOffsetInMilliseconds = 30 },
                    ]);
                    await WaitForAsync(() => !next.IsLoaded);
                }
                Assert.Equal(1, next.Opacity);
                Assert.DoesNotContain(VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot), p => p.IsOpen);
            }
            finally { flyout.Hide(); }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task ReopeningTheSameMenuAfterHoverRestoresItsBindingAndSelection()
        => WithThemeAsync("Paper", () => true, async (root, button, theme) =>
        {
            var menu = (MenuFlyout)Create(true);
            button.Flyout = menu;
            try
            {
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                menu.Closed += (_, _) => closed.TrySetResult();
                var presenter = await OpenAsync(button);
                await WaitForAsync(() => presenter.Opacity == 1);
                var item = Assert.Single(menu.Items.OfType<ToggleMenuFlyoutItem>());
                var surface = Assert.IsType<Grid>(VisualTreeHelper.GetChild(item, 0));
                var pointer = VisualStateManager.GetVisualStateGroups(surface).SelectMany(g => g.States)
                    .Single(s => s.Name == "PointerOver");
                var fill = pointer.Setters.OfType<Setter>().Single(s => s.Target?.Path?.Path == nameof(Panel.Background));
                var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate());
                var pt = item.TransformToVisual(root).TransformPoint(new(35, 13));
                mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)pt.X, DeltaY = (int)pt.Y }]);
                Assert.True(Assert.IsType<SolidColorBrush>(surface.Background).Color.A > 0);
                menu.Hide();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.Null(surface.BackgroundTransition);
                Assert.NotSame(item, fill.Target!.Target);
                mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = -220 }]);
                presenter = await OpenAsync(button);
                await WaitForAsync(() => presenter.Opacity == 1);
                var reused = Assert.IsType<Grid>(VisualTreeHelper.GetChild(item, 0));
                Assert.True(item.IsChecked);
                Assert.NotNull(reused.GetBindingExpression(Panel.BackgroundProperty));
                Assert.Equal(0, await AlphaAsync(reused));
            }
            finally { menu.Hide(); }
        });

    [Fact]
    public Task DisablingAnimationImmediatelySettlesTheMenuAndCurrentHover()
    {
        bool enabled = true;
        return WithThemeAsync("Fluent11", () => enabled, async (root, button, theme) =>
        {
            var menu = (MenuFlyout)Create(true);
            button.Flyout = menu;
            try
            {
                var presenter = await OpenAsync(button);
                Assert.True(presenter.Opacity < 1);
                var item = menu.Items[1];
                var surface = Assert.IsType<Grid>(VisualTreeHelper.GetChild(item, 0));
                await WaitForAsync(() => surface.BackgroundTransition != null);
                Assert.True(VisualStateManager.GoToState(item, "PointerOver", true));
                var hoverAlpha = Assert.IsType<SolidColorBrush>(surface.Background).Color.A;
                enabled = false;
                theme.RefreshSystemMotionPreference();
                Assert.Equal(1, presenter.Opacity);
                Assert.Null(surface.BackgroundTransition);
                Assert.Equal(hoverAlpha, await AlphaAsync(surface));
                await NextFrameAsync();
                Assert.Equal(hoverAlpha, await AlphaAsync(surface));
                Assert.True(VisualStateManager.GoToState(item, "Normal", true));
                await NextFrameAsync();
                Assert.Equal(0, await AlphaAsync(surface));
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                menu.Closed += (_, _) => closed.TrySetResult();
                menu.Hide();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                presenter = await OpenAsync(button);
                Assert.Equal(1, presenter.Opacity);
                await NextFrameAsync();
                Assert.Null(Assert.IsType<Grid>(VisualTreeHelper.GetChild(item, 0)).BackgroundTransition);
            }
            finally { menu.Hide(); }
        });
    }

    [Theory]
    [InlineData("Fluent11", false)]
    [InlineData("Fluent10", true)]
    [InlineData("Paper", true)]
    public Task PresenterOpensAtTheClickedEdgeAndResetsOnImmediateDismiss(string style, bool menu)
        => WithThemeAsync(style, () => true, async (root, button, _) =>
        {
            var flyout = Create(menu);
            button.Flyout = flyout;
            var mouse = new DesktopTestMouse(root, 8);
            try
            {
                foreach (var x in new[] { 12, 127 })
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    flyout.Closed += (_, _) => closed.TrySetResult();
                    mouse.Click(button, x);
                    var panel = await OpeningAsync(root);
                    var visual = ElementCompositionPreview.GetElementVisual(panel);
                    var pivot = await OpeningPivotAsync(panel);
                    if (x == 127)
                    {
                        await WaitForAsync(() => panel.Opacity == 1);
                        var p = button.TransformToVisual(panel).TransformPoint(new(x, button.ActualHeight / 2));
                        Assert.InRange(Math.Abs(pivot.X - Math.Clamp(p.X, 0, panel.ActualWidth)), 0, 2);
                        Assert.InRange(Math.Abs(pivot.Y - Math.Clamp(p.Y, 0, panel.ActualHeight)), 0, 2);
                    }
                    mouse.Key(VirtualKey.Escape);
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    Assert.False(panel.IsLoaded);
                    Assert.Equal(Vector3.One, visual.Scale);
                    Assert.IsNotType<Microsoft.UI.Composition.InsetClip>(visual.Clip);
                }
            }
            finally { flyout.Hide(); }
        });

    [Fact]
    public Task RightClickStartsAtTheMenuCornerClosestToTheInvocation()
        => WithThemeAsync("Fluent11", () => true, async (root, button, _) =>
        {
            var host = new Grid { Background = button.Background, Width = 300, Height = 180,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            var menu = new MenuFlyout { Items = { new MenuFlyoutItem { Text = "还原这项选择" } } };
            host.ContextFlyout = menu;
            root.Children.Add(host);
            await WaitForAsync(() => host.IsLoaded && host.ActualWidth > 0);
            try
            {
                new DesktopTestMouse(root, 12).RightClick(host, 260, 145);
                var panel = await OpeningAsync(root);
                var pivot = await OpeningPivotAsync(panel);
                await WaitForAsync(() => panel.Opacity == 1);
                var p = host.TransformToVisual(panel).TransformPoint(new(260, 145));
                Assert.InRange(Math.Abs(pivot.X - Math.Clamp(p.X, 0, panel.ActualWidth)), 0, 2);
                Assert.InRange(Math.Abs(pivot.Y - Math.Clamp(p.Y, 0, panel.ActualHeight)), 0, 2);
            }
            finally { menu.Hide(); }
        });

    private static async Task<FrameworkElement> OpeningAsync(Grid root)
    {
        FrameworkElement? panel = null;
        await WaitForAsync(() => (panel = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
            .SingleOrDefault(p => p.IsOpen)?.Child as FrameworkElement) is { IsLoaded: true, ActualHeight: > 0 });
        return panel!;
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

    private static async Task AssertTransitionAsync(Grid surface, byte from, byte to)
    {
        var colors = new List<byte>();
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds < 2)
        {
            var alpha = await AlphaAsync(surface);
            colors.Add(alpha);
            if (alpha == to) break;
            await NextFrameAsync();
        }
        Assert.Equal(to, colors[^1]);
        Assert.True(colors.Any(a => a > Math.Min(from, to) && a < Math.Max(from, to)),
            $"菜单 {from} → {to}: {string.Join('/', colors)}");
    }

    private static async Task<byte> AlphaAsync(FrameworkElement element, bool top = false)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var bytes = (await bitmap.GetPixelsAsync()).ToArray();
        var index = top ? bitmap.PixelWidth + bitmap.PixelWidth / 2 : bitmap.PixelWidth * (bitmap.PixelHeight / 2 + 1) - 7;
        return bytes[index * 4 + 3];
    }

    private static async Task NextFrameAsync()
    {
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Tick(object? sender, object args) => frame.TrySetResult();
        CompositionTarget.Rendering += Tick;
        try { await frame.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { CompositionTarget.Rendering -= Tick; }
    }

    private static FlyoutBase Create(bool menu) => menu
        ? new MenuFlyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            Items =
            {
                new MenuFlyoutItem { Text = "取消标记" },
                new ToggleMenuFlyoutItem { Text = "追番", IsChecked = true },
            },
        }
        : new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            Content = new Button { Content = "最新一季", Width = 260, Height = 112 },
        };

    private static async Task<FrameworkElement> OpenAsync(Button button)
    {
        button.Flyout!.ShowAt(button);
        var popup = Assert.Single(VisualTreeHelper.GetOpenPopupsForXamlRoot(button.XamlRoot), p => p.IsOpen);
        var presenter = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
        await WaitForAsync(() => presenter.IsLoaded && presenter.ActualHeight > 0);
        presenter.UpdateLayout();
        return presenter;
    }

    private static Task WithThemeAsync(string style, Func<bool> enabled, Func<Grid, Button, ThemeService, Task> verify)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, enabled);
            await theme.InitializeThemeAsync(root);
            var button = new Button
            {
                Width = 145, Height = 42, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Content = "打开菜单",
            };
            root.Children.Add(button);
            await WaitForAsync(() => button.IsLoaded && button.ActualWidth > 0);
            await verify(root, button, theme);
        });
}
