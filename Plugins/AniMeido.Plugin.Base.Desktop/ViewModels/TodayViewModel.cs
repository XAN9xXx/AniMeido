using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

namespace AniMeido.Plugin.Base.ViewModels;

public partial class TodayViewModel : ObservableObject
{
    // 多个今天页实例可能先后发现同一条旧记录；补建前的检查和写入共用一个入口。
    private static readonly SemaphoreSlim MissingPlanGate = new(1, 1);
    private readonly IAnimeDataSource _dataSource;
    private readonly TrackingService _tracking;
    private readonly ActionCenterService _actionCenter;
    private readonly PlanReminderCoordinator _reminders;
    private readonly BrowseHistoryService _browseHistory;
    private readonly ILogger _logger;
    private int _loadVersion;
    private int _browseHistoryVersion;
    private IReadOnlyList<Anime> _seasonal = [];
    private HashSet<int> _personalIds = [];
    private bool _scheduleFailed;

    [ObservableProperty]
    private ObservableCollection<TodayBroadcastDay> _broadcastDays = [];

    [ObservableProperty]
    private string _broadcastMessage = "正在加载放送日程…";

    [ObservableProperty]
    private string _nextBroadcastText = "";

    public bool HasNoBroadcasts => PersonalBroadcasts.Count == 0;
    public bool HasBroadcasts => PersonalBroadcasts.Count > 0;
    public bool HasBroadcastDays => BroadcastDays.Count > 0;
    public bool HasNextBroadcast => NextBroadcastText.Length > 0;
    // 初始的空集合不是读取结果。两块各自就绪就显示，刷新时保留内容，不等放送日程。
    public bool PlansReady { get; private set => SetProperty(ref field, value); }
    public bool BrowseHistoryReady { get; private set => SetProperty(ref field, value); }
    public bool HasNoPlans => Plans.Count == 0;
    public bool ShowWatchSection => IsPlaybackAvailable || RecentActivity.Count > 0;
    public bool HasNoRecentActivity => RecentActivity.Count == 0;
    public bool HasUnstarted => ContinueWatching.Count > 0;
    public bool HasNoBrowsed => RecentBrowsed.Count == 0;
    public bool HasBrowsed => RecentBrowsed.Count > 0;
    public bool HasNotification => !string.IsNullOrWhiteSpace(NotificationMessage);
    public string PlanCountText => $"{Plans.Count} 部 · 按计划日期排列";
    public bool HasOverflowPlans => OverflowPlans.Count > 0;
    public string PlanStackHint => $"还有 {OverflowPlans.Count} 项";
    public bool HasMultipleOverflowPlans => OverflowPlans.Count > 1;
    public bool HasThirdStackCard => OverflowPlans.Count > 2;
    public string FirstStackTitle => OverflowPlans.ElementAtOrDefault(0)?.Title ?? "";
    public string SecondStackTitle => OverflowPlans.ElementAtOrDefault(1)?.Title ?? "";
    public string ThirdStackTitle => OverflowPlans.ElementAtOrDefault(2)?.Title ?? "";

    partial void OnPersonalBroadcastsChanged(ObservableCollection<TodayAnimeEntry> value)
    {
        OnPropertyChanged(nameof(HasNoBroadcasts));
        OnPropertyChanged(nameof(HasBroadcasts));
    }
    partial void OnBroadcastDaysChanged(ObservableCollection<TodayBroadcastDay> value) => OnPropertyChanged(nameof(HasBroadcastDays));
    partial void OnNextBroadcastTextChanged(string value) => OnPropertyChanged(nameof(HasNextBroadcast));
    partial void OnPlansChanged(ObservableCollection<TodayPlanEntry> value) => UpdatePlanSummary();

    /// <summary>计划数量与卡包后排；原地替换条目后也要调用。</summary>
    private void UpdatePlanSummary()
    {
        OnPropertyChanged(nameof(HasNoPlans));
        OnPropertyChanged(nameof(PlanCountText));
        OverflowPlans = new(Plans.Skip(TodayPlanDeckPresentation.FrontCardCount));
        OnPropertyChanged(nameof(HasOverflowPlans));
        OnPropertyChanged(nameof(HasMultipleOverflowPlans));
        OnPropertyChanged(nameof(PlanStackHint));
        OnPropertyChanged(nameof(HasThirdStackCard));
        OnPropertyChanged(nameof(FirstStackTitle));
        OnPropertyChanged(nameof(SecondStackTitle));
        OnPropertyChanged(nameof(ThirdStackTitle));
    }
    partial void OnRecentActivityChanged(ObservableCollection<TodayAnimeEntry> value)
    {
        OnPropertyChanged(nameof(HasNoRecentActivity));
        OnPropertyChanged(nameof(ShowWatchSection));
    }
    partial void OnContinueWatchingChanged(ObservableCollection<TodayAnimeEntry> value) => OnPropertyChanged(nameof(HasUnstarted));
    partial void OnRecentBrowsedChanged(ObservableCollection<TodayBrowseEntry> value)
    {
        OnPropertyChanged(nameof(HasNoBrowsed));
        OnPropertyChanged(nameof(HasBrowsed));
    }
    partial void OnNotificationMessageChanged(string? value) => OnPropertyChanged(nameof(HasNotification));

    [ObservableProperty]
    private ObservableCollection<TodayAnimeEntry> _personalBroadcasts = [];

    [ObservableProperty]
    private ObservableCollection<Anime> _allBroadcasts = [];

    [ObservableProperty]
    private ObservableCollection<TodayAnimeEntry> _continueWatching = [];

    [ObservableProperty]
    private ObservableCollection<TodayPlanEntry> _plans = [];

    [ObservableProperty]
    private ObservableCollection<TodayPlanEntry> _overflowPlans = [];

    [ObservableProperty]
    private ObservableCollection<TodayAnimeEntry> _recentActivity = [];

    [ObservableProperty]
    private ObservableCollection<TodayBrowseEntry> _recentBrowsed = [];

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWatchSection))]
    private bool _isPlaybackAvailable;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _notificationMessage;

    public TodayViewModel(
        IAnimeDataSource dataSource,
        TrackingService tracking,
        PersonalFeatureStateStore featureState,
        ActionCenterService actionCenter,
        PlanReminderCoordinator reminders,
        BrowseHistoryService browseHistory,
        ArchiveService archive,
        ILogger logger)
    {
        _dataSource = dataSource;
        _tracking = tracking;
        _actionCenter = actionCenter;
        _reminders = reminders;
        _browseHistory = browseHistory;
        _logger = logger;
        Theme = new TodayThemeViewModel(dataSource, tracking, featureState, browseHistory, archive, actionCenter, logger);
    }

    /// <summary>今日主题：单独加载，慢或失败都不影响今天页其他部分。</summary>
    public TodayThemeViewModel Theme { get; }

    public string TodayLabel => DateTime.Today.ToString(
        "M月d日 dddd",
        System.Globalization.CultureInfo.GetCultureInfo("zh-CN"));

    internal Task<IReadOnlyList<PlanReminder>> PendingRemindersAsync(CancellationToken token, int? animeId = null)
        => _actionCenter.GetRemindersAsync(animeId, PlanReminderState.Pending, token);

    // 用户已确认的计划和提醒一起完成；页面离开只取消随后的刷新。
    internal async Task UpdatePlanAsync(AnimePlan plan, AnimePlanPriority priority, DateOnly? target, int order)
    {
        await _actionCenter.UpsertPlanAsync(plan.AnimeId, plan.TitleSnapshot, priority, target, order);
        if (await _actionCenter.GetPlanAsync(plan.AnimeId) is { } updated)
            await _reminders.RescheduleAnimeAsync(updated);
    }

    public async Task RemoveBlockedEntriesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var blocked = await _tracking.GetBlockedAnimeIdsAsync();
        cancellationToken.ThrowIfCancellationRequested();
        if (blocked.Count == 0)
        {
            return;
        }

        AllBroadcasts = new ObservableCollection<Anime>(
            AllBroadcasts.WithoutBlocked(blocked));
        PersonalBroadcasts = new ObservableCollection<TodayAnimeEntry>(
            PersonalBroadcasts.Where(entry => !blocked.Contains(entry.Anime.ID)));
        ContinueWatching = new ObservableCollection<TodayAnimeEntry>(
            ContinueWatching.Where(
                entry => !blocked.Contains(entry.Anime.ID)));
        RecentActivity = new ObservableCollection<TodayAnimeEntry>(
            RecentActivity.Where(
                entry => !blocked.Contains(entry.Anime.ID)));
        RecentBrowsed = new ObservableCollection<TodayBrowseEntry>(
            RecentBrowsed.Where(
                entry => !blocked.Contains(entry.Anime.ID)));
        // 组标题挂在每组首项上，过滤后要重新分组，否则标题可能丢失或数量不对。
        ApplyPlanEntries(TodayPlanDeckPresentation.Regroup(
            Plans.Where(entry => !blocked.Contains(entry.Plan.AnimeId)),
            DateOnly.FromDateTime(DateTime.Today)));
        _seasonal = _seasonal.WithoutBlocked(blocked).ToList();
        _personalIds.ExceptWith(blocked);
        UpdateBroadcastSummary(DateOnly.FromDateTime(DateTime.Today));
    }

    [RelayCommand]
    public async Task ClearBrowseHistoryAsync(
        CancellationToken cancellationToken = default)
    {
        await _browseHistory.ClearAsync(cancellationToken);
        // 清空只作废旧浏览结果，不打断本次放送、计划和主题加载。
        Interlocked.Increment(ref _browseHistoryVersion);
        RecentBrowsed = [];
    }

    private async Task LoadBrowseHistoryAsync(
        IReadOnlySet<int> blockedIds,
        LoadAttempt load)
    {
        var browseHistoryVersion = _browseHistoryVersion;
        var records = await _browseHistory.GetHistoryAsync(
            8,
            load.Token);
        var visibleRecords = records
            .Where(record => !blockedIds.Contains(record.AnimeId))
            .ToList();
        var resolved = (await ResolveAnimeAsync(
                visibleRecords.Select(record => record.AnimeId).ToList(),
                new Dictionary<int, Anime>(),
                load.Version,
                load.Token))
            .ToDictionary(anime => anime.ID);
        var entries = new List<TodayBrowseEntry>();
        foreach (var record in visibleRecords)
        {
            var anime = resolved.GetValueOrDefault(record.AnimeId)
                ?? new Anime(
                record.AnimeId,
                record.Title ?? $"#{record.AnimeId}",
                null,
                [],
                null,
                null,
                string.Empty,
                0,
                0);
            entries.Add(new TodayBrowseEntry(
                anime,
                TodayActivity.FormatRelativeTime(record.LastViewed.ToLocalTime(), DateTime.Now)));
        }

        if (load.CanPublish
            && browseHistoryVersion == _browseHistoryVersion)
        {
            RecentBrowsed = new(entries);
            BrowseHistoryReady = true;
        }
    }

    private async Task LoadPlaybackActivityAsync(
        TodayActivity activity,
        IReadOnlyList<Anime> seasonal,
        LoadAttempt load)
    {
        var progress = await _actionCenter.GetProgressAsync(
            load.Token);
        var seasonalById = seasonal.ToDictionary(item => item.ID);
        var watchingIds = IsPlaybackAvailable ? activity.UnstartedIds(progress) : [];
        var watchingAnime = await ResolveAnimeAsync(
            watchingIds,
            seasonalById,
            load.Version,
            load.Token);
        var continueWatching = new ObservableCollection<TodayAnimeEntry>(
            watchingAnime.Select(anime => new TodayAnimeEntry(anime, "尚无播放记录") { CanPlay = true }));
        var recentProgress = activity.Recent(progress);
        var recentAnime = await ResolveAnimeAsync(
            recentProgress.Select(item => item.AnimeId).ToList(),
            seasonalById,
            load.Version,
            load.Token);
        var recentActivity = new ObservableCollection<TodayAnimeEntry>(
            recentProgress
                .Join(
                    recentAnime,
                    item => item.AnimeId,
                    anime => anime.ID,
                    (item, anime) => TodayActivity.PlaybackEntry(anime, item, IsPlaybackAvailable, DateTime.Now)));
        if (load.CanPublish)
        {
            ContinueWatching = continueWatching;
            RecentActivity = recentActivity;
        }
    }

    private async Task EnsureMissingPlansAsync(
        IReadOnlyList<(
            int AnimeId,
            AnimeTrackingStatus Status,
            string UpdatedAt)> tracking,
        IReadOnlyList<Anime> seasonal,
        LoadAttempt load)
    {
        // 补番状态可能在今日页首次加载后新增；每次加载都只检查尚无计划记录的作品。
        await MissingPlanGate.WaitAsync(load.Token);
        try
        {
            var currentPlans = await _actionCenter.GetPlansAsync(
                includeArchived: true,
                load.Token);
            var planIds = currentPlans.Select(item => item.AnimeId).ToHashSet();
            var rows = tracking.Where(row =>
                    row.Status == AnimeTrackingStatus.PlanToWatch
                    && !planIds.Contains(row.AnimeId))
                .ToList();
            var seasonalById = seasonal.ToDictionary(item => item.ID);
            var resolved = (await ResolveMissingPlanTitlesAsync(
                    rows.Select(row => row.AnimeId).ToList(),
                    seasonalById,
                    load.Version,
                    load.Token))
                .ToDictionary(anime => anime.ID);
            foreach (var row in rows)
            {
                await _actionCenter.UpsertPlanAsync(
                    row.AnimeId,
                    resolved.GetValueOrDefault(row.AnimeId)?.Title
                        ?? AnimeTitleFallback.Untitled,
                    AnimePlanPriority.Normal,
                    targetStartDate: null,
                    sortOrder: 0,
                    load.Token);
            }
        }
        finally
        {
            MissingPlanGate.Release();
        }
    }

    private async Task<IReadOnlyList<Anime>> ResolveAnimeAsync(
        IReadOnlyList<int> animeIds,
        IReadOnlyDictionary<int, Anime> seasonal,
        int loadVersion,
        CancellationToken cancellationToken)
    {
        var distinctIds = animeIds.Distinct().ToList();
        var result = new Anime?[distinctIds.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, distinctIds.Count),
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = 4,
            },
            async (index, token) =>
        {
            var animeId = distinctIds[index];
            if (seasonal.TryGetValue(animeId, out var anime))
            {
                result[index] = anime;
                return;
            }

            try
            {
                result[index] = await _dataSource.GetAnimeDetailAsync(
                    animeId,
                    token);
            }
            catch (Exception ex) when (CatalogLoadFailure.CanPresent(ex))
            {
                if (ex is OperationCanceledException
                    && token.IsCancellationRequested)
                {
                    throw;
                }

                if (!token.IsCancellationRequested && loadVersion == _loadVersion
                    && ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogWarning(ex, "今天页作品 {AnimeId} 的详情加载失败，沿用已有资料或占位。", animeId);
            }
        });

        return result.OfType<Anime>().ToList();
    }

    private TodayPlanDeckPresentation CreatePlanDeck(
        IReadOnlyDictionary<int, AnimeTrackingStatus> statusById, IEnumerable<PlanReminder> reminders)
    {
        var known = Plans.Where(entry => entry.Anime is not null)
            .ToDictionary(entry => entry.Plan.AnimeId, entry => entry.Anime!);
        return new(DateOnly.FromDateTime(DateTime.Today), statusById, known, reminders);
    }

    /// <summary>
    /// 更新补番计划列表。计划与顺序都没变时只替换内容有变化的条目（例如补上了封面），
    /// 不整体替换集合：整体替换会重建全部卡片，并让页面收起已展开的卡包。
    /// </summary>
    private void ApplyPlanEntries(IReadOnlyList<TodayPlanEntry> entries)
    {
        if (entries.Count != Plans.Count
            || !entries.Select(entry => entry.Plan.AnimeId)
                .SequenceEqual(Plans.Select(entry => entry.Plan.AnimeId)))
        {
            Plans = new(entries);
            return;
        }

        var changed = false;
        for (var index = 0; index < entries.Count; index++)
        {
            if (Equals(Plans[index], entries[index]))
                continue;

            Plans[index] = entries[index];
            changed = true;
        }

        if (changed)
            UpdatePlanSummary();
    }

    /// <summary>按标记重算今日放送里与你相关的作品和本周放送概况；内容没变时不替换列表。</summary>
    private void ApplyPersonalStatuses(IReadOnlyDictionary<int, AnimeTrackingStatus> statusById, DateOnly today)
    {
        var personalIds = statusById
            .Where(pair => TodayBroadcastWeek.Includes(pair.Value))
            .Select(pair => pair.Key)
            .ToHashSet();
        var weekdayText = TodayBroadcastDay.LabelFor(today);
        // 放送卡片只展示封面、标题、个人状态与放送星期；日历接口不提供简介。
        var broadcasts = AllBroadcasts
            .Where(item => personalIds.Contains(item.ID))
            .Select(item => new TodayAnimeEntry(item, weekdayText)
            {
                Badge = TrackingActionDescriptor.ActiveLabelFor(statusById[item.ID]) ?? string.Empty,
            })
            .ToList();
        if (!broadcasts.SequenceEqual(PersonalBroadcasts))
            PersonalBroadcasts = new ObservableCollection<TodayAnimeEntry>(broadcasts);
        _personalIds = personalIds;
        UpdateBroadcastSummary(today);
    }

    private void UpdateBroadcastSummary(DateOnly today)
    {
        var week = TodayBroadcastWeek.Create(today, _seasonal, _personalIds, PersonalBroadcasts.Count, _scheduleFailed);
        BroadcastDays = new(week.Days);
        BroadcastMessage = week.Message;
        NextBroadcastText = week.NextBroadcast;
    }
}
