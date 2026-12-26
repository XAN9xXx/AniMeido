using AniMeido.App.Services;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopDisclosureMotionTests
{
    [Theory]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task ExpanderRevealsTheBodyAndChevronTogetherWithoutRemeasuringTheContents(string style)
        => WithMotionAsync(style, async (root, stopMotion) =>
        {
            var button = new Button { Content = "执行", VerticalAlignment = VerticalAlignment.Bottom };
            var calls = 0;
            button.Click += (_, _) => calls++;
            var body = new MeasuredBody { Height = 140, Children = { button } };
            var expander = new Expander { Header = "效果预览", Content = body, Width = 320, VerticalAlignment = VerticalAlignment.Top };
            root.Children.Add(expander);
            root.UpdateLayout();
            var header = Find<ToggleButton>(expander, p => p.Name == "ExpanderHeader");
            var clip = Find<Border>(expander, p => p.Name == "ExpanderContentClip");
            var rotation = Assert.IsType<RotateTransform>(Find<FontIcon>(header, p => p.Glyph == "\uE70D").RenderTransform);
            await WaitForAsync(() => header.IsLoaded);
            var closed = expander.ActualHeight;
            var mouse = new DesktopTestMouse(root);
            mouse.Click(header);
            Assert.True(expander.IsExpanded);
            root.UpdateLayout();
            Assert.True(expander.ActualHeight <= closed + 1 && rotation.Angle < 1,
                $"展开首帧：高度 {closed} → {expander.ActualHeight}，箭头 {rotation.Angle}°");
            await WaitForAsync(() => expander.ActualHeight > closed + 1 && rotation.Angle > 0);
            Assert.InRange(expander.ActualHeight, closed + 1, closed + 139);
            Assert.InRange(rotation.Angle, 1, 179);
            Assert.True(button.ActualHeight > 0);
            mouse.Click(button);
            Assert.Equal(0, calls);
            button.Focus(FocusState.Keyboard);
            Assert.NotSame(button, FocusManager.GetFocusedElement(root.XamlRoot!));
            await WaitForAsync(() => clip.IsHitTestVisible && expander.ActualHeight >= closed + 140 && rotation.Angle == 180);
            var opened = expander.ActualHeight;
            Assert.InRange(body.Measures, 1, 3);
            mouse.Click(button);
            Assert.Equal(1, calls);

            Assert.True(header.Focus(FocusState.Keyboard));
            mouse.Key(VirtualKey.Space);
            Assert.False(expander.IsExpanded);
            root.UpdateLayout();
            Assert.Equal(opened, expander.ActualHeight);
            Assert.False(clip.IsHitTestVisible);
            await WaitForAsync(() => expander.ActualHeight < opened - 1);
            var halfway = expander.ActualHeight;
            Assert.True(halfway > closed);
            var angle = rotation.Angle;
            expander.IsExpanded = true;
            root.UpdateLayout();
            Assert.InRange(Math.Abs(halfway - expander.ActualHeight), 0, 1);
            Assert.InRange(Math.Abs(angle - rotation.Angle), 0, 1);
            stopMotion();
            root.UpdateLayout();
            Assert.Equal(opened, expander.ActualHeight);
            Assert.Equal(180, rotation.Angle);
            expander.IsExpanded = false;
            root.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, clip.Visibility);
            Assert.Equal(closed, expander.ActualHeight);
            Assert.Equal(0, rotation.Angle);
        });

    [Theory]
    [InlineData(ExpandDirection.Down)]
    [InlineData(ExpandDirection.Up)]
    public Task ExpandedBodyReflowsAndLosesFocusAsSoonAsCollapseStarts(ExpandDirection direction)
        => WithMotionAsync("Fluent11", async (root, _) =>
        {
            var text = new TextBlock { Text = new string('字', 48), TextWrapping = TextWrapping.Wrap };
            var button = new Button { Content = "编辑" };
            var expander = new Expander
            {
                Header = "更多", Content = new StackPanel { Children = { text, button } }, IsExpanded = true,
                Width = 360, ExpandDirection = direction, VerticalAlignment = VerticalAlignment.Top,
            };
            root.Children.Add(expander);
            root.UpdateLayout();
            var header = Find<ToggleButton>(expander, p => p.Name == "ExpanderHeader");
            var clip = Find<Border>(expander, p => p.Name == "ExpanderContentClip");
            await WaitForAsync(() => button.IsLoaded);
            var full = expander.ActualHeight;
            Assert.True(full > header.ActualHeight + 50);
            Assert.True(button.Focus(FocusState.Keyboard));
            expander.IsExpanded = false;
            Assert.Same(header, FocusManager.GetFocusedElement(root.XamlRoot!));
            button.Focus(FocusState.Keyboard);
            Assert.Same(header, FocusManager.GetFocusedElement(root.XamlRoot!));
            Assert.Equal(Visibility.Visible, clip.Visibility);
            await WaitForAsync(() => clip.Visibility == Visibility.Collapsed);
            root.UpdateLayout();
            var closed = expander.ActualHeight;
            Assert.InRange(closed, header.ActualHeight, header.ActualHeight + 8);

            expander.IsExpanded = true;
            await WaitForAsync(() => expander.ActualHeight > closed);
            expander.Width = 210;
            text.Text += new string('字', 36);
            await WaitForAsync(() => clip.IsHitTestVisible && expander.ActualHeight > full);
            Assert.True(clip.ActualHeight >= text.ActualHeight + button.ActualHeight);
            Assert.Equal(direction == ExpandDirection.Up, Grid.GetRow(header) == 1);
            expander.IsExpanded = false;
            root.Children.Remove(expander);
            expander.IsExpanded = true;
            root.Children.Add(expander);
            root.UpdateLayout();
            var restored = expander.ActualHeight;
            Assert.True(restored > full);
            await Task.Delay(220);
            Assert.Equal(restored, expander.ActualHeight);
        });

    [Fact]
    public Task ColdLayoutDoesNotConsumeTheFirstRevealFrame()
        => WithMotionAsync("Fluent10", async (root, _) =>
        {
            var body = new MeasuredBody { Height = 180, FirstMeasureDelay = 80 };
            var expander = new Expander { Content = body, Header = "筛选档案", Width = 320, VerticalAlignment = VerticalAlignment.Top };
            root.Children.Add(expander);
            root.UpdateLayout();
            var clip = Find<Border>(expander, p => p.Name == "ExpanderContentClip");
            await WaitForAsync(() => expander.IsLoaded);
            var heights = new List<double>();
            clip.SizeChanged += (_, e) =>
            {
                if (e.NewSize.Height > 0) heights.Add(e.NewSize.Height);
            };
            expander.IsExpanded = true;
            root.UpdateLayout();
            await WaitForAsync(() => clip.IsHitTestVisible && clip.ActualHeight >= body.Height);
            Assert.True(heights[0] <= clip.ActualHeight * .30, $"冷展开的可见高度：{string.Join(", ", heights)}");
            Assert.InRange(body.Measures, 1, 3);
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task FirstCollapseClipsOnlyTheHiddenPixelsAndReloadDropsOldAppearanceListeners()
        => WithMotionAsync("Paper", async (root, _) =>
        {
            var ink = Color.FromArgb(255, 10, 130, 110);
            var body = new Border { Height = 160, Background = new SolidColorBrush(ink) };
            var expander = new Expander { Header = "展开", IsExpanded = true, Content = body };
            var toggle = new ToggleSwitch();
            var panel = new StackPanel { Width = 320, Children = { toggle, expander } };
            for (var i = 0; i < 2; i++)
            {
                root.Children.Add(panel);
                root.UpdateLayout();
                await WaitForAsync(() => body.IsLoaded && body.ActualHeight > 0);
                var clip = Find<Border>(expander, p => p.Name == "ExpanderContentClip");
                var top = body.TransformToVisual(root).TransformPoint(default);
                Task<Color> Pixel(double y) => PixelAsync(root, (int)top.X + 40, (int)(top.Y + y));
                Assert.Equal(ink, await Pixel(80));
                expander.IsExpanded = false;
                root.UpdateLayout();
                Assert.Equal(ink, await Pixel(80));
                await WaitForAsync(() => clip.ActualHeight is > 40 and < 130);
                Assert.Equal(ink, await Pixel(4));
                Assert.NotEqual(ink, await Pixel(150));

                toggle.IsOn = !toggle.IsOn;
                expander.IsExpanded = true;
                var controls = Descendants(panel).ToHashSet();
                root.Children.Remove(panel);
                var appearance = typeof(DesktopPresentationPreferences).GetField(nameof(DesktopPresentationPreferences.AppearanceChanged),
                    BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null) as Delegate;
                Assert.DoesNotContain(appearance?.GetInvocationList() ?? [],
                    handler => handler.Target is DependencyObject target && controls.Contains(target));
            }
        });

    private static Task WithMotionAsync(string style, Func<Grid, Action, Task> check)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            var enabled = true;
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            await check(root, () => { enabled = false; theme.RefreshSystemMotionPreference(); });
        });

    private sealed class MeasuredBody : Grid
    {
        public int FirstMeasureDelay { get; init; }
        public int Measures { get; private set; }
        protected override Size MeasureOverride(Size availableSize)
        {
            // 模拟冷开筛选器时首次生成并测量内容占用的 UI 线程时间。
            if (Measures == 0 && FirstMeasureDelay > 0) Thread.Sleep(FirstMeasureDelay);
            Measures++;
            return base.MeasureOverride(availableSize);
        }
    }

    [Theory]
    [MemberData(nameof(DesktopInteractionRenderTests.Modes), MemberType = typeof(DesktopInteractionRenderTests))]
    public Task ChoiceHoverIsVisibleAndFieldFocusKeepsItsOwnEdge(DesktopVisualStyle visual, bool dark)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, dark, async root =>
        {
            var combo = new ComboBox { ItemsSource = new[] { "时间", "评分" }, SelectedIndex = 0, Width = 260 };
            var expander = new Expander { Header = "更多筛选", Content = "选项" };
            var dropDown = new DropDownButton { Content = "状态", Width = 260 };
            var field = new TextBox { Text = "保留输入" };
            root.Children.Add(new StackPanel
            {
                Width = 260, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Children = { combo, expander, dropDown, field },
            });
            root.UpdateLayout();
            await Task.Delay(30);
            var mouse = new DesktopTestMouse(root);
            mouse.MoveTo(root, 800, 500);
            var controls = new List<Border>
            {
                Find<Border>(combo, p => p.Name == "ComboSurface"),
                Find<Border>(expander, p => p.Name == "ExpanderHeaderSurface"),
            };
            if (visual == DesktopVisualStyle.Paper) controls.Add(Find<Border>(dropDown, p => p.Name == "Surface"));
            foreach (var surface in controls)
            {
                var normal = await PixelAsync(surface);
                mouse.MoveTo(surface);
                if (surface.BackgroundTransition != null) await Task.Delay(160);
                var hover = await PixelAsync(surface);
                Assert.True(Math.Abs(hover.R - normal.R) >= 10, $"{surface.Name} 悬停：{normal} → {hover}");
                mouse.MoveTo(root, 800, 500);
                if (surface.BackgroundTransition != null) await Task.Delay(160);
                Assert.Equal(normal, await PixelAsync(surface));
            }

            var edge = Find<Border>(field, p => p.Name == "BorderElement");
            var resources = Application.Current.Resources;
            mouse.MoveTo(field);
            Assert.Same(resources["DesktopTextFieldHoverEdgeBrush"], edge.BorderBrush);
            Assert.True(field.Focus(FocusState.Keyboard));
            Assert.Same(resources["DesktopTextFieldFocusBrush"], edge.BorderBrush);
            Assert.Equal("保留输入", field.Text);
        });

    private static async Task<Color> PixelAsync(FrameworkElement surface, int? x = null, int? y = null)
    {
        var image = new RenderTargetBitmap();
        await image.RenderAsync(surface);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        var i = ((y ?? image.PixelHeight / 2) * image.PixelWidth + (x ?? image.PixelWidth * 2 / 3)) * 4;
        return Color.FromArgb(pixels[i + 3], pixels[i + 2], pixels[i + 1], pixels[i]);
    }
}
