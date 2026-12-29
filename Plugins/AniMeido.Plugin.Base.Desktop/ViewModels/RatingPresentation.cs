using AniMeido.Plugin.Base.Services;
using System.Globalization;

namespace AniMeido.Plugin.Base.ViewModels;

internal sealed record RatingPresentation(IReadOnlyList<RatingSourceRow> Rows, string Score, string SampleNotice)
{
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
