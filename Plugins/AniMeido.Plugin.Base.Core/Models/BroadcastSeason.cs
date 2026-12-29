using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.Models;

/// <summary>查询使用年份和季度，作品资料使用首月，展示时用同一季度的中文名。</summary>
internal readonly record struct BroadcastSeason(int Year, Season Season)
{
    public static BroadcastSeason From(DateOnly date) => new(date.Year, SeasonHelper.FromMonth(date.Month));

    public static BroadcastSeason Previous(DateOnly date)
    {
        var (year, season) = From(date);
        return season == Season.Winter ? new(year - 1, Season.Fall) : new(year, season - 1);
    }

    public static BroadcastSeason Next(DateOnly date) => From(date.AddMonths(3));

    public int StartMonth => SeasonHelper.ToMonth(Season);

    public string Caption => $"{Year} 年{ShortName(Season)}季";

    public static string ShortName(Season season) => season switch
    {
        Season.Winter => "冬",
        Season.Spring => "春",
        Season.Summer => "夏",
        Season.Fall => "秋",
        _ => "",
    };
}
