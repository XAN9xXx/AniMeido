using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Text.Json;

namespace AniMeido.Plugin.Base.ViewModels
{
    public enum CalendarSort
    {
        Score,
        AirDate,
        Title,
    }

    /// <summary>放送日历中的一部作品及其本地标记。</summary>
    /// <param name="isOther">不是已确认且有星期排期的 TV，归入“其他”一格的作品。</param>
    public sealed partial class CalendarEntry(Anime anime, bool isOther = false) : ObservableObject, ISeasonEntry
    {
        private readonly TimeProvider _timeProvider = TimeProvider.System;

        internal CalendarEntry(Anime anime, bool isOther, TimeProvider timeProvider) : this(anime, isOther)
        {
            _timeProvider = timeProvider;
        }

        public Anime Anime { get; private set; } = anime;

        public bool IsOther { get; private set; } = isOther;

        /// <summary>所在的格子：周一至周日为 1–7，“其他”为 <see cref="CalendarDay.OtherKey"/>。</summary>
        public int DayKey => IsOther ? CalendarDay.OtherKey : Anime.Weekday ?? 0;

        /// <summary>卡片右上角的标注：周更作品写星期，“其他”里的作品写形态。</summary>
        public string WeekdayText => IsOther
            ? GetFormatBadge(Anime.MediaFormat)
            : AnimeListPresentation.GetWeekdayName(Anime.Weekday);

        /// <summary>按天浏览时只有“其他”需要标形态；星期已由所在格子表明。</summary>
        public string? ShelfBadgeText => IsOther ? WeekdayText : null;

        /// <summary>已经上映或发售，才谈得上追番。没有日期的按未上映处理。</summary>
        public bool IsReleased =>
            Anime.AirDate is { } airDate
            && airDate <= DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

        /// <summary>有明确首播日期且晚于今天时显示“未开播”；缺日期不显示角标。</summary>
        public bool IsNotYetAired =>
            Anime.AirDate is { } airDate
            && airDate > DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

        /// <summary>未上映的“其他”作品只能关注，上映后才出现“追番”。</summary>
        public bool ShowWatchAction => !IsOther || IsReleased;

        [ObservableProperty]
        private AnimeTrackingStatus _status;

        [ObservableProperty]
        private bool _isSavingStatus;

        long ISeasonEntry.StatusWriteStamp { get; set; }

        public bool IsMine => Status is AnimeTrackingStatus.Watching
            or AnimeTrackingStatus.Following;

        /// <summary>补齐形态时保留同一条目及其标记写入，通知卡片更新分组与徽标。</summary>
        internal bool UpdateAnime(Anime value, bool isOther)
        {
            if (Anime == value && IsOther == isOther)
                return false;

            Anime = value;
            IsOther = isOther;
            OnPropertyChanged(nameof(Anime));
            OnPropertyChanged(nameof(IsOther));
            OnPropertyChanged(nameof(DayKey));
            OnPropertyChanged(nameof(WeekdayText));
            OnPropertyChanged(nameof(ShelfBadgeText));
            OnPropertyChanged(nameof(IsReleased));
            OnPropertyChanged(nameof(IsNotYetAired));
            OnPropertyChanged(nameof(ShowWatchAction));
            return true;
        }

        private static string GetFormatBadge(AnimeMediaFormat format) => format switch
        {
            AnimeMediaFormat.Movie => "剧场版",
            AnimeMediaFormat.Ova => "OVA",
            AnimeMediaFormat.Ona => "网络",
            AnimeMediaFormat.Television => "TV",
            _ => "其他",
        };
    }

    /// <summary>星期格上的一个小点：追番中或关注中。</summary>
    public sealed record CalendarDot(bool IsFollowing)
    {
        public bool IsWatching => !IsFollowing;
    }

    /// <summary>顶部八格之一：周一至周日的已确认 TV，以及其余作品的“其他”。</summary>
    public sealed partial class CalendarDay(
        int weekday,
        string label,
        bool isToday) : ObservableObject
    {
        /// <summary>“其他”一格的键，接在周日（7）之后。</summary>
        public const int OtherKey = 8;

        public int Weekday { get; } = weekday;

        public bool IsOther => Weekday == OtherKey;

        /// <summary>“其他”未选中时画虚线框；选中后改用与星期格相同的实线描边。</summary>
        public bool ShowOtherOutline => IsOther && !IsSelected;

        public string Label { get; } = label;

        public bool IsToday { get; } = isToday;

        [ObservableProperty]
        private string _countText = "";

        [ObservableProperty]
        private IReadOnlyList<CalendarDot> _dots = [];

        [ObservableProperty]
        private bool _isSelected;

        partial void OnIsSelectedChanged(bool value)
            => OnPropertyChanged(nameof(ShowOtherOutline));
    }

    public partial class CurrentSeasonViewModel : ObservableObject
    {
        /// <summary>标记写入中按钮的不透明度（与卡片上的快捷按钮一致）。</summary>
        public const double SavingActionOpacity = 0.55;

        private readonly IAnimeDataSource _animeDataSource;
        private readonly TrackingService _tracking;
        private readonly PersonalFeatureStateStore _featureState;
        private readonly ILogger _logger;
        private readonly TimeProvider _timeProvider;
        private readonly SeasonCalendar _calendar;
        private CalendarCatalogState _catalogState;
        private CancellationTokenSource? _othersCts;
        private bool _supplementaryLoadsSuspended;
        private int _supplementaryLoadGeneration;
        private bool _suppressRefresh;
        private int _discoverCapacity;
        private long _statusWriteCount;

        [ObservableProperty]
        private bool _isLoading;

        [ObservableProperty]
        private string? _errorMessage;

        [ObservableProperty]
        private bool _hasData;

        [ObservableProperty]
        private bool _isError;

        [ObservableProperty]
        private string _searchText = "";

        [ObservableProperty]
        private bool _showMineOnly;

        [ObservableProperty]
        private CalendarSort _sort = CalendarSort.Score;

        [ObservableProperty]
        private int _selectedWeekday;

        [ObservableProperty]
        private ObservableCollection<CalendarEntry> _visibleEntries = [];

        [ObservableProperty]
        private string _seasonSummary = "按放送表，上线时间以平台为准";

        [ObservableProperty]
        private string _totalCountText = "";

        [ObservableProperty]
        private string _mineCountText = "";

        [ObservableProperty]
        private string _listTitle = "";

        [ObservableProperty]
        private string _listCaption = "";

        [ObservableProperty]
        private string _emptyText = "";

        public CurrentSeasonViewModel(
            IAnimeDataSource dataSource,
            TrackingService tracking,
            PersonalFeatureStateStore featureState,
            ILogger logger)
            : this(dataSource, tracking, featureState, TimeProvider.System, logger)
        {
        }

        internal CurrentSeasonViewModel(
            IAnimeDataSource dataSource,
            TrackingService tracking,
            PersonalFeatureStateStore featureState,
            TimeProvider timeProvider,
            ILogger logger)
        {
            _animeDataSource = dataSource;
            _tracking = tracking;
            _featureState = featureState;
            _logger = logger;
            _timeProvider = timeProvider;
            _calendar = new SeasonCalendar(timeProvider);
            var today = AnimeListPresentation.ToBangumiWeekday(
                Today.DayOfWeek);
            _selectedWeekday = today;
            Days = new ObservableCollection<CalendarDay>(
                Enumerable.Range(1, 7)
                    .Select(weekday => new CalendarDay(
                        weekday,
                        AnimeListPresentation.GetWeekdayName(weekday),
                        weekday == today))
                    .Append(new CalendarDay(CalendarDay.OtherKey, "其他", isToday: false)));
        }

        public ObservableCollection<CalendarDay> Days { get; }

        private DateOnly Today => DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

        private (int Year, Season Season) CurrentSeason
        {
            get
            {
                var today = Today;
                return (today.Year, SeasonHelper.FromMonth(today.Month));
            }
        }

        /// <summary>搜索有内容或只看“我的”时，结果跨越多天，改用网格显示。</summary>
        public bool IsFiltering =>
            ShowMineOnly || !string.IsNullOrWhiteSpace(SearchText);

        public bool HasNoVisibleEntries => VisibleEntries.Count == 0;

        /// <summary>“其他”固定已标记优先、组内按上映日期排列，排序选项只在其余情况下生效。</summary>
        public bool IsSortApplicable =>
            IsFiltering || SelectedWeekday != CalendarDay.OtherKey;

        partial void OnSearchTextChanged(string value)
        {
            OnPropertyChanged(nameof(IsFiltering));
            OnPropertyChanged(nameof(IsSortApplicable));
            if (!_suppressRefresh)
                Refresh(rebuildList: true);
        }

        partial void OnShowMineOnlyChanged(bool value)
        {
            OnPropertyChanged(nameof(IsFiltering));
            OnPropertyChanged(nameof(IsSortApplicable));
            if (!_suppressRefresh)
                Refresh(rebuildList: true);
        }

        partial void OnSortChanged(CalendarSort value) => Refresh(rebuildList: true);

        partial void OnSelectedWeekdayChanged(int value)
            => OnPropertyChanged(nameof(IsSortApplicable));

        partial void OnVisibleEntriesChanged(ObservableCollection<CalendarEntry> value)
            => OnPropertyChanged(nameof(HasNoVisibleEntries));

        /// <summary>
        /// 切换到某一天。搜索或只看“我的”时点星期格，会清空搜索、回到全部，跳到那一天。
        /// </summary>
        public void SelectDay(int weekday)
        {
            _suppressRefresh = true;
            try
            {
                SelectedWeekday = weekday;
                SearchText = "";
                ShowMineOnly = false;
            }
            finally
            {
                _suppressRefresh = false;
            }

            Refresh(rebuildList: true);

            // “其他”加载失败时，点这一格就是重试。
            if (weekday == CalendarDay.OtherKey && _catalogState == CalendarCatalogState.Failed)
            {
                RetryOthersCommand.Execute(null);
            }
        }

        /// <summary>按剩余高度能完整放下的行数更新番剧时光机的条数。</summary>
        public void SetDiscoverCapacity(int capacity)
        {
            capacity = Math.Max(0, capacity);
            if (capacity == _discoverCapacity)
            {
                return;
            }

            _discoverCapacity = capacity;
            RefreshTimeMachine();
        }

        /// <summary>与详情页一致：已是该状态则取消，否则设为该状态。</summary>
        public Task ToggleStatusAsync(int animeId, AnimeTrackingStatus status)
            => ToggleEntryStatusAsync(_calendar.Entries.FirstOrDefault(item => item.Anime.ID == animeId), status);

        private async Task ToggleEntryStatusAsync(ISeasonEntry? entry, AnimeTrackingStatus status)
        {
            if (entry is null || entry.IsSavingStatus)
                return;

            var animeId = entry.Anime.ID;
            entry.IsSavingStatus = true;
            entry.StatusWriteStamp = ++_statusWriteCount;
            try
            {
                if (entry.Status == status)
                {
                    await _tracking.RemoveStatusAsync(animeId);
                    entry.Status = AnimeTrackingStatus.None;
                }
                else
                {
                    await _tracking.SetStatusAsync(animeId, status);
                    entry.Status = status;
                }

                if (entry is CalendarEntry)
                {
                    // “其他”的标记会改变优先顺序；其余普通视图仍保留既有列表位置。
                    Refresh(rebuildList: ShouldReorderOnStatusChange, keepUnchangedList: true);
                }
            }
            finally
            {
                entry.IsSavingStatus = false;
            }
        }

        /// <summary>
        /// 重新读取本地标记（例如拖放标记或从详情页返回后）。新屏蔽的作品会被移除。
        /// </summary>
        public async Task ReloadStatusesAsync()
        {
            if (!_calendar.HasSchedule)
            {
                return;
            }

            var supplementaryGeneration = _supplementaryLoadGeneration;
            var snapshot = BeginStatusRead();
            var statuses = await TryReadStatusesAsync();
            if (statuses is null
                || _supplementaryLoadsSuspended
                || supplementaryGeneration != _supplementaryLoadGeneration)
            {
                // 重新读取失败时保留屏幕上的既有状态，避免把所有标记误显示为“未设置”。
                return;
            }

            ApplyStatuses(statuses, snapshot);
            await EnsureDailyPickAsync(supplementaryGeneration);
        }

        /// <summary>在读取本地标记之前调用，用来判断读到的结果对哪些作品已经过时。</summary>
        internal SeasonStatusRead BeginStatusRead()
            => new(
                _statusWriteCount,
                _calendar.Entries.Concat<ISeasonEntry>(_timeMachineEntries)
                    .Where(entry => entry.IsSavingStatus)
                    .Select(entry => entry.Anime.ID)
                    .ToHashSet());

        private bool ShouldReorderOnStatusChange
            => ShowMineOnly || (!IsFiltering && SelectedWeekday == CalendarDay.OtherKey);

        /// <summary>把读到的标记合并进日历与时光机；新屏蔽的作品被移除，被解除屏蔽的重新出现。</summary>
        internal void ApplyStatuses(
            IReadOnlyDictionary<int, AnimeTrackingStatus> statuses,
            SeasonStatusRead snapshot)
        {
            ApplyTimeMachineStatuses(statuses, snapshot);

            var calendarChanged = _calendar.ApplyStatuses(statuses, snapshot);
            HasData = _calendar.Entries.Count > 0;
            // 例如“其他”合并进来时，当前这一天的列表没变，不重置滚动位置。
            Refresh(
                rebuildList: calendarChanged || ShouldReorderOnStatusChange,
                keepUnchangedList: true);
        }

        [RelayCommand]
        private void RetryLoad()
        {
            LoadSeasonalAnimeCommand.Execute(null);
        }

        [RelayCommand]
        private async Task ResumeMainLoadAsync()
        {
            var command = LoadSeasonalAnimeCommand;
            var generation = _supplementaryLoadGeneration;
            if (command.IsRunning)
            {
                if (!command.IsCancellationRequested || command.ExecutionTask is not { } interrupted)
                    return;

                try
                {
                    await interrupted;
                }
#pragma warning disable CA1031 // 原命令拥有失败；这里只等它退出，不重复报告或自动重试未知错误。
                catch (Exception)
                {
                    return;
                }
#pragma warning restore CA1031

                if (generation != _supplementaryLoadGeneration
                    || !ReferenceEquals(command.ExecutionTask, interrupted))
                {
                    return;
                }
            }

            if (!command.IsRunning && !HasData && !IsError)
                command.Execute(null);
        }

        [RelayCommand]
        private async Task LoadSeasonalAnimeAsync(CancellationToken ct = default)
        {
            // 首次加载和 F5 都会为新季度启动补充读取，不必先恢复上一轮的请求。
            _supplementaryLoadsSuspended = false;
            var supplementaryGeneration = _supplementaryLoadGeneration;
            IsLoading = true;
            IsError = false;
            ErrorMessage = null;
            HasData = false;
            CancelOthersLoad();
            _calendar.ClearSupplement();
            _catalogState = CalendarCatalogState.Pending;
            try
            {
                // 番剧时光机独立加载，失败或较慢都不影响放送日历本身。
                PendingTimeMachineLoad = LoadTimeMachineAsync();
                var scheduleTask = _animeDataSource
                    .GetCurrentBroadcastScheduleAsync(ct);
                var statuses = await TryReadStatusesAsync()
                    ?? new Dictionary<int, AnimeTrackingStatus>();
                var schedule = await scheduleTask;
                ct.ThrowIfCancellationRequested();

                // 已确认 TV 先显示在星期格，其余暂归“其他”；随后用季度目录补齐形态。
                _calendar.SetSchedule(schedule);
                _calendar.ApplyStatuses(statuses);
                HasData = _calendar.Entries.Count > 0;
                Refresh(rebuildList: true);
                PendingOthersLoad = LoadOthersAsync();
                await EnsureDailyPickAsync(supplementaryGeneration);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException
                or MetadataServiceException or TaskCanceledException
                or InvalidOperationException or JsonException)
            {
                if (ct.IsCancellationRequested)
                    return;

                if (ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogError(ex, "放送日历加载失败。");
                ErrorMessage = ex switch
                {
                    HttpRequestException => $"网络请求失败：{ex.Message}",
                    MetadataServiceException { IsRateLimited: true } => MetadataServiceException.RateLimitMessage,
                    MetadataServiceException => $"数据源请求失败：{ex.Message}",
                    TaskCanceledException => "网络请求超时，请检查网络后重试",
                    _ => $"数据解析失败：{ex.Message}",
                };
                IsError = true;
            }
            finally
            {
                IsLoading = false;
            }
        }

        /// <summary>“其他”这一次加载，测试用来等待它完成。</summary>
        internal Task PendingOthersLoad { get; private set; } = Task.CompletedTask;

        [RelayCommand]
        private Task RetryOthersAsync() => PendingOthersLoad = LoadOthersAsync();

        /// <summary>
        /// 按季查询补齐放送表的形态：只有已确认 TV 留在星期格，其余及目录补充作品归入“其他”。
        /// 与现有条目合并，保留标记与列表位置，不修改公共放送表或“今天”的数据。
        /// 离开页面时被取消，回到页面后由 <see cref="ResumeSupplementaryLoads"/> 重新开始。
        /// </summary>
        private async Task LoadOthersAsync()
        {
            var supplementaryGeneration = _supplementaryLoadGeneration;
            CancelOthersLoad();
            if (!_calendar.HasSchedule)
            {
                _catalogState = CalendarCatalogState.NoSchedule;
                Refresh(rebuildList: SelectedWeekday == CalendarDay.OtherKey, keepUnchangedList: true);
                return;
            }

            var cts = new CancellationTokenSource();
            _othersCts = cts;
            _catalogState = _calendar.HasSupplement ? CalendarCatalogState.Loaded : CalendarCatalogState.Pending;
            Refresh(rebuildList: false);
            try
            {
                var season = await TryLoadSeasonAnimeAsync(cts.Token);
                if (cts.IsCancellationRequested)
                    return;

                if (season is null)
                {
                    _catalogState = CalendarCatalogState.Failed;
                    return;
                }

                _calendar.Supplement(season);
                _catalogState = CalendarCatalogState.Loaded;
                // 读取标记失败时沿用页面上的标记，新出现的作品按未标记显示。
                var snapshot = BeginStatusRead();
                var statuses = await TryReadStatusesAsync()
                    ?? _calendar.Entries.ToDictionary(entry => entry.Anime.ID, entry => entry.Status);
                if (cts.IsCancellationRequested)
                {
                    // 已拿到作品，只差合并；回到页面时重新读取标记会把它们带上。
                    return;
                }

                ApplyStatuses(statuses, snapshot);
                await EnsureDailyPickAsync(supplementaryGeneration);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            finally
            {
                cts.Dispose();
                if (ReferenceEquals(_othersCts, cts))
                {
                    _othersCts = null;
                    Refresh(rebuildList: SelectedWeekday == CalendarDay.OtherKey, keepUnchangedList: true);
                }
            }
        }

        /// <summary>取消正在进行的“其他”查询；还没拿到结果的，回到页面时重新开始。</summary>
        private void CancelOthersLoad()
        {
            if (_othersCts is not { } cts)
                return;

            _othersCts = null;
            cts.Cancel();
        }

        /// <summary>“其他”正在加载或等待重新开始（还没有结果，也没有失败）。</summary>
        private bool IsOthersPending => _catalogState == CalendarCatalogState.Pending;

        /// <summary>
        /// 页面离开时调用：取消“其他”、番剧时光机和今日一抽详情的请求，
        /// 结果不再写回已离开的页面。主加载由页面自己取消。
        /// </summary>
        public void CancelSupplementaryLoads()
        {
            _supplementaryLoadsSuspended = true;
            _supplementaryLoadGeneration++;
            CancelOthersLoad();
            CancelTimeMachineLoad();
            CancelDailyPickDetails();
        }

        /// <summary>
        /// 页面回到前台时调用（例如从详情页返回，页面实例被复用）：
        /// 只重新开始被取消、还没有结果的请求；失败的不自动重试，等用户点重试。
        /// 正在进行的请求不重复发起。
        /// </summary>
        public void ResumeSupplementaryLoads()
        {
            _supplementaryLoadsSuspended = false;

            if (HasData && IsOthersPending && _othersCts is null)
                PendingOthersLoad = LoadOthersAsync();

            if (_timeMachineLoadedTarget is null
                && !IsTimeMachineFailed
                && _timeMachineCts is null)
            {
                PendingTimeMachineLoad = LoadTimeMachineAsync();
            }

            if (DailyPick is { } pick
                && !ReferenceEquals(_dailyPickDetailsFor, pick)
                && _dailyPickDetailCts is null)
            {
                LoadDailyPickDetailsCommand.Execute(pick);
            }
        }

        /// <summary>
        /// 按季查询本季全部作品，用于补齐放送形态和目录。失败时保留现有条目，未知形态仍归“其他”。
        /// </summary>
        private async Task<IReadOnlyList<Anime>?> TryLoadSeasonAnimeAsync(CancellationToken ct)
        {
            try
            {
                var (year, season) = CurrentSeason;
                return await _animeDataSource.GetAnimeBySeasonAsync(year, season, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException
                or MetadataServiceException
                or TaskCanceledException
                or InvalidOperationException
                or JsonException)
            {
                if (!ct.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogWarning(ex, "季度目录加载失败，保留放送列表。");
                return null;
            }
        }

        private async Task<IReadOnlyDictionary<int, AnimeTrackingStatus>?> TryReadStatusesAsync()
        {
            try
            {
                return (await _tracking.GetAllTrackingAsync())
                    .ToDictionary(row => row.AnimeId, row => row.Status);
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex)
            {
                // 初次加载可继续显示日程；后续刷新由调用方保留既有状态。
                _logger.LogWarning(ex, "日历追番标记读取失败，沿用已有标记或空状态。");
                return null;
            }
        }

        /// <param name="rebuildList">重建当前显示的列表（会回到开头）。</param>
        /// <param name="keepUnchangedList">重建出的列表与现有的完全相同时保留现有列表。</param>
        private void Refresh(bool rebuildList, bool keepUnchangedList = false)
        {
            var view = new CalendarProjection(_calendar, _catalogState, SelectedWeekday, SearchText, ShowMineOnly);
            TotalCountText = _calendar.Entries.Count.ToString(CultureInfo.InvariantCulture);
            MineCountText = view.MineCount.ToString(CultureInfo.InvariantCulture);
            var (year, season) = CurrentSeason;
            SeasonSummary =
                $"{year} 年{GetSeasonName(season)} · 共 {_calendar.Entries.Count} 部 · 上线时间以平台为准";

            foreach (var day in Days)
            {
                day.CountText = view.CountText(day.Weekday);
                var dots = view.Dots(day.Weekday);
                // 相同的点阵不要触发八格重新套模板。
                if (!day.Dots.SequenceEqual(dots)) day.Dots = dots;
                day.IsSelected = !IsFiltering && SelectedWeekday == day.Weekday;
            }

            ListTitle = view.Title;
            ListCaption = view.Caption;
            EmptyText = view.EmptyText;

            if (!rebuildList) return;
            var ordered = view.Ordered(Sort);
            if (!keepUnchangedList || !ordered.SequenceEqual(VisibleEntries))
                VisibleEntries = new ObservableCollection<CalendarEntry>(ordered);
        }

        private static string GetSeasonName(Season season) => season switch
        {
            Season.Winter => "冬季",
            Season.Spring => "春季",
            Season.Summer => "夏季",
            _ => "秋季",
        };
    }
}
