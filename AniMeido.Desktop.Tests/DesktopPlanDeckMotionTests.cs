using AniMeido.App.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System.Reflection;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopPlanDeckMotionTests
{
    [Theory]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public async Task FirstRearDetailsAndImmediateReopeningKeepTheActionLabelInSync(string style)
    {
        var source = new Source();
        await WithDeckAsync(style, async (root, page, setMotion) =>
        {
            var details = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            source.Detail = async (id, _) => { await details.Task; return Item(id); };
            var button = (Button)page.FindName("DesktopPlanMoreButton");
            var surface = (Grid)page.FindName("PlanVisual");
            try
            {
                AssertAction("还有 6 项");
                new DesktopTestMouse(root).Click(button);
                root.UpdateLayout();
                await WaitForAsync(() => surface.Clip == null);
                Assert.True(page.IsPlanDeckOpen);
                Assert.False(page.PendingOperation.IsCompleted);
                AssertAction("收起计划");

                details.SetResult();
                await page.PendingOperation;
                root.UpdateLayout();
                Assert.All(page.ViewModel.Plans, entry => Assert.NotNull(entry.Anime));
                AssertAction("收起计划");
                Click(button);
                AssertAction("还有 6 项");
                Click(button);
                AssertAction("收起计划");
                PopupInput(root);
                AssertRestored(page);
                AssertAction("还有 6 项");
                // 归位后先恢复布局尺寸，直接触发按钮动作，不等上一轮的 Closed 通知。
                root.UpdateLayout();
                Click(button);
                Assert.True(page.IsPlanDeckOpen);
                await page.PendingOperation;
                await WaitForAsync(() => surface.Clip == null);
                Assert.True(page.IsPlanDeckOpen);
                AssertAction("收起计划");
                setMotion(false);
                Click(button);
                AssertRestored(page);
                AssertAction("还有 6 项");
            }
            finally { details.TrySetResult(); }

            void AssertAction(string expected)
            {
                Assert.Equal(expected, button.Content);
                var peer = FrameworkElementAutomationPeer.FromElement(button) ?? FrameworkElementAutomationPeer.CreatePeerForElement(button);
                Assert.Equal(expected, peer.GetName());
            }
        }, source);
    }

    [Theory]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task ScrolledDeckUnfoldsFromItsVisiblePortionAndTheButtonFollowsTheEdge(string style)
        => WithDeckAsync(style, async (root, page, _) =>
        {
            var viewer = (ScrollViewer)page.FindName("PageScroll");
            var surface = (Grid)page.FindName("PlanVisual");
            var list = (ScrollViewer)page.FindName("PlanScroll");
            var button = (Button)page.FindName("DesktopPlanMoreButton");
            var mouse = new DesktopTestMouse(root);
            double Y(FrameworkElement element) => element.TransformToVisual(root).TransformPoint(default).Y;

            // 标题栏与下方的今日主题占位，保证展开前计划有一部分已滚出页面。
            page.Margin = new Thickness(0, 64, 0, 0);
            ((Grid)page.FindName("DesktopThemeLayout")).MinHeight = 650;
            root.UpdateLayout();
            viewer.ChangeView(null, Y(surface) - Y(viewer) + 100, null, true);
            await WaitForAsync(() => Y(surface) < Y(viewer) && Y(button) > Y(viewer));
            var startY = Y(button);
            var folded = surface.ActualHeight;
            mouse.Click(button);
            root.UpdateLayout();
            Assert.True(page.IsPlanDeckOpen);
            Assert.NotNull(surface.Clip);
            Assert.InRange(Y(surface) + surface.Clip.Rect.Top, Y(viewer) - 1, Y(viewer) + 1);
            Assert.InRange(Y(button), startY - 1, startY + 1);
            var expanded = surface.ActualHeight;
            Assert.True(expanded > folded);
            await WaitForAsync(() => surface.Clip == null || surface.Clip.Rect.Bottom > folded + 1);
            Assert.NotNull(surface.Clip);
            Assert.NotNull(list.Clip);
            Assert.True(Y(list) + list.Clip.Rect.Bottom <= Y(button));
            Assert.InRange(Y(button), startY + 1, Y(surface) + expanded);
            Assert.InRange(surface.ActualHeight, expanded - 1, expanded + 1);
            await WaitForAsync(() => surface.Clip == null);
            Assert.True(Y(surface) >= Y(viewer) - 1);
            Assert.Null(list.Clip);
            Assert.Null(button.RenderTransform);

            PopupInput(root, button);
            await WaitForAsync(() => surface.Clip == null || surface.Clip.Rect.Bottom < expanded - 1);
            Assert.NotNull(surface.Clip);
            Assert.True(surface.Clip.Rect.Bottom > folded);
            Assert.True(Y(surface) + surface.Clip.Rect.Top >= Y(viewer) - 1);
            await WaitForAsync(() => !page.IsPlanDeckOpen);
            root.UpdateLayout();
            AssertRestored(page);
            Assert.InRange(Y(button), startY - 1, startY + 1);
        });

    [Fact]
    public Task ReversingKeepsOneSurfaceAndTurningOffMotionSettlesTheRequestedState()
        => WithDeckAsync("Paper", async (root, page, setMotion) =>
        {
            var surface = (Grid)page.FindName("PlanVisual");
            var button = (Button)page.FindName("DesktopPlanMoreButton");
            var canvas = (Canvas)page.FindName("PlanDismissCanvas");
            var folded = surface.ActualHeight;
            Click(button);
            root.UpdateLayout();
            await WaitForAsync(() => surface.Clip == null || surface.Clip.Rect.Bottom > folded + 1);
            Assert.NotNull(surface.Clip);
            var before = surface.Clip.Rect;
            Click(button);
            Assert.Equal("还有 6 项", button.Content);
            Assert.Equal(before, surface.Clip.Rect);
            Click(button);
            Assert.Equal("收起计划", button.Content);
            Assert.Equal(before, surface.Clip.Rect);
            setMotion(false);
            Assert.True(page.IsPlanDeckOpen);
            Assert.Same(surface, Assert.Single(canvas.Children));
            Assert.Null(surface.Clip);
            Assert.Null(surface.RenderTransform);
            Assert.Null(button.RenderTransform);
            Click(button);
            AssertRestored(page);

            root.UpdateLayout();
            Click(button);
            root.UpdateLayout();
            Assert.True(page.IsPlanDeckOpen);
            Assert.Null(surface.Clip);
            setMotion(true);
            Click(button);
            Assert.NotNull(surface.Clip);
            setMotion(false);
            AssertRestored(page);
        });

    [Fact]
    public Task ClippedRowsAreNotClickableAndResizingThePageStopsAnOpenDeck()
        => WithDeckAsync("Paper", async (root, page, _) =>
        {
            var button = (Button)page.FindName("DesktopPlanMoreButton");
            var surface = (Grid)page.FindName("PlanVisual");
            var panel = ((ItemsControl)page.FindName("VisiblePlanList")).ItemsPanelRoot;
            Click(button);
            root.UpdateLayout();
            var canvas = (Canvas)page.FindName("PlanDismissCanvas");
            await WaitForAsync(() => canvas.IsLoaded && canvas.ActualWidth > 0);
            var hidden = Descendants(panel.Children[7]).OfType<Button>().First();
            Assert.True(hidden.TransformToVisual(surface).TransformPoint(default).Y > surface.Clip.Rect.Bottom);
            var clicked = false;
            hidden.Click += (_, _) => clicked = true;
            PopupInput(root, hidden);
            Assert.False(clicked);
            AssertRestored(page);
            root.UpdateLayout();
            Click(button);
            root.UpdateLayout();
            page.Width = 830;
            root.UpdateLayout();
            AssertRestored(page);
        });

    [Fact]
    public Task EscapeOutsidePressScaleAndUnloadInterruptTheMotionWithoutLeavingASecondSurface()
        => WithDeckAsync("Fluent11", async (root, page, _) =>
        {
            var button = (Button)page.FindName("DesktopPlanMoreButton");
            var mouse = new DesktopTestMouse(root);
            Assert.True(button.Focus(FocusState.Keyboard));
            Click(button);
            root.UpdateLayout();
            Assert.NotNull(((Grid)page.FindName("PlanVisual")).Clip);
            var xamlRoot = root.XamlRoot!;
            Assert.Same(button, FocusManager.GetFocusedElement(xamlRoot));
            mouse.Key(VirtualKey.Escape);
            AssertRestored(page);
            root.UpdateLayout();
            Assert.Same(button, FocusManager.GetFocusedElement(xamlRoot));
            Click(button);
            root.UpdateLayout();
            var canvas = (Canvas)page.FindName("PlanDismissCanvas");
            await WaitForAsync(() => canvas.IsLoaded && canvas.ActualWidth > 0);
            PopupInput(root);
            AssertRestored(page);
            root.UpdateLayout();
            Click(button);
            root.UpdateLayout();
            await WaitForAsync(() => canvas.IsLoaded && canvas.ActualWidth > 0);
            PopupInput(root, wheel: true);
            AssertRestored(page);
            root.UpdateLayout();
            Click(button);
            try
            {
                SetScale(xamlRoot, 1.25f);
                Assert.Null(((Grid)page.FindName("PlanVisual")).Clip);
                await WaitForAsync(() => canvas.Children.Count == 0);
                AssertRestored(page);
            }
            finally { SetScale(xamlRoot, 0); }
            root.UpdateLayout();
            Click(button);
            await DetachAsync(root, page);
            AssertRestored(page);
        });

    private static void AssertRestored(TodayPage page)
    {
        var surface = (Grid)page.FindName("PlanVisual");
        Assert.False(page.IsPlanDeckOpen);
        Assert.Equal(page.ViewModel.PlanStackHint, ((Button)page.FindName("DesktopPlanMoreButton")).Content);
        Assert.Same(surface, Assert.Single(((Grid)page.FindName("PlanCard")).Children));
        Assert.Empty(((Canvas)page.FindName("PlanDismissCanvas")).Children);
        Assert.Null(surface.Clip);
        Assert.Null(surface.RenderTransform);
        Assert.Null(((ScrollViewer)page.FindName("PlanScroll")).Clip);
        Assert.Null(((Button)page.FindName("DesktopPlanMoreButton")).RenderTransform);
        Assert.Null(((StackPanel)page.FindName("PlanFooter")).RenderTransform);
    }

    private static void Click(Button button)
        => typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);

    private static void PopupInput(Grid root, Button? button = null, bool wheel = false)
    {
        // 指定页面根的注入器不会命中独立的 Popup 树。
        var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate());
        var pt = button == null ? new Point(100, 100)
            : button.TransformToVisual(root).TransformPoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
        mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)pt.X, DeltaY = (int)pt.Y }]);
        if (wheel) mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120 }]);
        else mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.LeftDown },
            new() { MouseOptions = InjectedInputMouseOptions.LeftUp, TimeOffsetInMilliseconds = 30 }]);
    }

    private static Task WithDeckAsync(string style, Func<Grid, TodayPage, Action<bool>, Task> check, Source? source = null)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var enabled = true;
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var center = new ActionCenterService(fixture.Factory);
            for (var id = 1; id <= 9; ++id)
                await center.UpsertPlanAsync(id, $"计划{id}", AnimePlanPriority.Normal, null, id);
            var page = fixture.Today(source ?? new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                await check(root, page, on => { enabled = on; theme.RefreshSystemMotionPreference(); });
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingOperation;
                await page.ViewModel.Theme.PendingLoad;
            }
        });
}
