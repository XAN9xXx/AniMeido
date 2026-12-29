using AniMeido.Plugin.Base.Models;

namespace AniMeido.Tests;

public sealed class PlanReminderTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, -1)]
    [InlineData(365, -365)]
    public void GetRelativeDayOffset_ValidInteger_ReturnsNegativeOffset(
        double value,
        int expected)
        => Assert.Equal(
            expected,
            PlanReminder.GetRelativeDayOffset(value));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    [InlineData(1.5)]
    [InlineData(366)]
    public void GetRelativeDayOffset_InvalidValue_Throws(double value)
        => Assert.Throws<InvalidOperationException>(
            () => PlanReminder.GetRelativeDayOffset(value));

    [Fact]
    public void MovingAcrossAYearBoundary_KeepsLocalTimeAndIdentity_ButResetsCatchUpOnlyOnChange()
    {
        var target = new DateOnly(2027, 1, 1);
        var stamp = DateTimeOffset.UnixEpoch;
        var plan = new AnimePlan(1, "跨年", AnimePlanPriority.Normal, target, 0, stamp, stamp, null, null);
        var time = new TimeOnly(19, 30, 45);
        var original = PlanReminder.Relative(plan, -1, time) with { CatchUpSentAt = stamp };

        Assert.Equal(new DateTime(2026, 12, 31, 19, 30, 45), original.ScheduledFor.LocalDateTime);
        Assert.Equal(original, original.ForTargetDate(target));
        var moved = Assert.IsType<PlanReminder>(original.ForTargetDate(target.AddDays(1)));
        Assert.Equal(original with
        {
            ScheduledFor = new DateTimeOffset(new DateTime(2027, 1, 1, 19, 30, 45, DateTimeKind.Local)),
            CatchUpSentAt = null,
        }, moved);
        Assert.Null(original.ForTargetDate(null));
    }
}
