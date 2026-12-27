using AniMeido.Contracts.Models;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

public sealed partial class MetadataDataSource
{
    // 个人列表沿用详情页的日期精度和评分门槛。榜单的 Summary 会补齐缺失的月、日，不能用于这里。
    // 这里只补本地没有的作品。批量 GET 自带版本头，不先等待一次独立的 HEAD。
    internal Task<List<Anime>> GetTrackedCardsAsync(IEnumerable<int> ids, CancellationToken ct)
        => ReadWorkBatchesAsync(ids, work => MapAnime(work), ct, budget: null, trackedCards: true);

    // 只缺一部或批次需要确认合并身份时仍走原来的详情请求，不让同一条坏缓存再次挡住它。
    internal async Task<Anime?> GetTrackedCardAsync(int id, CancellationToken ct)
    {
        var work = await DetailAsync(id, ct, acceptCache: static row =>
            row.Data is { Id: > 0 } cached && CanMapCachedCard(cached)).ConfigureAwait(false);
        // 单部补缺保留详情的大图，但卡片不依赖演职员和角色列表。
        return work is null ? null : MapAnime(work) with { CoverURL = ImageUrl("work", work.Id, "cover", large: true) };
    }

    private static bool CanReadTrackedBatch(MetadataPage<MetadataWork> page)
        => page.Items is not null && page.Items.TrueForAll(static item =>
            item is not null && (!HasPublicCard(item) || CanMapCachedCard(item)));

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
            var work = new MetadataWork
            {
                Id = data.Id, Names = data.Names ?? [], Format = data.Format, FirstDate = data.FirstDate,
                BroadcastWeekday = data.BroadcastWeekday, Ratings = data.Ratings ?? [],
            };
            if (!CanMapCachedCard(work)) continue;
            var id = keys[key];
            if (data.Id != id)
            {
                RememberMergedIdentity(id, data.Id);
                QueueMergedCheck(id);
            }
            cards[id] = MapAnime(work) with { ID = id };
        }

        if (keys.Count > cards.Count)
        {
            var version = _dataVersion ?? await _cacheService.GetCacheAsync(VersionCacheKey).ConfigureAwait(false);
            if (version is not null)
                await FillFromBatchesAsync(ids, cards, version, allowExpired, ct).ConfigureAwait(false);
        }
        return [.. cards.Values];
    }

    private async Task FillFromBatchesAsync(IReadOnlyList<int> ids, Dictionary<int, Anime> cards, string version,
        bool allowExpired, CancellationToken ct)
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
        foreach (var key in await _cacheService.FindKeysAsync(prefix, suffix, allowExpired, ct).ConfigureAwait(false))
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
            // 断网后的补缺只读旧批次，损坏的记录交给正常读取或原有清理流程处理。
            var page = await ReadCacheAsync<MetadataPage<MetadataWork>>(key, expired: allowExpired, removeInvalid: !allowExpired)
                .ConfigureAwait(false);
            if (page?.Items is null) return;
            foreach (var work in page.Items)
            {
                if (work is null || !HasPublicCard(work) || !requested.Contains(work.Id) || !missing.Contains(work.Id)) continue;
                if (!CanMapCachedCard(work)) continue;
                cards[work.Id] = MapAnime(work);
                missing.Remove(work.Id);
            }
        }
    }

    // 合法 JSON 也可能包含空行。只跳过损坏的作品，仍允许同版本的其他批次补回这个 ID。
    private static bool CanMapCachedCard(MetadataWork work)
    {
        return Valid(work.Names) && Valid(work.Summaries) && Valid(work.Ratings);

        static bool Valid<T>(List<T>? rows) where T : class => rows is not null && !rows.Exists(static row => row is null);
    }

    // 列表只需卡片字段，跳过详情里的演职员、角色、关系和音乐等大集合。
    private sealed record CardDetail(CardWork? Data);
    private sealed record CardWork(int Id, List<MetadataName>? Names, string? Format,
        string? FirstDate, int? BroadcastWeekday, List<MetadataRating>? Ratings);
}
