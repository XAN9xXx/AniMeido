using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.Services;

internal sealed record SeasonGuideEntry(Anime Anime, string Category, string DateLabel, string Format, long? WishCount);

public sealed partial class MetadataDataSource
{
    internal async Task<List<SeasonGuideEntry>> GetSeasonGuideAsync(int year, Season season, CancellationToken ct)
    {
        var page = await ReadSeasonAsync(year, season, ct).ConfigureAwait(false);
        return page.Items.Where(w => w.Id > 0).DistinctBy(w => w.Id).Select(w =>
        {
            var anime = MapAnime(w);
            var date = anime.AirDate is { } day ? $"{day.Month} 月 {day.Day} 日开播"
                : w.FirstDate is { Length: 7 } raw && StartDate(raw) is { } month ? $"{month.Month} 月开播"
                : "日期待定";
            long? wishes = null;
            foreach (var collection in w.Collections)
                if (collection.Platform is "bangumi" or "anilist" or "mal" && collection.Breakdown?.Wish is >= 0 and int count)
                    wishes = (wishes ?? 0) + count;
            return new SeasonGuideEntry(anime, w.SourceType switch
            {
                "original" => "原创", "manga" => "漫画改编", "novel" => "小说改编", "game" => "游戏改编",
                "anime" => "动画改编", "live-action" => "真人作品改编", "doujin" => "同人作品改编", _ => "类型待补",
            }, date, w.Format switch
            {
                "tv" => "电视动画", "web" => "网络动画", "movie" => "剧场版", "ova" => "OVA",
                "motion-comic" => "动态漫画", _ => "其他形式",
            }, wishes);
        }).ToList();
    }
}
