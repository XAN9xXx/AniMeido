using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Contracts.Notifications;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

internal sealed class PersonalAnimeGatewayFixture : IAsyncDisposable
{
    private readonly MetadataSource _source = new();
    private readonly RecommendationCandidateProvider _candidates;
    private readonly RecommendationService _recommendations;

    public int MetadataCalls => _source.Calls;
    public TrackingService Tracking { get; }
    public ArchiveService Archive { get; }
    public ActionCenterService Action { get; }
    public BrowseHistoryService History { get; }
    public SavedTagService Saved { get; }
    public CacheService Cache { get; }
    public PlanReminderCoordinator Reminders { get; }
    public PersonalAnimeDataGateway Gateway { get; }

    public PersonalAnimeGatewayFixture(SqliteConnectionFactory factory,
        IAppNotificationService? notifications = null, ILogger<PersonalAnimeDataGateway>? logger = null)
    {
        notifications ??= new NoWriteNotifications();
        Tracking = new(factory);
        Archive = new(factory);
        Action = new(factory);
        History = new(factory);
        Saved = new(factory);
        Cache = new(factory);
        _candidates = new RecommendationCandidateProvider(_source, NullLogger<RecommendationCandidateProvider>.Instance);
        _recommendations = new RecommendationService(factory, Tracking, Saved, Archive, History, Action, Cache, _candidates);
        Reminders = new PlanReminderCoordinator(Action, notifications, new NoNavigation());
        Gateway = new PersonalAnimeDataGateway(factory, _source, Tracking, Action, Archive, Saved, History,
            _recommendations, Reminders, notifications, logger);
    }

    public async ValueTask DisposeAsync()
    {
        Reminders.Dispose();
        await _recommendations.DisposeAsync();
        await _candidates.DisposeAsync();
    }

    private sealed class MetadataSource : StrictAnimeDataSource
    {
        public int Calls { get; private set; }
        public override Task<Anime?> GetAnimeDetailAsync(int id, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<Anime?>(id == 17 ? new Anime(17, "Public Alpha", null, [], new DateOnly(2025, 1, 1), null, "公开简介", 2025, 1, Score: 7.5) : null);
        }
        public override Task<List<Tag>> GetTagsAsync(int id, CancellationToken ct) { Calls++; return Task.FromResult<List<Tag>>(id == 17 ? [new Tag("公开标签")] : []); }
        public override Task<List<Studio>> GetStudioAsync(int id, CancellationToken ct) { Calls++; return Task.FromResult<List<Studio>>(id == 17 ? [new Studio(1, "公开公司", null)] : []); }
        public override Task<List<VoiceActor>> GetCVsAsync(int id, CancellationToken ct) { Calls++; return Task.FromResult<List<VoiceActor>>(id == 17 ? [new VoiceActor(1, "公开声优", null)] : []); }
    }

    private sealed class NoWriteNotifications : IAppNotificationService, IDisposable
    {
        public bool IsSupported => false;
        public bool NotificationsEnabled => false;
        public IDisposable RegisterActivationHandler(string category, Func<AppNotificationActivation, CancellationToken, Task> handler) => this;
        public Task ScheduleAsync(AppNotificationRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Read invoked notification write");
        public Task CancelAsync(string group, string tag, CancellationToken ct = default) => throw new InvalidOperationException("Read invoked notification write");
        public Task CancelGroupAsync(string group, CancellationToken ct = default) => throw new InvalidOperationException("Read invoked notification write");
        public Task OpenNotificationSettingsAsync() => throw new InvalidOperationException("Read invoked settings");
        public void Dispose() { }
    }
    private sealed class NoNavigation : IPlanReminderNavigation
    {
        public void OpenPlan(int animeId) => throw new InvalidOperationException("Unexpected navigation");
    }
}
