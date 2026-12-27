using AniMeido.Contracts.Models;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

public sealed partial class MetadataDataSource
{
    // 个人列表沿用详情页的日期精度和评分门槛。榜单的 Summary 会补齐缺失的月、日，不能用于这里。
    // 这里只补本地没有的作品。批量 GET 自带版本头，不先等待一次独立的 HEAD。
    internal Task<List<Anime>> GetTrackedCardsAsync(IEnumerable<int> ids, CancellationToken ct)
        => ReadWorkBatchesAsync(ids, work => MapAnime(work), ct, budget: null, probeVersion: false);

    internal async Task<List<Anime>> ReadCachedCardsAsync(IReadOnlyList<int> ids, CancellationToken ct, bool allowExpired = false)
    {
        var keys = ids.ToDictionary(id => $"metadata:detail:{id}");
        if (keys.Count == 0) return [];
        var cached = await _cacheService.ReadEntriesAsync(keys.Keys, static (_, json) =>
        {
            try
            {
                return JsonSerializer.Deserialize<CardDetail>(json, JsonOptions)?.Data;
            }
            catch (JsonException)
            {
                // 坏行按未命中处理；正常详情读取负责复核和清理。
                return null;
            }
        }, ct, allowExpired).ConfigureAwait(false);

        var cards = new Dictionary<int, Anime>(cached.Count);
        foreach (var (key, data) in cached)
        {
            ct.ThrowIfCancellationRequested();
            if (data.Id <= 0) continue;
            var id = keys[key];
            if (data.Id != id)
            {
                RememberMergedIdentity(id, data.Id);
                QueueMergedCheck(id);
            }
            var work = new MetadataWork
            {
                Id = data.Id, Names = data.Names ?? [], Format = data.Format, FirstDate = data.FirstDate,
                BroadcastWeekday = data.BroadcastWeekday, Ratings = data.Ratings ?? [],
            };
            cards[id] = MapAnime(work) with { ID = id };
        }

        if (!allowExpired && keys.Count > cards.Count)
        {
            var version = _dataVersion ?? await _cacheService.GetCacheAsync(VersionCacheKey).ConfigureAwait(false);
            if (version is not null)
                await FillFromBatchesAsync(ids, cards, version, ct).ConfigureAwait(false);
        }
        return [.. cards.Values];
    }

    private async Task FillFromBatchesAsync(IReadOnlyList<int> ids, Dictionary<int, Anime> cards, string version,
        CancellationToken ct)
    {
        // 常见的原组重开直接命中整批，即使其中几部已经有了更新的详情。
        var missing = ids.Where(id => !cards.ContainsKey(id)).ToHashSet();
        foreach (var group in ids.Chunk(100))
        {
            ct.ThrowIfCancellationRequested();
            if (!missing.Overlaps(group)) continue;
            var key = VersionedKey(WorksKey(string.Join(',', group.Order())), version);
            await FillAsync(key, group).ConfigureAwait(false);
        }
        if (missing.Count == 0) return;

        // 改标记、增删作品或跨过百部分批边界后，旧批次仍可用。只读键中含有缺项的响应，
        // 不把未请求的附带作品或已移到别组的作品带进来。
        var prefix = WorksKey("");
        var suffix = VersionedKey("", version);
        var hits = new HashSet<int>();
        foreach (var key in await _cacheService.FindFreshKeysAsync(prefix, suffix, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (key.Length <= prefix.Length + suffix.Length) continue;
            var query = key.AsSpan(prefix.Length..^suffix.Length);
            hits.Clear();
            foreach (var part in query.Split(','))
                if (int.TryParse(query[part], out var id) && missing.Contains(id)) hits.Add(id);
            if (hits.Count == 0) continue;
            await FillAsync(key, hits).ConfigureAwait(false);
            if (missing.Count == 0) return;
        }

        async Task FillAsync(string key, ICollection<int> requested)
        {
            var page = await ReadCacheAsync<MetadataPage<MetadataWork>>(key).ConfigureAwait(false);
            if (page?.Items is null) return;
            foreach (var work in page.Items.Where(HasPublicCard))
                if (requested.Contains(work.Id) && missing.Remove(work.Id))
                    cards[work.Id] = MapAnime(work);
        }
    }

    // 列表只需卡片字段，跳过详情里的演职员、角色、关系和音乐等大集合。
    private sealed record CardDetail(CardWork? Data);
    private sealed record CardWork(int Id, List<MetadataName>? Names, string? Format,
        string? FirstDate, int? BroadcastWeekday, List<MetadataRating>? Ratings);
}
