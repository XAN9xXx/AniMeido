using AniMeido.Plugin.Base.Services;
using System.Globalization;

namespace AniMeido.Plugin.Base.ViewModels;

internal sealed record RatingPresentation(IReadOnlyList<RatingSourceRow> Rows, string Score, string SampleNotice)
{
    internal const string VersionLabel = "算法版本：" + CompositeRating.ParameterVersion;

    internal static string Thresholds { get; } =
        $"人数不跨站相加。至少一站达到 {CompositeRating.LowVoteMinimum} 人，详情页才显示综合分。首播日期在未来的作品只显示各站原始分。"
        + $"评分排序默认要求 {CompositeRating.DefaultMinimum} 人，在搜索或标签页勾选「包含评分人数较少的作品」可降至 {CompositeRating.LowVoteMinimum} 人。";

    private static readonly (string Platform, string Name, string Format, string Scale)[] Platforms =
    [
        ("bangumi", "Bangumi", "F1", "10"),
        ("mal", "MyAnimeList", "F2", "10"),
        ("anilist", "AniList", "F0", "100"),
        ("kitsu", "Kitsu", "F2", "10"),
        ("ann", "Anime News Network", "F2", "10"),
    ];

    internal static RatingPresentation From(MetadataPresentationDetails details)
    {
        var rows = new List<RatingSourceRow>();
        foreach (var (platform, name, format, scale) in Platforms)
        {
            var rating = details.Ratings.FirstOrDefault(rating =>
                rating.Platform == platform && CompositeRating.IsAvailable(rating, details.AsOf));
            if (rating is null) continue;
            rows.Add(new(name, rating.Score.GetValueOrDefault().ToString(format, CultureInfo.InvariantCulture),
                scale, rating.Votes.GetValueOrDefault().ToString("N0", CultureInfo.InvariantCulture)));
        }

        // 原始评分的展示不受综合评分的开播日期和最低票数限制。
        var result = CompositeRating.Calculate(details.Ratings, details.FirstDate, details.AsOf);
        if (result is not { } composite || !composite.IsEligible(includeLowVotes: true))
            return new(rows, "—", "");

        return new(rows, composite.Score.ToString("F1", CultureInfo.InvariantCulture),
            composite.IsEligible() ? "" : "评分人数较少");
    }
}
