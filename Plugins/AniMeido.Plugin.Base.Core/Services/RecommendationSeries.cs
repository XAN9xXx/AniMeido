namespace AniMeido.Plugin.Base.Services;

/// <summary>用已知的前后作关系分组。未收录的中间作品也可连接两季；不从标题或番外猜关系。</summary>
internal static class RecommendationSeries
{
    // 未确认系列的单部与恰好同号的系列不是同一组。
    internal static (bool Series, int Id) GroupKey(int animeId, int? seriesId)
        => (seriesId.HasValue, seriesId ?? animeId);

    internal static Dictionary<int, int> GroupIds(IEnumerable<(int Work, int Related)> links)
    {
        var parents = new Dictionary<int, int>();
        int Find(int id)
        {
            while (parents.TryGetValue(id, out var parent) && id != parent)
                id = parents[id] = parents.GetValueOrDefault(parent, parent);
            return id;
        }

        foreach (var (work, related) in links)
        {
            if (work <= 0 || related <= 0 || work == related) continue;
            int left = Find(work), right = Find(related);
            parents[left] = parents[right] = Math.Min(left, right);
        }
        return parents.Keys.ToArray().ToDictionary(id => id, Find);
    }
}
