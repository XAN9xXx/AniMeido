using AniMeido.Plugin.Base.Models;

namespace AniMeido.Tests;

public sealed class PendingReviewRowTests
{
    [Fact]
    public void RecordsGroupRelatedTablesOnceAndKeepUserFacingOrder()
    {
        var row = Row(new Dictionary<string, int>
        {
            ["tracking"] = 1, ["tracking_events"] = 4, ["episode_progress"] = 3,
            ["watch_sessions"] = 2, ["manual_watch_events"] = 1, ["plan_reminders"] = 1,
            ["anime_archives"] = 1, ["archive_entries"] = 2, ["screenshots"] = 5,
            ["anime_personal_tags"] = 2, ["work_preferences"] = 1,
        });

        Assert.Equal("你的记录：追番状态、观看进度、计划、档案、2 条感想、5 张截图、个人标签、作品偏好", row.RecordsText);
    }

    [Theory]
    [InlineData("work_preferences", "作品偏好")]
    [InlineData("tracking_events", "追番状态")]
    [InlineData("anime_progress", "观看进度")]
    [InlineData("manual_watch_events", "观看进度")]
    [InlineData("episode_progress", "观看进度")]
    [InlineData("watch_sessions", "观看进度")]
    [InlineData("anime_plans", "计划")]
    [InlineData("plan_reminders", "计划")]
    public void SingleRecordIsNotLostWhenRelatedTablesAreEmpty(string table, string category)
        => Assert.Equal($"你的记录：{category}", Row(new Dictionary<string, int> { [table] = 1 }).RecordsText);

    [Fact]
    public void BrowsingAndHiddenSuggestionsDoNotCountAsPersonalRecords()
    {
        var row = Row(new Dictionary<string, int> { ["browse_history"] = 9, ["recommendation_hidden_anime"] = 1 });
        Assert.Equal("你只浏览过这部作品，没有其他记录。", row.RecordsText);
    }

    [Theory]
    [InlineData("not_found", "选择对应的番剧…", "找不到这部作品")]
    [InlineData("deactivated", "选择对应的番剧…", "从番剧资料中移除")]
    [InlineData("conflict", "选择要合并到的作品…", "另一部作品是同一部")]
    public void UnresolvedIdentityKeepsTheOriginalLinkAndExplainsTheChoice(string reason, string action, string explanation)
    {
        var item = new PendingReviewItem(-7, 7, "甲", reason, null, null, null, new Dictionary<string, int>());
        var row = new PendingReviewRow(item);

        Assert.False(item.HasKnownTarget);
        Assert.Equal(reason == "conflict", item.PicksFromOwnRecords);
        Assert.Equal(new Uri("https://bgm.tv/subject/7"), item.BangumiUri);
        Assert.Equal(action, row.PrimaryActionText);
        Assert.Contains(explanation, row.ExplanationText);
    }

    [Theory]
    [InlineData("乙", "乙")]
    [InlineData(null, "另一部作品")]
    public void KnownTargetUsesTheSameNameInTheExplanationAndAction(string? title, string expected)
    {
        var item = new PendingReviewItem(2, null, "甲", "merged_conflict", 5, title, null, new Dictionary<string, int>());
        var row = new PendingReviewRow(item);

        Assert.True(item.HasKnownTarget);
        Assert.False(item.HasBangumiUri);
        Assert.Equal($"合并到《{expected}》", row.PrimaryActionText);
        Assert.Contains($"《{expected}》", row.ExplanationText);
    }

    private static PendingReviewRow Row(IReadOnlyDictionary<string, int> counts)
        => new(new PendingReviewItem(-7, 7, "甲", "not_found", null, null, null, counts));
}
