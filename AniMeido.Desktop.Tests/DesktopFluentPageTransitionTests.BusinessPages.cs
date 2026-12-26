using AniMeido.App.Services;
using AniMeido.Contracts.Desktop;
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
    public Task BusinessLayerCanBeCancelledBeforeLayoutAndIsNotUsedWithReducedMotion()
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

    [Fact]
    public Task UnlistedDrillInPagesStillUnmountImmediatelyOnFluent()
        => InShellAsync(DesktopVisualStyle.Fluent11, true, async scene =>
        {
            scene.ClickSidebar(3);
            await scene.UntilRestAsync();
            var frame = scene.Frame;
            var calendar = Assert.IsType<CurrentSeasonPage>(frame.Content);
            scene.Navigation.Navigate(typeof(VisitPage), 12);
            var other = Assert.IsType<VisitPage>(scene.Frame.Content);
            Assert.Same(frame, scene.Frame);
            Assert.False(calendar.IsLoaded);
            await scene.UntilRestAsync();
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
