using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.ViewModels
{
    public record TagItem(string TagName, bool IsSelected, bool Invalid = false)
    {
        public string DisplayName => Invalid ? TagName + "（已失效）" : TagName;
    }

    /// <summary>右侧显示的内容：某个状态、跨状态搜索结果或收藏的标签。</summary>
    public enum MineView
    {
        Status,
        Search,
        Tags,
    }

    public readonly record struct StatusChangeResult(int Succeeded, int Failed);

    public partial class ManagementViewModel : ObservableObject
    {
        // 标签下只列前若干部，完整结果到标签页查看。
        private const int TagPreviewCount = 24;

        private readonly TrackingService _trackingService;
        private readonly IAnimeDataSource _animeDataSource;
        private readonly SavedTagService _savedTagService;
        private readonly LocalSearchService _searchService;
        private readonly ArchiveService _archiveService;
        private readonly ILogger _logger;
        // 作品详情跨状态、跨次加载复用：返回页面时内容不变，列表就不会重置滚动位置。
        private readonly ConcurrentDictionary<int, Anime> _animeCache = new();
        private Dictionary<int, (AnimeTrackingStatus Status, DateTimeOffset? MarkedAt)> _tracking = [];
        private IReadOnlyDictionary<int, double> _myRatings = new Dictionary<int, double>();
        private CancellationTokenSource? _viewCancellation;
        private int _viewVersion;
        private Task _activation = Task.CompletedTask;
        private bool _readingIndex;
        // 切换筛选只更换读取；开始新加载或离页才使旧写入的展示回写失效。
        private int _loadVersion;
        private Task _statusChangeTail = Task.CompletedTask;

        public ObservableCollection<TrackingStatusSection> StatusSections { get; }

        public IReadOnlyList<TrackingStatusSection> MainSections { get; }

        public IReadOnlyList<TrackingStatusSection> HiddenSections { get; }

        private readonly ExplicitSortCollection<MineEntry> _entries = [];

        /// <summary>当前列表（状态或搜索结果），原地同步以保留滚动位置。</summary>
        public ObservableCollection<MineEntry> Entries => _entries;

        public ObservableCollection<PastSeasonEntry> TagEntries { get; } = [];

        public ObservableCollection<TagItem> TagList { get; } = [];
        private HashSet<string> _invalidTagNames = new(StringComparer.OrdinalIgnoreCase);

        [ObservableProperty]
        private TrackingStatusSection _selectedSection;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsStatusOrSearchView))]
        [NotifyPropertyChangedFor(nameof(IsTagsView))]
        private MineView _view = MineView.Status;

        [ObservableProperty]
        private bool _isHiddenExpanded;

        [ObservableProperty]
        private MineSortKey _sortKey = MineSortKey.RecentlyMarked;

        [ObservableProperty]
        private string _query = "";

        [ObservableProperty]
        private bool _isLoading;

        // 两个分组都可能还有未完成的卡片。首批结果发布时必须区分分组，不能只比较忙闲。
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPendingCards))]
        private TrackingStatusSection? _pendingSection;

        public bool HasPendingCards => PendingSection is not null;

        [ObservableProperty]
        private bool _isError;

        [ObservableProperty]
        private string? _errorMessage;

        [ObservableProperty]
        private string _headerText = "";

        [ObservableProperty]
        private string _summaryText = "";

        [ObservableProperty]
        private bool _hasNoEntries;

        [ObservableProperty]
        private string _emptyText = "";

        [ObservableProperty]
        private int _tagCount;

        [ObservableProperty]
        private string? _selectedTag;

        [ObservableProperty]
        private bool _isTagLoading;

        [ObservableProperty]
        private string? _tagResultSummary;

        public bool IsStatusOrSearchView => View != MineView.Tags;

        public bool IsTagsView => View == MineView.Tags;

        public bool HasTags => TagList.Count > 0;

        public ManagementViewModel(
            TrackingService trackingService,
            IAnimeDataSource dataSource,
            SavedTagService savedTagService,
            LocalSearchService searchService,
            ArchiveService archiveService,
            ILogger logger)
        {
            _trackingService = trackingService;
            _animeDataSource = dataSource;
            _savedTagService = savedTagService;
            _searchService = searchService;
            _archiveService = archiveService;
            _logger = logger;
            StatusSections = new(TrackingStatusSection.CreateDefaults());
            MainSections = StatusSections.Where(section => !MineBrowse.IsHidden(section.Status)).ToList();
            HiddenSections = StatusSections.Where(section => MineBrowse.IsHidden(section.Status)).ToList();
            _selectedSection = StatusSections[0];
            _selectedSection.IsSelected = true;
            TagList.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTags));
        }

        /// <summary>
        /// 读取全部标记、个人评分与收藏的标签，再刷新当前内容（状态、搜索或标签）。
        /// 返回页面时也调用，因此只同步变化，不清空已显示的列表。
        /// </summary>
        public Task LoadAsync(CancellationToken cancellationToken = default)
            => _activation = LoadIndexAndViewAsync(cancellationToken);

        private async Task LoadIndexAndViewAsync(CancellationToken cancellationToken)
        {
            _loadVersion++;
            var version = BeginView(cancellationToken, out var token);
            _readingIndex = true;
            IsLoading = true;
            ClearError();
            try
            {
                var rows = await _trackingService.GetAllTrackingAsync();
                var ratings = await TryReadRatingsAsync(token);
                var tagStates = await _savedTagService.GetSavedTagStatesAsync();
                var tags = tagStates.Select(t => t.Name).ToList();
                if (!IsCurrent(version, token))
                    return;

                _tracking = rows.ToDictionary(
                    row => row.AnimeId,
                    row => (row.Status, MineBrowse.ParseMarkedAt(row.UpdatedAt)));
                _myRatings = ratings ?? _myRatings;
                _invalidTagNames = tagStates.Where(t => t.Invalid).Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                ApplyCounts();
                SyncTagList(tags);

                _readingIndex = false;
                await RefreshViewAsync(version, token);
            }
            catch (Exception ex) when (HandleLoadException(ex, version, token))
            {
            }
            finally
            {
                FinishRead(version);
            }
        }

        public async Task SelectSectionAsync(TrackingStatusSection section)
        {
            SelectSectionOnly(section);
            Query = "";
            View = MineView.Status;
            await RunViewAsync();
        }

        /// <summary>搜索词进入“待搜索”，由下一次 <see cref="LoadAsync"/> 执行（带搜索词打开页面时使用）。</summary>
        public void PrepareSearch(string query)
        {
            Query = query.Trim();
            View = Query.Length > 0 ? MineView.Search : MineView.Status;
            // 搜索跨所有状态，左侧不高亮任何状态；清空搜索时恢复原来的选中项。
            if (View == MineView.Search)
            {
                foreach (var section in StatusSections)
                    section.IsSelected = false;
            }
        }

        public async Task SearchAsync(string query)
        {
            PrepareSearch(query);
            await RunViewAsync();
        }

        public async Task ClearSearchAsync()
        {
            if (View != MineView.Search)
                return;

            Query = "";
            View = MineView.Status;
            SelectSectionOnly(SelectedSection);
            await RunViewAsync();
        }

        public async Task ShowTagsAsync()
        {
            Query = "";
            View = MineView.Tags;
            foreach (var section in StatusSections)
                section.IsSelected = false;
            await RunViewAsync();
        }

        public void SetSortKey(MineSortKey key)
        {
            if (SortKey == key)
                return;

            SortKey = key;
            if (View != MineView.Tags && !HasPendingCards)
                _entries.ApplyOrder(MineBrowse.Sort(Entries, key));
        }

        /// <summary>
        /// 把作品改到 <paramref name="target"/>（null 表示取消标记）。逐部写入，互不影响；
        /// 返回成功与失败的部数，列表与数量随即更新。
        /// </summary>
        public async Task<StatusChangeResult> ChangeStatusAsync(
            IReadOnlyList<MineEntry> entries,
            AnimeTrackingStatus? target)
        {
            var loadVersion = _loadVersion;
            var requested = entries.Where(entry => entry.CanOpen).ToArray();
            if (requested.Length == 0) return default;
            var previous = _statusChangeTail;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _statusChangeTail = completion.Task;
            try
            {
                await previous;
                return await ChangeStatusCoreAsync(requested, target, loadVersion);
            }
            finally
            {
                completion.TrySetResult();
            }
        }

        private async Task<StatusChangeResult> ChangeStatusCoreAsync(
            IReadOnlyList<MineEntry> entries,
            AnimeTrackingStatus? target,
            int loadVersion)
        {
            var succeeded = 0;
            var failed = 0;
            foreach (var entry in entries)
            {
                try
                {
                    if (target is { } status)
                    {
                        // 页面可能在排队期间重新加载，按已提交状态去重。
                        if (await _trackingService.GetStatusAsync(entry.Anime.ID) == status)
                            continue;

                        await _trackingService.SetStatusAsync(entry.Anime.ID, status);
                        if (loadVersion == _loadVersion)
                            _tracking[entry.Anime.ID] = (status, DateTimeOffset.UtcNow);
                    }
                    else
                    {
                        await _trackingService.RemoveStatusAsync(entry.Anime.ID);
                        if (loadVersion == _loadVersion)
                            _tracking.Remove(entry.Anime.ID);
                    }

                    succeeded++;
                }
                catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
                {
                    failed++;
                }
            }

            if (loadVersion == _loadVersion)
            {
                ApplyCounts();
                await RunViewAsync();
            }
            return new StatusChangeResult(succeeded, failed);
        }

        public async Task SelectTagAsync(string tagName)
        {
            if (SelectedTag == tagName)
                return;

            SelectedTag = tagName;
            for (var index = 0; index < TagList.Count; index++)
            {
                var item = TagList[index];
                if (item.IsSelected != (item.TagName == tagName))
                    TagList[index] = item with { IsSelected = item.TagName == tagName };
            }

            await RunViewAsync();
        }

        public async Task RemoveTagAsync(string tagName)
        {
            var loadVersion = _loadVersion;
            await _savedTagService.RemoveTagAsync(tagName);
            if (loadVersion != _loadVersion)
                return;

            var index = TagList.ToList().FindIndex(item => item.TagName == tagName);
            if (index >= 0)
                TagList.RemoveAt(index);

            TagCount = TagList.Count;
            if (SelectedTag == tagName)
            {
                SelectedTag = null;
                TagEntries.Clear();
                TagResultSummary = null;
            }

            if (View == MineView.Tags)
                await RunViewAsync();
        }

        public void CancelPendingLoads()
        {
            _loadVersion++;
            Interlocked.Increment(ref _viewVersion);
            _viewCancellation?.Cancel();
            _viewCancellation?.Dispose();
            _viewCancellation = null;
            FinishRead(_viewVersion);
            IsTagLoading = false;
        }

        private void FinishRead(int version)
        {
            if (version != _viewVersion) return;
            _readingIndex = false;
            if (HasPendingCards)
            {
                // 中途取消、切去搜索或读取失败时也要解除尚未填入资料的空位。
                for (var i = Entries.Count - 1; i >= 0; --i)
                    if (Entries[i].IsPending) Entries.RemoveAt(i);
                PendingSection = null;
            }
            IsLoading = false;
        }

        private void SelectSectionOnly(TrackingStatusSection section)
        {
            foreach (var item in StatusSections)
                item.IsSelected = ReferenceEquals(item, section);
            SelectedSection = section;
            if (MineBrowse.IsHidden(section.Status))
                IsHiddenExpanded = true;
        }

        private async Task RunViewAsync()
        {
            // 分组和搜索共用本地标记、评分与标签。它们还没读完时只更新选择，
            // 由本次加载按最后一次选择取卡片；开始取卡后再切换则仍取消旧请求。
            if (_readingIndex)
            {
                await _activation;
                return;
            }
            var version = BeginView(default, out var token);
            IsLoading = true;
            ClearError();
            try
            {
                await RefreshViewAsync(version, token);
            }
            catch (Exception ex) when (HandleLoadException(ex, version, token))
            {
            }
            finally
            {
                FinishRead(version);
            }
        }

        private async Task RefreshViewAsync(int version, CancellationToken token)
        {
            switch (View)
            {
                case MineView.Search:
                    await ShowSearchAsync(version, token);
                    break;
                case MineView.Tags:
                    await ShowTagAsync(version, token);
                    break;
                default:
                    await ShowSectionAsync(version, token);
                    break;
            }
        }

        private async Task ShowSectionAsync(int version, CancellationToken token)
        {
            var section = SelectedSection;
            var rows = _tracking
                .Where(pair => pair.Value.Status == section.Status)
                .Select(pair => (pair.Key, pair.Value.Status, pair.Value.MarkedAt))
                .ToList();
            var missing = rows.Select(row => row.Key).Where(id => !_animeCache.ContainsKey(id)).ToArray();
            MetadataDataSource? remote = null;
            if (missing.Length > 0 && _animeDataSource is PersonalAnimeDataSource personal)
            {
                var local = await personal.ReadLocalCardsAsync(missing, token);
                if (!IsCurrent(version, token)) return;
                foreach (var anime in local.Values) _animeCache[anime.ID] = anime;
                missing = missing.Where(id => id > 0 && !local.ContainsKey(id)).ToArray();
                remote = PersonalAnimeDataSource.GetMetadataSource(personal);
            }
            if (missing.Length > 0)
            {
                // 本地命中立即可用。完全没命中时先让快速请求完成，不闪一下空占位。
                if (missing.Length < rows.Count) PresentPartial();
                var load = remote != null && missing.Length > 1
                    ? LoadBatchesAsync(remote, missing, version, token, PresentPartial)
                    : EnsureDetailsAsync(missing, token, remote);
                if (missing.Length == rows.Count && !load.IsCompleted && SortKey == MineSortKey.RecentlyMarked)
                {
                    await Task.WhenAny(load, Task.Delay(100, token));
                    if (!load.IsCompleted) PresentPartial();
                }
                await load;
            }
            if (!IsCurrent(version, token))
                return;

            var sorted = MineBrowse.Sort(Build(rows), SortKey);
            if (HasPendingCards && SortKey != MineSortKey.RecentlyMarked)
                _entries.ApplyOrder(sorted);
            else
                SyncEntries(sorted);
            PendingSection = null;
            HeaderText = section.Label;
            EmptyText = rows.Count > 0 && Entries.Count == 0
                ? $"{rows.Count} 部作品的标记已保留，暂时无法显示作品资料。"
                : section.EmptyMessage;
            HasNoEntries = Entries.Count == 0;

            void PresentPartial()
            {
                // 只有标记时间不依赖远端资料。标题和评分未知时不猜顺序，也不挤动旧分组。
                if (!IsCurrent(version, token) || SortKey != MineSortKey.RecentlyMarked) return;
                if (Entries.Count > 0 && !rows.Any(row => _animeCache.ContainsKey(row.Key))) return;
                HeaderText = section.Label;
                HasNoEntries = false;
                var slots = MineBrowse.BuildEntries(rows, _animeCache, _myRatings,
                    DateOnly.FromDateTime(DateTime.Now), keepSlots: true);
                SyncEntries(MineBrowse.Sort(slots, SortKey));
                PendingSection = section;
            }
        }

        private async Task ShowSearchAsync(int version, CancellationToken token)
        {
            var query = Query;
            var results = await _searchService.SearchTrackedAsync(query, token);
            if (!IsCurrent(version, token))
                return;

            foreach (var result in results)
                _animeCache[result.Anime.ID] = result.Anime;
            var rows = results
                .Select(result => result.Anime.ID)
                .Where(_tracking.ContainsKey)
                .Select(id => (id, _tracking[id].Status, _tracking[id].MarkedAt))
                .ToList();

            SyncEntries(MineBrowse.Sort(Build(rows), SortKey));
            HeaderText = $"搜索“{query}”";
            EmptyText = "没有匹配的作品";
            HasNoEntries = Entries.Count == 0;
        }

        private async Task ShowTagAsync(int version, CancellationToken token)
        {
            HeaderText = "收藏的标签";
            if (SelectedTag is null && TagList.Count > 0)
            {
                SelectedTag = TagList[0].TagName;
                TagList[0] = TagList[0] with { IsSelected = true };
            }

            if (SelectedTag is not { } tag)
            {
                TagEntries.Clear();
                TagResultSummary = null;
                return;
            }

            IsTagLoading = true;
            try
            {
                if (_invalidTagNames.Contains(tag)) { TagEntries.Clear(); TagResultSummary = "已失效"; return; }
                var (results, total) = await _animeDataSource.SearchByTagAsync(tag, 0, "rank", token);
                if (!IsCurrent(version, token) || SelectedTag != tag)
                    return;

                var entries = results
                    .Select(anime => new PastSeasonEntry(
                        anime,
                        _tracking.TryGetValue(anime.ID, out var mark) ? mark.Status : AnimeTrackingStatus.None))
                    .Where(entry => entry.Status != AnimeTrackingStatus.Blocked)
                    .Take(TagPreviewCount)
                    .ToList();
                if (!CollectionSync.SyncInPlace(TagEntries, entries, entry => entry.Anime.ID))
                {
                    TagEntries.Clear();
                    foreach (var entry in entries)
                        TagEntries.Add(entry);
                }

                TagResultSummary = total > entries.Count
                    ? $"评分前 {entries.Count} 部，共 {total} 部"
                    : $"共 {entries.Count} 部";
            }
            finally
            {
                if (version == _viewVersion)
                    IsTagLoading = false;
            }
        }

        private IReadOnlyList<MineEntry> Build(
            IEnumerable<(int AnimeId, AnimeTrackingStatus Status, DateTimeOffset? MarkedAt)> rows)
            => MineBrowse.BuildEntries(
                rows,
                _animeCache,
                _myRatings,
                DateOnly.FromDateTime(DateTime.Now));

        private void SyncEntries(IReadOnlyList<MineEntry> target)
        {
            if (Entries.Count == 0)
            {
                _entries.ApplyOrder(target);
                return;
            }
            if (CollectionSync.SyncInPlace(Entries, target, entry => entry.Anime.ID))
                return;

            Entries.Clear();
            foreach (var entry in target)
                Entries.Add(entry);
        }

        private void ApplyCounts()
        {
            var counts = MineBrowse.CountByStatus(_tracking.Values.Select(value => value.Status));
            foreach (var section in StatusSections)
                section.Count = counts.GetValueOrDefault(section.Status);
            var shown = MainSections.Sum(section => section.Count);
            SummaryText = $"共 {shown} 部";
        }

        private void SyncTagList(IReadOnlyList<string> tags)
        {
            if (SelectedTag is { } selected && !tags.Contains(selected))
                SelectedTag = null;

            var wanted = tags.Select(tag => new TagItem(tag, tag == SelectedTag, _invalidTagNames.Contains(tag))).ToList();
            if (!CollectionSync.SyncInPlace(TagList, wanted, item => item.TagName))
            {
                TagList.Clear();
                foreach (var item in wanted)
                    TagList.Add(item);
            }

            TagCount = TagList.Count;
        }

        private async Task<IReadOnlyDictionary<int, double>?> TryReadRatingsAsync(CancellationToken token)
        {
            try
            {
                return await _archiveService.GetPersonalRatingsAsync(token);
            }
            catch (SqliteException ex)
            {
                if (!token.IsCancellationRequested)
                    _logger.LogWarning(ex, "Personal ratings could not be refreshed; keeping previously loaded ratings");
                return null;
            }
        }

        private async Task LoadBatchesAsync(MetadataDataSource remote, int[] ids, int version, CancellationToken token,
            Action presentPartial)
        {
            var read = 0;
            try
            {
                foreach (var batch in ids.Chunk(100))
                {
                    var cards = await remote.GetTrackedCardsAsync(batch, token);
                    if (!IsCurrent(version, token)) return;
                    foreach (var card in cards) _animeCache[card.ID] = card;
                    read += batch.Length;
                    if (read < ids.Length || cards.Count < batch.Length) presentPartial();
                    // 批量响应不跟随合并；只对漏项走原详情链路，保留个人记录 ID。
                    await EnsureDetailsAsync(batch, token);
                }
            }
            catch (MetadataServiceException ex) when (!token.IsCancellationRequested)
            {
                // 只给失败和未发出的批次找旧卡片，不恢复前面已确认缺失或停用的作品。
                var missing = ids[read..];
                var stale = await Task.Run(() => remote.ReadCachedCardsAsync(missing, token, allowExpired: true), token);
                if (!IsCurrent(version, token)) return;
                foreach (var card in stale) _animeCache[card.ID] = card;
                if (stale.Count < missing.Length) HandleLoadException(ex, version, token);
            }
        }

        /// <summary>补齐缺少的作品详情，已缓存的不再请求；单部失败时跳过该部。</summary>
        private async Task EnsureDetailsAsync(IEnumerable<int> ids, CancellationToken cancellationToken,
            MetadataDataSource? retainedCards = null)
        {
            var missing = ids.Where(id => !_animeCache.ContainsKey(id)).Distinct().ToList();
            if (missing.Count == 0)
                return;

            await Parallel.ForEachAsync(
                missing,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = 4,
                    CancellationToken = cancellationToken,
                },
                async (id, token) =>
                {
                    try
                    {
                        var anime = _animeDataSource is PersonalAnimeDataSource personal
                            ? await personal.GetAnimeDetailAsync(id, token, trackedCard: true)
                            : await _animeDataSource.GetAnimeDetailAsync(id, token);
                        if (anime is not null && !token.IsCancellationRequested)
                            _animeCache[id] = anime;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is HttpRequestException
                        or MetadataServiceException
                        or InvalidOperationException
                        or JsonException)
                    {
                        if (token.IsCancellationRequested) return;
                        // 分组只缺一部时沿用单部详情请求。仅请求失败才找旧批次，正常的空结果不回填。
                        if (retainedCards != null && ex is MetadataServiceException)
                        {
                            var old = await retainedCards.ReadCachedCardsAsync([id], token, allowExpired: true);
                            if (token.IsCancellationRequested) return;
                            if (old.Count != 0)
                            {
                                _animeCache[id] = old[0];
                                return;
                            }
                        }
                        _logger.LogWarning(ex, "Skipping unavailable tracked anime {AnimeId}", id);
                    }
                });
        }

        private int BeginView(CancellationToken outer, out CancellationToken token)
        {
            _viewCancellation?.Cancel();
            _viewCancellation?.Dispose();
            _viewCancellation = CancellationTokenSource.CreateLinkedTokenSource(outer);
            token = _viewCancellation.Token;
            return Interlocked.Increment(ref _viewVersion);
        }

        private bool IsCurrent(int version, CancellationToken token)
            => version == _viewVersion && !token.IsCancellationRequested;

        private bool HandleLoadException(
            Exception exception,
            int version,
            CancellationToken cancellationToken)
        {
            string errorMessage;
            switch (exception)
            {
                case OperationCanceledException
                    when cancellationToken.IsCancellationRequested:
                    return true;
                case TaskCanceledException:
                    errorMessage = "网络请求超时，请检查网络后重试";
                    break;
                case HttpRequestException:
                    errorMessage = $"网络请求失败：{exception.Message}";
                    break;
                case MetadataServiceException { IsRateLimited: true }:
                    errorMessage = MetadataServiceException.RateLimitMessage;
                    break;
                case MetadataServiceException:
                    errorMessage = $"数据源请求失败：{exception.Message}";
                    break;
                case SqliteException:
                    errorMessage = $"读取本地记录失败：{exception.Message}";
                    break;
                case InvalidOperationException:
                case JsonException:
                    errorMessage = $"数据解析失败：{exception.Message}";
                    break;
                default:
                    return false;
            }

            if (IsCurrent(version, cancellationToken))
            {
                if (exception is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogError(exception, "My anime view could not be loaded");
                ErrorMessage = errorMessage;
                IsError = true;
            }
            return true;
        }

        private void ClearError()
        {
            IsError = false;
            ErrorMessage = null;
        }
    }
}
