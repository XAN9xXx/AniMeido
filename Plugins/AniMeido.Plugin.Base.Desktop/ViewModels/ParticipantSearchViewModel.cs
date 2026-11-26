using System.Collections.ObjectModel;
using AniMeido.Contracts;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.ViewModels;

public sealed partial class ParticipantSearchViewModel(IAnimeDataSource source, ILogger logger) : ObservableObject
{
    private readonly MetadataDataSource? _metadata = PersonalAnimeDataSource.GetMetadataSource(source);
    private CancellationTokenSource? _pending;
    private SearchContext? _context;
    private int _offset;
    private bool _interrupted;
    private string _query = "";

    public ObservableCollection<ParticipantNameResult> Items { get; } = [];
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _canLoadMore;

    public Task SearchAsync(string query)
    {
        Clear();
        _query = query.Trim();
        return _query.Length == 0 ? Task.CompletedTask : ReadPageAsync();
    }

    public Task LoadMoreAsync() => CanLoadMore && !IsBusy ? ReadPageAsync() : Task.CompletedTask;
    internal Task ResumeAsync() => _interrupted ? ReadPageAsync() : Task.CompletedTask;

    internal void Cancel()
    {
        _interrupted = _pending is not null || _interrupted;
        var request = _pending;
        _pending = null;
        request?.Cancel();
        IsBusy = false;
    }

    internal void Clear()
    {
        Cancel();
        _interrupted = false;
        _offset = 0;
        _query = "";
        _context = null;
        Items.Clear();
        Status = "";
        CanLoadMore = false;
    }

    private async Task ReadPageAsync()
    {
        if (_metadata is null) { Status = "当前数据源不支持搜索人物或制作方。"; return; }
        using var request = new CancellationTokenSource();
        _pending = request;
        IsBusy = true;
        _interrupted = false;
        Status = "";
        try
        {
            var page = await _metadata.SearchParticipantsAsync(_query, _offset, _context, request.Token);
            if (_pending != request) return;
            foreach (var item in page.Items) Items.Add(item);
            _offset = page.NextOffset;
            _context = page.Context;
            CanLoadMore = _offset < page.Total;
            Status = page.Total == 0 ? "未找到匹配的人物或制作方" : $"共 {page.Total} 个结果";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (MetadataServiceException error)
        {
            if (_pending != request) return;
            logger.LogWarning(error, "Participant name search failed at offset {Offset}", _offset);
            if (error.Code == "search_context_changed") CanLoadMore = false;
            Status = error.Message;
        }
        finally
        {
            if (_pending == request) { _pending = null; IsBusy = false; }
        }
    }
}
