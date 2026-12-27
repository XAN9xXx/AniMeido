using AniMeido.App.Services;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopSwitchMotionTests
{
    [Theory]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task ReleasingAtEitherEndDoesNotRestartFromTheOtherEnd(string style)
        => WithSwitchAsync(style, async (root, toggle, area, knob, fill) =>
        {
            var mouse = new DesktopTestMouse(root);
            foreach (var open in new[] { true, false })
            {
                var end = open ? 20 : 0;
                mouse.MoveTo(area, open ? 12 : 32);
                mouse.Press();
                mouse.MoveTo(area, 22);
                var middle = knob.X;
                var progress = fill.Opacity;
                mouse.MoveTo(area, end + 12);
                var last = knob.X;
                mouse.Release();
                Assert.Equal(open, toggle.IsOn);
                Assert.InRange(middle, 1, 19);
                Assert.Equal(middle / 20, progress, 3);
                Assert.Equal(end, last);
                var samples = new List<double>();
                for (var i = 0; i < 6; i++)
                {
                    samples.Add(knob.X);
                    await Task.Delay(16);
                }
                Assert.True(samples.All(x => x == end), $"开关拖动到 {last} 后，松手轨迹：{string.Join(", ", samples)}");
                Assert.Equal(end / 20d, fill.Opacity);
            }
        });

    [Fact]
    public Task BoundValueIsVisibleImmediatelyAndPartialDragSettlesFromReleasePoint()
        => WithSwitchAsync("Fluent11", async (root, toggle, area, knob, fill) =>
        {
            Assert.Equal(20, knob.X);
            Assert.Equal(1, fill.Opacity);
            var mouse = new DesktopTestMouse(root);
            mouse.MoveTo(area, 32);
            mouse.Press();
            mouse.MoveTo(area, 24);
            mouse.MoveTo(area, 17);
            var last = knob.X;
            mouse.Release();
            Assert.False(toggle.IsOn);
            Assert.InRange(last, 1, 9);
            Assert.Equal(last, knob.X, 3);
            await WaitForAsync(() => knob.X == 0 && fill.Opacity == 0);
        }, initiallyOn: true);

    [Theory]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task ClickClosesContinuouslyAndCanReverseMidFlight(string style)
        => WithSwitchAsync(style, async (root, toggle, area, knob, fill) =>
        {
            var surface = Find<AniMeido.App.Controls.DesktopSwitchSurface>(toggle, _ => true);
            var duration = style switch { "Fluent10" => 110, "Fluent11" => 130, _ => 150 };
            var mouse = new DesktopTestMouse(root);
            mouse.Click(area);
            Assert.True(toggle.IsOn);
            Assert.Equal(duration, surface.TransitionMilliseconds);
            await WaitForAsync(() => knob.X is > 0 and < 20);
            await WaitForAsync(() => knob.X == 20 && fill.Opacity == 1);
            mouse.Click(area);
            Assert.False(toggle.IsOn);
            Assert.Equal(duration, surface.TransitionMilliseconds);
            Assert.InRange(knob.X, 19, 20);
            await WaitForAsync(() => knob.X is > 2 and < 18);
            var position = knob.X;
            var opacity = fill.Opacity;
            mouse.Click(area);
            Assert.True(toggle.IsOn);
            Assert.InRange(Math.Abs(position - knob.X), 0, 1);
            Assert.InRange(Math.Abs(opacity - fill.Opacity), 0, .05);
            await WaitForAsync(() => knob.X == 20 && fill.Opacity == 1);
            toggle.IsOn = false;
            await WaitForAsync(() => knob.X is > 0 and < 20);
            root.Children.Remove(toggle);
            toggle.IsOn = true;
            root.Children.Add(toggle);
            root.UpdateLayout();
            Assert.Equal(20, knob.X);
            await Task.Delay(180);
            Assert.Equal(20, knob.X);
        });

    [Theory]
    [InlineData("Paper")]
    [InlineData("Fluent11")]
    [InlineData("Fluent10")]
    public Task KnobReactsTowardsThePointerWithoutChangingTheThresholdOrTrack(string style)
        => WithSwitchAsync(style, async (root, toggle, area, knob, fill) =>
        {
            var mouse = new DesktopTestMouse(root, 12);
            var ball = Find<Ellipse>(area, _ => true);
            double Lead() => (ball.RenderTransform as CompositeTransform)?.TranslateX ?? 0;
            var size = area.ActualSize;
            mouse.MoveTo(area, 37);
            await Task.Delay(110);
            Assert.InRange(Lead(), .3, 2);
            Assert.Equal(0, knob.X);
            Assert.Equal(0, fill.Opacity);
            mouse.MoveTo(area, 3);
            await WaitForAsync(() => Lead() < -.15);
            Assert.False(toggle.IsOn);
            mouse.MoveTo(area, 10);
            mouse.Press();
            try
            {
                mouse.MoveTo(area, 18);
                mouse.MoveTo(area, 25);
                await Task.Delay(92);
                Assert.InRange(Lead(), .3, 2);
                Assert.Equal(style != "Fluent10", ((CompositeTransform)ball.RenderTransform).ScaleX > 1.025);
                Assert.InRange(knob.X, 11, 19);
                Assert.Equal(knob.X / 20, fill.Opacity, 3);
                Assert.False(toggle.IsOn);
            }
            finally { mouse.Release(); }
            Assert.True(toggle.IsOn);
            await WaitForAsync(() => knob.X == 20 && Lead() == 0);
            Assert.Equal(size, area.ActualSize);
            Assert.Null(ball.RenderTransform);
            mouse.MoveTo(area, 32);
            mouse.Press();
            try
            {
                mouse.MoveTo(area, 19);
                await WaitForAsync(() => Lead() < -.3);
                var previous = Lead();
                mouse.MoveTo(area, 27);
                Assert.Equal(previous, Lead());
                await WaitForAsync(() => Lead() > .3);
            }
            finally { mouse.Release(); }
            // 净位移很小时原生开关可能按单击处理，不能按指针最后一次移动方向猜测结果。
            var afterTurn = toggle.IsOn;
            await WaitForAsync(() => knob.X == (afterTurn ? 20 : 0) && ball.RenderTransform == null);
            Assert.Equal(afterTurn ? 1 : 0, fill.Opacity);
            Assert.True(toggle.Focus(FocusState.Keyboard));
            mouse.Key(Windows.System.VirtualKey.Space);
            await WaitForAsync(() => toggle.IsOn != afterTurn && knob.X == (afterTurn ? 0 : 20));
            Assert.Null(ball.RenderTransform);
        });

    [Fact]
    public Task TurningOffMotionSettlesTheDecorationButLeavesDraggingNative()
        => WithSwitchAsync("Paper", async (root, toggle, area, knob, fill) =>
        {
            var mouse = new DesktopTestMouse(root, 10);
            var ball = Find<Ellipse>(area, _ => true);
            mouse.MoveTo(area, 34);
            await Task.Delay(110);
            Assert.NotNull(ball.RenderTransform);
            var resources = Application.Current.Resources;
            try
            {
                resources["DesktopMotionEnabled"] = false;
                DesktopPresentationPreferences.NotifyAppearanceChanged();
                Assert.Null(ball.RenderTransform);
                mouse.DragAcross(area, 10, 32);
                Assert.True(toggle.IsOn);
                Assert.Equal(20, knob.X);
                Assert.Equal(1, fill.Opacity);
                Assert.Null(ball.RenderTransform);
            }
            finally
            {
                resources["DesktopMotionEnabled"] = true;
                DesktopPresentationPreferences.NotifyAppearanceChanged();
            }
            mouse.MoveTo(root, 300, 300);
            mouse.MoveTo(area, 7);
            await WaitForAsync(() => ball.RenderTransform != null);
            root.Children.Remove(toggle);
            await WaitForAsync(() => !area.IsLoaded);
            Assert.Null(ball.RenderTransform);
        });

    private static Task WithSwitchAsync(string style, Func<Grid, ToggleSwitch, Grid, TranslateTransform, Rectangle, Task> check,
        bool initiallyOn = false)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style, ThemeSetting = "Light" });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var toggle = new ToggleSwitch { IsOn = initiallyOn, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            root.Children.Add(toggle);
            root.UpdateLayout();
            var area = Find<Grid>(toggle, p => p.Name == "SwitchAreaGrid");
            var knob = Assert.IsType<TranslateTransform>(Find<Grid>(toggle, p => p.Name == "SwitchKnob").RenderTransform);
            var fill = Find<Rectangle>(toggle, p => p.Name == "SwitchKnobBounds");
            await WaitForAsync(() => area.IsLoaded && area.ActualWidth > 0);
            await Task.Delay(30);
            await check(root, toggle, area, knob, fill);
        });
}
