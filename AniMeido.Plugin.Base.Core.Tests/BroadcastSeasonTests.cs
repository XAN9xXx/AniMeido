using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Tests;

public sealed class BroadcastSeasonTests
{
    [Theory]
    [InlineData(1, 1, 2025, Season.Fall, 2026, Season.Spring)]
    [InlineData(3, 31, 2025, Season.Fall, 2026, Season.Spring)]
    [InlineData(4, 1, 2026, Season.Winter, 2026, Season.Summer)]
    [InlineData(7, 1, 2026, Season.Spring, 2026, Season.Fall)]
    [InlineData(10, 1, 2026, Season.Summer, 2027, Season.Winter)]
    [InlineData(12, 31, 2026, Season.Summer, 2027, Season.Winter)]
    public void PreviousAndNext_ExcludeTheCurrentSeasonEvenOnBoundaryDays(
        int month, int day, int previousYear, Season previous, int nextYear, Season next)
    {
        var date = new DateOnly(2026, month, day);
        Assert.Equal(new BroadcastSeason(previousYear, previous), BroadcastSeason.Previous(date));
        Assert.Equal(new BroadcastSeason(nextYear, next), BroadcastSeason.Next(date));
    }
}
