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

    [RelayCommand]
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var loadVersion = Interlocked.Increment(ref _loadVersion);
        CancelPlanDetailsRequest();
        IsLoadInterrupted = true;
        OnPropertyChanged(nameof(TodayLabel));
        _ = Theme.LoadAsync();
        IsLoading = true;
        ErrorMessage = null;
        _scheduleFailed = false;
        Task<List<Anime>>? scheduleTask = null;
        Task? browseTask = null;
        try
        {
            var trackingTask = _tracking.GetAllTrackingAsync();
            scheduleTask = _dataSource.GetCurrentBroadcastScheduleAsync(
                cancellationToken);
            var trackingRows = await trackingTask;
            if (!IsCurrentLoad(loadVersion, cancellationToken))
                return;

            var statusById = trackingRows.ToDictionary(
                row => row.AnimeId,
                row => row.Status);
            // 本地标记已经能确定周历是否占位。慢请求先排真实日期，既不报「0 部」也不挤走计划。
            if (!scheduleTask.IsCompleted && !HasBroadcastDays && statusById.Values.Any(TodayBroadcastWeek.Includes))
                BroadcastDays = new(TodayBroadcastWeek.PendingDays(DateOnly.FromDateTime(DateTime.Today)));
            var blockedIds = statusById
                .Where(pair => pair.Value == AnimeTrackingStatus.Blocked)
                .Select(pair => pair.Key)
                .ToHashSet();
            var plansTask = _actionCenter.GetPlansAsync(
                cancellationToken: cancellationToken);
            var remindersTask = _actionCenter.GetRemindersAsync(
                state: PlanReminderState.Pending,
                cancellationToken: cancellationToken);
            browseTask = LoadBrowseHistoryAsync(
                blockedIds,
                loadVersion,
                cancellationToken);
            await Task.WhenAll(plansTask, remindersTask);
            if (!IsCurrentLoad(loadVersion, cancellationToken))
                return;

            var plans = await plansTask;
            var reminders = await remindersTask;
            // 本地计划先显示，不等放送日程与作品详情。补建后沿用同一批日期、提醒和已有封面。
            var deck = CreatePlanDeck(statusById, reminders);
            ApplyPlanEntries(deck.Build(plans, DesktopPresentationPreferences.ShowPlanReminders));
            PlansReady = true;

            IReadOnlyList<Anime> seasonal;
            try
            {
                seasonal = AnimeListPresentation.Filter(
                    await scheduleTask,
                    blockedIds);
            }
            catch (Exception ex) when (
                ex is HttpRequestException
                or MetadataServiceException
                or InvalidOperationException
                or System.Text.Json.JsonException)
            {
                if (!IsCurrentLoad(loadVersion, cancellationToken))
                    return;

                if (ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogWarning(ex, "放送数据加载失败，继续显示本地计划。");
                seasonal = [];
                _scheduleFailed = true;
                ErrorMessage = ex is MetadataServiceException { IsRateLimited: true }
                    ? MetadataServiceException.RateLimitMessage : $"放送数据加载失败：{ex.Message}";
            }

            if (!IsCurrentLoad(loadVersion, cancellationToken))
                return;

            var broadcastDate = DateOnly.FromDateTime(DateTime.Today);
            AllBroadcasts = new(TodayBroadcastWeek.AiringOn(seasonal, broadcastDate));
            _seasonal = seasonal;
            ApplyPersonalStatuses(statusById, broadcastDate);

            await EnsureMissingPlansAsync(
                trackingRows,
                seasonal,
                loadVersion,
                cancellationToken);
            // Re-read after legacy plan creation, then reuse the existing bounded detail resolver for covers.
            plans = await _actionCenter.GetPlansAsync(cancellationToken: cancellationToken);
            if (!IsCurrentLoad(loadVersion, cancellationToken))
                return;

            ApplyPlanEntries(deck.Build(plans, DesktopPresentationPreferences.ShowPlanReminders));
            await EnsurePlanDetailsAsync(loadVersion, cancellationToken);
            if (!IsCurrentLoad(loadVersion, cancellationToken)) return;
            var playbackTask = LoadPlaybackActivityAsync(
                new TodayActivity(statusById, plans), seasonal,
                loadVersion, cancellationToken);
            await Task.WhenAll(browseTask, playbackTask);
            if (!IsCurrentLoad(loadVersion, cancellationToken))
                return;

            try
            {
                await _reminders.ReconcileAsync(cancellationToken);
                if (!IsCurrentLoad(loadVersion, cancellationToken))
                    return;

                NotificationMessage = _reminders.NotificationsAvailable
                    ? null
                    : "系统通知不可用，补番计划只会显示在今天页。";
            }
            catch (InvalidOperationException ex)
            {
                if (!IsCurrentLoad(loadVersion, cancellationToken))
                    return;

                NotificationMessage = ex.Message;
            }

            MarkLoadFinished(loadVersion);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (
            ex is HttpRequestException
            or MetadataServiceException
            or InvalidOperationException
            or System.Text.Json.JsonException)
        {
            if (!IsCurrentLoad(loadVersion, cancellationToken))
                return;

            if (ex is not MetadataServiceException { IsRateLimited: true })
                _logger.LogError(ex, "今天页加载失败。");
            ErrorMessage = ex is MetadataServiceException { IsRateLimited: true }
                ? MetadataServiceException.RateLimitMessage : $"今天页加载失败：{ex.Message}";
            // 失败已经提示，由用户点刷新重试，返回页面时不自动重来。
            MarkLoadFinished(loadVersion);
        }
        finally
        {
            // 取消或换代只阻止发布，已经启动的请求仍由本次加载负责收尾。
            await Task.WhenAll(scheduleTask ?? Task.CompletedTask, browseTask ?? Task.CompletedTask)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);

            if (loadVersion == _loadVersion)
            {
                if (BroadcastDays.FirstOrDefault()?.Pending == true) BroadcastDays = [];
                IsLoading = false;
            }
        }
    }

    /// <summary>
    /// 最近一次整页加载没有走完（例如离开页面时被取消）。页面按原实例返回时据此重新加载。
    /// </summary>
    public bool IsLoadInterrupted { get; private set; }

    private void MarkLoadFinished(int loadVersion)
    {
        // 被新一次加载取代的旧加载不能替新加载报告完成。
        if (loadVersion == _loadVersion)
            IsLoadInterrupted = false;
    }

    /// <summary>
    /// 在今日主题里改了标记之后调用：只重读标记、计划与提醒，刷新补番计划、今日放送与“还没开始看”。
    /// 放送日程与封面沿用本次已加载的，不重跑今日主题、浏览记录、播放记录与提醒对账。
    /// 整页加载还没结束时改为整页重新加载。
    /// </summary>
    public async Task RefreshAfterStatusChangeAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading)
        {
            await LoadAsync(cancellationToken);
            return;
        }

        // 与整页加载共用版本：重叠的刷新以最后一次为准，先开始、后完成的一次不再写回。
        var loadVersion = Interlocked.Increment(ref _loadVersion);
        CancelPlanDetailsRequest();
        bool IsCurrent() => loadVersion == _loadVersion && !cancellationToken.IsCancellationRequested;
        try
        {
            var trackingRows = await _tracking.GetAllTrackingAsync();
            // 刚标成补番的作品还没有计划记录，与整页加载一样先补建，再读取计划。
            await EnsureMissingPlansAsync(trackingRows, _seasonal, loadVersion, cancellationToken);
            var plans = await _actionCenter.GetPlansAsync(cancellationToken: cancellationToken);
            var reminders = await _actionCenter.GetRemindersAsync(
                state: PlanReminderState.Pending,
                cancellationToken: cancellationToken);
            if (!IsCurrent())
                return;

            var statusById = trackingRows.ToDictionary(row => row.AnimeId, row => row.Status);
            var deck = CreatePlanDeck(statusById, reminders);
            ApplyPlanEntries(deck.Build(plans, DesktopPresentationPreferences.ShowPlanReminders));
            await EnsurePlanDetailsAsync(loadVersion, cancellationToken);
            if (!IsCurrent())
                return;
            ApplyPersonalStatuses(statusById, DateOnly.FromDateTime(DateTime.Today));
            var activity = new TodayActivity(statusById, plans);
            var unstarted = ContinueWatching.Where(entry => activity.CanRemainUnstarted(entry.Anime.ID)).ToList();
            if (unstarted.Count != ContinueWatching.Count)
                ContinueWatching = new ObservableCollection<TodayAnimeEntry>(unstarted);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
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
            AllBroadcasts.Where(anime => !blocked.Contains(anime.ID)));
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
        _seasonal = _seasonal.Where(anime => !blocked.Contains(anime.ID)).ToList();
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
        int loadVersion,
        CancellationToken cancellationToken)
    {
        var browseHistoryVersion = _browseHistoryVersion;
        var records = await _browseHistory.GetHistoryAsync(
            8,
            cancellationToken);
        var visibleRecords = records
            .Where(record => !blockedIds.Contains(record.AnimeId))
            .ToList();
        var resolved = (await ResolveAnimeAsync(
                visibleRecords.Select(record => record.AnimeId).ToList(),
                new Dictionary<int, Anime>(),
                loadVersion,
                cancellationToken))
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

        if (IsCurrentLoad(loadVersion, cancellationToken)
            && browseHistoryVersion == _browseHistoryVersion)
        {
            RecentBrowsed = new(entries);
            BrowseHistoryReady = true;
        }
    }

    private async Task LoadPlaybackActivityAsync(
        TodayActivity activity,
        IReadOnlyList<Anime> seasonal,
        int loadVersion,
        CancellationToken cancellationToken)
    {
        var progress = await _actionCenter.GetProgressAsync(
            cancellationToken);
        var seasonalById = seasonal.ToDictionary(item => item.ID);
        var watchingIds = IsPlaybackAvailable ? activity.UnstartedIds(progress) : [];
        var watchingAnime = await ResolveAnimeAsync(
            watchingIds,
            seasonalById,
            loadVersion,
            cancellationToken);
        var continueWatching = new ObservableCollection<TodayAnimeEntry>(
            watchingAnime.Select(anime => new TodayAnimeEntry(anime, "尚无播放记录") { CanPlay = true }));
        var recentProgress = activity.Recent(progress);
        var recentAnime = await ResolveAnimeAsync(
            recentProgress.Select(item => item.AnimeId).ToList(),
            seasonalById,
            loadVersion,
            cancellationToken);
        var recentActivity = new ObservableCollection<TodayAnimeEntry>(
            recentProgress
                .Join(
                    recentAnime,
                    item => item.AnimeId,
                    anime => anime.ID,
                    (item, anime) => TodayActivity.PlaybackEntry(anime, item, IsPlaybackAvailable, DateTime.Now)));
        if (IsCurrentLoad(loadVersion, cancellationToken))
        {
            ContinueWatching = continueWatching;
            RecentActivity = recentActivity;
        }
    }

    private bool IsCurrentLoad(
        int loadVersion,
        CancellationToken cancellationToken)
        => !cancellationToken.IsCancellationRequested
            && loadVersion == _loadVersion;

    private async Task EnsureMissingPlansAsync(
        IReadOnlyList<(
            int AnimeId,
            AnimeTrackingStatus Status,
            string UpdatedAt)> tracking,
        IReadOnlyList<Anime> seasonal,
        int loadVersion,
        CancellationToken cancellationToken)
    {
        // 补番状态可能在今日页首次加载后新增；每次加载都只检查尚无计划记录的作品。
        await MissingPlanGate.WaitAsync(cancellationToken);
        try
        {
            var currentPlans = await _actionCenter.GetPlansAsync(
                includeArchived: true,
                cancellationToken);
            var planIds = currentPlans.Select(item => item.AnimeId).ToHashSet();
            var rows = tracking.Where(row =>
                    row.Status == AnimeTrackingStatus.PlanToWatch
                    && !planIds.Contains(row.AnimeId))
                .ToList();
            var seasonalById = seasonal.ToDictionary(item => item.ID);
            var resolved = (await ResolveMissingPlanTitlesAsync(
                    rows.Select(row => row.AnimeId).ToList(),
                    seasonalById,
                    loadVersion,
                    cancellationToken))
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
                    cancellationToken);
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
            catch (Exception ex) when (
                ex is HttpRequestException
                or MetadataServiceException
                or InvalidOperationException
                or System.Text.Json.JsonException
                or TaskCanceledException)
            {
                if (ex is OperationCanceledException
                    && token.IsCancellationRequested)
                {
                    throw;
                }

                if (IsCurrentLoad(loadVersion, token) && ex is not MetadataServiceException { IsRateLimited: true })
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
