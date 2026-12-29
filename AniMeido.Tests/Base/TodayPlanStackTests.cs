using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

/// <summary>前三项直接显示，其余进入浮层，原顺序与条目引用不变。</summary>
public sealed class TodayPlanStackTests : DbTestBase
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 1, 0)]
    [InlineData(3, 3, 0)]
    [InlineData(4, 3, 1)]
    [InlineData(5, 3, 2)]
    [InlineData(12, 3, 9)]
    public void PublishedPlansKeepThreeInFrontAndUpdateTheOverflowSummary(
        int count, int visibleCount, int overflowCount)
    {
        var source = new TodayDetailSource(_ => throw new InvalidOperationException("Unexpected detail."));
        using var page = new TodayPageFixture<TodayDetailSource>(DbFactory, source);
        var vm = page.ViewModel;
        var plans = Plans(Enumerable.Range(1, count).ToArray());

        vm.Plans = new(plans);

        Assert.Equal(count == 0, vm.HasNoPlans);
        Assert.Equal(overflowCount, vm.OverflowPlans.Count);
        Assert.Equal(visibleCount, vm.Plans.Count - vm.OverflowPlans.Count);
        Assert.Equal(overflowCount > 0, vm.HasOverflowPlans);
        Assert.Equal(overflowCount > 1, vm.HasMultipleOverflowPlans);
        Assert.Equal(overflowCount > 2, vm.HasThirdStackCard);
        Assert.Equal($"还有 {overflowCount} 项", vm.PlanStackHint);
        Assert.Equal(overflowCount > 0 ? "作品4" : "", vm.FirstStackTitle);
        Assert.Equal(overflowCount > 1 ? "作品5" : "", vm.SecondStackTitle);
        Assert.Equal(overflowCount > 2 ? "作品6" : "", vm.ThirdStackTitle);
        for (var i = 0; i < count; i++)
            Assert.Same(plans[i], i < visibleCount ? vm.Plans[i] : vm.OverflowPlans[i - visibleCount]);

        vm.Plans = [];
        Assert.True(vm.HasNoPlans);
        Assert.Empty(vm.OverflowPlans);
        Assert.Empty(vm.FirstStackTitle);
    }

    private static IReadOnlyList<TodayPlanEntry> Plans(params int[] animeIds)
        => animeIds
            .Select(id => new TodayPlanEntry(
                new AnimePlan(
                    id,
                    $"作品{id}",
                    AnimePlanPriority.Normal,
                    null,
                    0,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    null,
                    null),
                ""))
            .ToList();
}
