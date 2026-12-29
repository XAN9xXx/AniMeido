using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.ViewModels;

internal static class AnimeListPresentation
{
    internal static IEnumerable<Anime> WithoutBlocked(this IEnumerable<Anime> source, IReadOnlySet<int> blockedIds)
        => source.Where(anime => !blockedIds.Contains(anime.ID));

    internal static string GetWeekdayName(DateOnly date) => GetWeekdayName(ToBangumiWeekday(date.DayOfWeek));

    internal static string GetWeekdayName(int? weekday) => weekday switch
    {
        1 => "周一",
        2 => "周二",
        3 => "周三",
        4 => "周四",
        5 => "周五",
        6 => "周六",
        7 => "周日",
        _ => "其他",
    };

    internal static int ToBangumiWeekday(DayOfWeek day) =>
        day == DayOfWeek.Sunday ? 7 : (int)day;
}
