using AniMeido.Plugin.Base.Models;
using System.Text;

namespace AniMeido.Plugin.Base.Services;

// 模型按题材匹配，可以折叠全半角。不要拿这个键替代收藏、手动调整偏好时的标签身份。
internal static class TasteTags
{
    internal static string? Key(RecommendationFeature feature)
    {
        if (feature.Kind != RecommendationFeatureKind.Tag || feature.IsAttribute) return null;
        var key = feature.DisplayName.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        return key is "" or "日本" or "中国" or "TV" or "剧场版" or "OVA" or "ONA" or "漫画改" or "漫改" or "小说改" or "原创"
            ? null : key;
    }

    internal static HashSet<string> Keys(IReadOnlyList<RecommendationFeature> features)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var feature in features)
            if (Key(feature) is { } key) keys.Add(key);
        return keys;
    }

    internal static Dictionary<string, RecommendationFeature> FirstByKey(IEnumerable<RecommendationFeature> features)
    {
        var first = new Dictionary<string, RecommendationFeature>(StringComparer.Ordinal);
        foreach (var feature in features)
            if (Key(feature) is { } key) first.TryAdd(key, feature);
        return first;
    }

    internal static double RatingLift(HashSet<string> tags, Dictionary<string, double>? effects)
    {
        if (effects is null || tags.Count == 0) return 0;
        double lift = 0;
        foreach (var tag in tags) lift += effects.GetValueOrDefault(tag);
        return lift / Math.Sqrt(tags.Count);
    }
}
