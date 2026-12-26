using System.Xml.Linq;
using AniMeido.App.Services;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Xunit;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopToastShellTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    public Task NewToastOpensAndClosesItsOwnSpaceWithoutJumpingTheStack(DesktopVisualStyle visual, bool error)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var presenter = new DesktopToastPresenter(root);
            var resources = Application.Current.Resources;
            resources["DesktopMotionEnabled"] = true;
            presenter.Show("第一条", error, visual, resources);
            await WaitForAsync(() => Find("第一条") is { ActualHeight: > 0 });
            var first = Find("第一条")!;
            Assert.True(first.Opacity < 1);
            await WaitForAsync(() => first.Opacity == 1);
            var before = Y(first);

            const string message = "第二条\n完整内容";
            presenter.Show(message, error, visual, resources);
            root.UpdateLayout();
            Assert.InRange(Math.Abs(Y(first) - before), 0, 1);
            await WaitForAsync(() => Find(message) is { ActualHeight: > 0 });
            var second = Find(message)!;
            await WaitForAsync(() => second.Opacity is > .1 and < .95 && Distance() > 1);
            var opening = Distance();
            await WaitForAsync(() => second.Opacity == 1);
            var full = Distance();
            Assert.InRange(Math.Abs(full - second.ActualHeight - 10), 0, 1);
            Assert.InRange(opening, 1, full - 1);

            presenter.Dismiss(message, error);
            root.UpdateLayout();
            Assert.True(second.IsLoaded);
            Assert.False(second.IsHitTestVisible);
            Assert.InRange(Math.Abs(Distance() - full), 0, 1);
            await WaitForAsync(() => second.Opacity is > .1 and < .95 && Distance() < full - 1);
            Assert.InRange(Distance(), 1, full - 1);
            await WaitForAsync(() => !second.IsLoaded);
            Assert.InRange(Math.Abs(Distance()), 0, 1);

            double Distance() => (Y(first) - before) * (error ? -1 : 1);
            double Y(Border card) => card.TransformToVisual(root).TransformPoint(default).Y;
            Border? Find(string value) => Descendants(root).OfType<TextBlock>().SingleOrDefault(t => t.Text == value) is { } text
                ? BorderOf(text) : null;
        });

    [Fact]
    public Task NewestErrorRemainsVisibleWhenTheStackOverflowsAndMotionSettlesOnUnload()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var host = new Grid { Width = 480, Height = 340 };
            var body = new BodyProbe();
            host.Children.Add(body);
            root.Children.Add(host);
            await WaitForAsync(() => host.ActualHeight > 0);
            using var presenter = new DesktopToastPresenter(host);
            var resources = Application.Current.Resources;
            resources["DesktopMotionEnabled"] = false;
            const DesktopVisualStyle visual = DesktopVisualStyle.Paper;
            foreach (var message in new[] { "一", "二", "三" })
                presenter.Show(message, true, visual, resources);
            var viewport = Descendants(host).OfType<ScrollView>().Single(v => v.VerticalAlignment == VerticalAlignment.Bottom);
            await WaitForAsync(() => viewport.ScrollableHeight > 0);
            var measures = body.Measures;
            resources["DesktopMotionEnabled"] = true;
            presenter.Show("最新错误", true, visual, resources);
            await WaitForAsync(() => Message("最新错误") is { Opacity: 1 });
            await WaitForAsync(() => Math.Abs(viewport.ScrollableHeight - viewport.VerticalOffset) < 1);
            Assert.Equal(measures, body.Measures);

            presenter.Show("刚刚完成", false, visual, resources);
            await WaitForAsync(() => Message("刚刚完成") is { Opacity: > .05 and < .95 });
            var incoming = Message("刚刚完成")!;
            presenter.Dismiss("最新错误", true);
            root.Children.Remove(host);
            await WaitForAsync(() => !incoming.IsLoaded);
            Assert.Equal(1, incoming.Opacity);
            root.Children.Add(host);
            await WaitForAsync(() => incoming.IsLoaded);
            Assert.Null(Message("最新错误"));

            Border? Message(string value) => Descendants(host).OfType<TextBlock>().SingleOrDefault(t => t.Text == value) is { } text
                ? BorderOf(text) : null;
        });

    private sealed class BodyProbe : FrameworkElement
    {
        public int Measures { get; private set; }
        protected override Size MeasureOverride(Size availableSize)
        {
            Measures++;
            return default;
        }
    }

    [Fact]
    public Task MotionOffSettlesBothStacksAndLateRetryCannotDismissAReplacement()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var presenter = new DesktopToastPresenter(root);
            var resources = Application.Current.Resources;
            resources["DesktopMotionEnabled"] = true;
            var retry = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            const string error = "暂未保存";
            const DesktopVisualStyle visual = DesktopVisualStyle.Paper;
            presenter.Show(error, true, visual, resources, () => retry.Task);
            await WaitForAsync(() => Messages(error).SingleOrDefault() is { IsLoaded: true, Opacity: 1 });
            var old = Messages(error).Single();
            var button = Descendants(old).OfType<Button>().Single(b => b.Content as string == "重试");
            Invoke(button);
            Assert.False(button.IsEnabled);
            presenter.Dismiss(error, true);
            presenter.Show(error, true, visual, resources, () => Task.FromResult(true));
            presenter.Show("刷新完成", false, visual, resources);
            resources["DesktopMotionEnabled"] = false;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            root.UpdateLayout();
            await WaitForAsync(() => !old.IsLoaded && Messages(error).Length == 1 && Messages("刷新完成").Length == 1);
            var replacement = Messages(error).Single();
            Assert.Equal(1, replacement.Opacity);
            Assert.Equal(1, Messages("刷新完成").Single().Opacity);
            retry.SetResult(true);
            await WaitForAsync(() => button.IsEnabled);
            root.UpdateLayout();
            Assert.Same(replacement, Assert.Single(Messages(error)));
            Invoke(Descendants(replacement).OfType<Button>().Single(b => b.Content as string == "重试"));
            presenter.Dismiss("刷新完成", false);
            root.UpdateLayout();
            Assert.Empty(Messages(error));
            Assert.Empty(Messages("刷新完成"));

            Border[] Messages(string message) => Descendants(root).OfType<TextBlock>()
                .Where(t => t.Text == message).Select(BorderOf).ToArray();
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, 1.25f, true)]
    [InlineData(DesktopVisualStyle.Fluent10, 1f, false)]
    [InlineData(DesktopVisualStyle.Fluent11, 1.5f, true)]
    public Task FunctionalBurstLeavesBodyActionsReachableWithoutDroppingOlderMessages(
        DesktopVisualStyle visual, float scale, bool motion)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Light" });
            await using var theme = new ThemeService(store, null, () => motion);
            var shell = LoadShellGrid();
            shell.Width = 610;
            shell.Height = 450;
            shell.HorizontalAlignment = HorizontalAlignment.Left;
            shell.VerticalAlignment = VerticalAlignment.Top;
            root.Children.Add(shell);
            try
            {
                SetScale(root.XamlRoot!, scale);
                var feedback = (Grid)shell.FindName("FeedbackHost");
                await theme.InitializeThemeAsync(shell, feedback);
                ((Grid)shell.FindName("StartupOverlay")).Visibility = Visibility.Collapsed;
                var probe = new Button
                {
                    Content = "看番习惯", Width = 120, Height = 40, Margin = new(0, 155, 144, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                };
                var hits = 0;
                probe.Click += (_, _) => hits++;
                var blanks = 0;
                var body = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { probe } };
                body.PointerPressed += (_, e) => { if (ReferenceEquals(e.OriginalSource, body)) blanks++; };
                ((Frame)shell.FindName("ContentFrame")).Content = body;

                string[] messages = ["已跳过，换一批后可能再出现。", "已从推荐中隐藏，可在“已隐藏”中恢复。",
                    "已标记为不感兴趣，不会再出现在推荐中。", "已恢复。刷新后该作品可能重新出现。"];
                foreach (var message in messages) theme.ShowFeedback(message);
                theme.ShowFeedback(messages[0]);
                var viewport = Descendants(feedback).OfType<ScrollView>().Single(v => v.VerticalAlignment == VerticalAlignment.Top);
                await WaitForAsync(() => viewport.ActualHeight > 0 && Labels().Length == messages.Length &&
                    Labels().All(t => BorderOf(t).Opacity == 1));
                var labels = Labels();
                Assert.Equal(messages.Reverse(), labels.Select(t => t.Text));
                var cards = labels.Select(BorderOf).ToArray();
                var mouse = new DesktopTestMouse(root);
                mouse.Click(probe);
                Assert.Equal(1, hits);
                AssertVisiblePair();
                mouse.Click(cards[0]);
                Assert.Equal(0, blanks);
                mouse.Click(shell, Origin(cards[1]).X + 4, Origin(cards[0]).Y + 12);
                Assert.Equal(1, blanks);

                await theme.SetVisualStyleAsync(visual == DesktopVisualStyle.Paper ? DesktopVisualStyle.Fluent11 : DesktopVisualStyle.Paper);
                root.UpdateLayout();
                AssertVisiblePair();
                await CloseOldestAsync(cards[3]);
                Assert.Equal(3, Labels().Length);

                var detail = string.Join("\n", Enumerable.Repeat("这是一条多行功能提示。", 5));
                theme.ShowFeedback(detail);
                await WaitForAsync(() => viewport.VerticalOffset == 0 &&
                    Descendants(viewport).OfType<TextBlock>().Any(t => t.Text == detail && t.ActualHeight > 0 && BorderOf(t).Opacity == 1));
                var longCard = BorderOf(Descendants(viewport).OfType<TextBlock>().Single(t => t.Text == detail));
                Assert.True(longCard.ActualHeight > viewport.ActualHeight);
                await CloseOldestAsync(cards[2]);
                await CloseOldestAsync(cards[1]);
                await WaitForAsync(() => viewport.ActualHeight >= longCard.ActualHeight);
                Assert.True(longCard.IsLoaded && cards[0].IsLoaded);

                async Task CloseOldestAsync(Border card)
                {
                    Assert.True(Descendants(card).OfType<Button>().Single().Focus(FocusState.Keyboard));
                    await WaitForAsync(() => viewport.VerticalOffset > 0);
                    mouse.Key(VirtualKey.Space);
                    await WaitForAsync(() => !card.IsLoaded);
                }
                TextBlock[] Labels() => Descendants(viewport).OfType<TextBlock>()
                    .Where(t => t.ActualHeight > 0 && messages.Contains(t.Text)).ToArray();
                Point Origin(FrameworkElement element) => element.TransformToVisual(shell).TransformPoint(default);
                void AssertVisiblePair()
                {
                    var edge = Origin(viewport).Y + viewport.ActualHeight;
                    Assert.True(viewport.ScrollableHeight > 0);
                    Assert.True(Origin(cards[1]).Y + cards[1].ActualHeight <= edge + 0.5 && Origin(cards[2]).Y >= edge - 0.5,
                        $"Toasts: viewport bottom {edge}, second bottom {Origin(cards[1]).Y + cards[1].ActualHeight}, third top {Origin(cards[2]).Y}.");
                    Assert.InRange(Math.Abs(Origin(cards[0]).X + cards[0].ActualWidth - Origin(cards[1]).X - cards[1].ActualWidth), 0, 1);
                }
            }
            finally
            {
                root.Children.Remove(shell);
                SetScale(root.XamlRoot!, 0);
            }
        });

    [Theory]
    [InlineData(760, 600, 1f)]
    [InlineData(455, 455, 1.25f)]
    public Task FunctionalToastsFitBelowTheActualShellTitleAndLeaveEmptyAreasClickable(int width, int height, float scale)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = "Paper", ThemeSetting = "Dark", FontStyle = "Serif" });
            await using var theme = new ThemeService(store);
            var shell = LoadShellGrid();
            shell.Width = width;
            shell.Height = height;
            shell.HorizontalAlignment = HorizontalAlignment.Left;
            shell.VerticalAlignment = VerticalAlignment.Top;
            root.Children.Add(shell);
            try
            {
                UnoVisualEvidence.SetScale(root.XamlRoot!, scale);
                await theme.InitializeThemeAsync(shell, Part<Grid>("FeedbackHost"));
                var body = Part<Grid>("ShellBody");
                var title = Part<Grid>("TitleBarHost");
                var frame = Part<Frame>("ContentFrame");
                Part<Grid>("StartupOverlay").Visibility = Visibility.Collapsed;
                var notice = Part<InfoBar>("LegacyInstallationInfoBar");
                notice.IsOpen = true;
                notice.Visibility = Visibility.Visible;
                var hits = 0;
                var probe = new Button
                {
                    Content = "空区点击", HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new(14, 0, 0, 0),
                };
                probe.Click += (_, _) => hits++;
                var blankHits = 0;
                var content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { probe } };
                content.PointerPressed += (_, e) => { if (ReferenceEquals(e.OriginalSource, content)) blankHits++; };
                frame.Content = content;
                // 和主窗口一样改动真实标题栏行高；校验提示跟随布局，不跟写死的像素。
                shell.RowDefinitions[0].Height = new(66);
                const string shortMessage = "档案已刷新";
                const string longMessage = "这是一条较长的功能提示。界面变窄时仍可以读完整句子，也可以用键盘关闭这一条提示。";
                const string errorMessage = "刷新失败，已保留上次的内容。";
                theme.ShowFeedback(shortMessage);
                var shortText = await ToastTextAsync(shortMessage);
                var shortToast = BorderOf(shortText);
                await UnoVisualEvidence.WaitForAsync(() => shortText.ActualWidth >= 65 && notice.ActualHeight > 80);
                var before = Bounds(shortToast);
                await UnoVisualEvidence.CaptureAsync(shell, "H-acceptance", $"toast-{width}-short");
                Assert.True(before.Top >= Bounds(body).Top, $"内容起点 {Bounds(body).Top:F1}；提示起点 {before.Top:F1}。");
                Assert.True(before.Top >= Bounds(title).Bottom);
                Assert.InRange(before.Height, 24, 39);
                Assert.InRange(before.Width, 80, 132);
                var mouse = new DesktopTestMouse(root);
                mouse.Click(Part<Button>("BackButton"));
                mouse.Click(probe);
                Assert.Equal(1, hits);

                theme.ShowFeedback(longMessage);
                theme.ShowFeedback(errorMessage, error: true);
                var longText = await ToastTextAsync(longMessage);
                var longToast = BorderOf(longText);
                var error = BorderOf(await ToastTextAsync(errorMessage));
                await UnoVisualEvidence.CaptureAsync(shell, "H-acceptance", $"toast-{width}-stack");
                Assert.True(longText.ActualHeight > shortText.ActualHeight);
                Assert.True(Bounds(longToast).Right <= Bounds(body).Right);
                Assert.True(Bounds(shortToast).Top >= Bounds(longToast).Bottom);
                Assert.Equal(before.Width, shortToast.ActualWidth, 1);
                Assert.True(Bounds(error).Top >= Bounds(shortToast).Bottom);
                Assert.True(Bounds(error).Bottom <= Bounds(body).Bottom);
                mouse.Click(probe);
                Assert.Equal(2, hits);
                var blankX = Math.Max(Bounds(frame).Left, Bounds(longToast).Left) + 20;
                Assert.True(blankX < Bounds(shortToast).Left);
                mouse.Click(shell, blankX, Bounds(shortToast).Top + 8);
                Assert.Equal(1, blankHits);
                var close = Descendants(shortToast).OfType<Button>()
                    .Single(button => AutomationProperties.GetName(button) == "关闭提示");
                Assert.True(close.Focus(FocusState.Keyboard));
                mouse.Key(VirtualKey.Space);
                await UnoVisualEvidence.WaitForAsync(() => !shortToast.IsLoaded);
                Assert.True(longToast.IsLoaded && error.IsLoaded);
                if (scale > 1)
                {
                    theme.ShowFeedback("第一条追加提示");
                    theme.ShowFeedback("第二条追加提示");
                    theme.ShowFeedback("第三条追加提示");
                    await ToastTextAsync("第三条追加提示");
                    var scrolling = Descendants(Part<Grid>("FeedbackHost")).OfType<ScrollView>()
                        .Single(view => view.VerticalAlignment == VerticalAlignment.Top);
                    await UnoVisualEvidence.WaitForAsync(() => scrolling.ScrollableHeight > 30);
                    var oldestClose = Descendants(longToast).OfType<Button>().Single();
                    Assert.True(oldestClose.Focus(FocusState.Keyboard));
                    await UnoVisualEvidence.WaitForAsync(() => scrolling.VerticalOffset > 0);
                    mouse.Key(VirtualKey.Space);
                    await UnoVisualEvidence.WaitForAsync(() => !longToast.IsLoaded);
                    Assert.True(error.IsLoaded);
                }

                T Part<T>(string name) where T : FrameworkElement => Assert.IsAssignableFrom<T>(shell.FindName(name));
                Rect Bounds(FrameworkElement item)
                {
                    var pt = item.TransformToVisual(shell).TransformPoint(default);
                    return new(pt.X, pt.Y, item.ActualWidth, item.ActualHeight);
                }
                async Task<TextBlock> ToastTextAsync(string value)
                {
                    TextBlock? text = null;
                    await UnoVisualEvidence.WaitForAsync(() => (text = Descendants(shell).OfType<TextBlock>()
                        .FirstOrDefault(item => item.IsLoaded && item.ActualHeight > 0 && item.Text == value && BorderOf(item).Opacity == 1)) is not null);
                    return text!;
                }
            }
            finally
            {
                root.Children.Remove(shell);
                UnoVisualEvidence.SetScale(root.XamlRoot!, 0);
            }
        });

    private static Border BorderOf(TextBlock text)
    {
        for (var current = VisualTreeHelper.GetParent(text); current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is Border border) return border;
        throw new InvalidOperationException("找不到实际提示边框。");
    }

    private static Grid LoadShellGrid()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "AniMeido.slnx")))
            directory = directory.Parent ?? throw new DirectoryNotFoundException("找不到 AniMeido.slnx。");
        var window = XDocument.Load(Path.Combine(directory.FullName, "AniMeido.Desktop", "MainWindow.xaml")).Root!;
        var ns = window.Name.Namespace;
        var grid = new XElement(window.Element(ns + "Grid")!);
        // 使用实际外壳的布局和控件，只摘掉宿主事件与导航模板资源。
        grid.Element(ns + "Grid.Resources")?.Remove();
        var events = new[] { "Loaded", "SizeChanged", "KeyDown", "Click", "Closed" };
        foreach (var attribute in grid.DescendantsAndSelf().Attributes().Where(attr => events.Contains(attr.Name.LocalName)).ToArray())
            attribute.Remove();
        var shell = Assert.IsType<Grid>(XamlReader.Load(grid.ToString()));
        // 指针命中也受工作区裁剪影响，补上刚摘掉的主窗口尺寸处理。
        var workspace = (Border)shell.FindName("Workspace");
        workspace.SizeChanged += (_, e) => ((RectangleGeometry)workspace.Clip).Rect =
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        return shell;
    }
}
