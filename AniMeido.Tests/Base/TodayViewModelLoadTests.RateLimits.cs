using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed partial class TodayViewModelLoadTests
{
    [Fact]
    public async Task RateLimitedScheduleKeepsTheLocalPlanAndShowsTheRetryNotice()
    {
        await RunProductionMigrationAsync();
        var actionCenter = new ActionCenterService(DbFactory);
        await actionCenter.UpsertPlanAsync(80, "本地计划", AnimePlanPriority.Normal, null, 0);
        var source = new OfflineSource
        {
            ScheduleRequest = _ => Task.FromException<List<Anime>>(MetadataServiceException.RateLimited()),
        };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        var vm = page.ViewModel;

        await LoadAndDrainThemeAsync(vm);

        Assert.Equal(80, Assert.Single(vm.Plans).Plan.AnimeId);
        Assert.Equal("请求较多，请稍后重试。", vm.ErrorMessage);
        Assert.False(vm.IsLoading);
    }
}
