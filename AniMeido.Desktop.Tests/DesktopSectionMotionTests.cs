using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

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
                await SwitchAsync(showList, list, grid);
                await SwitchAsync(showGrid, grid, list);
                Assert.Equal(reads, source.DetailCalls);

                async Task SwitchAsync(FrameworkElement toggle, ListViewBase incoming, ListViewBase outgoing)
                {
                    var frames = new List<(double Before, double After, bool CanClick)>();
                    void Sample(object? sender, object args)
                    {
                        if (outgoing.Visibility == Visibility.Visible && incoming.Visibility == Visibility.Visible)
                            frames.Add((outgoing.Opacity, incoming.Opacity, body.IsHitTestVisible));
                    }
                    CompositionTarget.Rendering += Sample;
                    try
                    {
                        mouse.Click(toggle);
                        Assert.Equal(Visibility.Visible, incoming.Visibility);
                        Sample(null, EventArgs.Empty);
                        await UnoVisualEvidence.WaitForAsync(() => outgoing.Visibility == Visibility.Collapsed
                            && incoming.ContainerFromIndex(0) is FrameworkElement { ActualHeight: > 0 } && body.IsHitTestVisible);
                    }
                    finally { CompositionTarget.Rendering -= Sample; }

                    var blend = frames.Where(f => f.After is > 0 and < 1).ToArray();
                    if (enabled) Assert.True(blend.Select(f => f.After).Distinct().Count() >= 2);
                    else Assert.Empty(blend);
                    Assert.All(frames, f =>
                    {
                        Assert.False(f.CanClick);
                        Assert.Equal(1, f.After + f.Before, 4);
                    });
                    Assert.True(frames.Select(f => f.After).SequenceEqual(frames.Select(f => f.After).Order()));
                    Assert.Equal(1, incoming.Opacity);
                    Assert.Null(toggle.RenderTransform);
                    Assert.Null(body.RenderTransform);
                    Assert.Equal(1, body.Opacity);
                }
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
                page.ShowSection(RecommendationSection.Profile);
                if (enabled)
                {
                    var t = Assert.IsType<CompositeTransform>(host.RenderTransform);
                    Assert.True(style switch { "Fluent10" => t.ScaleX < 1 && t.ScaleY == t.ScaleX,
                        "Fluent11" => t.TranslateY > 0, _ => t.TranslateX > 0 && host.Opacity == 1 });
                    page.ShowSection(RecommendationSection.Profile);
                    Assert.Same(t, host.RenderTransform);
                    await Task.Delay(66);
                    var position = (t.ScaleX, t.TranslateY, t.TranslateX, host.Opacity);
                    page.ShowSection(RecommendationSection.Feed);
                    var returning = Assert.IsType<CompositeTransform>(host.RenderTransform);
                    Assert.Equal(position, (returning.ScaleX, returning.TranslateY, returning.TranslateX, host.Opacity));
                    await UnoVisualEvidence.WaitForAsync(() => host.RenderTransform == null);
                    page.ShowSection(RecommendationSection.Hidden);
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
