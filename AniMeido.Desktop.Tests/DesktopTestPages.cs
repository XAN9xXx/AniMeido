using AniMeido.App.Services;
using AniMeido.App.Views;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Contracts.Notifications;
using AniMeido.Contracts.Playback;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using AniMeido.Tests;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Xunit;

namespace AniMeido.Desktop.Tests;

internal static class DesktopTestPages
{
    public sealed class SearchStatePage : Page
    {
        internal TextBox Query { get; } = new();
        internal ScrollViewer Scroll { get; } = new() { Height = 300, Content = new Border { Height = 2000 } };
        public SearchStatePage() => Content = new StackPanel { Children = { Query, Scroll } };
    }

    public sealed class DetailStatePage : Page, INavigationAware
    {
        public Task OnNavigatedToAsync(object? parameter) => Task.CompletedTask;
    }

    internal static void Invoke(Button button)
        => Assert.IsAssignableFrom<IInvokeProvider>(new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    internal static void InvokeScreenshotMenu(ArchivePage page, string text)
    {
        var menu = Assert.IsType<MenuFlyout>(page.Resources["ScreenshotMoreActionsFlyout"]);
        Invoke(menu.Items.OfType<MenuFlyoutItem>().Single(entry => entry.Text == text));
    }

    internal static void Invoke(MenuFlyoutItem item)
    {
        var peer = new MenuFlyoutItemAutomationPeer(item);
        Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    internal static T Find<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
        => UnoVisualEvidence.DescendantsAndSelf<T>(root).FirstOrDefault(predicate)
            ?? throw new InvalidOperationException($"页面缺少 {typeof(T).Name}。");

    internal static T Find<T>(DependencyObject root, string name) where T : FrameworkElement
        => UnoVisualEvidence.DescendantsAndSelf<T>(root).FirstOrDefault(item => item.Name == name)
            ?? throw new InvalidOperationException($"模板缺少 {name}。");

    internal static Task<SqliteConnection> LockDatabaseAsync(Fixture fixture)
        => AniMeido.Tests.TestDatabaseLock.AcquireAsync(fixture.Factory);

    internal static RecommendationBrowseState State(int count = 3) => new()
    {
        Snapshot = new(RecommendationSnapshot.CurrentSchemaVersion, DateTimeOffset.UtcNow, false,
            Enumerable.Range(1, count).Select(id => new RecommendationItem(Item(id), 1, [], false, true)).ToArray()),
    };

    internal static Anime Item(int id) => new(id, $"作品{id}", null, [], DateOnly.FromDateTime(DateTime.Today),
        null, "合成作品简介", DateTime.Today.Year, DateTime.Today.Month,
        DateTime.Today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)DateTime.Today.DayOfWeek);

    internal static async Task AttachAsync(Grid root, FrameworkElement element)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Loaded(object sender, RoutedEventArgs args) => loaded.TrySetResult();
        element.Loaded += Loaded;
        try { root.Children.Add(element); await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { element.Loaded -= Loaded; }
    }

    // 挂上档案页后，激活只会启动部分读取；要检查完整内容还得等这一轮读取结束。
    internal static async Task AttachArchiveAsync(Grid root, ArchivePage page)
    {
        await AttachAsync(root, page);
        await page.PendingActivation;
        await page.PendingRead;
    }

    internal static async Task DetachAsync(Grid root, FrameworkElement element)
    {
        if (!root.Children.Contains(element)) return;
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Unloaded(object sender, RoutedEventArgs args) => unloaded.TrySetResult();
        element.Unloaded += Unloaded;
        try { root.Children.Remove(element); await unloaded.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { element.Unloaded -= Unloaded; }
    }

    internal sealed class Fixture : IAsyncDisposable, IAppDataPaths
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("AniMeido-page-").FullName;
        private readonly List<IAsyncDisposable> _services = [];
        private readonly List<IDisposable> _registrations = [];
        internal SqliteConnectionFactory Factory { get; }
        internal Navigator Navigation { get; } = new();
        internal RecommendationService? Recommendations { get; private set; }
        internal CacheService? RecommendationCache { get; private set; }
        internal ScreenshotShortcutAction? ScreenshotShortcut { get; private set; }
        private Fixture() => Factory = new(this);
        public string DatabasePath => Path.Combine(_directory, "personal.db");
        public string BackupDirectory => Path.Combine(_directory, "backups");
        public string LogDirectory => Path.Combine(_directory, "logs");

        internal static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            try
            {
                using var connection = await fixture.Factory.OpenAsync();
                await PersonalDatabaseSchema.CreateInitialBusinessTablesBeforeConfigAsync(connection);
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE config(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)";
                await command.ExecuteNonQueryAsync();
                await PersonalDatabaseSchema.CreateInitialBusinessTablesAfterConfigAsync(connection);
                await PersonalDatabaseSchema.RunMigrationsAsync(connection);
                await PersonalDatabaseSchema.UpgradeEmptyDatabaseAsync(connection);
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        internal ServiceProvider BuildServices(IServiceCollection services)
        {
            var provider = services.BuildServiceProvider();
            _services.Add(provider);
            return provider;
        }

        internal PastSeasonPage PastSeason(IAnimeDataSource source, (double Width, double Height)? size = null)
        {
            var tracking = new TrackingService(Factory);
            var drag = new DragDropService(tracking, new PersonalFeatureStateStore(Factory), NullLogger<DragDropService>.Instance);
            var page = new PastSeasonPage(source, new CacheService(Factory), drag, tracking,
                Navigation, NullLogger<PastSeasonPage>.Instance);
            if (size is { } bounds)
            {
                page.Width = bounds.Width;
                page.Height = bounds.Height;
            }
            return page;
        }

        internal SeasonGuidePage SeasonGuide(Func<HttpMessageHandler> responses,
            double width = double.NaN, double height = double.NaN)
        {
            var services = new ServiceCollection().AddLogging().AddSingleton(Factory);
            services.AddMetadataService();
            services.AddHttpClient("AniMeidoMetadata").ConfigurePrimaryHttpMessageHandler(responses);
            var provider = BuildServices(services);
            return new SeasonGuidePage(provider.GetRequiredService<MetadataDataSource>(),
                provider.GetRequiredService<TrackingService>(), Navigation, NullLogger<SeasonGuidePage>.Instance)
                { Width = width, Height = height };
        }

        internal TodayPage Today(Source source, IAppNotificationService? notifications = null)
        {
            var action = new ActionCenterService(Factory);
            var reminders = new PlanReminderCoordinator(action, notifications ?? new RecordingPlanNotifications(), Navigation);
            _registrations.Add(reminders);
            return new(source, new TrackingService(Factory), new PersonalFeatureStateStore(Factory), action,
                reminders, new BrowseHistoryService(Factory), new ArchiveService(Factory), Navigation,
                new Playback(), NullLogger<TodayPage>.Instance);
        }

        internal RecommendationPage Recommendation(IAnimeDataSource source, RecommendationBrowseState state, ILogger<RecommendationPage>? logger = null)
        {
            var candidates = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
            RecommendationCache = new CacheService(Factory);
            var service = new RecommendationService(Factory, new TrackingService(Factory), new SavedTagService(Factory),
                new ArchiveService(Factory), new BrowseHistoryService(Factory), new ActionCenterService(Factory),
                RecommendationCache, candidates);
            _services.Add(service);
            Recommendations = service;
            _services.Add(candidates);
            return new(service, Navigation, state, logger ?? NullLogger<RecommendationPage>.Instance);
        }

        internal static LocalSearchService LocalSearch(TrackingService tracking, Source source)
            => new(tracking, source, NullLogger<LocalSearchService>.Instance);

        internal ManagementPage Mine(Source source)
        {
            var tracking = new TrackingService(Factory);
            var search = LocalSearch(tracking, source);
            return new(tracking, source, new SavedTagService(Factory), search, new ArchiveService(Factory), Navigation,
                NullLogger<ManagementPage>.Instance);
        }

        internal AnimeDetailPage Details(Source source, HttpClient? detailClient = null)
            => new(source, new TrackingService(Factory), new SavedTagService(Factory), new BrowseHistoryService(Factory),
                Navigation, new ArchiveService(Factory), [], CreateRatingSource(detailClient), NullLogger<AnimeDetailPage>.Instance);

        internal MetadataDataSource CreateRatingSource(HttpClient? detailClient = null)
        {
            var client = detailClient ?? new HttpClient(new RatingHandler()) { BaseAddress = new Uri("https://api.animeido.com:38443") };
            _registrations.Add(client);
            return new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(Factory));
        }

        internal ArchivePage Archives(Source source)
        {
            var archive = new ArchiveService(Factory);
            var remap = new PersonalIdRemapService(Factory, NullLogger<PersonalIdRemapService>.Instance);
            var desktop = new HeadlessScreenshots();
            var screenshots = desktop.CreateService(archive);
            ScreenshotShortcut = new(screenshots, archive, desktop, Navigation);
            _registrations.Add(ScreenshotShortcut);
            return new(archive, new ArchiveQueryService(archive), new ArchiveReviewExporter(archive), source,
                screenshots, ScreenshotShortcut, new NoWindow(), NullLogger<ArchivePage>.Instance,
                new PendingReviewService(Factory, remap), remap);
        }

        internal PluginManagementService PluginManager()
        {
            var paths = new PluginInstallationPaths(Path.Combine(_directory, "plugins"));
            var packages = new PluginPackageManager(paths, new PluginPackageVerifier(new Version(2, 1, 2)));
            return new PluginManagementService(packages, new IdlePluginHost());
        }

        internal AppSettingsPage AppSettings(
            DesktopSettingsStore store, ThemeService theme, InstalledAppContext? installed = null,
            IHttpClientFactory? http = null)
        {
            var context = installed ?? new InstalledAppContext(null);
            http ??= new OfflineUpdates();
            var updates = new InstalledUpdateService(http, context);
            var legacy = new UpdateService(http, "https://example.invalid/updates");
            var check = new AppUpdateCheckService(context, store, updates, legacy);
            var rollback = new RollbackDataStore(this);
            _services.Add(rollback);
            return new AppSettingsPage(check, PluginManager(), store, theme, updates, context, rollback);
        }

        internal DataManagementSettingsPage DataSettings()
        {
            var archive = new ArchiveService(Factory);
            var export = new ExportService(Factory);
            var backup = new BackupService(Factory, this);
            var bundle = new ArchiveBundleService(export, archive, backup, NullLogger<ArchiveBundleService>.Instance);
            return new(new CacheService(Factory), new PersonalDataTransferService(Factory, export, backup, bundle), this,
                new NoWindow(), NullLogger<DataManagementSettingsPage>.Instance, Factory);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var service in _services) await service.DisposeAsync();
            foreach (var registration in _registrations) registration.Dispose();
            await Factory.StopAsync();
            using (var connection = Factory.CreateConnection()) SqliteConnection.ClearPool(connection);
            await DesktopTestFiles.DeleteAsync(DatabasePath);
            Directory.Delete(_directory, recursive: true);
        }
    }

    internal sealed class Navigator : IPluginNavigator, IPlanReminderNavigation
    {
        internal object? Parameter { get; private set; }
        internal Type? Page { get; private set; }
        public void Navigate(Type pageType, object? parameter = null) { Page = pageType; Parameter = parameter; }
        public void OpenPlan(int animeId) { }
    }

    internal sealed class Source : IAnimeDataSource
    {
        internal int ScheduleCalls { get; private set; }
        internal int TagCalls { get; private set; }
        internal int DetailCalls { get; private set; }
        internal Func<int, CancellationToken, Task<Anime?>> Detail { get; set; } = (id, _) => Task.FromResult<Anime?>(Item(id));
        internal Func<int, CancellationToken, Task<List<CharacterRole>>> Characters { get; set; } = (_, _) => Task.FromResult(new List<CharacterRole>());
        internal Func<int, CancellationToken, Task<List<Anime>>> Schedule { get; set; } = (_, _) => Task.FromResult(new List<Anime>());
        internal Func<CancellationToken, Task<List<Anime>>> Seasonal { get; set; } = _ => Task.FromResult(new List<Anime>());
        internal Func<int, CancellationToken, Task<List<Tag>>> Tags { get; set; } = (_, _) => Task.FromResult(new List<Tag>());
        internal Func<int, string?, CancellationToken, Task<(List<Anime>, int)>> Search { get; init; } = (_, _, _) => Task.FromResult((new List<Anime>(), 0));
        internal Func<string, int, CancellationToken, Task<(List<Anime>, int, int)>> KeywordSearch { get; init; } = (_, offset, _) => Task.FromResult((new List<Anime>(), 0, offset));
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct) => Schedule(++ScheduleCalls, ct);
        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct) => Seasonal(ct);
        public Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct) { DetailCalls++; return Detail(animeID, ct); }
        public Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct) => Tags(++TagCalls, ct);
        public Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct) => Task.FromResult(new List<Studio>());
        public Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct) => Task.FromResult(new List<VoiceActor>());
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct) => Characters(animeID, ct);
        internal Func<int, CancellationToken, Task<List<PersonWork>>> Works { get; init; } = (_, _) => Task.FromResult(new List<PersonWork>());
        public Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct) => Works(personId, ct);
        public Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort, CancellationToken ct,
            string? airDateFrom = null, string? airDateTo = null) => Search(offset, airDateFrom, ct);
        public Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(string keyword, int offset,
            CancellationToken ct) => KeywordSearch(keyword, offset, ct);
    }

    internal sealed class Playback : IAnimePlaybackLauncher
    {
        public bool IsAvailable => false;
        public event EventHandler? AvailabilityChanged { add { } remove { } }
        public Task LaunchAsync(AnimePlaybackContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class IdlePluginHost : IPluginReloadHost
    {
        public event EventHandler? StatusChanged { add { } remove { } }
        public string StatusText => "未启动";
        public Task<bool> HasActivePluginUiAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    internal sealed class OfflineUpdates : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
            => throw new InvalidOperationException($"设置页测试不应发起网络请求：{name}");
    }

    private sealed class NoWindow : AniMeido.Contracts.Desktop.IWindowHandleProvider
    {
        public bool TryGetWindowHandle(out nint handle) { handle = 0; return false; }
    }

    internal sealed class RatingHandler(int bangumiVotes = 12000, int malVotes = 18000) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var result = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    dataVersion = "fixture-v1",
                    data = new
                    {
                        id = 1,
                        firstDate = "2020-01-01",
                        ratings = new[]
                        {
                            new { platform = "bangumi", score = 8.1, votes = bangumiVotes },
                            new { platform = "mal", score = 8.4, votes = malVotes },
                        },
                    },
                }),
            };
            result.Headers.Add("X-Data-Version", "fixture-v1");
            return Task.FromResult(result);
        }
    }
}
