using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

// 一次「我的番剧」会话内跨分组、搜索和重新进入复用同一批卡片，不让页面滚动位置随刷新丢失。
internal sealed class TrackedCardSession(IAnimeDataSource source, ILogger logger)
{
    private readonly ConcurrentDictionary<int, Anime> _cards = new();
    private readonly PersonalAnimeDataSource? _personal = source as PersonalAnimeDataSource;

    internal IReadOnlyDictionary<int, Anime> Cards => _cards;

    internal void Remember(Anime anime) => _cards[anime.ID] = anime;

    internal async Task<int[]> ReadLocalAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var missing = ids.Where(id => !_cards.ContainsKey(id)).ToArray();
        if (missing.Length == 0 || _personal is null) return missing;

        var local = await _personal.ReadLocalCardsAsync(missing, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var anime in local.Values) Remember(anime);
        return missing.Where(id => id > 0 && !local.ContainsKey(id)).ToArray();
    }

    // 批量请求失败仍可能得到部分卡片；仅当旧资料补不齐时才同时返回错误。
    internal async Task<MetadataServiceException?> FillAsync(int[] ids, Action onBatch, CancellationToken ct)
    {
        var remote = _personal is null ? null : PersonalAnimeDataSource.GetMetadataSource(_personal);
        if (remote is null || ids.Length <= 1)
        {
            await EnsureDetailsAsync(ids, ct, remote).ConfigureAwait(false);
            return null;
        }

        var read = 0;
        try
        {
            foreach (var batch in ids.Chunk(100))
            {
                // 分批回调要留在调用者的上下文，按请求顺序发布进度。
                var cards = await remote.GetTrackedCardsAsync(batch, ct);
                ct.ThrowIfCancellationRequested();
                foreach (var card in cards) Remember(card);
                read += batch.Length;
                if (read < ids.Length || cards.Count < batch.Length) onBatch();
                // 批量响应不跟随合并；只对漏项走详情链路，保留个人记录 ID。
                await EnsureDetailsAsync(batch, ct);
            }
            return null;
        }
        catch (MetadataServiceException ex) when (!ct.IsCancellationRequested)
        {
            // 只给失败和未发出的批次找旧卡片，不恢复前面已确认缺失或停用的作品。
            var missing = ids[read..];
            var stale = await Task.Run(() => remote.ReadCachedCardsAsync(missing, ct, allowExpired: true), ct);
            ct.ThrowIfCancellationRequested();
            foreach (var card in stale) Remember(card);
            return stale.Count < missing.Length ? ex : null;
        }
    }

    private Task EnsureDetailsAsync(IEnumerable<int> ids, CancellationToken ct, MetadataDataSource? retainedCards = null)
    {
        var missing = ids.Where(id => !_cards.ContainsKey(id)).Distinct().ToArray();
        if (missing.Length == 0) return Task.CompletedTask;

        return Parallel.ForEachAsync(missing,
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (id, token) =>
            {
                try
                {
                    var anime = _personal is not null
                        ? await _personal.GetAnimeDetailAsync(id, token, trackedCard: true)
                        : await source.GetAnimeDetailAsync(id, token);
                    if (anime is not null && !token.IsCancellationRequested)
                        _cards[id] = anime;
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
                            _cards[id] = old[0];
                            return;
                        }
                    }
                    logger.LogWarning(ex, "Skipping unavailable tracked anime {AnimeId}", id);
                }
            });
    }
}
