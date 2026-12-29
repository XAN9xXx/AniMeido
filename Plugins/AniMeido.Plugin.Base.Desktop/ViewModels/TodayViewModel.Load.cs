using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

namespace AniMeido.Plugin.Base.ViewModels;

public partial class TodayViewModel
{
    /// <summary>整页加载被中断时，页面按原实例返回需要重试。</summary>
    public bool IsLoadInterrupted { get; private set; }

    // 整页加载与状态刷新共用版本。取消后仍要清理自己的占位，但不能发布新内容。
    private sealed class LoadAttempt(TodayViewModel page, int version, CancellationToken token)
    {
        internal int Version { get; } = version;
        internal CancellationToken Token { get; } = token;
        internal bool OwnsPage => Version == page._loadVersion;
        internal bool CanPublish => !Token.IsCancellationRequested && OwnsPage;
        internal Task Schedule { get; set; } = Task.CompletedTask;
        internal Task Browse { get; set; } = Task.CompletedTask;
    }

    private LoadAttempt BeginLoad(CancellationToken token)
    {
        var load = new LoadAttempt(this, Interlocked.Increment(ref _loadVersion), token);
        CancelPlanDetailsRequest();
        return load;
    }

    [RelayCommand]
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var load = BeginLoad(cancellationToken);
        IsLoadInterrupted = true;
        OnPropertyChanged(nameof(TodayLabel));
        _ = Theme.LoadAsync();
        IsLoading = true;
        ErrorMessage = null;
        _scheduleFailed = false;

        try
        {
            await LoadSectionsAsync(load);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (CatalogLoadFailure.IsDataFailure(ex))
        {
            if (!load.CanPublish) return;
            if (ex is not MetadataServiceException { IsRateLimited: true })
                _logger.LogError(ex, "今天页加载失败。");
            ErrorMessage = ex is MetadataServiceException { IsRateLimited: true }
                ? MetadataServiceException.RateLimitMessage : $"今天页加载失败：{ex.Message}";
            // 失败已经提示，由用户点刷新重试，返回页面时不自动重来。
            if (load.OwnsPage) IsLoadInterrupted = false;
        }
        finally
        {
            // 取消或换代只阻止发布，已经启动的请求仍由本次加载负责收尾。
            await Task.WhenAll(load.Schedule, load.Browse)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (load.OwnsPage)
            {
                if (BroadcastDays.FirstOrDefault()?.Pending == true) BroadcastDays = [];
                IsLoading = false;
            }
        }
    }

    private async Task LoadSectionsAsync(LoadAttempt load)
    {
        var trackingTask = _tracking.GetAllTrackingAsync();
        var schedule = _dataSource.GetCurrentBroadcastScheduleAsync(load.Token);
        load.Schedule = schedule;
        var tracking = await trackingTask;
        if (!load.CanPublish) return;

        var statuses = tracking.ToDictionary(row => row.AnimeId, row => row.Status);
        // 慢请求先排真实日期，既不报「0 部」也不挤走计划。
        if (!schedule.IsCompleted && !HasBroadcastDays && statuses.Values.Any(TodayBroadcastWeek.Includes))
            BroadcastDays = new(TodayBroadcastWeek.PendingDays(DateOnly.FromDateTime(DateTime.Today)));
        var blocked = statuses.Where(pair => pair.Value == AnimeTrackingStatus.Blocked)
            .Select(pair => pair.Key).ToHashSet();
        var plansTask = _actionCenter.GetPlansAsync(cancellationToken: load.Token);
        var remindersTask = PendingRemindersAsync(load.Token);
        load.Browse = LoadBrowseHistoryAsync(blocked, load);
        await Task.WhenAll(plansTask, remindersTask);
        if (!load.CanPublish) return;

        // 本地计划先显示，不等放送日程与作品详情。补建后沿用同一批日期、提醒和已有封面。
        var plans = await plansTask;
        var deck = CreatePlanDeck(statuses, await remindersTask);
        ApplyPlanEntries(deck.Build(plans, DesktopPresentationPreferences.ShowPlanReminders));
        PlansReady = true;

        var seasonal = await ReadScheduleAsync(schedule, blocked, load);
        if (!load.CanPublish) return;
        var broadcastDate = DateOnly.FromDateTime(DateTime.Today);
        AllBroadcasts = new(TodayBroadcastWeek.AiringOn(seasonal, broadcastDate));
        _seasonal = seasonal;
        ApplyPersonalStatuses(statuses, broadcastDate);

        await EnsureMissingPlansAsync(tracking, seasonal, load);
        plans = await _actionCenter.GetPlansAsync(cancellationToken: load.Token);
        if (!load.CanPublish) return;
        ApplyPlanEntries(deck.Build(plans, DesktopPresentationPreferences.ShowPlanReminders));
        await EnsurePlanDetailsAsync(load.Version, load.Token);
        if (!load.CanPublish) return;
        var playback = LoadPlaybackActivityAsync(new TodayActivity(statuses, plans), seasonal, load);
        await Task.WhenAll(load.Browse, playback);
        if (load.CanPublish) await FinishWithRemindersAsync(load);
    }

    private async Task<IReadOnlyList<Anime>> ReadScheduleAsync(
        Task<List<Anime>> schedule, IReadOnlySet<int> blocked, LoadAttempt load)
    {
        try
        {
            return (await schedule).WithoutBlocked(blocked).ToList();
        }
        catch (Exception ex) when (CatalogLoadFailure.IsDataFailure(ex))
        {
            if (!load.CanPublish) return [];
            if (ex is not MetadataServiceException { IsRateLimited: true })
                _logger.LogWarning(ex, "放送数据加载失败，继续显示本地计划。");
            _scheduleFailed = true;
            ErrorMessage = ex is MetadataServiceException { IsRateLimited: true }
                ? MetadataServiceException.RateLimitMessage : $"放送数据加载失败：{ex.Message}";
            return [];
        }
    }

    private async Task FinishWithRemindersAsync(LoadAttempt load)
    {
        try
        {
            await _reminders.ReconcileAsync(load.Token);
            if (!load.CanPublish) return;
            NotificationMessage = _reminders.NotificationsAvailable
                ? null : "系统通知不可用，补番计划只会显示在今天页。";
        }
        catch (InvalidOperationException ex)
        {
            if (!load.CanPublish) return;
            NotificationMessage = ex.Message;
        }
        if (load.OwnsPage) IsLoadInterrupted = false;
    }

    internal async Task ApplyThemeStatusAsync(TodayThemeItem item, AnimeTrackingStatus status, CancellationToken token)
    {
        if (await Theme.ApplyStatusAsync(item, status) && !token.IsCancellationRequested)
            await RefreshAfterStatusChangeAsync(token);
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

        var load = BeginLoad(cancellationToken);
        try
        {
            var trackingRows = await _tracking.GetAllTrackingAsync();
            // 刚标成补番的作品还没有计划记录，与整页加载一样先补建，再读取计划。
            await EnsureMissingPlansAsync(trackingRows, _seasonal, load);
            var plans = await _actionCenter.GetPlansAsync(cancellationToken: load.Token);
            var reminders = await PendingRemindersAsync(load.Token);
            if (!load.CanPublish)
                return;

            var statusById = trackingRows.ToDictionary(row => row.AnimeId, row => row.Status);
            var deck = CreatePlanDeck(statusById, reminders);
            ApplyPlanEntries(deck.Build(plans, DesktopPresentationPreferences.ShowPlanReminders));
            await EnsurePlanDetailsAsync(load.Version, load.Token);
            if (!load.CanPublish)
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
}
