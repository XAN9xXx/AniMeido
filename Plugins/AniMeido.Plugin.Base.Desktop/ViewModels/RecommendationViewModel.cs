using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

namespace AniMeido.Plugin.Base.ViewModels;

public partial class RecommendationTagOption(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    private bool _isSelected;
}

public partial class RecommendationViewModel : ObservableObject
{
    private const int OnboardingTagBatchSize = 12;
    private static readonly IReadOnlyList<string> OnboardingTags = RecommendationTagCatalog.Tags;

    private readonly RecommendationService _recommendations;
    private readonly RecommendationBrowseState _browse;
    private readonly ILogger _logger;
    private readonly Dictionary<int, Task<RecommendationPreview>> _tagRequests = [];
    private int _selectionGeneration;
    private int _tagLoadGeneration;
    private int _preferenceGeneration;
    private int _loadGeneration;
    private int _loadMoreGeneration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private RecommendationItem? _selectedItem;

    [ObservableProperty]
    private string _previewMetadata = "";

    [ObservableProperty]
    private ObservableCollection<RecommendationTagPreference> _selectedTags = [];

    [ObservableProperty]
    private bool _isLoadingTags;

    [ObservableProperty]
    private string? _tagError;

    [ObservableProperty]
    private string _followLabel = "+ 关注";

    private readonly HashSet<int> _savingFollowingIds = [];
    public IReadOnlySet<int> SavingFollowingIds => _savingFollowingIds;

    private bool _isSavingPreference;
    private bool _isActionRunning;
    private readonly AsyncLocal<PersonalWriteOperation?> _personalWrite = new();
    public bool HasSelection => SelectedItem is not null;
    public RecommendationBrowseState BrowseState => _browse;
    public string TagSummary => $"标签 · 共 {SelectedTags.Count} 个 · 手动设置 {SelectedTags.Count(tag => tag.Adjustment is not null)} 个";

    partial void OnSelectedItemChanged(RecommendationItem? value)
    {
        _browse.SelectedAnimeId = value?.Anime.ID;
        _selectionGeneration++;
        PreviewMetadata = value?.Metadata ?? "";
        // 本季补位的正向理由是栏目名，不是可以配置的题材。
        SelectedTags = new(value?.Reasons.Where(reason => reason.Feature.Kind == RecommendationFeatureKind.Tag
                && (value.IsPersonalized || reason.IsReduction))
            .DistinctBy(reason => reason.Feature.Key)
            .Select(reason => new RecommendationTagPreference(reason.Feature,
                Profile.FirstOrDefault(profile => profile.Feature.Kind == RecommendationFeatureKind.Tag
                    && profile.Feature.Key == reason.Feature.Key)?.Adjustment)) ?? []);
        TagError = null;
        IsLoadingTags = false;
        FollowLabel = value is not null && _browse.TrackingLabels.TryGetValue(value.Anime.ID, out var label)
            ? label : "+ 关注";
        OnPropertyChanged(nameof(TagSummary));
    }

    /// <summary>
    /// 页面离开时调用：作废进行中的请求。旧请求收尾时代数已不符，不会复位加载状态，所以在这里复位；
    /// 被打断的是整页加载或刷新时记下来，页面回来后重新加载。
    /// </summary>
    public void Suspend()
    {
        var interrupted = IsBusy || IsRefreshing;
        _resumeNeedsReload |= interrupted;
        _selectionGeneration++;
        _loadGeneration++;
        _refreshGeneration++;
        _loadMoreGeneration++;
        _tagRequests.Clear();
        // 画像还没读出过时不能用初始的空画像覆盖已保存的画像；读出之后即使刷新被打断也要写回，
        // 返回后的快速恢复只从 _browse.Profile 取画像。
        if (_profileLoaded)
            _browse.Profile = Profile.ToArray();
        IsBusy = false;
        IsRefreshing = false;
        IsLoadingTags = false;
        IsLoadingMore = false;
    }

    /// <summary>离开前的整页加载或刷新是否被打断；读取后清除。</summary>
    public bool TakeResumeReload()
    {
        var needsReload = _resumeNeedsReload;
        _resumeNeedsReload = false;
        return needsReload;
    }

    public async Task LoadSelectedTagsAsync(CancellationToken cancellationToken = default)
    {
        var item = SelectedItem;
        if (item is null) return;
        var generation = _selectionGeneration;
        var tagGeneration = ++_tagLoadGeneration;
        bool IsCurrent() => generation == _selectionGeneration && tagGeneration == _tagLoadGeneration
            && !cancellationToken.IsCancellationRequested;
        IsLoadingTags = true;
        TagError = null;
        Task<RecommendationPreview>? request = null;
        try
        {
            var status = await _recommendations.GetTrackingStatusAsync(item.Anime.ID);
            if (!IsCurrent()) return;
            FollowLabel = status switch
            {
                null => "+ 关注",
                AnimeTrackingStatus.Following => "已关注",
                _ => "已有标记",
            };
            if (status is null) _browse.TrackingLabels.Remove(item.Anime.ID);
            else _browse.TrackingLabels[item.Anime.ID] = FollowLabel;
            if (!_tagRequests.TryGetValue(item.Anime.ID, out request))
            {
                request = _recommendations.GetPreviewAsync(item.Anime.ID, cancellationToken);
                _tagRequests[item.Anime.ID] = request;
            }
            var (tags, prequels) = await request;
            if (!IsCurrent()) return;
            PreviewMetadata = prequels.Count switch
            {
                0 => item.Metadata,
                1 => $"{item.Metadata} · 前作《{prequels[0]}》",
                _ => $"{item.Metadata} · 前作《{prequels[0]}》等 {prequels.Count} 部",
            };
            var preferenceGeneration = _preferenceGeneration;
            var preferences = await _recommendations.GetFeaturePreferencesAsync(cancellationToken);
            if (!IsCurrent()) return;
            // A completed save wins over a preference read started before that save.
            if (preferenceGeneration != _preferenceGeneration)
                preferences = await _recommendations.GetFeaturePreferencesAsync(cancellationToken);
            if (!IsCurrent()) return;
            var reasonKeys = item.Reasons.Select(reason => reason.Feature.Key).ToHashSet();
            SelectedTags = new(tags.OrderByDescending(tag => reasonKeys.Contains(tag.Key))
                .ThenBy(tag => tag.DisplayName, StringComparer.Ordinal)
                .Select(tag => new RecommendationTagPreference(tag,
                    preferences.FirstOrDefault(preference => preference.Kind == tag.Kind
                        && preference.Key == tag.Key)?.Adjustment)));
            OnPropertyChanged(nameof(TagSummary));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            if (IsCurrent())
            {
                _logger.LogWarning(ex, "Recommendation tag preview failed; retaining known tags.");
                TagError = $"标签加载失败，保留已知标签。{ex.Message}";
            }
        }
        finally
        {
            // Never retain a failed task, or let an old request remove a newer retry.
            if (request is { IsCompletedSuccessfully: false }
                && _tagRequests.TryGetValue(item.Anime.ID, out var cached)
                && ReferenceEquals(request, cached))
                _tagRequests.Remove(item.Anime.ID);
            if (IsCurrent()) IsLoadingTags = false;
        }
    }

    public async Task SaveTagAsync(RecommendationTagPreference tag,
        RecommendationAdjustment? adjustment, CancellationToken cancellationToken)
    {
        if (tag.IsSaving || _isSavingPreference) return;
        tag.IsSaving = true;
        try
        {
            await SetPreferenceAsync(tag.Feature, adjustment, cancellationToken);
            if (!cancellationToken.IsCancellationRequested) tag.Adjustment = adjustment;
        }
        finally
        {
            tag.IsSaving = false;
            OnPropertyChanged(nameof(TagSummary));
        }
    }

    public async Task ToggleFollowingAsync(RecommendationItem item, CancellationToken cancellationToken)
    {
        if (!_savingFollowingIds.Add(item.Anime.ID)) return;
        OnPropertyChanged(nameof(SavingFollowingIds));
        try
        {
            var (status, changed) = await CompletePersonalWriteAsync(token => _recommendations.ToggleFollowingAsync(item.Anime.ID, token), cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            var label = status switch
            {
                null => "+ 关注",
                AnimeTrackingStatus.Following => "已关注",
                _ => "已有标记",
            };
            if (status is null) _browse.TrackingLabels.Remove(item.Anime.ID);
            else _browse.TrackingLabels[item.Anime.ID] = label;
            if (SelectedItem?.Anime.ID == item.Anime.ID) FollowLabel = label;
            Message = status switch
            {
                null when changed => "已取消关注",
                AnimeTrackingStatus.Following when changed => "已关注",
                _ => "这部作品已有别的标记，没有改成关注。",
            };
        }
        finally
        {
            _savingFollowingIds.Remove(item.Anime.ID);
            OnPropertyChanged(nameof(SavingFollowingIds));
        }
    }

    public void Skip(RecommendationItem item)
    {
        _browse.SkippedIds.Add(item.Anime.ID);
        RemoveItem(item);
        Message = "已跳过，换一批后可能再出现。";
    }

    private void RemoveItem(RecommendationItem item)
    {
        var index = Items.IndexOf(item);
        var wasSelected = SelectedItem?.Anime.ID == item.Anime.ID;
        Items.Remove(item);
        if (wasSelected)
        {
            var next = RecommendationBrowseState.SelectAfterRemoval(Items, index);
            SelectedItem = Items.FirstOrDefault(candidate => candidate.Anime.ID == next);
        }
        OnPropertyChanged(nameof(HasItems));
    }

    private int _refreshGeneration;
    private int _onboardingTagOffset;
    private bool _resumeNeedsReload;
    private bool _profileLoaded;

    [ObservableProperty]
    private ObservableCollection<RecommendationItem> _items = [];

    [ObservableProperty]
    private ObservableCollection<RecommendationFeatureProfile> _profile = [];

    // 字段初始值只是空占位；被真实画像赋值过之后，离开页面时才写回浏览状态。
    partial void OnProfileChanged(ObservableCollection<RecommendationFeatureProfile> value) => _profileLoaded = true;

    [ObservableProperty]
    private ObservableCollection<RecommendationHiddenAnime> _hiddenAnime = [];

    [ObservableProperty]
    private ObservableCollection<RecommendationTagOption> _suggestedTags = [];

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private bool _isLoadingMore;

    [ObservableProperty]
    private bool _hasMoreRecommendations;

    [ObservableProperty]
    private string? _loadMoreError;

    [ObservableProperty]
    private bool _isPersonalized;

    [ObservableProperty]
    private string _snapshotText = "尚未生成推荐";

    private const string TastePrompt = "在作品详情里标记喜欢、无感或不喜欢，刷新后就能看到这些选择的影响。";

    [ObservableProperty]
    private string _tasteSummary = TastePrompt;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private string? _refreshNotice;

    [ObservableProperty]
    private bool _hasError;

    public RecommendationViewModel(
        RecommendationService recommendations,
        RecommendationBrowseState browse,
        ILogger logger)
    {
        _recommendations = recommendations;
        _browse = browse;
        _logger = logger;
        RefreshSuggestedTags();
    }

    public IReadOnlyList<string> SelectedOnboardingTags => SuggestedTags
        .Where(option => option.IsSelected)
        .Select(option => option.Name)
        .ToArray();

    public bool IsColdStart => Profile.Count == 0;

    public bool HasItems => Items.Count > 0;

    public bool HasHiddenAnime => HiddenAnime.Count > 0;

    public void ReportError(string message)
        => ShowError(message);

    public void ReportBusyAction()
    {
        Message = "正在处理上一项操作，请稍后重试。";
        HasError = false;
    }

    /// <summary>用操作开始时的访问令牌协调串行与错误；确认和保存共用该令牌。</summary>
    public async Task RunActionAsync(
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken,
        bool serialize = true)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        if (serialize && _isActionRunning)
        {
            ReportBusyAction();
            return;
        }

        if (serialize)
            _isActionRunning = true;
        var previousWrite = _personalWrite.Value;
        var write = new PersonalWriteOperation();
        _personalWrite.Value = write;
        try
        {
            await action(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !write.Failed)
        {
        }
#pragma warning disable CA1031 // 页面操作的最终错误边界；显示提示，不让事件异常终止应用。
        catch (Exception ex)
        {
            if (write.Failed || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Recommendation action failed.");
            }
            if (!cancellationToken.IsCancellationRequested)
            {
                ReportError(ex.Message);
            }
        }
#pragma warning restore CA1031
        finally
        {
            _personalWrite.Value = previousWrite;
            if (serialize)
                _isActionRunning = false;
        }
    }

    private async Task<T> CompletePersonalWriteAsync<T>(Func<CancellationToken, Task<T>> write, CancellationToken pageToken)
    {
        pageToken.ThrowIfCancellationRequested();
        // 点击确认后交给服务完成写入；原令牌继续管后续读取和展示。
        try { return await write(CancellationToken.None); }
        catch
        {
            if (_personalWrite.Value is { } operation) operation.Failed = true;
            throw;
        }
    }

    private Task CompletePersonalWriteAsync(Func<CancellationToken, Task> write, CancellationToken pageToken)
        => CompletePersonalWriteAsync(async token => { await write(token); return true; }, pageToken);

    private sealed class PersonalWriteOperation
    {
        internal bool Failed { get; set; }
    }

    public void RefreshSuggestedTags()
    {
        var selected = SuggestedTags
            .Where(option => option.IsSelected)
            .ToList();
        var selectedNames = selected
            .Select(option => option.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = Enumerable.Range(0, OnboardingTags.Count)
            .Select(index => OnboardingTags[
                (_onboardingTagOffset + index) % OnboardingTags.Count])
            .Where(tag => !selectedNames.Contains(tag))
            .Take(OnboardingTagBatchSize - selected.Count)
            .Select(tag => new RecommendationTagOption(tag));
        SuggestedTags = new(selected.Concat(candidates));
        _onboardingTagOffset = (
            _onboardingTagOffset + OnboardingTagBatchSize)
            % OnboardingTags.Count;
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var generation = Interlocked.Increment(ref _loadGeneration);
        Interlocked.Increment(ref _refreshGeneration);
        IsRefreshing = false;
        IsBusy = true;
        ClearMessage();
        try
        {
            if (_browse.Snapshot is { SchemaVersion: RecommendationSnapshot.CurrentSchemaVersion } saved)
            {
                saved = await _recommendations.FilterRatedItemsAsync(saved, cancellationToken);
                if (!IsCurrentLoad(generation, cancellationToken)) return;
                RestoreBrowse(saved);
                await LoadHiddenAsync(generation, cancellationToken);
                if (!IsCurrentLoad(generation, cancellationToken))
                    return;
                if (_browse.HasPendingPreferences) Message = "偏好已保存，刷新推荐后生效。";
                if (!RecommendationService.IsSnapshotFresh(saved, DateTimeOffset.UtcNow))
                {
                    // RefreshAsync republishes Profile on success; on failure the
                    // restored browse profile stays, because it is the only copy
                    // that carries this session's manual preference edits.
                    await RefreshAsync(cancellationToken);
                }
                return;
            }
            var validSnapshot = await _recommendations.GetCachedSnapshotAsync(
                allowExpired: false,
                cancellationToken);
            var snapshot = validSnapshot ?? await _recommendations
                .GetCachedSnapshotAsync(
                    allowExpired: true,
                    cancellationToken);
            if (!IsCurrentLoad(generation, cancellationToken))
            {
                return;
            }

            if (snapshot is not null)
            {
                ApplySnapshot(snapshot);
            }

            await LoadPersonalDataAsync(generation, cancellationToken);
            if (!IsCurrentLoad(generation, cancellationToken))
            {
                return;
            }

            if (validSnapshot is null)
            {
                await RefreshAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            if (generation == _loadGeneration)
            {
                // 本机记录暂时不可读时保留上次已经展示的内容，不把读取失败当作空推荐。
                if (!HasItems && !cancellationToken.IsCancellationRequested
                    && _browse.Snapshot is { SchemaVersion: RecommendationSnapshot.CurrentSchemaVersion } saved)
                    RestoreBrowse(saved);
                if (!cancellationToken.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogError(ex, "Recommendation load failed.");
                ShowError(ex is MetadataServiceException { IsRateLimited: true }
                    ? MetadataServiceException.RateLimitMessage : $"推荐加载失败：{ex.Message}");
            }
        }
        finally
        {
            if (generation == _loadGeneration)
            {
                IsBusy = false;
            }
        }
    }

    public async Task<bool> RefreshAsync(
        CancellationToken cancellationToken = default,
        bool preferNewBatch = false)
    {
        var generation = Interlocked.Increment(ref _refreshGeneration);
        Interlocked.Increment(ref _loadMoreGeneration);
        IsLoadingMore = false;
        LoadMoreError = null;
        var previousIds = Items.Select(item => item.Anime.ID).ToHashSet();
        // 刚保存选择时先按新偏好重排。把屏幕上的作品全部排除，可能连唯一的匹配也丢掉。
        preferNewBatch &= !_browse.HasPendingPreferences;
        IsRefreshing = true;
        ClearMessage();
        RefreshNotice = null;
        try
        {
            var result = await _recommendations.RefreshAsync(
                cancellationToken,
                preferNewBatch,
                preferNewBatch ? previousIds : null);
            if (generation != _refreshGeneration || cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            if (result is null)
            {
                RefreshNotice = "刷新时你的记录有变化，已保留上次结果。请再按 F5。";
                return false;
            }

            ApplySnapshot(result.Snapshot);
            var displayProfile = await WithInvalidPreferencesAsync(result.Profile, cancellationToken);
            if (generation != _refreshGeneration || cancellationToken.IsCancellationRequested) return false;
            Profile = new(displayProfile);
            _browse.Profile = Profile.ToArray();
            OnPropertyChanged(nameof(IsColdStart));
            var hasDifferentItems = result.Snapshot.Items
                .Select(item => item.Anime.ID)
                .Any(id => !previousIds.Contains(id));
            Message = result.Snapshot.Items.Count == 0 && result.Snapshot.HasMore
                ? "这一批还没找到合适的作品，可以在列表底部继续加载。"
                : preferNewBatch && previousIds.Count > 0
                ? hasDifferentItems
                    ? "已换一批。"
                    : "暂时没有更多不同的作品了。"
                : result.Snapshot.IsPersonalized
                ? "推荐已更新。"
                : "本轮没有找到合适的个性化推荐，先看看热门作品。";
            return true;
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            if (generation == _refreshGeneration && !cancellationToken.IsCancellationRequested)
            {
                if (ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogError(ex, "Recommendation refresh failed.");
                var failureMessage = Items.Count > 0
                    ? $"刷新失败，已保留上次结果：{ex.Message}"
                    : $"推荐生成失败：{ex.Message}";
                ShowError(ex is MetadataServiceException { IsRateLimited: true }
                    ? MetadataServiceException.RateLimitMessage : failureMessage);
            }
            return false;
        }
        finally
        {
            if (generation == _refreshGeneration)
            {
                IsRefreshing = false;
            }
        }
    }

    public async Task LoadMoreAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoadingMore || IsRefreshing || IsBusy || !HasMoreRecommendations
            || _browse.Snapshot is not { } snapshot) return;
        var generation = ++_loadMoreGeneration;
        IsLoadingMore = true;
        LoadMoreError = null;
        try
        {
            var removed = _browse.SkippedIds.Concat(_browse.RemovedIds).ToHashSet();
            var result = await _recommendations.LoadMoreAsync(snapshot, removed,
                cancellationToken);
            if (generation != _loadMoreGeneration || cancellationToken.IsCancellationRequested)
                return;
            _browse.Snapshot = result.Snapshot;
            var visible = _browse.VisibleItems;
            var visibleIds = visible.Select(item => item.Anime.ID).ToHashSet();
            foreach (var item in Items.Where(item => !visibleIds.Contains(item.Anime.ID)).ToArray()) RemoveItem(item);
            var existingIds = Items.Select(item => item.Anime.ID).ToHashSet();
            foreach (var item in visible)
                if (existingIds.Add(item.Anime.ID)) Items.Add(item);
            SelectedItem ??= Items.FirstOrDefault();
            HasMoreRecommendations = result.Snapshot.HasMore;
            OnPropertyChanged(nameof(HasItems));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            if (generation == _loadMoreGeneration)
            {
                if (!cancellationToken.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                    _logger.LogError(ex, "Loading more recommendations failed.");
                LoadMoreError = ex is MetadataServiceException { IsRateLimited: true }
                    ? MetadataServiceException.RateLimitMessage : $"加载更多失败：{ex.Message}";
            }
        }
        finally
        {
            if (generation == _loadMoreGeneration) IsLoadingMore = false;
        }
    }

    public async Task HideAsync(
        RecommendationItem item,
        CancellationToken cancellationToken = default)
    {
        var generation = _loadGeneration;
        await CompletePersonalWriteAsync(token => _recommendations.HideAnimeAsync(
            item.Anime.ID,
            item.Anime.Title,
            token), cancellationToken);
        _browse.RemovedIds.Add(item.Anime.ID);
        if (!IsCurrentLoad(generation, cancellationToken))
            return;
        RemoveItem(item);
        await LoadHiddenAsync(generation, cancellationToken);
        if (!IsCurrentLoad(generation, cancellationToken))
            return;
        OnPropertyChanged(nameof(HasItems));
        Message = "已从推荐中隐藏，可在“已隐藏”中恢复。";
    }

    public async Task MarkNotInterestedAsync(
        RecommendationItem item,
        CancellationToken cancellationToken = default)
    {
        await CompletePersonalWriteAsync(token => _recommendations.MarkNotInterestedAsync(
            item.Anime.ID,
            token), cancellationToken);
        _browse.RemovedIds.Add(item.Anime.ID);
        if (cancellationToken.IsCancellationRequested) return;
        RemoveItem(item);
        Message = "已标记为不感兴趣，不会再出现在推荐中。";
    }

    public async Task RestoreAsync(
        RecommendationHiddenAnime item,
        CancellationToken cancellationToken = default)
    {
        var generation = _loadGeneration;
        await CompletePersonalWriteAsync(token => _recommendations.RestoreAnimeAsync(
            item.AnimeId,
            token), cancellationToken);
        if (!IsCurrentLoad(generation, cancellationToken))
            return;

        HiddenAnime.Remove(item);
        OnPropertyChanged(nameof(HasHiddenAnime));
        Message = "已恢复。刷新后该作品可能重新出现。";
    }

    public async Task ClearHiddenAsync(
        CancellationToken cancellationToken = default)
    {
        var generation = _loadGeneration;
        await CompletePersonalWriteAsync(_recommendations.ClearHiddenAnimeAsync, cancellationToken);
        if (!IsCurrentLoad(generation, cancellationToken))
            return;

        HiddenAnime.Clear();
        OnPropertyChanged(nameof(HasHiddenAnime));
        Message = "已恢复全部隐藏作品。";
    }

    internal Task<PreferenceHabits> GetHabitsAsync(CancellationToken cancellationToken)
        => _recommendations.Preferences.GetHabitsAsync(cancellationToken);

    internal async Task SetHabitsAsync(PreferenceHabits habits, CancellationToken cancellationToken)
    {
        await CompletePersonalWriteAsync(token => _recommendations.Preferences.SetHabitsAsync(habits, token), cancellationToken);
        _browse.HasPendingPreferences = true;
        if (cancellationToken.IsCancellationRequested) return;
        Message = "看番习惯已保存，刷新推荐后生效。";
        HasError = false;
    }

    public async Task SetPreferenceAsync(
        RecommendationFeature feature,
        RecommendationAdjustment? adjustment,
        CancellationToken cancellationToken = default)
    {
        if (_isSavingPreference) return;
        _isSavingPreference = true;
        try
        {
            await CompletePersonalWriteAsync(token => _recommendations.SetFeaturePreferenceAsync(feature, adjustment, token), cancellationToken);
            _preferenceGeneration++;
            _browse.HasPendingPreferences = true;
            // Preserve the current evidence and ordering; only explicit preference state changes.
            var existing = Profile.FirstOrDefault(item => item.Feature.Kind == feature.Kind && item.Feature.Key == feature.Key);
            var updated = existing is null
                ? new RecommendationFeatureProfile(feature, 0, adjustment, [])
                : existing with { Adjustment = adjustment };
            var profile = Profile.ToList();
            if (adjustment is null && updated.Evidence.Count == 0 && !updated.IsSavedTag)
            {
                if (existing is not null) profile.Remove(existing);
            }
            else if (existing is not null) profile[profile.IndexOf(existing)] = updated;
            else profile.Add(updated);
            _browse.Profile = profile;
            if (cancellationToken.IsCancellationRequested) return;
            Profile = new(profile);
            OnPropertyChanged(nameof(IsColdStart));
            foreach (var tag in SelectedTags.Where(tag => tag.Feature.Kind == feature.Kind && tag.Feature.Key == feature.Key))
                tag.Adjustment = adjustment;
            OnPropertyChanged(nameof(TagSummary));
            Message = "偏好已保存，刷新推荐后生效。";
            HasError = false;
        }
        finally { _isSavingPreference = false; }
    }

    public async Task ApplyOnboardingTagsAsync(
        IEnumerable<string> displayNames,
        CancellationToken cancellationToken = default)
    {
        var tags = displayNames
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (tags.Length == 0)
        {
            return;
        }

        await CompletePersonalWriteAsync(async token =>
        {
            foreach (var tag in tags)
            {
                await _recommendations.SetFeaturePreferenceAsync(
                    new RecommendationFeature(RecommendationFeatureKind.Tag, RecommendationCandidateProvider.NormalizeTag(tag), tag),
                    RecommendationAdjustment.Like, token);
            }
        }, cancellationToken);

        if (!cancellationToken.IsCancellationRequested) await RefreshAsync(cancellationToken);
    }

    public async Task ClearPreferencesAsync(
        CancellationToken cancellationToken = default)
    {
        await CompletePersonalWriteAsync(_recommendations.ClearFeaturePreferencesAsync, cancellationToken);
        if (!cancellationToken.IsCancellationRequested) await RefreshAsync(cancellationToken);
    }

    private async Task LoadPersonalDataAsync(
        int generation,
        CancellationToken cancellationToken)
    {
        var hidden = await _recommendations.GetHiddenAnimeAsync(
            cancellationToken);
        if (!IsCurrentLoad(generation, cancellationToken))
        {
            return;
        }

        HiddenAnime = new(hidden);
        OnPropertyChanged(nameof(HasHiddenAnime));
        var recorded = _browse.Snapshot?.RoundProfile ?? _recommendations.LastProfile;
        if (recorded.Count > 0)
        {
            var profile = await WithInvalidPreferencesAsync(recorded, cancellationToken);
            if (!IsCurrentLoad(generation, cancellationToken))
                return;
            Profile = new(profile);
        }
        else
        {
            var preferences = await _recommendations
                .GetFeaturePreferencesAsync(cancellationToken);
            if (!IsCurrentLoad(generation, cancellationToken))
            {
                return;
            }

            Profile = new(preferences.Select(item =>
                new RecommendationFeatureProfile(
                    new RecommendationFeature(
                        item.Kind,
                        item.Key,
                        item.StateDisplayName),
                    0,
                    item.Adjustment,
                    [])));
        }

        _browse.Profile = Profile.ToArray();
        OnPropertyChanged(nameof(IsColdStart));
    }

    private async Task<IEnumerable<RecommendationFeatureProfile>> WithInvalidPreferencesAsync(
        IReadOnlyList<RecommendationFeatureProfile> profile, CancellationToken cancellationToken)
    {
        var invalid = (await _recommendations.GetFeaturePreferencesAsync(cancellationToken)).Where(p => p.Invalid);
        // 只追加到显示画像；传入推荐计算的画像仍排除失效偏好。
        return profile.OrderByDescending(p => p.EffectiveScore).Concat(invalid.Select(p =>
            new RecommendationFeatureProfile(new RecommendationFeature(p.Kind, p.Key, p.StateDisplayName),
                0, p.Adjustment, [])));
    }

    private bool IsCurrentLoad(
        int generation,
        CancellationToken cancellationToken)
        => generation == _loadGeneration
            && !cancellationToken.IsCancellationRequested;

    private async Task LoadHiddenAsync(int generation, CancellationToken cancellationToken)
    {
        var hidden = await _recommendations.GetHiddenAnimeAsync(cancellationToken);
        if (!IsCurrentLoad(generation, cancellationToken))
            return;

        HiddenAnime = new(hidden);
        OnPropertyChanged(nameof(HasHiddenAnime));
    }

    private void RestoreBrowse(RecommendationSnapshot saved)
    {
        _browse.Snapshot = saved;
        var selectedId = _browse.SelectedAnimeId;
        Profile = new(_browse.Profile);
        Items = new(_browse.VisibleItems);
        SelectedItem = Items.FirstOrDefault(item => item.Anime.ID == selectedId) ?? Items.FirstOrDefault();
        IsPersonalized = saved.IsPersonalized;
        HasMoreRecommendations = saved.HasMore;
        SnapshotText = $"{saved.GeneratedAt.ToLocalTime():M月d日 HH:mm} 更新";
        TasteSummary = DescribeTaste(saved.Overview);
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsColdStart));
    }

    private void ApplySnapshot(RecommendationSnapshot snapshot)
    {
        var selectedId = _browse.SelectedAnimeId;
        _tagRequests.Clear();
        _browse.StartRound(snapshot);
        HasMoreRecommendations = snapshot.HasMore;
        LoadMoreError = null;
        Items = new(snapshot.Items);
        SelectedItem = Items.FirstOrDefault(item => item.Anime.ID == selectedId) ?? Items.FirstOrDefault();
        IsPersonalized = snapshot.IsPersonalized;
        SnapshotText = $"{snapshot.GeneratedAt.ToLocalTime():M月d日 HH:mm} 更新";
        TasteSummary = DescribeTaste(snapshot.Overview);
        OnPropertyChanged(nameof(HasItems));
    }

    private static string DescribeTaste(RecommendationOverview? stats)
    {
        if (stats is null) return TastePrompt;
        var completed = stats.Completed == 0 ? "" :
            $"已看完 {stats.Completed} 部：喜欢 {stats.Liked} 部、无感 {stats.Neutral} 部、不喜欢 {stats.Disliked} 部、" +
            $"未表态 {stats.Completed - stats.Liked - stats.Neutral - stats.Disliked} 部。\n";
        var details = stats.Labels == 0 ? TastePrompt :
            $"{stats.Labels} 部已表态作品中，{stats.WithContent} 部有题材资料。" +
            (stats.UsesCombinations ? "本轮还会比较题材组合。" : "");
        return completed + details;
    }

    private void ClearMessage()
    {
        Message = null;
        HasError = false;
    }

    private void ShowError(string message)
    {
        Message = message;
        HasError = true;
    }

    private static bool IsExpectedFailure(Exception exception)
        => exception is InvalidOperationException
            or HttpRequestException
            or MetadataServiceException
            or OperationCanceledException
            or Microsoft.Data.Sqlite.SqliteException
            or System.Text.Json.JsonException;
}
