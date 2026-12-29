using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Plugin.Base.ViewModels;

// 读取与接纳分开：只有页面确认搜索仍是当前这一轮后，才能推进游标或丢弃旧结果。
internal sealed class KeywordSearchPages(IAnimeDataSource source)
{
    internal sealed record Page(IReadOnlyList<Anime> Items, int Total, int NextOffset,
        bool Append, MetadataSearchPage? Raw = null);

    private const int DisplayStep = 20;
    private readonly MetadataDataSource? _metadata = source as MetadataDataSource;
    private readonly Dictionary<int, string> _matchedNames = [];
    private Page? _last;

    public bool SupportsPresentationRequests => _metadata is not null;
    public IReadOnlyList<Anime> Items { get; private set; } = [];
    public int VisibleLimit { get; private set; } = DisplayStep;
    public int Total => _last?.Total ?? 0;
    public bool HasNextPage => _last is { } page && page.NextOffset < page.Total;
    public bool IsComplete => _last?.Raw?.Complete == true;
    public DateTimeOffset? OfflineAt => _last?.Raw is { IsOffline: true } page ? page.FetchedAt : null;

    public string? MatchedName(int id) => _matchedNames.GetValueOrDefault(id);

    public void ShowMore() => VisibleLimit += DisplayStep;

    public void Reset(bool preservePosition = false)
    {
        _last = null;
        Items = [];
        _matchedNames.Clear();
        if (!preservePosition) VisibleLimit = DisplayStep;
    }

    public async Task<Page> ReadAsync(string query, AnimeMediaFormat? format, bool includeLowVotes,
        CancellationToken ct, bool append = false, bool complete = false)
    {
        var previous = append ? _last : null;
        var offset = previous?.NextOffset ?? 0;
        if (_metadata is null)
        {
            var (items, total, next) = await source.SearchByKeywordAsync(query, offset, ct);
            return new(items, total, next, append);
        }

        var code = format switch
        {
            AnimeMediaFormat.Television => "tv",
            AnimeMediaFormat.Ova => "ova",
            AnimeMediaFormat.Movie => "movie",
            AnimeMediaFormat.Ona => "web",
            _ => null,
        };
        KeywordSearchPage page;
        try
        {
            page = await _metadata.SearchPageAsync(query, offset, code, complete, includeLowVotes,
                previous?.Raw?.Context, ct);
        }
        catch (MetadataServiceException error) when (error.Code == "search_context_changed" && !ct.IsCancellationRequested)
        {
            // 规则或数据版本变更后只重试一次。新第一页不能追加到旧版本的结果上。
            offset = 0;
            append = false;
            page = await _metadata.SearchPageAsync(query, 0, code, complete, includeLowVotes, null, ct, forceRefresh: true);
        }

        // 详情可能缺失，显示出来的卡片数不能作下一页的偏移量。
        return new(page.Items, page.Raw.Total, offset + page.Raw.Items.Count, append, page.Raw);
    }

    public void Accept(Page page, bool preservePosition = false)
    {
        if (!page.Append) Reset(preservePosition);
        Items = SearchBrowse.AppendPage(Items, page.Items);
        _last = page;
        if (page.Raw is not null)
            foreach (var hit in page.Raw.Items)
                _matchedNames[hit.Id] = hit.MatchedName;
    }
}
