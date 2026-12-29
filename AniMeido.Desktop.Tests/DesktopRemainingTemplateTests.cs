using AniMeido.App.Services;
using AniMeido.Contracts;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopRemainingTemplateTests
{
    [Fact]
    public Task SelectionControlsUseOwnedTemplateRoots()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var combo = new ComboBox { Header = "排序", ItemsSource = new[] { "时间", "评分" }, SelectedIndex = 0 };
            await AttachAsync(root, combo);
            root.UpdateLayout();
            Assert.NotNull(Find<Grid>(combo, "DesktopComboRoot"));
        });

    [Fact]
    public Task EmptyComboShowsItsPlaceholderAgainAfterClearingTheSelection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var combo = new ComboBox { PlaceholderText = "选择关联作品", ItemsSource = new[] { "作品1", "作品2" }, Width = 260,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            await AttachAsync(root, combo);
            root.UpdateLayout();
            var presenter = Find<ContentPresenter>(combo, "ContentPresenter");
            var placeholder = Assert.IsType<TextBlock>(presenter.Content);
            Assert.Equal("选择关联作品", placeholder.Text);
            Assert.Equal(Visibility.Visible, placeholder.Visibility);
            Assert.True(placeholder.ActualWidth > 0);
            combo.SelectedIndex = 0; Assert.Equal("作品1", presenter.Content);
            combo.SelectedIndex = -1; root.UpdateLayout();
            Assert.Same(placeholder, presenter.Content); Assert.Equal(Visibility.Visible, placeholder.Visibility);
        });

    [Theory]
    [MemberData(nameof(DesktopTestTheme.Modes), MemberType = typeof(DesktopTestTheme))]
    public Task ComboKeepsHeaderSelectionPopupAndFocusStates(DesktopVisualStyle visual, bool dark)
        => DesktopTestTheme.RunAsync(visual, dark, async root =>
        {
            var combo = new ComboBox { Header = "排序", Description = "选择排序方式", ItemsSource = new[] { "时间", "评分", "人数" },
                SelectedIndex = 0, Width = 220, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            await AttachAsync(root, combo);
            root.UpdateLayout();
            Assert.Equal("排序", Find<ContentPresenter>(combo, "HeaderContentPresenter").Content);
            Assert.Equal("时间", Find<ContentPresenter>(combo, "ContentPresenter").Content);
            Assert.True(VisualStateManager.GoToState(combo, "Focused", false));
            var surface = Find<Border>(combo, "ComboSurface");
            Assert.Equal(ColorOf("DesktopFieldFocusBrush"), ((SolidColorBrush)surface.BorderBrush).Color);
            combo.IsDropDownOpen = true;
            await WaitForAsync(() => combo.ContainerFromIndex(1) is ComboBoxItem { IsLoaded: true });
            var container = Assert.IsType<ComboBoxItem>(combo.ContainerFromIndex(1));
            Assert.Same(Application.Current.Resources[visual == DesktopVisualStyle.Paper ? "DesktopPaperComboBoxItemStyle" : "DesktopNativeComboBoxItemStyle"], container.Style);
            combo.SelectedIndex = 1; combo.IsDropDownOpen = false;
            Assert.Equal("评分", Find<ContentPresenter>(combo, "ContentPresenter").Content);
            combo.IsEnabled = false;
            Assert.Equal(0.4, Find<Grid>(combo, "DesktopComboRoot").Opacity);
            combo.IsEnabled = true;
            Assert.Equal(1, Find<Grid>(combo, "DesktopComboRoot").Opacity);
        });

    [Fact]
    public Task SwitchReversesFromItsCurrentPositionAndStopsOnPreferenceChange()
        => DesktopTestTheme.RunAsync(DesktopVisualStyle.Paper, false, async root =>
        {
            var resources = Application.Current.Resources;
            var previous = resources["DesktopMotionEnabled"];
            var toggle = new ToggleSwitch();
            try
            {
                resources["DesktopMotionEnabled"] = true;
                root.Children.Add(toggle);
                root.UpdateLayout();
                var track = Assert.IsType<TranslateTransform>(Find<Grid>(toggle, "SwitchKnob").RenderTransform);
                var fill = Find<Microsoft.UI.Xaml.Shapes.Rectangle>(toggle, "SwitchKnobBounds");
                toggle.IsOn = true;
                await WaitForAsync(() => track.X is > 1 and < 20);
                var position = track.X;
                toggle.IsOn = false;
                Assert.InRange(Math.Abs(position - track.X), 0, 1);
                toggle.IsOn = true;
                resources["DesktopMotionEnabled"] = false;
                DesktopPresentationPreferences.NotifyAppearanceChanged();
                Assert.Equal(20, track.X);
                Assert.Equal(1, fill.Opacity);
                await Task.Delay(200);
                Assert.Equal(20, track.X);
                resources["DesktopMotionEnabled"] = true;
                DesktopPresentationPreferences.NotifyAppearanceChanged();
                toggle.IsOn = false;
                await WaitForAsync(() => track.X is > 0 and < 20);
                await WaitForAsync(() => track.X == 0);
            }
            finally
            {
                resources["DesktopMotionEnabled"] = previous;
                DesktopPresentationPreferences.NotifyAppearanceChanged();
            }
        });

    [Fact]
    public Task SwitchUsesTheFinalKnobPositionImmediatelyWithMotionDisabled()
        => DesktopTestTheme.RunAsync(DesktopVisualStyle.Paper, false, async root =>
        {
            var resources = Application.Current.Resources;
            var previous = resources["DesktopMotionEnabled"];
            var toggle = new ToggleSwitch();
            try
            {
                resources["DesktopMotionEnabled"] = false;
                root.Children.Add(toggle);
                root.UpdateLayout();
                var transform = Assert.IsType<TranslateTransform>(Find<Grid>(toggle, "SwitchKnob").RenderTransform);
                toggle.IsOn = true;
                root.UpdateLayout();
                Assert.Equal(20, transform.X);
                await Task.Delay(40);
                Assert.Equal(20, transform.X);
                toggle.IsOn = false;
                root.UpdateLayout();
                Assert.Equal(0, transform.X);
            }
            finally { resources["DesktopMotionEnabled"] = previous; }
        });

    [Theory]
    [MemberData(nameof(DesktopTestTheme.Modes), MemberType = typeof(DesktopTestTheme))]
    public Task SwitchKeepsHeaderAndToggleAutomationWithOwnedTrack(DesktopVisualStyle visual, bool dark)
        => DesktopTestTheme.RunAsync(visual, dark, async root =>
        {
            var toggle = new ToggleSwitch { Header = "启用提醒", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            await AttachAsync(root, toggle);
            root.UpdateLayout();
            Assert.Equal("启用提醒", Find<ContentPresenter>(toggle, "HeaderContentPresenter").Content);
            var provider = Assert.IsAssignableFrom<IToggleProvider>(new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle));
            provider.Toggle(); Assert.True(toggle.IsOn);
            var knob = Assert.IsType<TranslateTransform>(Find<Grid>(toggle, "SwitchKnob").RenderTransform);
            await WaitForAsync(() => knob.X == 20);
            provider.Toggle(); Assert.False(toggle.IsOn);
            toggle.IsEnabled = false;
            Assert.Equal(0.4, Find<Grid>(toggle, "DesktopSwitchRoot").Opacity);
            toggle.IsEnabled = true; Assert.Equal(1, Find<Grid>(toggle, "DesktopSwitchRoot").Opacity);
        });

    [Theory]
    [MemberData(nameof(DesktopTestTheme.Modes), MemberType = typeof(DesktopTestTheme))]
    public Task ExpanderHeaderRemainsKeyboardToggleAndOwnsItsContent(DesktopVisualStyle visual, bool dark)
        => DesktopTestTheme.RunAsync(visual, dark, async root =>
        {
            var expander = new Expander { Header = "更多筛选", Content = new TextBox { Text = "保留输入" }, Width = 300,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            await AttachAsync(root, expander);
            root.UpdateLayout();
            var header = Find<ToggleButton>(expander, "ExpanderHeader");
            Assert.Equal(Visibility.Collapsed, Find<Border>(expander, "ExpanderContentClip").Visibility);
            header.IsChecked = true; Assert.True(expander.IsExpanded);
            Assert.Equal(Visibility.Visible, Find<Border>(expander, "ExpanderContentClip").Visibility);
            header.IsChecked = false; Assert.False(expander.IsExpanded);
            Assert.Equal("保留输入", ((TextBox)expander.Content).Text);
            Assert.True(header.UseSystemFocusVisuals);
        });

    [Theory]
    [MemberData(nameof(DesktopTestTheme.Modes), MemberType = typeof(DesktopTestTheme))]
    public Task ListContainersKeepSelectionDuringHoverAndDisable(DesktopVisualStyle visual, bool dark)
        => DesktopTestTheme.RunAsync(visual, dark, async root =>
        {
            var list = new ListView { ItemsSource = new[] { new TextBlock { Text = "甲" }, new TextBlock { Text = "乙" } },
                SelectionMode = ListViewSelectionMode.Multiple, Width = 300, Height = 180,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            await AttachAsync(root, list);
            root.UpdateLayout();
            var item = Assert.IsType<ListViewItem>(list.ContainerFromIndex(0));
            item.IsSelected = true;
            var surface = Find<Border>(item, "DesktopListSurface");
            Assert.Equal(ColorOf("DesktopListSelectedBrush"), ((SolidColorBrush)surface.Background).Color);
            Assert.True(VisualStateManager.GoToState(item, "SelectedPointerOver", false));
            Assert.True(item.IsSelected);
            item.IsEnabled = false; Assert.Equal(0.4, surface.Opacity);
            item.IsEnabled = true; Assert.True(item.IsSelected); Assert.Equal(1, surface.Opacity);
        });

    [Theory]
    [MemberData(nameof(DesktopTestTheme.Modes), MemberType = typeof(DesktopTestTheme))]
    public Task DialogOwnsButtonsAndDeferralCanKeepTheEditorOpen(DesktopVisualStyle visual, bool dark)
        => DesktopTestTheme.RunAsync(visual, dark, async root =>
        {
            var editor = new TextBox { Text = "保留编辑内容" };
            var dialog = new ContentDialog { XamlRoot = root.XamlRoot, Title = "保存", Content = editor,
                PrimaryButtonText = "保存", SecondaryButtonText = "另存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary };
            ContentDialogButtonClickDeferral? validation = null;
            ContentDialogButtonClickEventArgs? first = null;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (first is not null) return;
                first = args;
                validation = args.GetDeferral();
            };
            var result = dialog.ShowAsync().AsTask();
            try
            {
                Assert.Same(dialog, await WaitForDialogAsync(root));
                Assert.NotNull(Find<Grid>(dialog, "LayoutRoot"));
                var primary = Find<Button>(dialog, "PrimaryButton");
                Assert.Equal("保存", primary.Content);
                Assert.Equal("另存", Find<Button>(dialog, "SecondaryButton").Content);
                Assert.Equal("取消", Find<Button>(dialog, "CloseButton").Content);
                Invoke(primary);
                Assert.NotNull(first);
                Assert.NotNull(validation);
                await NextFrameAsync();
                Assert.False(result.IsCompleted);
                first.Cancel = true;
                validation.Complete();
                validation = null;
                Assert.Same(dialog, OpenDialog(root));
                Assert.Equal("保留编辑内容", editor.Text);
                Invoke(primary);
                Assert.Equal(ContentDialogResult.Primary, await result.WaitAsync(TimeSpan.FromSeconds(5)));
            }
            finally
            {
                validation?.Complete();
                dialog.Hide();
                await result;
            }
        });

    private static Color ColorOf(string key) => ((SolidColorBrush)Application.Current.Resources[key]).Color;

    [Theory]
    [MemberData(nameof(DesktopTestTheme.Modes), MemberType = typeof(DesktopTestTheme))]
    public Task OwnedControlGalleryRendersAllThemes(DesktopVisualStyle visual, bool dark)
        => DesktopTestTheme.RunAsync(visual, dark, async root =>
        {
            var panel = new StackPanel { Spacing = 20, Padding = new(32), Width = 620, HorizontalAlignment = HorizontalAlignment.Left,
                Background = (Brush)Application.Current.Resources["DesktopPageBrush"] };
            panel.Children.Add(new TextBlock { Text = "界面控件", Style = (Style)Application.Current.Resources["AniMeidoPageTitleStyle"] });
            panel.Children.Add(new ComboBox { Header = "排序方式", ItemsSource = new[] { "放送时间", "综合评分", "评分人数" }, SelectedIndex = 1, Width = 260 });
            panel.Children.Add(new ToggleSwitch { Header = "启用截图音效", IsOn = true, HorizontalAlignment = HorizontalAlignment.Left });
            panel.Children.Add(new Expander { Header = "更多筛选", IsExpanded = true, Content = new TextBox { Header = "年份", Text = "2026" } });
            var list = new ListView { Height = 128, ItemsSource = new[] { "星海中的远行", "风吹过夏天", "山间的小小旅馆" }, SelectedIndex = 1 };
            panel.Children.Add(list);
            await AttachAsync(root, panel);
            root.UpdateLayout();
            await WaitForAsync(() => list.ContainerFromIndex(1) is ListViewItem { IsSelected: true, ActualWidth: > 0 });
            await AssertRenderedAsync(panel, $"controls-{visual}-{dark}");
        });
}
