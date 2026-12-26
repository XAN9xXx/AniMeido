using AniMeido.App.Services;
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
