using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

public sealed class TodayPlanEntriesTests
{
    private static readonly DateOnly Today = new(2026, 9, 13);

    [Fact]
    public void Plans_AreGroupedByUrgencyWithHeaderOnFirstEntryOnly()
    {
        var entries = Build(
            [
                Plan(1, null),
                Plan(2, Today.AddDays(-3)),
                Plan(3, Today.AddDays(3)),
                Plan(4, Today.AddDays(30)),
                Plan(5, null),
            ]);

        Assert.Equal(
            new[] { 2, 3, 4, 1, 5 },
            entries.Select(entry => entry.Plan.AnimeId));
        Assert.Equal(
            new[] { "已逾期 · 1", "近期 · 七天内 · 1", "之后 · 1", "未排期 · 2", "" },
            entries.Select(entry => entry.GroupHeader));
    }

    [Fact]
    public void EveryPersistedPriorityUsesTheSameLabelInRowsAndInThePicker()
    {
        var priorities = Enum.GetValues<AnimePlanPriority>();
        Assert.Equal(priorities.Length, PlanPriorityText.Choices.Count);
        foreach (var priority in priorities)
        {
            var row = Assert.Single(Build([Plan(1, null, priority)]));
            Assert.Equal(PlanPriorityText.Choices[(int)priority], row.PriorityText);
        }
    }

    [Fact]
    public void DefaultValues_AreNotRepeatedOnEveryRow()
    {
        // 未排期、无提醒、普通优先级都是默认值，行内不再逐条重复。
        var entry = Assert.Single(Build(
            [Plan(1, null)]));

        Assert.False(entry.HasSubtitle);
        Assert.False(entry.HasPriority);
    }

    [Fact]
    public void OverduePlan_ShowsDateAndHigherPriorityAsOneWarningLine()
    {
        var entry = Assert.Single(Build(
            [Plan(1, Today.AddDays(-3), AnimePlanPriority.High)]));

        Assert.True(entry.HasOverdueMeta);
        Assert.False(entry.HasNormalMeta);
        Assert.Equal("已逾期 3 天 · 高优先级", entry.Meta);
    }

    [Fact]
    public void RemovingFirstEntryOfGroup_RegroupsHeaderAndCount()
    {
        var entries = Build(
            [Plan(1, null), Plan(2, null), Plan(3, null)]);

        // 屏蔽作品后只过滤条目：组标题挂在首项上，必须重新分组。
        var regrouped = TodayPlanDeckPresentation.Regroup(
            entries.Where(entry => entry.Plan.AnimeId != 1),
            Today);

        Assert.Equal(
            new[] { "未排期 · 2", "" },
            regrouped.Select(entry => entry.GroupHeader));
    }

    [Fact]
    public void WithinGroup_TargetDateComesBeforePriority()
    {
        // 服务返回的顺序是优先级优先；今天页写的是“按计划日期排列”。
        var entries = Build(
            [Plan(1, Today.AddDays(5), AnimePlanPriority.High), Plan(2, Today)]);

        Assert.Equal(new[] { 2, 1 }, entries.Select(entry => entry.Plan.AnimeId));
    }

    [Theory]
    [InlineData(-1, "已逾期", "已逾期 1 天")]
    [InlineData(0, "近期 · 七天内", "计划今天开始")]
    [InlineData(7, "近期 · 七天内", "7 天后开始")]
    [InlineData(8, "之后", "目标 2026-09-21")]
    [InlineData(null, "未排期", "")]
    public void GroupAndSubtitleAgreeOnDateBoundaries(int? offset, string group, string subtitle)
    {
        var target = offset is int days ? Today.AddDays(days) : (DateOnly?)null;
        var entries = Build(
            [Plan(2, target, AnimePlanPriority.Critical), Plan(1, target, AnimePlanPriority.Low)]);

        Assert.Equal(new[] { 2, 1 }, entries.Select(item => item.Plan.AnimeId));
        Assert.Equal($"{group} · 2", entries[0].GroupHeader);
        Assert.True(entries[0].HasGroupHeader);
        Assert.False(entries[1].HasGroupHeader);
        Assert.All(entries, item => Assert.Equal(subtitle, item.Subtitle));
        Assert.Equal("最高", entries[0].PriorityText);
        Assert.Equal("低", entries[1].PriorityText);
        Assert.True(entries[0].HasPriority);
        Assert.False(entries[1].HasPriority);
    }

    [Fact]
    public void ReminderVisibilityDoesNotChangeFilteringOrderOrKnownCovers()
    {
        var cover = new Anime(1, "标题", null, [], null, "cover", "", 2026, 1);
        var at = new DateTimeOffset(2026, 9, 14, 8, 0, 0, TimeSpan.FromHours(8));
        PlanReminder Reminder(string id, int animeId)
            => new(id, animeId, PlanReminderKind.Absolute, null, null, at, at, PlanReminderState.Pending, null, null);
        var deck = new TodayPlanDeckPresentation(Today,
            new Dictionary<int, AnimeTrackingStatus> { [2] = AnimeTrackingStatus.Blocked },
            new Dictionary<int, Anime> { [1] = cover },
            [Reminder("a", 1), Reminder("b", 1), Reminder("c", 3)]);
        AnimePlan[] plans = [Plan(3, null), Plan(2, Today), Plan(1, Today)];

        var visible = deck.Build(plans, showReminders: true);
        var hidden = deck.Build(plans, showReminders: false);

        Assert.Equal(new[] { 1, 3 }, visible.Select(item => item.Plan.AnimeId));
        Assert.Equal(new[] { "计划今天开始 · 2 个提醒", "1 个提醒" }, visible.Select(item => item.Subtitle));
        Assert.Equal(new[] { "计划今天开始", "" }, hidden.Select(item => item.Subtitle));
        Assert.Equal(visible.Select(item => item.Plan), hidden.Select(item => item.Plan));
        Assert.Same(cover, visible[0].Anime);
        Assert.Same(cover, hidden[0].Anime);
        Assert.Null(visible[1].Anime);
    }

    private static IReadOnlyList<TodayPlanEntry> Build(IEnumerable<AnimePlan> plans)
        => new TodayPlanDeckPresentation(Today, new Dictionary<int, AnimeTrackingStatus>(),
            new Dictionary<int, Anime>(), []).Build(plans, showReminders: false);

    private static AnimePlan Plan(
        int id,
        DateOnly? target,
        AnimePlanPriority priority = AnimePlanPriority.Normal) => new(
        id,
        $"计划{id}",
        priority,
        target,
        0,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        null,
        null);
}
