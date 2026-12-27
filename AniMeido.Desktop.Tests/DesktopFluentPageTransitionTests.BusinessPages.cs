using AniMeido.App.Services;
using AniMeido.Contracts.Desktop;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

public sealed partial class DesktopFluentPageTransitionTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public async Task LateBroadcastDoesNotReplayTheAlreadyVisibleTodaySections(DesktopVisualStyle style)
    {
        var reply = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        await InShellAsync(style, true, async scene =>
        {
            scene.Navigation.NavigateTopLevel(typeof(TodayPage));
            var page = Assert.IsType<TodayPage>(scene.Frame.Content);
            var body = (Grid)page.FindName("ActivityGrid");
            try
            {
                await scene.UntilRestAsync();
                await UnoVisualEvidence.WaitForAsync(() => page.ViewModel.PlansReady && body.ActualHeight > 0);
                Assert.False(page.PendingActivation.IsCompleted);
                Assert.True(IsAtRest(body));
                bool replayed = false;
                var token = body.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) => replayed |= body.Opacity < 1);
                try
                {
                    reply.SetResult([Item(1)]);
                    await page.PendingActivation;
                    await UnoVisualEvidence.WaitForAsync(() => page.LoadSurface.ReadyTarget != null);
                    Assert.False(replayed);
                    Assert.True(IsAtRest(body));
                }
                finally { body.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, token); }
            }
            finally { reply.TrySetResult([]); await page.PendingActivation; await page.ViewModel.Theme.PendingLoad; }
        }, new Source { Schedule = (_, _) => reply.Task });
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task DetailAndArchiveKeepTheOutgoingPageMountedInBothDirections(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            scene.Navigation.Navigate(typeof(AnimeDetailPage), 42);
            var detail = Assert.IsType<AnimeDetailPage>(scene.Frame.Content);
            await scene.UntilRestAsync();
            await detail.PendingActivation;

            var archive = await SwitchBusinessPageAsync<ArchivePage>(scene,
                () => scene.Navigation.Navigate(typeof(ArchivePage), 42));
            await archive.PendingActivation;
            await archive.PendingRead;
            Assert.Same(detail, await SwitchBusinessPageAsync<AnimeDetailPage>(scene, scene.Navigation.GoBack));
            Assert.True(scene.Navigation.CanGoBack);
            await detail.PendingActivation;
            Assert.Equal(42, detail.ViewModel.AnimeDetail?.ID);
        }, CatalogSource(), "Dark");

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task CalendarCatalogAndTagSearchRoundTripsRetainOnlyTheOutgoingFrame(DesktopVisualStyle style)
        => InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var calendar = Assert.IsType<CurrentSeasonPage>(scene.Frame.Content);
            await SwitchBusinessPageAsync<PastSeasonPage>(scene, () => scene.Navigation.Navigate(typeof(PastSeasonPage)));
            Assert.Same(calendar, await SwitchBusinessPageAsync<CurrentSeasonPage>(scene, scene.Navigation.GoBack));
            await calendar.PendingActivation;
            Assert.False(scene.Navigation.CanGoBack);

            scene.Navigation.NavigateTopLevel(typeof(GlobalSearchPage));
            await scene.UntilRestAsync();
            var search = Assert.IsType<GlobalSearchPage>(scene.Frame.Content);
            await search.PendingActivation;
            var tag = await SwitchBusinessPageAsync<TagSearchResultPage>(scene,
                () => scene.Navigation.Navigate(typeof(TagSearchResultPage), "原创"));
            await Task.WhenAll(tag.PendingActivation, tag.PendingFavorite);
            Assert.Same(search, await SwitchBusinessPageAsync<GlobalSearchPage>(scene, scene.Navigation.GoBack));
            await search.PendingActivation;
            Assert.False(scene.Navigation.CanGoBack);
        }, CatalogSource());

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    public Task EarlyBackFromAnotherDetailOrArchiveRetracesItsActualLayer(DesktopVisualStyle style, bool anotherDetail)
        => InShellAsync(style, true, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            scene.Navigation.Navigate(typeof(AnimeDetailPage), 42);
            var lower = scene.Frame;
            var original = Assert.IsType<AnimeDetailPage>(lower.Content);
            await scene.UntilRestAsync();
            await original.PendingActivation;
            var unloaded = 0;
            original.Unloaded += (_, _) => unloaded++;
            scene.Navigation.Navigate(anotherDetail ? typeof(AnimeDetailPage) : typeof(ArchivePage), 43);
            var upper = scene.Frame;
            var incoming = Assert.IsAssignableFrom<Page>(upper.Content);
            Assert.NotSame(lower, upper);
            await scene.UntilMovingAsync(_ => upper.Opacity > .4);
            var motion = Assert.IsType<CompositeTransform>(upper.RenderTransform);
            var pose = (upper.Opacity, motion.ScaleX, motion.TranslateX);

            scene.Navigation.GoBack();
            Assert.Same(lower, scene.Frame);
            Assert.Same(original, lower.Content);
            Assert.Same(motion, upper.RenderTransform);
            Assert.Equal(pose, (upper.Opacity, motion.ScaleX, motion.TranslateX));
            Assert.False(lower.IsHitTestVisible || upper.IsHitTestVisible);
            await scene.UntilRestAsync();
            Assert.Equal(0, unloaded);
            Assert.Null(upper.Content);
            Assert.Null(upper.RenderTransform);
            Assert.False(incoming.IsLoaded);
            Assert.True(lower.IsHitTestVisible);
            Assert.Equal(42, original.ViewModel.AnimeDetail?.ID);
            if (incoming is ArchivePage archive) await archive.PendingRead;
            else await ((AnimeDetailPage)incoming).PendingActivation;
        }, new Source());

    [Fact]
    public Task BusinessLayerCanBeCancelledBeforeLayoutAndReleasesAnUnarrangedPageWhenMotionIsTurnedOff()
        => InShellAsync(DesktopVisualStyle.Fluent11, true, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var original = scene.Frame;
            var calendar = Assert.IsType<CurrentSeasonPage>(original.Content);
            scene.Navigation.Navigate(typeof(PastSeasonPage));
            var pending = scene.Frame;
            Assert.NotSame(original, pending);
            scene.Navigation.GoBack();
            Assert.Same(calendar, scene.Frame.Content);
            Assert.Null(pending.Content);
            Assert.True(scene.AtRest);

            scene.Navigation.Navigate(typeof(PastSeasonPage));
            scene.SystemMotion = false;
            scene.Theme.RefreshSystemMotionPreference();
            Assert.Null(original.Content);
            Assert.True(scene.AtRest);
            var current = scene.Frame;
            scene.Navigation.GoBack();
            Assert.Same(current, scene.Frame);
            Assert.Same(calendar, scene.Frame.Content);
            Assert.True(scene.AtRest);
            await calendar.PendingActivation;
        }, CatalogSource());

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ReducedBusinessSwitchReplacesTheOldPixelsAtLayoutWithoutPlayingAnEntrance(DesktopVisualStyle style)
        => InShellAsync(style, false, async scene =>
        {
            await OpenCatalogAsync(scene);
            var original = scene.Frame;
            var catalog = Assert.IsType<PastSeasonPage>(original.Content);
            scene.Navigation.NavigateTopLevel(typeof(ArchivePage));
            var next = scene.Frame;
            var archive = Assert.IsType<ArchivePage>(next.Content);
            Assert.Same(catalog, original.Content);
            Assert.True(catalog.IsLoaded && original.IsEnabled);
            Assert.False(original.IsHitTestVisible || next.IsHitTestVisible);
            Assert.Equal(1, original.Opacity);
            Assert.Equal(0, next.Opacity);
            bool partial = false;
            void Sample(object? sender, object args) => partial |= next.Opacity is > 0 and < 1
                || next.RenderTransform != null || next.Clip != null
                || original.Content == null && (next.Opacity != 1 || archive.ActualWidth <= 0 || !archive.IsLoaded);
            CompositionTarget.Rendering += Sample;
            try
            {
                await scene.UntilRestAsync();
                Assert.True(archive.IsLoaded && archive.ActualWidth > 0);
                Assert.Null(original.Content);
                Assert.False(catalog.IsLoaded);
                Assert.False(scene.Navigation.CanGoBack);
                await archive.PendingActivation;
                await archive.PendingRead;
                Assert.False(partial);
                Assert.Null(next.RenderTransform);
                Assert.Null(next.Clip);
                Assert.True(scene.AtRest);
            }
            finally { CompositionTarget.Rendering -= Sample; }
        }, CatalogSource());

    [Fact]
    public Task ReducedBusinessSwitchCanReturnBeforeLayoutOrRedirectToAThirdPage()
        => InShellAsync(DesktopVisualStyle.Fluent11, false, async scene =>
        {
            await OpenCatalogAsync(scene);
            var original = scene.Frame;
            var catalog = (PastSeasonPage)original.Content;
            scene.Navigation.Navigate(typeof(AnimeDetailPage), 42);
            var pending = scene.Frame;
            Assert.NotSame(original, pending);
            scene.Navigation.GoBack();
            Assert.Same(original, scene.Frame);
            Assert.Same(catalog, original.Content);
            Assert.Null(pending.Content);
            Assert.True(scene.AtRest);
            scene.Navigation.NavigateTopLevel(typeof(CurrentSeasonPage));
            scene.Navigation.NavigateTopLevel(typeof(ArchivePage));
            Assert.Same(catalog, original.Content);
            Assert.False(original.IsHitTestVisible);
            var archive = Assert.IsType<ArchivePage>(scene.Frame.Content);
            await scene.UntilRestAsync();
            Assert.Null(original.Content);
            Assert.False(scene.Navigation.CanGoBack);
            Assert.True(archive.IsLoaded);
            await archive.PendingActivation;
            await archive.PendingRead;
        }, CatalogSource());

    [Fact]
    public Task ReducedBusinessSwitchReleasesTheOldPageEvenIfTheDestinationCannotArrange()
        => InShellAsync(DesktopVisualStyle.Paper, false, async scene =>
        {
            await OpenCatalogAsync(scene);
            var original = scene.Frame;
            scene.Navigation.NavigateTopLevel(typeof(ArchivePage));
            var next = scene.Frame;
            var archive = Assert.IsType<ArchivePage>(next.Content);
            // 模拟窗口最小化，目标页收不到有效布局。
            archive.Visibility = Visibility.Collapsed;
            Assert.NotNull(original.Content);
            await UnoVisualEvidence.WaitForAsync(() => original.Content == null);
            Assert.Equal(0, archive.ActualWidth);
            Assert.True(scene.AtRest);
            archive.Visibility = Visibility.Visible;
            await UnoVisualEvidence.WaitForAsync(() => archive.IsLoaded && archive.ActualWidth > 0);
            await archive.PendingActivation;
            await archive.PendingRead;
            Assert.Null(next.RenderTransform);
            Assert.True(scene.AtRest);
        }, CatalogSource());

    [Fact]
    public Task RapidBusinessDrillDoesNotExtendTheLifetimeOfAnUnlistedSidebarUnderlay()
        => InShellAsync(DesktopVisualStyle.Fluent11, true, async scene =>
        {
            var old = scene.Frame;
            var home = Assert.IsAssignableFrom<Page>(old.Content);
            scene.ClickSidebar(3);
            Assert.Same(home, old.Content);
            scene.Navigation.Navigate(typeof(PastSeasonPage));
            Assert.Null(old.Content);
            Assert.False(home.IsLoaded);
            var catalog = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
            await UnoVisualEvidence.WaitForAsync(() => catalog.LoadSurface.ReadyTarget != null);
            await scene.UntilRestAsync();
        }, CatalogSource());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task UnlistedDrillInPagesStillUnmountImmediatelyOnFluent(bool motion)
        => InShellAsync(DesktopVisualStyle.Fluent11, motion, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var frame = scene.Frame;
            var calendar = Assert.IsType<CurrentSeasonPage>(frame.Content);
            await UnoVisualEvidence.WaitForAsync(() => calendar.IsLoaded && calendar.ActualWidth > 0);
            scene.Navigation.Navigate(typeof(VisitPage), 12);
            var other = Assert.IsType<VisitPage>(scene.Frame.Content);
            Assert.Same(frame, scene.Frame);
            Assert.False(calendar.IsLoaded);
            await scene.UntilRestAsync();
            await UnoVisualEvidence.WaitForAsync(() => other.IsLoaded && other.ActualWidth > 0);
            scene.Navigation.GoBack();
            Assert.Same(frame, scene.Frame);
            Assert.Same(calendar, frame.Content);
            Assert.False(other.IsLoaded);
            await calendar.PendingActivation;
        }, CatalogSource());

    private static async Task<T> SwitchBusinessPageAsync<T>(Scene scene, Action navigate) where T : Page
    {
        var lower = scene.Frame;
        var outgoing = Assert.IsAssignableFrom<Page>(lower.Content);
        navigate();
        var upper = scene.Frame;
        var incoming = Assert.IsType<T>(upper.Content);
        Assert.NotSame(lower, upper);
        Assert.Same(outgoing, lower.Content);
        Assert.True(outgoing.IsLoaded && lower.IsEnabled);
        Assert.False(lower.IsHitTestVisible || upper.IsHitTestVisible);
        Assert.Equal(1, lower.Opacity);
        Assert.Equal(0, upper.Opacity);
        await scene.UntilMovingAsync(_ => upper.Opacity > .1);
        Assert.Same(outgoing, lower.Content);
        Assert.False(lower.IsHitTestVisible);
        Assert.Equal(1, lower.Opacity);
        await scene.UntilRestAsync();
        Assert.True(incoming.IsLoaded && upper.IsHitTestVisible);
        Assert.False(outgoing.IsLoaded);
        Assert.Null(lower.Content);
        Assert.Equal(Visibility.Collapsed, ((Border)scene.Shell.FindName("PageVeil")).Visibility);
        return incoming;
    }

    private sealed class HeadlessWindow : IWindowHandleProvider, IAppWindowActivationService
    {
        public bool TryGetWindowHandle(out nint handle) { handle = 0; return false; }
        public void ActivateMainWindow() { }
    }
}
