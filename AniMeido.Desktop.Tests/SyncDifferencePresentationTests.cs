using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Shared;
using Xunit;

namespace AniMeido.Desktop.Tests;

public sealed class SyncDifferencePresentationTests
{
    [Theory]
    [InlineData(AnimeTrackingStatus.Watching, "追番")]
    [InlineData(AnimeTrackingStatus.PlanToWatch, "补番")]
    [InlineData(AnimeTrackingStatus.NotInterested, "不感兴趣")]
    [InlineData(AnimeTrackingStatus.Following, "关注")]
    [InlineData(AnimeTrackingStatus.Completed, "看完")]
    [InlineData(AnimeTrackingStatus.Dropped, "弃坑")]
    [InlineData(AnimeTrackingStatus.Blocked, "屏蔽")]
    public void RemovingMarkShowsTheOldMarkAndAnExplicitClear(AnimeTrackingStatus mark, string label)
    {
        var text = new SyncDifferencePresentation(new(12, SyncField.Mark, (int)mark, null, null, false));

        Assert.Contains($"本机：{label}", text.Comparison);
        Assert.Contains("同步空间：未设置", text.Comparison);
        Assert.Equal("将清除标记", text.Outcome);
    }

    [Fact]
    public void ChoosingBetweenNeutralAndUnsetIsNotAnAutomaticClear()
    {
        var text = new SyncDifferencePresentation(new(4, SyncField.Attitude, null, (int)WorkAttitude.Neutral, null, true));

        Assert.Null(text.Outcome);
        Assert.Equal("保留本机：未设置", text.LocalOption);
        Assert.Equal("采用同步空间：无感", text.RemoteOption);
    }

    [Fact]
    public void ExclusionIsExpressedAsTheInverseOfUsingTheWorkToInferTaste()
    {
        var text = new SyncDifferencePresentation(new(7, SyncField.ExcludeFromLearning, 1, 0, 0, false));

        Assert.Contains("用这部推测口味", text.Comparison);
        Assert.Contains("本机：否", text.Comparison);
        Assert.Contains("同步空间：是", text.Comparison);
        Assert.Equal("同步后：是", text.Outcome);
    }

    [Theory]
    [InlineData(SyncField.LikeFrom, "喜欢的最低分")]
    [InlineData(SyncField.DislikeThrough, "不喜欢的最高分")]
    [InlineData(SyncField.Rating, "评分")]
    public void RatingsDisplayAsScoresForBothHabitsAndWorks(SyncField field, string label)
    {
        var text = new SyncDifferencePresentation(new(field == SyncField.Rating ? 5 : 0, field, null, 7.5, 7.5, false));

        Assert.StartsWith(label, text.Comparison);
        Assert.Equal($"同步后：{7.5:0.#} 分", text.Outcome);
    }

    [Theory]
    [InlineData(CompletionHabit.Reference, "仅作参考")]
    [InlineData(CompletionHabit.UsuallyLike, "看完通常代表喜欢")]
    [InlineData(CompletionHabit.Ignore, "不据此推测")]
    public void CompletionHabitsShowMeaningRatherThanAStatusCode(CompletionHabit habit, string label)
    {
        var text = new SyncDifferencePresentation(new(0, SyncField.Completion, null, (int)habit, (int)habit, false));

        Assert.Equal($"同步后：{label}", text.Outcome);
    }
}
