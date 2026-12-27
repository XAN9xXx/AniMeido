using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopSectionMotionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FirstVisitPresentsTheArrangedLocalContentOnceWhileRemoteDataIsPending(bool mine)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new TrackingService(fixture.Factory).SetStatusAsync(42, AnimeTrackingStatus.Watching);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new Source
            {
                Detail = async (id, _) => { await gate.Task; return Item(id); },
                Schedule = async (_, _) => { await gate.Task; return [Item(42)]; },
            };
            Page page = mine ? fixture.Mine(source) : fixture.Today(source);
            var surface = Assert.IsAssignableFrom<IDesktopLoadingPage>(page).LoadSurface;
            var body = (Grid)page.FindName(mine ? "SectionBody" : "ActivityGrid");
            int calls = 0;
            bool arranged = false;
            surface.Ready += (_, _) =>
            {
                calls++;
                arranged = body.ActualWidth > 0 && body.ActualHeight > 0 && (mine
                    ? ((GridView)page.FindName("MineGrid")).ContainerFromIndex(0) is GridViewItem { ActualWidth: > 0, ActualHeight: > 0 }
                    : page.FindName("PlanCard") is Grid { Visibility: Visibility.Visible, ActualHeight: > 0 });
            };
            Task Activation() => page is ManagementPage list ? list.PendingActivation : ((TodayPage)page).PendingActivation;
            try
            {
                Assert.Null(surface.ReadyTarget);
                await AttachAsync(root, page);
                await UnoVisualEvidence.WaitForAsync(() => mine ? source.DetailCalls > 0 : source.ScheduleCalls > 0);
                await UnoVisualEvidence.WaitForAsync(() => surface.ReadyTarget != null);
                Assert.Same(body, surface.ReadyTarget);
                Assert.True(arranged);
                Assert.False(Activation().IsCompleted);
                if (page is ManagementPage pending)
                    Assert.True(Assert.Single(pending.ViewModel.Entries).IsPending);
                else Assert.True(((TodayPage)page).ViewModel.PlansReady);
                gate.SetResult();
                await Activation();
                if (page is ManagementPage loaded)
                    Assert.Equal(42, Assert.Single(loaded.ViewModel.Entries).DisplayAnime?.ID);
                Assert.Equal(1, calls);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await Activation();
                root.UpdateLayout();
                Assert.Equal(1, calls);
            }
            finally { gate.TrySetResult(); await DetachAsync(root, page); await Activation(); }
        });

    [Fact]
    public Task RecommendationWaitsForTheMainSelectionButNotItsSupplementaryTags()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var tags = new TaskCompletionSource<List<Tag>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Recommendation(new Source { Tags = (_, _) => tags.Task }, State());
            var preview = (Border)page.FindName("PreviewPanel");
            var pager = (StackPanel)page.FindName("DesktopRecommendationPager");
            Assert.Equal(Visibility.Collapsed, preview.Visibility);
            Assert.Equal(Visibility.Collapsed, pager.Visibility);
            var surface = Assert.IsAssignableFrom<IDesktopLoadingPage>(page).LoadSurface;
            Assert.Null(surface.ReadyTarget);
            try
            {
                await AttachAsync(root, page);
                await UnoVisualEvidence.WaitForAsync(() => surface.ReadyTarget != null);
                Assert.Same(page.FindName("SectionBody"), surface.ReadyTarget);
                Assert.NotNull(page.ViewModel.SelectedItem);
                Assert.True(preview.ActualWidth > 0 && preview.Visibility == Visibility.Visible);
                Assert.Equal(Visibility.Visible, pager.Visibility);
                Assert.False(tags.Task.IsCompleted);
            }
            finally { tags.TrySetResult([]); await DetachAsync(root, page); await page.PendingActivation; await page.PendingTags; }
        });

    [Theory]
    [InlineData("Fluent10", true)]
    [InlineData("Fluent11", true)]
    [InlineData("Paper", true)]
    [InlineData("Paper", false)]
    public Task MineLayoutChangesAnimateOnlyTheResultsAndNeverReloadThem(string style, bool enabled)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            await new TrackingService(fixture.Factory).SetStatusAsync(42, AnimeTrackingStatus.Watching);
            var source = new Source();
            var page = fixture.Mine(source);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var reads = source.DetailCalls;
                var body = (Grid)page.FindName("SectionBody");
                var list = (ListView)page.FindName("MineList");
                var grid = (GridView)page.FindName("MineGrid");
                var showList = (FrameworkElement)page.FindName("ListLayoutButton");
                var showGrid = (FrameworkElement)page.FindName("GridLayoutButton");
                var mouse = new DesktopTestMouse(root);
                mouse.Click(showGrid);
                Assert.Null(body.RenderTransform);
                mouse.Click(showList);
                Assert.Equal(Visibility.Visible, list.Visibility);
                if (list.ContainerFromIndex(0) is not ListViewItem { ActualHeight: > 0 }) Assert.Null(body.RenderTransform);
                await UnoVisualEvidence.WaitForAsync(() => grid.Visibility == Visibility.Collapsed
                    && list.ContainerFromIndex(0) is ListViewItem { ActualHeight: > 0 } && body.IsHitTestVisible);
                if (enabled) Assert.IsType<CompositeTransform>(body.RenderTransform);
                else Assert.Null(body.RenderTransform);
                var moving = body.RenderTransform;
                mouse.Click(showGrid);
                Assert.Equal(Visibility.Visible, grid.Visibility);
                Assert.Same(moving, body.RenderTransform);
                Assert.Null(showGrid.RenderTransform);
                Assert.Equal(reads, source.DetailCalls);
                await UnoVisualEvidence.WaitForAsync(() => body.RenderTransform == null);
                Assert.Equal(1, body.Opacity);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData("Fluent10", true)]
    [InlineData("Fluent11", true)]
    [InlineData("Paper", true)]
    [InlineData("Paper", false)]
    public Task RecommendationMovesOnlyTheBodyAndSettlesOnRepeatOrUnload(string style, bool enabled)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var page = fixture.Recommendation(new Source(), State());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var host = (Grid)VisualTreeHelper.GetParent((Grid)page.FindName("ProfilePanel"));
                Assert.Null(host.RenderTransform);
                page.ShowSection("profile");
                if (enabled)
                {
                    var t = Assert.IsType<CompositeTransform>(host.RenderTransform);
                    Assert.True(style switch { "Fluent10" => t.ScaleX < 1 && t.ScaleY == t.ScaleX,
                        "Fluent11" => t.TranslateY > 0, _ => t.TranslateX > 0 && host.Opacity == 1 });
                    page.ShowSection("profile");
                    Assert.Same(t, host.RenderTransform);
                    await Task.Delay(66);
                    var position = (t.ScaleX, t.TranslateY, t.TranslateX, host.Opacity);
                    page.ShowSection("recommendations");
                    var returning = Assert.IsType<CompositeTransform>(host.RenderTransform);
                    Assert.Equal(position, (returning.ScaleX, returning.TranslateY, returning.TranslateX, host.Opacity));
                    await UnoVisualEvidence.WaitForAsync(() => host.RenderTransform == null);
                    page.ShowSection("hidden");
                    Assert.NotNull(host.RenderTransform);
                }
                else Assert.Null(host.RenderTransform);
                Assert.Null(((FrameworkElement)page.FindName("ProfileSectionButton")).RenderTransform);
                await DetachAsync(root, page);
                Assert.Null(host.RenderTransform);
                Assert.Equal(1, host.Opacity);
            }
            finally { await DetachAsync(root, page); }
        });
}
