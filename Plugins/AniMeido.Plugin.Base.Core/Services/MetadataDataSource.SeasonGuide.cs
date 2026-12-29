using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.Services;

internal enum SeasonGuideOrigin { Unknown, Original, Manga, Novel, Game, Anime, LiveAction, Doujin }

internal sealed record SeasonGuideEntry(
    Anime Anime, SeasonGuideOrigin Origin, int? PremiereMonth, string? FormatCode, long? WishCount);

public sealed partial class MetadataDataSource
{
    internal async Task<List<SeasonGuideEntry>> GetSeasonGuideAsync(int year, Season season, CancellationToken ct)
    {
        var page = await ReadSeasonAsync(year, season, ct).ConfigureAwait(false);
        return page.Items.Where(w => w.Id > 0).DistinctBy(w => w.Id).Select(w =>
        {
            var anime = MapAnime(w);
            var month = anime.AirDate?.Month
                ?? (w.FirstDate is { Length: 7 } raw ? StartDate(raw)?.Month : null);
            long? wishes = null;
            foreach (var collection in w.Collections)
                if (collection.Platform is "bangumi" or "anilist" or "mal" && collection.Breakdown?.Wish is >= 0 and int count)
                    wishes = (wishes ?? 0) + count;
            var origin = w.SourceType switch
            {
                "original" => SeasonGuideOrigin.Original,
                "manga" => SeasonGuideOrigin.Manga,
                "novel" => SeasonGuideOrigin.Novel,
                "game" => SeasonGuideOrigin.Game,
                "anime" => SeasonGuideOrigin.Anime,
                "live-action" => SeasonGuideOrigin.LiveAction,
                "doujin" => SeasonGuideOrigin.Doujin,
                _ => SeasonGuideOrigin.Unknown,
            };
            return new SeasonGuideEntry(anime, origin, month, w.Format, wishes);
        }).ToList();
    }
}
