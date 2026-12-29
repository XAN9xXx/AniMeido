using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging;

namespace AniMeido.Tests;

public sealed partial class TodayViewModelLoadTests
{
    [Fact]
    public async Task Logging_ScheduleFailureWarnsOnceAndKeepsLocalPlans()
    {
        await RunProductionMigrationAsync();
        await LoggingSeedPlanAsync();
        var failure = new HttpRequestException("schedule fixture failure");
        var source = new OfflineSource
        {
            ScheduleRequest = _ => Task.FromException<List<Anime>>(failure),
            SeasonRequest = (_, _, _) => Task.FromResult(new List<Anime>()),
            DetailRequest = (_, _) => Task.FromResult<Anime?>(null),
        };
        var logger = new RecordingLogger(LogLevel.Warning);
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source, logger);
        var vm = page.ViewModel;
        var loading = vm.LoadAsync();
        var theme = vm.Theme.PendingLoad;
        try
        {
            await loading.WaitAsync(Budget);

            Assert.Equal(80, Assert.Single(vm.Plans).Plan.AnimeId);
            Assert.StartsWith("放送数据加载失败：", vm.ErrorMessage);
            LoggingAssertFailure(logger, failure, LogLevel.Warning);
        }
        finally
        {
            vm.SuspendPlanDetails();
            vm.Theme.CancelLoad();
            await Task.WhenAll(loading, theme, vm.Theme.PendingLoad).WaitAsync(Budget);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logging_LateScheduleFailureDoesNotLogAfterCancellationOrReplacement(bool replace)
    {
        await RunProductionMigrationAsync();
        var entered = NewCompletion();
        var schedule = NewCompletion<List<Anime>>();
        var failure = new HttpRequestException("obsolete schedule fixture failure");
        var calls = 0;
        var source = new OfflineSource
        {
            ScheduleRequest = _ =>
            {
                if (Interlocked.Increment(ref calls) > 1)
                    return Task.FromResult(new List<Anime> { Broadcast(2) });

                entered.TrySetResult();
                return schedule.Task;
            },
            SeasonRequest = (_, _, _) => Task.FromResult(new List<Anime>()),
            DetailRequest = (_, _) => Task.FromResult<Anime?>(null),
        };
        var logger = new RecordingLogger(LogLevel.Warning);
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source, logger);
        var vm = page.ViewModel;
        using var cancellation = new CancellationTokenSource();
        var loading = vm.LoadAsync(cancellation.Token);
        var firstTheme = vm.Theme.PendingLoad;
        Task replacement = Task.CompletedTask;
        try
        {
            await entered.Task.WaitAsync(Budget);
            if (replace)
            {
                replacement = vm.LoadAsync();
                await replacement.WaitAsync(Budget);
            }
            else
            {
                cancellation.Cancel();
            }

            // 请求故意忽略取消，在失去页面所有权后才交回真实网络失败。
            schedule.SetException(failure);
            await loading.WaitAsync(Budget);

            Assert.DoesNotContain(logger.Entries, entry => ReferenceEquals(entry.Exception, failure));
            Assert.Null(vm.ErrorMessage);
            if (replace)
                Assert.Equal(2, Assert.Single(vm.AllBroadcasts).ID);
            else
                Assert.True(vm.IsLoadInterrupted);
        }
        finally
        {
            cancellation.Cancel();
            vm.SuspendPlanDetails();
            vm.Theme.CancelLoad();
            schedule.TrySetResult([]);
            await Task.WhenAll(loading, replacement, firstTheme, vm.Theme.PendingLoad).WaitAsync(Budget);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logging_SynchronousSourceFailureErrorsOnlyIfItStillOwnsTheLoad(bool replace)
    {
        await RunProductionMigrationAsync();
        var failure = new HttpRequestException("synchronous schedule fixture failure");
        var source = new OfflineSource
        {
            SeasonRequest = (_, _, _) => Task.FromResult(new List<Anime>()),
            DetailRequest = (_, _) => Task.FromResult<Anime?>(null),
        };
        var logger = new RecordingLogger(LogLevel.Warning);
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source, logger);
        var vm = page.ViewModel;
        var calls = 0;
        Task replacement = Task.CompletedTask;
        Task firstTheme = Task.CompletedTask;
        source.ScheduleRequest = _ =>
        {
            if (++calls > 1)
                return Task.FromResult(new List<Anime> { Broadcast(2) });

            firstTheme = vm.Theme.PendingLoad;
            if (replace)
                replacement = vm.LoadAsync();
            throw failure;
        };
        var loading = vm.LoadAsync();
        try
        {
            await Task.WhenAll(loading, replacement).WaitAsync(Budget);

            if (replace)
            {
                Assert.DoesNotContain(logger.Entries, entry => ReferenceEquals(entry.Exception, failure));
                Assert.Null(vm.ErrorMessage);
                Assert.Equal(2, Assert.Single(vm.AllBroadcasts).ID);
            }
            else
            {
                LoggingAssertFailure(logger, failure, LogLevel.Error);
                Assert.StartsWith("今天页加载失败：", vm.ErrorMessage);
            }
        }
        finally
        {
            vm.SuspendPlanDetails();
            vm.Theme.CancelLoad();
            await Task.WhenAll(loading, replacement, firstTheme, vm.Theme.PendingLoad).WaitAsync(Budget);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logging_PlanDetailFailureWarnsOnlyWhileTheRequestIsActive(bool cancelBeforeFailure)
    {
        await RunProductionMigrationAsync();
        await LoggingSeedPlanAsync();
        var entered = NewCompletion();
        var detail = NewCompletion<Anime?>();
        var failure = new HttpRequestException("plan cover fixture failure");
        var source = new OfflineSource
        {
            SeasonRequest = (_, _, _) => Task.FromResult(new List<Anime>()),
            DetailRequest = (_, _) =>
            {
                entered.TrySetResult();
                return detail.Task;
            },
        };
        var logger = new RecordingLogger(LogLevel.Warning);
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source, logger);
        var vm = page.ViewModel;
        using var cancellation = new CancellationTokenSource();
        var loading = vm.LoadAsync(cancellation.Token);
        var theme = vm.Theme.PendingLoad;
        try
        {
            await entered.Task.WaitAsync(Budget);
            if (cancelBeforeFailure)
                cancellation.Cancel();

            detail.SetException(failure);
            await loading.WaitAsync(Budget);

            var entry = Assert.Single(vm.Plans);
            Assert.Equal(80, entry.Plan.AnimeId);
            Assert.Null(entry.Anime);
            Assert.Null(vm.ErrorMessage);
            if (cancelBeforeFailure)
                Assert.DoesNotContain(logger.Entries, row => ReferenceEquals(row.Exception, failure));
            else
                LoggingAssertFailure(logger, failure, LogLevel.Warning);
        }
        finally
        {
            cancellation.Cancel();
            vm.SuspendPlanDetails();
            vm.Theme.CancelLoad();
            detail.TrySetResult(null);
            await Task.WhenAll(loading, theme, vm.Theme.PendingLoad).WaitAsync(Budget);
        }
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task Logging_ObsoleteBrowseDetailFailureDoesNotWarnOrReplaceCurrentHistory()
    {
        await RunProductionMigrationAsync();
        var entered = NewCompletion();
        var detail = NewCompletion<Anime?>();
        var failure = new HttpRequestException("obsolete browse fixture failure");
        var detailCalls = 0;
        var observedToken = CancellationToken.None;
        var source = new OfflineSource
        {
            SeasonRequest = (_, _, _) => Task.FromResult(new List<Anime>()),
            DetailRequest = (id, token) =>
            {
                if (Interlocked.Increment(ref detailCalls) > 1)
                    return Task.FromResult<Anime?>(Broadcast(id));

                observedToken = token;
                entered.TrySetResult();
                return detail.Task;
            },
        };
        var logger = new RecordingLogger(LogLevel.Warning);
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source, logger);
        var vm = page.ViewModel;
        await new BrowseHistoryService(DbFactory).RecordAsync(301, "浏览记录301");
        // 让详情请求来自真实浏览模块；今日主题独立加载，不参与这次交错。
        source.ScheduleRequest = _ =>
        {
            vm.Theme.CancelLoad();
            return Task.FromResult(new List<Anime>());
        };
        var oldLoad = vm.LoadAsync();
        var oldTheme = vm.Theme.PendingLoad;
        Task replacement = Task.CompletedTask;
        try
        {
            await entered.Task.WaitAsync(Budget);

            replacement = vm.LoadAsync();
            await replacement.WaitAsync(Budget);
            Assert.Equal("作品301", Assert.Single(vm.RecentBrowsed).Anime.Title);
            Assert.False(observedToken.IsCancellationRequested);
            Assert.False(oldLoad.IsCompleted);

            detail.SetException(failure);
            await oldLoad.WaitAsync(Budget);

            Assert.DoesNotContain(logger.Entries, entry => ReferenceEquals(entry.Exception, failure));
            Assert.Equal("作品301", Assert.Single(vm.RecentBrowsed).Anime.Title);
            Assert.Null(vm.ErrorMessage);
        }
        finally
        {
            vm.SuspendPlanDetails();
            vm.Theme.CancelLoad();
            detail.TrySetResult(null);
            await Task.WhenAll(oldLoad, oldTheme, replacement, vm.Theme.PendingLoad).WaitAsync(Budget);
        }
    }

    private async Task LoggingSeedPlanAsync()
    {
        await new ActionCenterService(DbFactory).UpsertPlanAsync(80, "本地计划", AnimePlanPriority.Normal, null, 0);
        await new TrackingService(DbFactory).SetStatusAsync(80, AnimeTrackingStatus.PlanToWatch);
    }

    private static void LoggingAssertFailure(RecordingLogger logger, Exception failure, LogLevel level)
    {
        var entry = Assert.Single(logger.Entries, row => ReferenceEquals(row.Exception, failure));
        Assert.Equal(level, entry.Level);
    }
}
