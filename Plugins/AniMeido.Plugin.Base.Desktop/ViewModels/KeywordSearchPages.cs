using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Plugin.Base.ViewModels;

// 读取与接纳分开：只有页面确认搜索仍是当前这一轮后，才能推进游标或丢弃旧结果。
internal sealed class KeywordSearchPages(IAnimeDataSource source)
{
    internal readonly record struct Page(KeywordSearchPage Batch, bool Append);

    private const int DisplayStep = 20;
    private readonly Dictionary<int, string> _matchedNames = [];
    private KeywordSearchCursor _cursor;

    public bool SupportsPresentationRequests => source is IKeywordSearchSource;
    public IReadOnlyList<Anime> Items { get; private set; } = [];
    public int VisibleLimit { get; private set; } = DisplayStep;
    public int Total => _cursor.Total;
    public bool HasNextPage => _cursor.NextOffset < _cursor.Total;
    public bool IsComplete => _cursor.Complete;
    public DateTimeOffset? OfflineAt => _cursor.OfflineAt;

    public string? MatchedName(int id) => _matchedNames.GetValueOrDefault(id);

    public void ShowMore() => VisibleLimit += DisplayStep;

    public void Reset(bool preservePosition = false)
    {
        _cursor = default;
        Items = [];
        _matchedNames.Clear();
        if (!preservePosition) VisibleLimit = DisplayStep;
    }

    public async Task<Page> ReadAsync(string query, AnimeMediaFormat? format, bool includeLowVotes,
        CancellationToken ct, bool append = false, bool complete = false)
    {
        var previous = append ? _cursor : default;
        if (source is not IKeywordSearchSource search)
        {
            var (items, total, next) = await source.SearchByKeywordAsync(query, previous.NextOffset, ct);
            return new(new(items, new(total, next)), append);
        }

        var request = new KeywordSearchRequest(query, previous.NextOffset, format, complete, includeLowVotes, previous.Context);
        try
        {
            return new(await search.SearchPageAsync(request, ct), append);
        }
        catch (MetadataServiceException error) when (error.Code == "search_context_changed" && !ct.IsCancellationRequested)
        {
            // 规则或数据版本变更后只重试一次。新第一页不能追加到旧版本的结果上。
            var restart = request with { Offset = 0, Expected = null, ForceRefresh = true };
            return new(await search.SearchPageAsync(restart, ct), Append: false);
        }
    }

    public void Accept(Page page, bool preservePosition = false)
    {
        if (!page.Append) Reset(preservePosition);
        Items = SearchBrowse.AppendPage(Items, page.Batch.Items);
        _cursor = page.Batch.Cursor;
        foreach (var (id, name) in page.Batch.MatchedNames)
            _matchedNames[id] = name;
    }
}
