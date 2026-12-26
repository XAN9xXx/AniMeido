using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

// 普通标签页只返回按榜单排序的作品。推荐还要知道同题材、同年代里哪些作品较少人评过。
internal interface IRecommendationTagSource
{
    Task<RecommendationTagPage[]> ReadTagPagesAsync(string tag, RecommendationTagRange[] ranges,
        Func<int, bool> excluded, CancellationToken ct);
}

internal readonly record struct RecommendationTagRange(int Offset, string? From, string? To);

internal readonly record struct RankedTagWork(int Id, double? Score, long Votes);

// 想看与评分人数必须来自同一平台，不能拿各站相加的想看和单站最高票数比较。
internal sealed record RecommendationBrief(RecommendationFeature[] Tags, long Votes = 0,
    long? Wishes = null, string? Platform = null);

internal sealed record RecommendationTagPage(
    List<Anime> Results, int Total, int NextOffset, IReadOnlySet<int>? Discoveries = null,
    IReadOnlyDictionary<int, RecommendationBrief>? Summaries = null)
{
    internal const double MinimumQuality = 7;

    internal static bool IsQuieter(long votes, double reference) => votes > 0 && votes < 0.75 * reference;

    internal static (List<int> Ids, int NextOffset, HashSet<int> Discoveries) Select(
        IReadOnlyList<RankedTagWork> ranked, int offset, Func<int, bool> excluded)
    {
        const int pageSize = 20;
        const int extraLimit = 10;
        // 游标始终指向原始排名。前瞻不消耗中间的作品，后续翻页按本轮已取过的来源去重。
        var next = offset;
        var page = new List<RankedTagWork>(pageSize);
        while (next < ranked.Count && page.Count < pageSize)
        {
            var work = ranked[next++];
            if (!excluded(work.Id)) page.Add(work);
        }
        var ids = page.Select(w => w.Id).ToList();
        var votes = page.Where(w => w.Votes > 0).Select(w => w.Votes).Order().ToArray();
        if (votes.Length < 6) return (ids, next, []);

        // 对照同一来源的可推荐作品。人数只决定是否值得探索，不按票数倒序奖励小样本。
        double median = votes[(votes.Length - 1) / 2] * 0.5 + votes[votes.Length / 2] * 0.5;
        bool LessKnown(RankedTagWork w) => w.Score >= MinimumQuality && IsQuieter(w.Votes, median);
        var discoveries = page.Where(LessKnown).Select(w => w.Id).ToHashSet();
        // /brief 已包含整个标签的分数和人数。用同一个批量请求补充榜单以外的候选。
        for (var i = next; i < ranked.Count && ids.Count < pageSize + extraLimit; i++)
        {
            var work = ranked[i];
            if (work.Score is null or < MinimumQuality) break;
            if (!LessKnown(work) || excluded(work.Id)) continue;
            ids.Add(work.Id);
            discoveries.Add(work.Id);
        }
        return (ids, next, discoveries);
    }
}
