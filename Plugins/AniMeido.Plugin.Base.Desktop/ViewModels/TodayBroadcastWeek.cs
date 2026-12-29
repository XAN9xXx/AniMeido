using AniMeido.Contracts.Models;
using System.Globalization;

namespace AniMeido.Plugin.Base.ViewModels;

public sealed record TodayBroadcastDay(string Label, IReadOnlyList<Anime> Items)
{
    internal static string LabelFor(DateOnly date) => date.ToString("ddd", CultureInfo.GetCultureInfo("zh-CN"));

    internal bool Pending { get; init; }
    public bool IsToday { get; init; }
    public string ShortDate { get; init; } = "";
    public bool HasBroadcasts => Items.Count > 0;
    public bool IsEmpty => Items.Count == 0;
    public string DisplayLabel => IsToday ? "今天" : Label;
    public string CountText => IsEmpty ? "" : $"{Items.Count} 部";
    public string Description => Pending ? $"{DisplayLabel}，{ShortDate}" : $"{DisplayLabel}，{Items.Count} 部"
        + (IsEmpty ? "" : "：" + string.Join("、", Items.Select(item => item.Title)));
    public IReadOnlyList<string> PreviewTitles => Items.Take(2).Select(item => item.Title).ToList();
}

internal sealed record TodayBroadcastWeek(
    IReadOnlyList<TodayBroadcastDay> Days,
    string Message,
    string NextBroadcast)
{
    internal static bool Includes(AnimeTrackingStatus status)
        => status is AnimeTrackingStatus.Watching or AnimeTrackingStatus.PlanToWatch or AnimeTrackingStatus.Following;

    // 只有首播日已知时才过滤；每一天使用自己的日期，而不是统一按今天判断。
    internal static bool HasAiredBy(Anime anime, DateOnly date)
        => anime.AirDate is not { } airDate || airDate <= date;

    internal static IEnumerable<Anime> AiringOn(IEnumerable<Anime> schedule, DateOnly date)
    {
        var weekday = AnimeListPresentation.ToBangumiWeekday(date.DayOfWeek);
        return schedule.Where(item => item.Weekday == weekday && HasAiredBy(item, date));
    }

    internal static IReadOnlyList<TodayBroadcastDay> PendingDays(DateOnly today)
        => BuildDays(today, byWeekday: null);

    internal static TodayBroadcastWeek Create(
        DateOnly today, IReadOnlyList<Anime> schedule, IReadOnlySet<int> personalIds,
        int todayCount, bool scheduleFailed)
    {
        if (scheduleFailed)
            return new([], "放送日程加载失败，请刷新重试。", "");
        if (personalIds.Count == 0)
            return new([], "还没有追番、补番或关注的作品。", "");

        var byWeekday = schedule.Where(item => personalIds.Contains(item.ID)).ToLookup(item => item.Weekday);
        var days = BuildDays(today, byWeekday);
        return todayCount > 0
            ? new(days, $"今天有 {todayCount} 部你标记的作品放送。", "")
            : new(days, "今天没有你标记的作品放送。", DescribeNext(days));
    }

    private static IReadOnlyList<TodayBroadcastDay> BuildDays(DateOnly today, ILookup<int?, Anime>? byWeekday)
    {
        var days = new TodayBroadcastDay[7];
        for (var offset = 0; offset < days.Length; offset++)
        {
            var date = today.AddDays(offset);
            var weekday = AnimeListPresentation.ToBangumiWeekday(date.DayOfWeek);
            days[offset] = new TodayBroadcastDay(TodayBroadcastDay.LabelFor(date),
                byWeekday is null ? [] : byWeekday[weekday].Where(item => HasAiredBy(item, date)).ToList())
            {
                Pending = byWeekday is null,
                IsToday = offset == 0,
                ShortDate = date.ToString("M'/'d", CultureInfo.InvariantCulture),
            };
        }
        return days;
    }

    private static string DescribeNext(IReadOnlyList<TodayBroadcastDay> days)
    {
        for (var offset = 1; offset < days.Count; offset++)
        {
            var day = days[offset];
            if (day.IsEmpty) continue;
            var tomorrow = offset == 1 ? "明天 " : "";
            var more = day.Items.Count > 1 ? $" 等 {day.Items.Count} 部" : "";
            return $"预计下次：{tomorrow}{day.Label} · {day.Items[0].Title}{more}";
        }
        return "接下来几天也没有你标记的作品放送。";
    }
}
