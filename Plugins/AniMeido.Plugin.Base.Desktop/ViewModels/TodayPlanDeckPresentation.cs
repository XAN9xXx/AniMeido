using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Plugin.Base.ViewModels;

public sealed record TodayPlanEntry(
    AnimePlan Plan,
    string Subtitle)
{
    public string Title => Plan.TitleSnapshot;
    public Anime? Anime { get; init; }
    public string GroupHeader { get; init; } = "";
    public bool IsOverdue { get; init; }
    public bool HasGroupHeader => GroupHeader.Length > 0;
    public bool HasSubtitle => Subtitle.Length > 0;
    public bool HasPriority => Plan.Priority is AnimePlanPriority.High or AnimePlanPriority.Critical;

    public string PriorityText => Plan.Priority switch
    {
        AnimePlanPriority.Critical => "最高",
        AnimePlanPriority.High => "高",
        AnimePlanPriority.Normal => "普通",
        _ => "低",
    };

    /// <summary>日期、提醒与较高优先级合成一行；默认值不显示。</summary>
    public string Meta => string.Join(
        " · ",
        new[] { Subtitle, HasPriority ? $"{PriorityText}优先级" : "", Plan.AnimeId < 0 || (Anime is { } anime && PersonalAnimeDataSource.IsUnavailable(anime)) ? "资料不可用" : "" }
            .Where(part => part.Length > 0));
    public bool HasNormalMeta => !IsOverdue && Meta.Length > 0;
    public bool HasOverdueMeta => IsOverdue && Meta.Length > 0;
}

internal sealed class TodayPlanDeckPresentation(
    DateOnly today,
    IReadOnlyDictionary<int, AnimeTrackingStatus> statuses,
    IReadOnlyDictionary<int, Anime> knownAnime,
    IEnumerable<PlanReminder> pendingReminders)
{
    public const int FrontCardCount = 3;
    public const int RearCardCount = 3;
    public const int FoldedCardCount = FrontCardCount + RearCardCount;

    private enum Period { Overdue, Upcoming, Later, Unscheduled }

    private readonly Dictionary<int, int> _reminderCounts = pendingReminders.CountBy(item => item.AnimeId).ToDictionary();

    internal IReadOnlyList<TodayPlanEntry> Build(IEnumerable<AnimePlan> plans, bool showReminders)
    {
        var entries = plans
            .Where(plan => statuses.GetValueOrDefault(plan.AnimeId) != AnimeTrackingStatus.Blocked)
            .Select(plan => new TodayPlanEntry(plan,
                Subtitle(plan, showReminders ? _reminderCounts.GetValueOrDefault(plan.AnimeId) : 0))
            {
                Anime = knownAnime.GetValueOrDefault(plan.AnimeId),
            });
        return Regroup(entries, today);
    }

    // 标题挂在组内第一项上，屏蔽后也要重新分组。相同日期按服务给出的优先级顺序排列。
    internal static IReadOnlyList<TodayPlanEntry> Regroup(IEnumerable<TodayPlanEntry> entries, DateOnly today)
    {
        var groups = entries.GroupBy(entry => Classify(entry.Plan, today)).OrderBy(group => group.Key);
        var result = new List<TodayPlanEntry>();
        foreach (var group in groups)
        {
            var header = $"{Label(group.Key)} · {group.Count()}";
            foreach (var entry in group.OrderBy(item => item.Plan.TargetStartDate))
            {
                result.Add(entry with { GroupHeader = header, IsOverdue = group.Key == Period.Overdue });
                header = "";
            }
        }
        return result;
    }

    private static Period Classify(AnimePlan plan, DateOnly today)
        => (plan.TargetStartDate?.DayNumber - today.DayNumber) switch
        {
            null => Period.Unscheduled,
            < 0 => Period.Overdue,
            <= 7 => Period.Upcoming,
            _ => Period.Later,
        };

    private static string Label(Period period) => period switch
    {
        Period.Overdue => "已逾期",
        Period.Upcoming => "近期 · 七天内",
        Period.Later => "之后",
        _ => "未排期",
    };

    private string Subtitle(AnimePlan plan, int reminderCount)
    {
        var reminder = reminderCount == 0 ? "" : $"{reminderCount} 个提醒";
        if (plan.TargetStartDate is not { } date)
            return reminder;

        var days = date.DayNumber - today.DayNumber;
        var dateText = Classify(plan, today) switch
        {
            Period.Overdue => $"已逾期 {-days} 天",
            Period.Upcoming when days == 0 => "计划今天开始",
            Period.Upcoming => $"{days} 天后开始",
            _ => $"目标 {date:yyyy-MM-dd}",
        };
        return reminderCount == 0 ? dateText : $"{dateText} · {reminder}";
    }
}
