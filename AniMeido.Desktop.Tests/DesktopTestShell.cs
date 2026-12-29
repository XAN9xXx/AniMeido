using AniMeido.App;
using AniMeido.App.Controls;
using AniMeido.App.Services;
using AniMeido.Contracts;
using AniMeido.Contracts.Desktop;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Views.Controls;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using AniMeido.Tests;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

internal static class DesktopTestShell
{
    internal static Task InShellAsync(DesktopVisualStyle style, bool motion, Func<Scene, Task> check, Source? details = null, string appearance = "System")
        => UnoHeadlessTestHost.RunAsync(root => RunShellAsync(root, style, motion, check, details, appearance));

    internal static async Task RunShellAsync(Grid root, DesktopVisualStyle style, bool motion, Func<Scene, Task> check, Source? details, string appearance)
    {
        await using var fixture = await Fixture.CreateAsync();
        var settings = new DesktopSettingsStore(fixture);
        await settings.SaveAsync(new DesktopSettings { VisualStyle = style.ToString(), ThemeSetting = appearance, PrivacyAccepted = true, AnnouncementShown = true });
        var tracking = new TrackingService(fixture.Factory);
        var features = new PersonalFeatureStateStore(fixture.Factory);
        var drag = new DragDropService(tracking, features, NullLogger<DragDropService>.Instance);
        var scene = new Scene(drag) { SystemMotion = motion };
        await using var theme = new ThemeService(settings, null, () => scene.SystemMotion);
        var services = new ServiceCollection();
        NavigationService? navigation = null;
        if (details is not null)
        {
            await new AniMeido.Plugin.Base.BasePlugin().InitializeAsync(services);
            services.AddSingleton(fixture.Factory);
            services.AddSingleton<IWindowHandleProvider, HeadlessWindow>();
            services.AddSingleton<IAppWindowActivationService, HeadlessWindow>();
            services.AddSingleton(sp => new HeadlessScreenshots().CreateService(sp.GetRequiredService<ArchiveService>()));
            services.AddSingleton<IAnimeDataSource>(details);
            services.AddSingleton(tracking);
            services.AddSingleton(new SavedTagService(fixture.Factory));
            services.AddSingleton(new BrowseHistoryService(fixture.Factory));
            services.AddSingleton(new ArchiveService(fixture.Factory));
            services.AddSingleton<IPluginNavigator>(_ => navigation!);
            services.AddSingleton(fixture.CreateRatingSource());
            services.AddSingleton<ILogger<AnimeDetailPage>>(NullLogger<AnimeDetailPage>.Instance);
            services.AddSingleton(new CacheService(fixture.Factory));
            services.AddSingleton(drag);
            services.AddSingleton<ILogger<PastSeasonPage>>(NullLogger<PastSeasonPage>.Instance);
            services.AddSingleton(features);
            services.AddSingleton<ILogger<CurrentSeasonPage>>(NullLogger<CurrentSeasonPage>.Instance);
            services.AddSingleton<ILogger<TodayPage>>(NullLogger<TodayPage>.Instance);
            services.AddSingleton<AniMeido.Contracts.Playback.IAnimePlaybackLauncher, Playback>();
            services.AddSingleton<AniMeido.Contracts.Notifications.IAppNotificationService, RecordingPlanNotifications>();
        }
        await using var provider = services.BuildServiceProvider();
        navigation = new NavigationService(new PageFactory(provider), NullLogger<NavigationService>.Instance);
        var items = scene.Contributions;
        items.SetBuiltInItems([
            PluginNavigationItem.CreatePage("首页", "", "Home", typeof(DetailStatePage)),
            PluginNavigationItem.CreatePage("列表", "", "List", typeof(SearchStatePage)),
            PluginNavigationItem.CreatePage("番剧库", "", "Catalog", typeof(PastSeasonPage)),
            PluginNavigationItem.CreatePage("放送日历", "", "Calendar", typeof(CurrentSeasonPage)),
        ]);
        var window = new MainWindow(items, navigation, theme, new StartupDialogCoordinator(new PrivacyService(settings), settings),
            new MainWindowDragDropAdapter(drag));
        var shell = Assert.IsType<Grid>(window.Content);
        await theme.InitializeThemeAsync(shell, window.FeedbackSurface);
        scene.Window = window.AppWindow;
        scene.Shell = shell;
        scene.Navigation = navigation;
        scene.Theme = theme;
        root.Children.Add(shell);
        try
        {
            await UnoVisualEvidence.WaitForAsync(() => scene.Frame.IsLoaded && navigation.IsFirstNavigationCompleted);
            await window.WaitForStartupAsync();
            root.UpdateLayout();
            await check(scene);
        }
        finally { window.BeginShutdown(); root.Children.Remove(shell); window.Close(); }
    }

    internal static Source CatalogSource(Task<Anime?>? details = null) => new()
    {
        Seasonal = _ => Task.FromResult(new List<Anime> { Item(42) }),
        Schedule = (_, _) => Task.FromResult(new List<Anime> { Item(42) }),
        Detail = (_, _) => details ?? Task.FromResult<Anime?>(Item(42)),
    };

    internal static async Task<AnimeCard> OpenCatalogAsync(Scene scene, int id = 42)
    {
        scene.Navigation.NavigateTopLevel(typeof(PastSeasonPage));
        var catalog = Assert.IsType<PastSeasonPage>(scene.Frame.Content);
        AnimeCard? Card() => UnoVisualEvidence.Descendants(catalog).OfType<AnimeCard>()
            .FirstOrDefault(c => c.IsLoaded && c.ActualWidth > 0 && c.Anime?.ID == id);
        await UnoVisualEvidence.WaitForAsync(() => Card() != null && scene.AtRest);
        return Card()!;
    }

    private sealed class HeadlessWindow : IWindowHandleProvider, IAppWindowActivationService
    {
        public bool TryGetWindowHandle(out nint handle) { handle = 0; return false; }
        public void ActivateMainWindow() { }
    }

    internal static bool IsAtRest(FrameworkElement element) => element.Opacity == 1 && (element.RenderTransform is null
        or CompositeTransform { ScaleX: 1, ScaleY: 1, TranslateX: 0, TranslateY: 0 });

    internal sealed class Scene(DragDropService drag)
    {
        internal DragDropService Drag { get; } = drag;
        internal bool SystemMotion { get; set; }
        private DesktopTestMouse? _mouse;
        internal Microsoft.UI.Windowing.AppWindow Window { get; set; } = null!;
        internal Grid Shell { get; set; } = null!;
        internal DesktopTestMouse Mouse => _mouse ??= new(Shell);
        internal PluginContributionRegistry Contributions { get; } = new();
        internal NavigationService Navigation { get; set; } = null!;
        internal ThemeService Theme { get; set; } = null!;
        internal Frame Frame => Navigation.ActiveFrame!;
        internal bool AtRest => Frame.Clip is null && Frame.IsHitTestVisible && IsAtRest(Frame);

        internal void ClickSidebar(int index)
        {
            var buttons = (StackPanel)Shell.FindName("NavigationItems");
            var button = Assert.IsType<DesktopShellNavigationItem>(buttons.Children[index]);
            Shell.UpdateLayout();
            Mouse.Click(button);
        }

        internal async Task BackToAsync(Page previous)
        {
            var button = (Button)Shell.FindName("BackButton");
            Assert.True(button.IsEnabled);
            Invoke(button);
            await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(previous, Frame.Content));
        }

        internal Point ContentCenter()
        {
            Assert.True(Frame.ActualWidth > 0 && Frame.ActualHeight > 0);
            return Frame.TransformToVisual((Border)Shell.FindName("Workspace"))
                .TransformPoint(new Point(Frame.ActualWidth / 2, Frame.ActualHeight / 2));
        }

        internal Task UntilRestAsync() => UnoVisualEvidence.WaitForAsync(() => AtRest);

        internal async Task UntilPaperRevealAsync()
        {
            await UnoVisualEvidence.WaitForFrameAsync(() => Frame.Clip is { } clip && Frame.ActualWidth > 0
                && clip.Rect.Width / Frame.ActualWidth is > .2 and < .7);
            Assert.Equal(1, Frame.Opacity);
            Assert.Null(Frame.RenderTransform);
        }

        internal async Task UntilMovingAsync(Func<CompositeTransform, bool> direction)
        {
            await UnoVisualEvidence.WaitForFrameAsync(() => Frame.Opacity is > 0 and < 1
                && Frame.RenderTransform is CompositeTransform t && direction(t));
            Assert.Equal(1, ((Grid)Shell.FindName("NavigationPane")).Opacity);
            Assert.Null(((Grid)Shell.FindName("ShellBody")).RenderTransform);
            Assert.Null(((Grid)Shell.FindName("TitleBarHost")).RenderTransform);
        }
    }
}
