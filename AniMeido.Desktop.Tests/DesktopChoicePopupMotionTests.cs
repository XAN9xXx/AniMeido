using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using Windows.System;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopChoicePopupMotionTests
{
    [Theory]
    [InlineData("Fluent11", false)]
    [InlineData("Fluent10", true)]
    [InlineData("Paper", false)]
    [InlineData("Paper", true)]
    public Task ComboOpensAtItsFieldAndKeepsNativePointerKeyboardAndEscape(string style, bool bottom)
        => WithThemeAsync(style, async (root, stopMotion) =>
        {
            var combo = new ComboBox
            {
                ItemsSource = new[] { "时间", "评分", "人数" }, SelectedIndex = 1, Width = 220,
                Margin = new Thickness(0, 64, 0, 64),
                VerticalAlignment = bottom ? VerticalAlignment.Bottom : VerticalAlignment.Top,
            };
            root.Children.Add(combo);
            await WaitForAsync(() => combo.ActualHeight > 0);
            var arrow = Find<FontIcon>(combo, x => x.Glyph == "\uE70D");
            var rotation = Assert.IsType<RotateTransform>(arrow.RenderTransform);
            var mouse = new DesktopTestMouse(root);
            try
            {
                mouse.Click(combo);
                var surface = await PopupAsync(root);
                var first = Y(surface);
                if (style == "Paper")
                    Assert.True(bottom ? first + surface.ActualHeight <= Y(combo) : first >= Y(combo) + combo.ActualHeight,
                        $"组合框 {Y(combo)}+{combo.ActualHeight}，箭头 {Y(arrow)}+{arrow.ActualHeight}，弹层 {first}+{surface.ActualHeight}");
                await VerifyEntryAsync(surface);
                Assert.InRange(Math.Abs(Y(surface) - first), 0, 1);
                if (style == "Paper") await WaitForAsync(() => rotation.Angle == 180);
                mouse.Key(VirtualKey.Escape);
                await WaitForAsync(() => !combo.IsDropDownOpen && !surface.IsLoaded);
                Assert.Equal(1, combo.SelectedIndex);
                Assert.Same(combo, FocusManager.GetFocusedElement(root.XamlRoot!));

                mouse.Click(combo);
                surface = await PopupAsync(root);
                Assert.True(surface.Opacity is > 0 and < 1);
                mouse.Key(VirtualKey.Escape);
                await WaitForAsync(() => !surface.IsLoaded);
                Assert.Equal(1, surface.Opacity);

                mouse.Click(combo);
                surface = await PopupAsync(root);
                Assert.True(surface.Opacity is > 0 and < 1);
                stopMotion();
                Assert.Equal(1, surface.Opacity);
                Assert.InRange(Math.Abs(Y(surface) - first), 0, 1);
                if (style == "Paper") Assert.Equal(180, rotation.Angle);
                var item = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(0));
                await WaitForAsync(() => item.IsLoaded && item.ActualHeight > 0);
                ClickOption(root, item);
                await WaitForAsync(() => !combo.IsDropDownOpen);
                Assert.Equal(0, combo.SelectedIndex);
                Assert.Equal(0, rotation.Angle);

                Assert.True(combo.Focus(FocusState.Keyboard));
                mouse.Key(VirtualKey.Space);
                surface = await PopupAsync(root);
                Assert.Equal(1, surface.Opacity);
                if (style == "Paper") Assert.InRange(Math.Abs(Y(surface) - first), 0, 1);
                mouse.Key(VirtualKey.Down);
                mouse.Key(VirtualKey.Enter);
                await WaitForAsync(() => !combo.IsDropDownOpen);
                Assert.Equal(1, combo.SelectedIndex);
            }
            finally { combo.IsDropDownOpen = false; }

            double Y(FrameworkElement item) => item.TransformToVisual(root).TransformPoint(default).Y;
        });

    [Theory]
    [Trait("Category", "Mechanism")]
    [InlineData("Paper", false)]
    [InlineData("Fluent11", false)]
    [InlineData("Fluent10", true)]
    [InlineData("Paper", true)]
    public Task PopupCannotPaintAnEmptyOrStaleLayoutOverItsFieldBeforeEntry(string style, bool suggest)
        => WithThemeAsync(style, async (root, stopMotion) =>
        {
            var values = Enumerable.Range(0, 67).Select(i => (2026 - i).ToString()).ToArray();
            Control owner = suggest
                ? new AutoSuggestBox()
                : new ComboBox { ItemsSource = values, SelectedIndex = 24 };
            owner.Width = 180;
            owner.VerticalAlignment = VerticalAlignment.Center;
            root.Children.Add(owner);
            await WaitForAsync(() => owner.IsLoaded && owner.ActualHeight > 0);
            var popup = Assert.IsType<Popup>(owner.FindName(suggest ? "SuggestionsPopup" : "Popup"));
            var surface = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
            var exposed = new List<string>();
            void CheckFirstLayout(object? sender, object args)
            {
                // Win32 可以先合成一次尚未 Loaded 的布局：初次是一行白框，重开则是上次的选项。
                if (popup.IsOpen && !surface.IsLoaded && surface.ActualHeight > 0 && surface.Opacity > 0)
                    exposed.Add($"{surface.ActualHeight} @ {surface.Opacity}");
            }
            surface.LayoutUpdated += CheckFirstLayout;
            var mouse = new DesktopTestMouse(root);
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    if (i == 1) stopMotion();
                    if (owner is AutoSuggestBox box)
                    {
                        await Task.Yield();
                        box.ItemsSource = values.Skip(i).Take(3).ToArray();
                        box.Focus(FocusState.Programmatic);
                        box.IsSuggestionListOpen = true;
                    }
                    else mouse.Click(owner);
                    await PopupAsync(root);
                    Assert.True(i == 0 ? surface.Opacity is > 0 and < 1 : surface.Opacity == 1);
                    await WaitForAsync(() => surface.Opacity == 1);
                    mouse.Key(VirtualKey.Escape);
                    await WaitForAsync(() => !surface.IsLoaded && !popup.IsOpen);
                    if (owner is ComboBox combo) combo.SelectedIndex = 3;
                }
                Assert.Empty(exposed);
            }
            finally
            {
                surface.LayoutUpdated -= CheckFirstLayout;
                if (owner is ComboBox combo) combo.IsDropDownOpen = false;
                else ((AutoSuggestBox)owner).IsSuggestionListOpen = false;
            }
        });

    [Theory]
    [InlineData("Fluent11", true)]
    [InlineData("Fluent10", false)]
    [InlineData("Paper", true)]
    public Task EscapeDuringTheOpeningLayoutCancelsOnlyThePendingList(string style, bool motion)
        => WithThemeAsync(style, async (root, stopMotion) =>
        {
            if (!motion) stopMotion();
            var combo = new ComboBox { Width = 160, VerticalAlignment = VerticalAlignment.Center };
            foreach (var label in new[] { "评分", "开播日期", "人数" })
                combo.Items.Add(new ComboBoxItem { Content = label });
            combo.SelectedIndex = 0;
            root.Children.Add(combo);
            await WaitForAsync(() => combo.IsLoaded && combo.ActualHeight > 0);
            var mouse = new DesktopTestMouse(root);
            var escaped = false;
            void OnKeyDown(object sender, KeyRoutedEventArgs e) => escaped |= e.Key == VirtualKey.Escape;
            root.KeyDown += OnKeyDown;
            try
            {
                mouse.Click(combo);
                Assert.True(combo.IsDropDownOpen);
                Assert.Same(combo.SelectedItem, FocusManager.GetFocusedElement(root.XamlRoot!));
                mouse.Key(VirtualKey.Escape);
                Assert.False(combo.IsDropDownOpen);
                await Task.Yield();
                Assert.DoesNotContain(VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot), p => p.IsOpen);
                Assert.False(escaped);
                Assert.Equal(0, combo.SelectedIndex);
                Assert.Same(combo, FocusManager.GetFocusedElement(root.XamlRoot!));

                mouse.Click(combo);
                var panel = await PopupAsync(root);
                await WaitForAsync(() => panel.Opacity == 1);
                mouse.Key(VirtualKey.Down);
                mouse.Key(VirtualKey.Enter);
                await WaitForAsync(() => !combo.IsDropDownOpen);
                Assert.Equal(1, combo.SelectedIndex);
            }
            finally
            {
                root.KeyDown -= OnKeyDown;
                combo.IsDropDownOpen = false;
            }
        });

    [Theory]
    [InlineData("Fluent10", false, 3)]
    [InlineData("Fluent11", true, 3)]
    [InlineData("Paper", true, 3)]
    [InlineData("Paper", false, 3)]
    [InlineData("Fluent10", true, 66)]
    [InlineData("Fluent11", false, 24)]
    [InlineData("Paper", true, 24)]
    public Task LongChoiceOpensOnItsSelectionEvenAfterBrowsingToTheOtherEnd(string style, bool explicitRows, int start)
        => WithThemeAsync(style, async (root, stopMotion) =>
        {
            var years = Enumerable.Range(0, 67).Select(i => (2026 - i).ToString()).ToArray();
            var combo = new ComboBox { Width = 150, VerticalAlignment = VerticalAlignment.Center };
            if (explicitRows)
                foreach (var year in years) combo.Items.Add(new ComboBoxItem { Content = year });
            else combo.ItemsSource = years;
            combo.SelectedIndex = start;
            root.Children.Add(combo);
            await WaitForAsync(() => combo.ActualHeight > 0);
            var mouse = new DesktopTestMouse(root);
            try
            {
                await VerifyOpenAsync(start, browse: true);
                await VerifyOpenAsync(start);
                stopMotion();
                combo.SelectedIndex = 24;
                await VerifyOpenAsync(24);

                mouse.Key(VirtualKey.Space);
                var opened = await PopupAsync(root);
                await WaitForAsync(() => combo.ContainerFromIndex(24) is ComboBoxItem { IsLoaded: true });
                Assert.Equal(1, opened.Opacity);
                mouse.Key(VirtualKey.Down);
                mouse.Key(VirtualKey.Enter);
                await WaitForAsync(() => !combo.IsDropDownOpen);
                Assert.Equal(25, combo.SelectedIndex);

                async Task VerifyOpenAsync(int index, bool browse = false)
                {
                    mouse.Click(combo);
                    var panel = await PopupAsync(root);
                    var scroll = Descendants(panel).OfType<ScrollViewer>().First();
                    var shown = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(index));
                    var y = shown.TransformToVisual(scroll).TransformPoint(default).Y;
                    var offset = scroll.VerticalOffset;
                    // Uno 在完成排版后才派发选项的 Loaded；首帧检查位置，入场完成时还要真能命中。
                    Assert.True(shown.ActualHeight > 0 && y >= -1 && y + shown.ActualHeight <= scroll.ActualHeight + 1,
                        $"第 {index} 项 {y}+{shown.ActualHeight}，视口 {scroll.ActualHeight}，偏移 {offset}/{scroll.ScrollableHeight}");
                    await WaitForAsync(() => panel.Opacity == 1 && shown.IsLoaded);
                    Assert.True(shown.IsHitTestVisible);
                    Assert.Equal(offset, scroll.VerticalOffset, 1);
                    Assert.Equal(index, combo.SelectedIndex);
                    if (browse)
                    {
                        var end = index < years.Length / 2 ? scroll.ScrollableHeight : 0;
                        scroll.ChangeView(null, end, null, true);
                        await WaitForAsync(() => Math.Abs(scroll.VerticalOffset - end) < 1);
                    }
                    mouse.Key(VirtualKey.Escape);
                    await WaitForAsync(() => !combo.IsDropDownOpen);
                    Assert.Same(combo, FocusManager.GetFocusedElement(root.XamlRoot!));
                    Assert.Equal(index, combo.SelectedIndex);
                }
            }
            finally { combo.IsDropDownOpen = false; }
        });

    [Fact]
    public Task PaperPopupRepositionsAfterItsHeightChangesAndResetsOnEachClose()
        => WithThemeAsync("Paper", async (root, _) =>
        {
            var choices = new ObservableCollection<string> { "时间", "评分", "人数" };
            var combo = new ComboBox
            {
                ItemsSource = choices, SelectedIndex = 1, Width = 200,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 480, 0, 0),
            };
            root.Children.Add(combo);
            await WaitForAsync(() => combo.ActualHeight > 0);
            var mouse = new DesktopTestMouse(root);
            try
            {
                for (var i = 0; i < 2; ++i)
                {
                    mouse.Click(combo);
                    var popup = await PopupAsync(root);
                    var below = Y(combo) + combo.ActualHeight + 4;
                    Assert.InRange(Math.Abs(Y(popup) - below), 0, 1);
                    var height = popup.ActualHeight;
                    choices.Add("名称");
                    choices.Add("热度");
                    await WaitForAsync(() => popup.ActualHeight > height + 50);
                    Assert.InRange(Math.Abs(Y(popup) + popup.ActualHeight + 4 - Y(combo)), 0, 1);
                    choices.RemoveAt(4);
                    choices.RemoveAt(3);
                    await WaitForAsync(() => Math.Abs(popup.ActualHeight - height) < 1);
                    Assert.InRange(Math.Abs(Y(popup) - below), 0, 1);
                    mouse.Key(VirtualKey.Escape);
                    await WaitForAsync(() => !popup.IsLoaded);
                    Assert.Null(popup.RenderTransform);
                    Assert.Equal(1, combo.SelectedIndex);
                }
            }
            finally { combo.IsDropDownOpen = false; }

            double Y(FrameworkElement item) => item.TransformToVisual(root).TransformPoint(default).Y;
        });

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    public Task TallPaperListReservesItsFieldWithoutLosingTheSelectedOption(float scale)
        => WithThemeAsync("Paper", async (root, _) =>
        {
            var combo = new ComboBox
            {
                ItemsSource = Enumerable.Range(0, 40).Select(i => $"年份 {2000 + i}").ToArray(),
                SelectedIndex = 4, Width = 200, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            try
            {
                SetScale(root.XamlRoot!, scale);
                root.Children.Add(combo);
                await WaitForAsync(() => combo.ActualHeight > 0);
                var mouse = new DesktopTestMouse(root);
                mouse.Click(combo);
                var popup = await PopupAsync(root);
                var opening = Y(popup);
                await WaitForAsync(() => popup.Opacity == 1);
                var scroll = Descendants(popup).OfType<ScrollViewer>().First();
                var selected = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(combo.SelectedIndex));
                var info = $"根 {root.ActualHeight}，框 {Y(combo)}+{combo.ActualHeight}，弹层 {opening} → {Y(popup)}+{popup.ActualHeight}/{popup.MaxHeight}，选中 {Y(selected)}+{selected.ActualHeight}，偏移 {scroll.VerticalOffset}/{scroll.ScrollableHeight}";
                Assert.True(Y(popup) >= Y(combo) + combo.ActualHeight || Y(popup) + popup.ActualHeight <= Y(combo), info);
                Assert.InRange(Math.Abs(Y(popup) - opening), 0, 1);
                Assert.InRange(Y(popup), 0, root.ActualHeight - popup.ActualHeight);
                Assert.True(Y(selected) >= Y(popup) - 1 && Y(selected) + selected.ActualHeight <= Y(popup) + popup.ActualHeight + 1, info);
                mouse.Key(VirtualKey.Down);
                mouse.Key(VirtualKey.Enter);
                await WaitForAsync(() => !combo.IsDropDownOpen);
                Assert.Equal(5, combo.SelectedIndex);

                // 远端选项已进入视口，滚轮浏览或按 Esc 都不能篡改选中值。
                combo.SelectedIndex = 24;
                combo.IsDropDownOpen = true;
                popup = await PopupAsync(root);
                await WaitForAsync(() => popup.Opacity == 1);
                var before = scroll.VerticalOffset;
                var input = PointAt(root, popup);
                input.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120 }]);
                await WaitForAsync(() => scroll.VerticalOffset > before);
                mouse.Key(VirtualKey.Escape);
                await WaitForAsync(() => !combo.IsDropDownOpen);
                Assert.Equal(24, combo.SelectedIndex);
            }
            finally
            {
                combo.IsDropDownOpen = false;
                SetScale(root.XamlRoot!, 0);
            }

            double Y(FrameworkElement item) => item.TransformToVisual(root).TransformPoint(default).Y;
        });

    [Theory]
    [InlineData("Fluent11")]
    [InlineData("Fluent10")]
    [InlineData("Paper")]
    public Task SuggestionsAnimateWithoutFadingTheEditorOrChangingItsFocus(string style)
        => WithThemeAsync(style, async (root, stopMotion) =>
        {
            var box = new AutoSuggestBox
            {
                Width = 240, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 60, 0, 0),
            };
            root.Children.Add(box);
            await WaitForAsync(() => box.ActualHeight > 0);
            var mouse = new DesktopTestMouse(root);
            try
            {
                box.ItemsSource = new[] { "草木", "橙子", "薰衣草" };
                box.Focus(FocusState.Programmatic);
                box.IsSuggestionListOpen = true;
                var surface = await PopupAsync(root);
                var edit = Find<TextBox>(box, _ => true);
                Assert.Same(edit, FocusManager.GetFocusedElement(root.XamlRoot!));
                Assert.Equal(1, box.Opacity);
                await VerifyEntryAsync(surface);
                mouse.Key(VirtualKey.Escape);
                await WaitForAsync(() => !box.IsSuggestionListOpen && !surface.IsLoaded);
                Assert.Same(edit, FocusManager.GetFocusedElement(root.XamlRoot!));

                await Task.Yield();
                box.ItemsSource = new[] { "草木", "橙子", "薰衣草" };
                box.Focus(FocusState.Programmatic);
                box.IsSuggestionListOpen = true;
                surface = await PopupAsync(root);
                Assert.True(surface.Opacity is > 0 and < 1);
                stopMotion();
                Assert.Equal(1, surface.Opacity);
                ClickOption(root, Descendants(surface).OfType<TextBlock>().First(t => t.Text == "橙子"));
                await WaitForAsync(() => !box.IsSuggestionListOpen);
                Assert.Equal("橙子", box.Text);
            }
            finally { box.IsSuggestionListOpen = false; }
        });

    [Theory]
    [InlineData("Paper", false)]
    [InlineData("Paper", true)]
    [InlineData("Fluent11", false)]
    [InlineData("Fluent10", true)]
    public Task ChoiceGrowsFromContactAfterPlacementAndKeyboardDoesNotReuseIt(string style, bool bottom)
        => WithThemeAsync(style, async (root, stop) =>
        {
            var combo = new ComboBox
            {
                Width = 258, Margin = new Thickness(0, 24, 0, 24),
                ItemsSource = new[] { "第一项", "第二项", "第三项" }, SelectedIndex = 1,
                VerticalAlignment = bottom ? VerticalAlignment.Bottom : VerticalAlignment.Top,
            };
            root.Children.Add(combo);
            await WaitForAsync(() => combo.ActualHeight > 0 && combo.IsLoaded);
            var mouse = new DesktopTestMouse(root, 8);
            try
            {
                foreach (var x in new[] { 28, 223, 129 })
                {
                    if (x == 129)
                    {
                        Assert.True(combo.Focus(FocusState.Keyboard));
                        mouse.Key(VirtualKey.Space);
                    }
                    else mouse.Click(combo, x);
                    var popup = await PopupAsync(root);
                    var visual = ElementCompositionPreview.GetElementVisual(popup);
                    var pivot = await OpeningPivotAsync(popup);
                    var origin = combo.TransformToVisual(root).TransformPoint(new(x, combo.ActualHeight / 2));
                    var openingTop = popup.TransformToVisual(root).TransformPoint(default);
                    Assert.Equal(Vector3.One, ElementCompositionPreview.GetElementVisual(combo).Scale);
                    if (x == 223)
                    {
                        // 不只检查合成器属性：右侧点击，首帧左缘应仍未显露，内部已经能画出选项。
                        var bitmap = new RenderTargetBitmap();
                        await bitmap.RenderAsync(popup);
                        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                        var middle = bitmap.PixelWidth * (bitmap.PixelHeight / 2);
                        Assert.Equal(0, pixels[(middle + 1) * 4 + 3]);
                        Assert.NotEqual(0, pixels[(middle + bitmap.PixelWidth / 2) * 4 + 3]);
                    }
                    if (x == 129) stop();
                    if (x == 28)
                    {
                        mouse.Key(VirtualKey.Escape);
                        await WaitForAsync(() => !popup.IsLoaded);
                    }
                    else
                    {
                        await WaitForAsync(() => popup.Opacity == 1);
                        var top = popup.TransformToVisual(root).TransformPoint(default);
                        Assert.Equal(openingTop, top);
                        Assert.InRange(Math.Abs(pivot.X - Math.Clamp(origin.X - top.X, 0, popup.ActualWidth)), 0, 2);
                        Assert.InRange(Math.Abs(pivot.Y - Math.Clamp(origin.Y - top.Y, 0, popup.ActualHeight)), 0, 2);
                        if (style == "Paper") Assert.InRange(Math.Abs(pivot.Y - (bottom ? popup.ActualHeight : 0)), 0, 1);
                        mouse.Key(VirtualKey.Escape);
                        await WaitForAsync(() => !popup.IsLoaded);
                    }
                    Assert.Equal(Vector3.One, visual.Scale);
                    Assert.IsNotType<Microsoft.UI.Composition.InsetClip>(visual.Clip);
                    Assert.Equal(1, combo.SelectedIndex);
                }
            }
            finally { combo.IsDropDownOpen = false; }
        });

    [Fact]
    public Task ChoiceOpenedByAnotherButtonUsesTheFieldsCenterRatherThanThatButtonsClick()
        => WithThemeAsync("Fluent11", async (root, _) =>
        {
            var combo = new ComboBox
            {
                Width = 240, ItemsSource = new[] { "第一项", "第二项", "第三项" }, SelectedIndex = 1,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            };
            var other = new Button { Content = "展开", HorizontalAlignment = HorizontalAlignment.Left };
            other.Click += (_, _) => combo.IsDropDownOpen = true;
            root.Children.Add(combo);
            root.Children.Add(other);
            await WaitForAsync(() => other.ActualWidth > 0 && combo.ActualHeight > 0);
            try
            {
                new DesktopTestMouse(root).Click(other);
                var popup = await PopupAsync(root);
                var pivot = await OpeningPivotAsync(popup);
                var center = combo.TransformToVisual(root).TransformPoint(new(combo.ActualWidth / 2, combo.ActualHeight / 2));
                var top = popup.TransformToVisual(root).TransformPoint(default);
                Assert.InRange(Math.Abs(pivot.X - Math.Clamp(center.X - top.X, 0, popup.ActualWidth)), 0, 2);
                Assert.InRange(Math.Abs(pivot.Y - Math.Clamp(center.Y - top.Y, 0, popup.ActualHeight)), 0, 2);
            }
            finally { combo.IsDropDownOpen = false; }
        });

    private static async Task VerifyEntryAsync(FrameworkElement surface)
    {
        Assert.True(surface.Opacity is > 0 and < 1);
        var opening = await PeakAlphaAsync();
        await WaitForAsync(() => surface.Opacity == 1);
        var final = await PeakAlphaAsync();
        Assert.True(opening > 0 && opening < final, $"{surface.Name} 首帧/结束像素透明度：{opening}/{final}");

        async Task<int> PeakAlphaAsync()
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(surface);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            var peak = 0;
            for (var i = 3; i < pixels.Length; i += 4) peak = Math.Max(peak, pixels[i]);
            return peak;
        }
    }

    private static InputInjector PointAt(Grid root, FrameworkElement option)
    {
        // 页面根注入器不会命中独立的 Popup 树。
        var input = Assert.IsType<InputInjector>(InputInjector.TryCreate());
        var point = option.TransformToVisual(root).TransformPoint(new(option.ActualWidth / 2, option.ActualHeight / 2));
        input.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)point.X, DeltaY = (int)point.Y }]);
        return input;
    }

    private static void ClickOption(Grid root, FrameworkElement option)
    {
        PointAt(root, option).InjectMouseInput([
            new() { MouseOptions = InjectedInputMouseOptions.LeftDown },
            new() { MouseOptions = InjectedInputMouseOptions.LeftUp, TimeOffsetInMilliseconds = 30 },
        ]);
    }

    private static async Task<FrameworkElement> PopupAsync(Grid root)
    {
        FrameworkElement? surface = null;
        await WaitForAsync(() => (surface = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
            .SingleOrDefault(p => p.IsOpen)?.Child as FrameworkElement) is { IsLoaded: true, ActualHeight: > 0 });
        return surface!;
    }

    private static Task WithThemeAsync(string style, Func<Grid, Action, Task> check)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            var motion = true;
            await using var theme = new ThemeService(store, null, () => motion);
            await theme.InitializeThemeAsync(root);
            await check(root, () => { motion = false; theme.RefreshSystemMotionPreference(); });
        });
}
