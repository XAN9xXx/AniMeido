using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Contracts.Notifications;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;

namespace AniMeido.Tests;

internal sealed class TodayPageFixture<TSource> : IDisposable where TSource : IAnimeDataSource
{
    private readonly PlanReminderCoordinator _reminders;

    internal TodayPageFixture(
        SqliteConnectionFactory database,
        TSource source,
        ILogger? logger = null,
        IAppNotificationService? notifications = null)
    {
        Source = source;
        Tracking = new TrackingService(database);
        ActionCenter = new ActionCenterService(database);
        FeatureState = new PersonalFeatureStateStore(database);
        _reminders = new PlanReminderCoordinator(
            ActionCenter, notifications ?? new NoopNotifications(), new NoopNavigator());
        ViewModel = new TodayViewModel(
            source, Tracking, FeatureState, ActionCenter, _reminders,
            new BrowseHistoryService(database), new ArchiveService(database), logger ?? NullLogger.Instance);
    }

    internal TSource Source { get; }
    internal TrackingService Tracking { get; }
    internal PersonalFeatureStateStore FeatureState { get; }
    internal ActionCenterService ActionCenter { get; }
    internal TodayViewModel ViewModel { get; }

    internal async Task LoadAsync()
    {
        try
        {
            await ViewModel.LoadAsync();
            await ViewModel.Theme.PendingLoad;
        }
        finally
        {
            ViewModel.Theme.CancelLoad();
            await ViewModel.Theme.PendingLoad;
        }
    }

    public void Dispose()
    {
        ViewModel.SuspendPlanDetails();
        ViewModel.Theme.CancelLoad();
        _reminders.Dispose();
    }

    private sealed class NoopNotifications : IAppNotificationService
    {
        public bool IsSupported => true;
        public bool NotificationsEnabled => true;
        public Task ScheduleAsync(AppNotificationRequest request, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task CancelAsync(string group, string tag, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task CancelGroupAsync(string group, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task OpenNotificationSettingsAsync() => Task.CompletedTask;
        public IDisposable RegisterActivationHandler(
            string category, Func<AppNotificationActivation, CancellationToken, Task> handler)
            => new Registration();

        private sealed class Registration : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class NoopNavigator : IPlanReminderNavigation
    {
        public void OpenPlan(int animeId) { }
    }
}

// 只记录详情请求；独立加载的今日主题允许读取目录，但不提供额外候选。
internal sealed class TodayDetailSource(Func<int, Anime> item) : StrictAnimeDataSource
{
    internal List<Anime> Schedule { get; init; } = [];
    internal ConcurrentQueue<int> DetailRequests { get; } = new();
    internal Func<int, CancellationToken, Task<Anime?>>? Detail { get; set; }

    public override Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        DetailRequests.Enqueue(animeID);
        return Detail?.Invoke(animeID, ct) ?? Task.FromResult<Anime?>(item(animeID));
    }

    public override Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct)
        => Task.FromResult(Schedule);
    public override Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
        => Task.FromResult(new List<Anime>());
    public override Task<(List<Anime> Results, int Total)> SearchByTagAsync(
        string tag, int offset, string sort, CancellationToken ct, string? airDateFrom = null, string? airDateTo = null)
        => Task.FromResult((new List<Anime>(), 0));
    public override Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct)
        => Task.FromResult(new List<Studio>());
    public override Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct)
        => Task.FromResult(new List<Tag>());
}
