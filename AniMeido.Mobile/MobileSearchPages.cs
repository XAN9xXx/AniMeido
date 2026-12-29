using AniMeido.Contracts;
using AniMeido.Contracts.Models;

namespace AniMeido.Mobile;

internal sealed class MobileSearchPages(string query)
{
    private readonly PosterItems _hits = new();
    private int _next;

    internal string Keyword { get; } = query.Trim();
    internal bool HasMore { get; private set; }

    internal async Task LoadAsync(IAnimeDataSource catalog, bool more, CancellationToken ct)
    {
        if (Keyword.Length == 0 || (!more && _next != 0)) return;

        var batch = await catalog.SearchByKeywordAsync(Keyword, _next, ct);
        ct.ThrowIfCancellationRequested();
        _hits.Append(batch.Results);
        // 去重、缺失资料、整页被屏蔽都不改变服务端给出的下一页位置。
        _next = batch.NextOffset;
        HasMore = _next < batch.Total;
    }

    internal PosterItems Visible(IReadOnlyDictionary<int, AnimeTrackingStatus> marks)
        => PosterItems.ForDiscovery(_hits, marks);
}
