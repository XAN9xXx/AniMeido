using AniMeido.App.Controls;
using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.System;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopPointerSurfaceTests
{
    [Theory]
    [InlineData("Paper", "DesktopButtonStyle")]
    [InlineData("Fluent11", "DesktopAccentButtonStyle")]
    [InlineData("Fluent10", "DesktopSubtleButtonStyle")]
    [InlineData("Paper", "DesktopCardButtonStyle")]
    [InlineData("Fluent11", "DesktopToggleButtonStyle")]
    public Task ActionSinksAtTheActualContactAndNeverChangesItsHitBox(string style, string template)
        => WithButtonAsync(style, template, async (root, button, surface, mouse, _) =>
        {
            var visual = ElementCompositionPreview.GetElementVisual(surface);
            var rest = visual.CenterPoint;
            var size = button.ActualSize;
            var start = button.TransformToVisual(root).TransformPoint(default);
            var clicks = 0;
            button.Click += (_, _) => ++clicks;
            mouse.MoveTo(button, 17, 9);
            mouse.Press();
            try
            {
                await Task.Delay(135);
                Assert.InRange(visual.Scale.X, .95f, .997f);
                Assert.Equal(visual.Scale.X, visual.Scale.Y);
                Assert.InRange(visual.CenterPoint.X, 15, 19);
                Assert.InRange(visual.CenterPoint.Y, 7, 11);
                Assert.Equal(size, button.ActualSize);
                Assert.Equal(start, button.TransformToVisual(root).TransformPoint(default));
                Assert.Null(button.RenderTransform);
                mouse.MoveTo(button, button.ActualWidth - 1, button.ActualHeight - 1);
            }
            finally { mouse.Release(); }
            Assert.Equal(1, clicks);
            await WaitForAsync(() => visual.Scale == Vector3.One);
            Assert.Equal(rest, visual.CenterPoint);
            mouse.MoveTo(root, 2, 2);
            Assert.True(button.Focus(FocusState.Keyboard));
            mouse.Key(VirtualKey.Space);
            Assert.Equal(2, clicks);
            Assert.Equal(Vector3.One, visual.Scale);
        });

    [Theory]
    [InlineData("Paper")]
    [InlineData("Fluent11")]
    [InlineData("Fluent10")]
    public Task LightTracksTheLatestPointWithoutLayoutAndStopsOnPreferenceChange(string style)
        => WithButtonAsync(style, "DesktopButtonStyle", async (root, button, surface, mouse, setMotion) =>
        {
            mouse.MoveTo(button, 9);
            await Task.Delay(265);
            var left = await EndsAsync(button);
            var layout = 0;
            void Changed(object? sender, object args) => ++layout;
            button.LayoutUpdated += Changed;
            try
            {
                for (var i = 0; i < 32; i++) mouse.MoveTo(button, i % 2 == 0 ? 12 : button.ActualWidth - 8);
                await Task.Delay(48);
            }
            finally { button.LayoutUpdated -= Changed; }
            var right = await EndsAsync(button);
            Assert.True(Math.Abs(left.Left - right.Left) > 18 && Math.Abs(left.Right - right.Right) > 18,
                $"{style} 左右采样 {left} -> {right}");
            Assert.Equal(0, layout);
            mouse.Press();
            try
            {
                await Task.Delay(55);
                setMotion(false);
                Assert.Equal(Vector3.One, ElementCompositionPreview.GetElementVisual(surface).Scale);
                var stopped = await EndsAsync(button);
                Assert.InRange(Math.Abs(stopped.Left - stopped.Right), 0, 2);
            }
            finally { mouse.Release(); }
            mouse.MoveTo(root, 2, 2);
            mouse.Click(button);
            await Task.Delay(55);
            var plain = await EndsAsync(button);
            Assert.InRange(Math.Abs(plain.Left - plain.Right), 0, 2);
            Assert.Equal(Vector3.One, ElementCompositionPreview.GetElementVisual(surface).Scale);
        });

    [Fact]
    public Task ASecondTouchReversesInPlaceAndUnloadClearsTheDecoration()
        => WithButtonAsync("Paper", "DesktopButtonStyle", async (root, button, surface, mouse, _) =>
        {
            var visual = ElementCompositionPreview.GetElementVisual(surface);
            mouse.Click(button, 11, 8);
            await Task.Delay(45);
            Assert.True(visual.Scale.X < .998);
            var scale = visual.Scale;
            var center = visual.CenterPoint;
            mouse.MoveTo(button, 192, 36);
            mouse.Press();
            try
            {
                Assert.Equal(scale, visual.Scale);
                Assert.Equal(center, visual.CenterPoint);
                await WaitForAsync(() => visual.CenterPoint.X > 178);
                root.Children.Remove(button);
                await WaitForAsync(() => !surface.IsLoaded);
                Assert.Equal(Vector3.One, visual.Scale);
            }
            finally { mouse.Release(); }
        });

    [Theory]
    [InlineData("Paper")]
    [InlineData("Fluent11")]
    [InlineData("Fluent10")]
    public Task CoverExpanderAndNativeActionsKeepTheirOwnTemplatesAndInput(string style)
        => WithButtonAsync(style, "DesktopButtonStyle", async (root, _, _, mouse, _) =>
        {
            var drop = new DropDownButton { Content = "移到", Flyout = new MenuFlyout { Items = { new MenuFlyoutItem { Text = "追番" } } } };
            var check = new CheckBox { Content = "仅显示未关联" };
            var link = new HyperlinkButton { Content = "查看" };
            var cover = new Button { Content = "作品", Style = (Style)Application.Current.Resources["DesktopCoverButtonStyle"] };
            var expander = new Expander { Header = "更多", Content = "附加内容" };
            var controls = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(32), Spacing = 12, Children = { drop, check, link, cover, expander } };
            root.Children.Add(controls);
            root.UpdateLayout();
            await WaitForAsync(() => drop.IsLoaded && drop.ActualWidth > 0 && expander.IsLoaded);
            var header = Find<ToggleButton>(expander, _ => true);
            var inactive = new List<string>();
            foreach (var item in new ButtonBase[] { drop, check, link, cover, header })
            {
                mouse.MoveTo(item);
                await Task.Yield();
                mouse.Press();
                try
                {
                    await Task.Delay(80);
                    var surface = (FrameworkElement)VisualTreeHelper.GetChild(item, 0);
                    if (ElementCompositionPreview.GetElementVisual(surface).Scale.X > .999f)
                        inactive.Add($"{item.GetType().Name}/{surface.Name}");
                }
                finally { mouse.Release(); }
                if (item == drop) drop.Flyout.Hide();
            }
            Assert.True(check.IsChecked);
            Assert.True(expander.IsExpanded);
            Assert.Empty(inactive);
        });

    [Theory]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task TheFarCornerDoesNotKeepASecondGlow(string style)
        => WithButtonAsync(style, "DesktopButtonStyle", async (root, button, _, mouse, setMotion) =>
        {
            mouse.MoveTo(button, button.ActualWidth - 12, 25);
            await Task.Delay(215);
            var lit = await CornerAsync();
            setMotion(false);
            var plain = await CornerAsync();
            var differences = lit.Zip(plain, (a, b) => Math.Abs(a - b)).ToArray();
            Assert.InRange(differences.Max(), 0, 2);

            async Task<List<byte>> CornerAsync()
            {
                var image = new RenderTargetBitmap();
                await image.RenderAsync(button);
                var pixels = (await image.GetPixelsAsync()).ToArray();
                var values = new List<byte>();
                for (var y = 4; y < 17; ++y)
                    for (var x = 5; x < 33; ++x)
                        values.Add(pixels[4 * (image.PixelWidth * y + x)]);
                return values;
            }
        }, dark: true);

    [Theory]
    [InlineData("Paper", "DesktopUnderlinedSectionTabStyle", false)]
    [InlineData("Paper", "DesktopFilledSectionTabStyle", true)]
    [InlineData("Fluent11", "DesktopFilledSectionTabStyle", false)]
    [InlineData("Fluent10", "DesktopFilledSectionTabStyle", true)]
    [InlineData("Fluent11", "DesktopToggleButtonStyle", true)]
    public Task SelectedFillSpreadsFromTheTapButTheLabelAndHitBoxStayStill(string style, string template, bool dark)
        => WithButtonAsync(style, template, async (root, button, surface, mouse, motion) =>
        {
            var chip = Assert.IsType<ToggleButton>(button);
            var origin = chip.TransformToVisual(root).TransformPoint(default);
            var size = chip.ActualSize;
            mouse.Click(chip, 36);
            Assert.True(chip.IsChecked);
            var opening = Assert.IsType<LinearGradientBrush>(surface.Background);
            Assert.InRange(BandCenter(opening), .10, .24);
            var first = new RenderTargetBitmap();
            await first.RenderAsync(surface);
            var firstPixels = (await first.GetPixelsAsync()).ToArray();
            var far = 4 * (first.PixelWidth * (first.PixelHeight / 2) + first.PixelWidth - 36);
            var selected = opening.GradientStops[1].Color;
            // 合成器更新渐变前的首帧可以保留按下色，但不能先亮满再退回触点。
            Assert.True(Math.Abs(firstPixels[far] - selected.B) + Math.Abs(firstPixels[far + 1] - selected.G)
                + Math.Abs(firstPixels[far + 2] - selected.R) > 6, $"{style} 远侧先闪过完整选中色。");
            var firstRight = opening.GradientStops[2].Offset;
            await WaitForAsync(() => opening.GradientStops[2].Offset > firstRight);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(surface);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            var left = (bitmap.PixelHeight / 2 * bitmap.PixelWidth + 36) * 4;
            var right = left + (bitmap.PixelWidth - 72) * 4;
            var contrast = Enumerable.Range(0, 3).Max(c => Math.Abs(pixels[left + c] - pixels[right + c]));
            Assert.True(contrast > 4, $"{style}/{template} 展开时触点和远端色差仅 {contrast}。");
            mouse.MoveTo(root, 8, 8);
            Assert.Same(opening, surface.Background);
            await WaitForAsync(() => surface.Background is SolidColorBrush);
            Assert.Same(DesktopButtonSurfaceMotion.GetFill(surface), surface.Background);
            Assert.Equal(size, chip.ActualSize);
            Assert.Equal(origin, chip.TransformToVisual(root).TransformPoint(default));

            chip.IsChecked = false;
            mouse.Click(chip, 181);
            Assert.InRange(BandCenter(Assert.IsType<LinearGradientBrush>(surface.Background)), .76, .91);
            chip.IsChecked = false;
            Assert.IsType<SolidColorBrush>(surface.Background);
            Assert.True(chip.Focus(FocusState.Keyboard));
            mouse.Key(VirtualKey.Space);
            Assert.InRange(BandCenter(Assert.IsType<LinearGradientBrush>(surface.Background)), .49, .51);
            motion(false);
            Assert.Same(DesktopButtonSurfaceMotion.GetFill(surface), surface.Background);
            chip.IsChecked = false;
            mouse.Click(chip, 23);
            Assert.True(chip.IsChecked);
            Assert.IsType<SolidColorBrush>(surface.Background);

            static double BandCenter(LinearGradientBrush fill)
                => (fill.GradientStops[1].Offset + fill.GradientStops[^2].Offset) / 2;
        }, dark);

    [Theory]
    [InlineData("Fluent11")]
    [InlineData("Fluent10")]
    public Task UnderlinedTabsRevealOnlyTheMarkerAndCancelOnRetarget(string style)
        => WithButtonAsync(style, "DesktopUnderlinedSectionTabStyle", async (root, button, surface, mouse, stop) =>
        {
            var toggle = Assert.IsType<ToggleButton>(button);
            var bar = Find<Border>(button, part => part.Name == "SelectionMarker");
            var visual = ElementCompositionPreview.GetElementVisual(bar);
            toggle.IsChecked = true;
            Assert.Null(visual.Clip);
            toggle.IsChecked = false;
            mouse.Click(toggle, 167);
            var clip = Assert.IsType<Microsoft.UI.Composition.InsetClip>(visual.Clip);
            Assert.True(clip.LeftInset > 2 * clip.RightInset && clip.RightInset > 0);
            Assert.IsNotType<LinearGradientBrush>(surface.Background);
            toggle.IsChecked = false;
            Assert.Null(visual.Clip);
            Assert.Equal(0, bar.Opacity);
            mouse.Click(toggle, 23);
            clip = Assert.IsType<Microsoft.UI.Composition.InsetClip>(visual.Clip);
            Assert.True(clip.RightInset > 2 * clip.LeftInset);
            await WaitForAsync(() => visual.Clip == null);
            Assert.Equal(1, bar.Opacity);
            toggle.IsChecked = false;
            Assert.True(toggle.Focus(FocusState.Keyboard));
            mouse.Key(VirtualKey.Space);
            clip = Assert.IsType<Microsoft.UI.Composition.InsetClip>(visual.Clip);
            Assert.InRange(Math.Abs(clip.LeftInset - clip.RightInset), 0, 2);
            stop(false);
            Assert.Null(visual.Clip);
            Assert.Equal(1, bar.Opacity);
        });

    [Fact]
    public Task ALabelWithItsOwnContextMenuDoesNotStealTheFilterTap()
        => WithButtonAsync("Paper", "DesktopUnderlinedSectionTabStyle", async (root, button, surface, mouse, _) =>
        {
            var label = new TextBlock { Text = "TV 动画 23", ContextFlyout = new MenuFlyout(), Width = 166 };
            button.Content = label;
            await WaitForAsync(() => label.IsLoaded && label.ActualWidth > 0);
            var contact = label.TransformToVisual(button).TransformPoint(new(13, 0)).X;
            mouse.MoveTo(label, 13);
            mouse.Press();
            await Task.Delay(108);
            mouse.Release();
            var fill = Assert.IsType<LinearGradientBrush>(surface.Background);
            var pivot = (fill.GradientStops[1].Offset + fill.GradientStops[2].Offset) * button.ActualWidth / 2;
            Assert.InRange(Math.Abs(pivot - contact), 0, 2);
        });

    [Fact]
    public Task PressingASegmentDoesNotMoveTheOtherItemsOrSelectUntilRelease()
        => WithButtonAsync("Paper", "DesktopButtonStyle", async (root, button, _, mouse, _) =>
        {
            var list = new ListBox
            {
                Style = (Style)Application.Current.Resources["DesktopSegmentsStyle"],
                VerticalAlignment = VerticalAlignment.Top, Width = 420,
            };
            foreach (var label in new[] { "封面", "详细", "紧凑" }) list.Items.Add(new ListBoxItem { Content = label });
            list.SelectedIndex = 0;
            root.Children.Add(list);
            var item = (ListBoxItem)list.Items[2];
            await WaitForAsync(() => item.IsLoaded && item.ActualWidth > 0);
            var face = Find<Border>(item, element => element.Name == "SegmentSurface");
            var sibling = (ListBoxItem)list.Items[1];
            var before = sibling.TransformToVisual(root).TransformPoint(default);
            var visual = ElementCompositionPreview.GetElementVisual(face);
            mouse.MoveTo(item, 19);
            mouse.Press();
            try
            {
                await Task.Delay(95);
                Assert.InRange(visual.Scale.X, .95f, .998f);
                Assert.InRange(visual.CenterPoint.X, 16, 22);
                Assert.Equal(before, sibling.TransformToVisual(root).TransformPoint(default));
                Assert.Equal(0, list.SelectedIndex);
            }
            finally { mouse.Release(); }
            await WaitForAsync(() => visual.Scale == Vector3.One);
            Assert.Equal(2, list.SelectedIndex);
        });

    [Theory]
    [InlineData("Paper", "DesktopArchiveListItemStyle")]
    [InlineData("Fluent11", "DesktopListViewItemStyle")]
    [InlineData("Fluent10", "DesktopGridViewItemStyle")]
    public Task SelectableRowsPressAtThePointerWithoutChangingLayoutOrSelectingEarly(string style, string template)
        => WithButtonAsync(style, "DesktopButtonStyle", async (root, _, _, mouse, stop) =>
        {
            ListViewBase list = template == "DesktopGridViewItemStyle" ? new GridView() : new ListView();
            list.ItemContainerStyle = (Style)Application.Current.Resources[template];
            list.SelectionMode = ListViewSelectionMode.Single;
            list.HorizontalAlignment = HorizontalAlignment.Left;
            list.VerticalAlignment = VerticalAlignment.Top;
            list.Width = 384;
            list.Height = 180;
            list.ItemsSource = new[] { new TextBlock { Text = "测试条目", Width = 220, Height = 42 } };
            root.Children.Add(list);
            await WaitForAsync(() => list.ContainerFromIndex(0) is SelectorItem { ActualWidth: > 0 });
            var item = Assert.IsAssignableFrom<SelectorItem>(list.ContainerFromIndex(0));
            var face = Find<Border>(item, e => e.Name == "DesktopListSurface");
            var marker = Find<Border>(item, e => e.Name == "DesktopListIndicator");
            var pose = ElementCompositionPreview.GetElementVisual(face);
            var start = item.TransformToVisual(root).TransformPoint(default);
            mouse.MoveTo(face, 29, 13);
            mouse.Press();
            try
            {
                await Task.Delay(95);
                Assert.InRange(pose.Scale.X, .96f, .998f);
                Assert.InRange(pose.CenterPoint.X, 27, 31);
                Assert.InRange(pose.CenterPoint.Y, 11, 15);
                Assert.Equal(start, item.TransformToVisual(root).TransformPoint(default));
                Assert.False(item.IsSelected);
                Assert.Equal(0, marker.Opacity);
            }
            finally { mouse.Release(); }
            await WaitForAsync(() => item.IsSelected && pose.Scale == Vector3.One);
            Assert.Equal(1, marker.Opacity);
            mouse.MoveTo(face, 166, 21);
            mouse.Press();
            try
            {
                await WaitForAsync(() => pose.Scale.X < .999);
                stop(false);
                Assert.Equal(Vector3.One, pose.Scale);
                Assert.True(item.IsSelected);
                Assert.Equal(1, marker.Opacity);
            }
            finally { mouse.Release(); }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OnlyTheActualActionPressesInsideAListRow(bool clickable)
        => WithButtonAsync("Fluent11", "DesktopButtonStyle", async (root, button, surface, mouse, _) =>
        {
            root.Children.Remove(button);
            button.HorizontalAlignment = HorizontalAlignment.Right;
            var list = new ListView
            {
                Width = 420, Height = 190, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = clickable,
                ItemsSource = new[] { new Grid { Children = { button } } },
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            int rows = 0, actions = 0;
            list.ItemClick += (_, _) => rows++;
            button.Click += (_, _) => actions++;
            root.Children.Add(list);
            await WaitForAsync(() => button.IsLoaded && list.ContainerFromIndex(0) is ListViewItem { ActualWidth: > 0 });
            var item = Assert.IsType<ListViewItem>(list.ContainerFromIndex(0));
            var row = ElementCompositionPreview.GetElementVisual(Find<Border>(item, e => e.Name == "DesktopListSurface"));
            var child = ElementCompositionPreview.GetElementVisual(surface);
            mouse.MoveTo(button, 60, 21);
            mouse.Press();
            try
            {
                await Task.Delay(100);
                Assert.InRange(child.Scale.X, .96f, .998f);
                Assert.Equal(Vector3.One, row.Scale);
            }
            finally { mouse.Release(); }
            Assert.Equal(1, actions);
            Assert.Equal(0, rows);
            mouse.MoveTo(item, 37, 18);
            mouse.Press();
            try
            {
                await Task.Delay(100);
                Assert.Equal(clickable, row.Scale.X < .999);
            }
            finally { mouse.Release(); }
            await WaitForAsync(() => row.Scale == Vector3.One);
            Assert.Equal(clickable ? 1 : 0, rows);
            Assert.Equal(1, actions);
        });

    private static async Task<(int Left, int Right)> EndsAsync(ButtonBase button)
    {
        var image = new RenderTargetBitmap();
        await image.RenderAsync(button);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        int Ink(int x)
        {
            var offset = (image.PixelHeight / 2 * image.PixelWidth + x) * 4;
            return pixels[offset] + pixels[offset + 1] + pixels[offset + 2];
        }
        return (Ink(1) + Ink(2), Ink(image.PixelWidth - 2) + Ink(image.PixelWidth - 3));
    }

    private static Task WithButtonAsync(string style, string template,
        Func<Grid, ButtonBase, ContentPresenter, DesktopTestMouse, Action<bool>, Task> check, bool dark = false)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style, ThemeSetting = dark ? "Dark" : "Light" });
            var enabled = true;
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var mouse = new DesktopTestMouse(root, 8);
            mouse.MoveTo(root, 2, 2);
            ButtonBase button = template == "DesktopToggleButtonStyle" || template.EndsWith("SectionTabStyle", StringComparison.Ordinal)
                ? new ToggleButton() : new Button();
            button.Style = (Style)Application.Current.Resources[template];
            button.Width = 216;
            button.Height = 48;
            button.Content = "示例";
            button.HorizontalAlignment = HorizontalAlignment.Center;
            button.VerticalAlignment = VerticalAlignment.Center;
            root.Children.Add(button);
            await WaitForAsync(() => button.IsLoaded && button.ActualWidth > 0);
            var surface = Find<ContentPresenter>(button, p => p.Name is "Surface" or "ContentPresenter");
            await check(root, button, surface, mouse, on => { enabled = on; theme.RefreshSystemMotionPreference(); });
        });
}
