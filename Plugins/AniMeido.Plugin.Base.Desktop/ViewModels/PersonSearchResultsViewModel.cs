using System.Collections.ObjectModel;
using System.Text.Json;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.ViewModels;

public sealed partial class PersonSearchResultsViewModel(
    IAnimeDataSource dataSource,
    TrackingService tracking,
    ILogger logger) : ObservableObject
{
    private const int DetailBatchSize = 4;
    private readonly ILogger _logger = logger;
    private readonly PanelLoadState _load = new();
    private readonly PanelLoadState _albumLoad = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlbums))]
    private IReadOnlyList<ParticipantAlbum> _albums = [];
    public bool HasAlbums => Albums.Count > 0;
    [ObservableProperty]
    private bool _albumLoadFailed;
    private int? _personId;
    private bool _allCredits;
    private List<PersonWork>? _works;
    private int _processedCount;
    private HashSet<int> _blocked = [];

    public ObservableCollection<Anime> Results { get; } = [];

    internal IReadOnlyList<PersonWork> DesktopWorkSnapshots => _works ?? [];

    [ObservableProperty]
    private string _title = "";

    [ObservableProperty]
    private string _resultText = "";

    [ObservableProperty]
    private bool _isLoading;

    public Task LoadAsync(int personId, string personName, bool allCredits = false)
    {
        _load.Invalidate();
        _albumLoad.Invalidate();
        Albums = [];
        AlbumLoadFailed = false;
        _personId = personId;
        _works = null;
        _processedCount = 0;
        _blocked = [];
        Results.Clear();
        ResultText = "";
        _allCredits = allCredits;
        Title = allCredits ? $"参与作品：{personName}" : $"声优作品：{personName}";
        return Task.WhenAll(EnsureLoadedAsync(), LoadAlbumsAsync());
    }

    public void CancelLoad()
    {
        _load.CancelInflight();
        _albumLoad.CancelInflight();
        IsLoading = false;
    }

    public Task ResumeAsync()
        => Task.WhenAll(_load.IsLoading ? EnsureLoadedAsync() : ResumeCoreAsync(), LoadAlbumsAsync());

    internal async Task LoadAlbumsAsync()
    {
        if (!_allCredits || _personId is not { } id || PersonalAnimeDataSource.GetMetadataSource(dataSource) is not { } metadata)
            return;
        var task = _albumLoad.EnsureAsync(async (version, ct) =>
        {
            AlbumLoadFailed = false;
            var result = await metadata.GetParticipantAlbumsAsync(id, ct);
            if (_albumLoad.IsCurrent(version, ct)) Albums = result;
        }, default);
        var generation = _albumLoad.Generation;
        try { await task; }
        catch (OperationCanceledException) { }
        catch (MetadataServiceException ex) when (generation == _albumLoad.Generation)
        {
            _logger.LogWarning(ex, "Could not load album credits for participant {Id}", id);
            AlbumLoadFailed = true;
        }
        catch (MetadataServiceException) when (generation != _albumLoad.Generation) { }
    }

    private async Task ResumeCoreAsync()
    {
        var generation = _load.Generation;
        await RefreshBlockedOnlyAsync(generation);
        if (generation != _load.Generation || _personId is null || _load.IsLoaded)
            return;

        await EnsureLoadedAsync();
    }

    private async Task EnsureLoadedAsync()
    {
        var pending = _load.EnsureAsync(LoadCoreAsync, CancellationToken.None);
        var generation = _load.Generation;
        try
        {
            await pending;
        }
        catch (OperationCanceledException)
        {
        }
        catch (HttpRequestException ex)
        {
            if (generation == _load.Generation)
                ResultText = $"加载失败：{ex.Message}";
        }
        catch (MetadataServiceException ex)
        {
            if (generation == _load.Generation)
                ResultText = ex.IsRateLimited ? MetadataServiceException.RateLimitMessage : $"数据源请求失败：{ex.Message}";
        }
        catch (JsonException ex)
        {
            if (generation == _load.Generation)
                ResultText = $"数据解析失败：{ex.Message}";
        }
    }

    private async Task LoadCoreAsync(int generation, CancellationToken token)
    {
        if (_personId is not { } personId)
            return;

        IsLoading = _works is null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (_works is null)
            {
                var works = _allCredits && PersonalAnimeDataSource.GetMetadataSource(dataSource) is { } metadata
                    ? await metadata.GetParticipantCreditsAsync(personId, token)
                    : await dataSource.GetPersonWorksAsync(personId, token);
                if (!_load.IsCurrent(generation, token))
                    return;

                var visibleWorks = works
                    .Where(work => work.ID > 0)
                    .DistinctBy(work => work.ID)
                    .ToList();
                var blocked = await tracking.GetBlockedAnimeIdsAsync();
                if (!_load.IsCurrent(generation, token))
                    return;

                _works = visibleWorks;
                _blocked = blocked;
            }

            IsLoading = false;
            if (_allCredits)
            {
                // 关系接口已返回卡片所需资料。大型制作方无需再逐部请求详情。
                foreach (var work in _works.Skip(_processedCount))
                {
                    if (!_blocked.Contains(work.ID))
                        Results.Add(new Anime(work.ID, work.Title, null, [], work.AirDate, work.CoverURL,
                            "", work.AirDate?.Year ?? 0, work.AirDate?.Month ?? 0, Score: work.Score));
                }
                _processedCount = _works.Count;
            }
            ResultText = $"正在加载 {_processedCount}/{_works.Count} 部作品";
            while (_processedCount < _works.Count)
            {
                token.ThrowIfCancellationRequested();
                var batch = _works.GetRange(
                    _processedCount,
                    Math.Min(DetailBatchSize, _works.Count - _processedCount));
                var loaded = await Task.WhenAll(batch.Select(work => LoadWorkAsync(work, generation, token)));
                if (!_load.IsCurrent(generation, token))
                    return;

                foreach (var anime in loaded)
                {
                    if (anime is not null && !_blocked.Contains(anime.ID))
                        Results.Add(anime);
                }

                // 只推进已发布的整批，离页时尚未完成的批次会在返回后重试。
                _processedCount += batch.Count;
                ResultText = $"正在加载 {_processedCount}/{_works.Count} 部作品";
            }

            ResultText = Results.Count == 0
                ? "未找到相关作品"
                : Results.Count == _works.Count ? $"参与 {_works.Count} 部作品"
                : $"参与 {_works.Count} 部作品，显示 {Results.Count} 部";
        }
        catch (Exception ex) when (ex is HttpRequestException or MetadataServiceException or JsonException)
        {
            // 同一次加载可能有多个等待者；由实际查询任务报告，外层只保留原来的错误展示。
            if (_load.IsCurrent(generation, token) && ex is not MetadataServiceException { IsRateLimited: true })
                _logger.LogError(ex, "Person works load failed for {PersonId}.", personId);
            throw;
        }
        finally
        {
            if (_load.IsCurrent(generation, token))
                IsLoading = false;
        }
    }

    internal Task RefreshBlockedAsync() => RefreshBlockedOnlyAsync(_load.Generation);

    private async Task RefreshBlockedOnlyAsync(int generation)
    {
        try
        {
            var blocked = await tracking.GetBlockedAnimeIdsAsync();
            if (generation != _load.Generation)
                return;

            _blocked = blocked;
            for (var index = Results.Count - 1; index >= 0; index--)
            {
                if (blocked.Contains(Results[index].ID))
                    Results.RemoveAt(index);
            }

            ResultText = Results.Count == 0
                ? "未找到相关作品"
                : $"显示 {Results.Count} 部作品";
        }
#pragma warning disable CA1031 // 屏蔽刷新失败时保留已有结果，不打断页面。
        catch (Exception ex)
        {
            if (generation == _load.Generation)
                _logger.LogWarning(ex, "Blocked status refresh failed; keeping published person works.");
        }
#pragma warning restore CA1031
    }

    private async Task<Anime?> LoadWorkAsync(PersonWork work, int generation, CancellationToken token)
    {
        try
        {
            return await dataSource.GetAnimeDetailAsync(work.ID, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or MetadataServiceException or JsonException)
        {
            if (_load.IsCurrent(generation, token) && ex is not MetadataServiceException { IsRateLimited: true })
                _logger.LogWarning(ex, "Details unavailable for work {AnimeId}; using its person-list snapshot.", work.ID);
            return new Anime(
                work.ID,
                work.Title,
                null,
                [],
                null,
                work.CoverURL,
                work.Staff ?? string.Empty,
                0,
                0,
                null,
                null);
        }
    }
}
