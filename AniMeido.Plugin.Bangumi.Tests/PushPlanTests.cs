using AniMeido.Contracts.Models;
using Xunit;

namespace AniMeido.Plugin.Bangumi;

public sealed class PushPlanTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);
    private static readonly TransferRow Row = new(5, 17, "作品", Today);
    private static readonly RemoteMark Remote = new(1, 8, "旧评论", ["标签"], true);

    [Fact]
    public void MissingAirDateRequiresAnExplicitChoiceAndCannotCreateAScoreOnlyCollection()
    {
        var preview = new TransferPreview(Row with { Air = null }, new(AnimeTrackingStatus.Watching, 8.5), null, null);
        var unknown = PushPlan.For(preview, Today);

        Assert.True(unknown.NeedsMapping);
        Assert.False(unknown.CanSetStatus);
        Assert.False(unknown.CanSetScore);
        Assert.False(unknown.CanConfirm(status: true, score: true));
        Assert.Null(PushPlan.For(preview, Today, 2).Target);

        Assert.Equal([1, 3], PushPlan.WatchingTargets.ToArray());
        Assert.All(PushPlan.WatchingTargets, type => Assert.Equal(type, PushPlan.For(preview, Today, type).Target));
        var chosen = PushPlan.For(preview, Today, 3);
        Assert.True(chosen.CanSetStatus);
        Assert.True(chosen.CanSetScore);
        Assert.True(chosen.CanConfirm(status: true, score: false));
        Assert.False(chosen.CanConfirm(status: false, score: true));
        Assert.Throws<ArgumentException>(() => chosen.Resolve(new(false, true, null, 3)));
        Assert.Equal((3, 9), chosen.Resolve(new(true, true, null, 3)));
        Assert.Equal((3, 0), chosen.Resolve(new(true, false, null, 3)));
    }

    [Fact]
    public void CrossingTheAirDateRequiresConfirmationOfTheNewProjection()
    {
        var preview = new TransferPreview(Row, new(AnimeTrackingStatus.Watching, null), null, null);
        var before = PushPlan.For(preview, Today.AddDays(-1));
        var after = PushPlan.For(preview, Today, before.Target);

        Assert.False(after.NeedsMapping);
        Assert.Equal(1, before.Target);
        Assert.Equal(3, after.Target);
        Assert.Throws<PreviewChangedException>(() => after.Resolve(new(true, false, null, before.Target)));
    }

    [Fact]
    public void ConflictStillAllowsOnlyTheChosenFieldsToOverrideTheRemote()
    {
        var previous = new SyncStamp(17, new(AnimeTrackingStatus.Watching, 6), 3, 6);
        var preview = new TransferPreview(Row, new(AnimeTrackingStatus.Completed, 7.5), Remote with { Rate = 5 }, previous);
        var plan = PushPlan.For(preview, Today);

        Assert.True(plan.Fields.Conflict);
        Assert.False(plan.CanConfirm(status: false, score: false));
        Assert.True(plan.CanConfirm(status: false, score: true));
        Assert.Equal((1, 8), plan.Resolve(new(false, true, null, 2)));
        Assert.Equal((2, 5), plan.Resolve(new(true, false, null, 2)));
    }

    [Fact]
    public void UnchangedScoreCannotBeSelectedAgainEvenWhenTheStatusChanges()
    {
        var preview = new TransferPreview(Row, new(AnimeTrackingStatus.Completed, 7.5), Remote, null);
        var plan = PushPlan.For(preview, Today);

        Assert.True(plan.CanSetStatus);
        Assert.False(plan.CanSetScore);
        Assert.False(plan.CanConfirm(status: true, score: true));
        Assert.True(plan.CanConfirm(status: true, score: false));
        Assert.Throws<PreviewChangedException>(() => plan.Resolve(new(true, true, null, 2)));
    }
}
