using AniMeido.Contracts;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.ViewModels;

// 每次提交关键词开始一次独立搜索。输入框后续的编辑不影响“加载更多”。
internal sealed class ArchiveTargetSearch(IAnimeDataSource source, string query, int excludedId = 0)
{
    private int _offset;

    internal string Query { get; } = query.Trim();
    internal IReadOnlyList<LocalAnimeTarget> Items { get; private set; } = [];
    internal bool CanLoadMore { get; private set; }

    internal async Task ReadNextAsync(CancellationToken token)
    {
        var page = await source.SearchByKeywordAsync(Query, _offset, token);
        if (token.IsCancellationRequested) return;

        var targets = page.Results.Where(a => a.ID > 0 && a.ID != excludedId)
            .Select(a => new LocalAnimeTarget(a.ID, a.Title));
        Items = Items.Concat(targets).DistinctBy(item => item.AnimeId).ToArray();

        // 即使整页被过滤，也要使用原始偏移量；没有向前推进则不要重复请求同页。
        CanLoadMore = page.NextOffset > _offset && page.NextOffset < page.Total;
        _offset = page.NextOffset;
    }
}
