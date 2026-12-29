using AniMeido.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

[Collection(CurrentSeasonSessionCollection.Name)]
public sealed partial class TodayViewModelLoadTests : DbTestBase
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    public TodayViewModelLoadTests() => CurrentSeasonViewModel.ResetTimeMachineSession();

    [Fact]
    public async Task CalendarTvOnlyGrouping_DoesNotFilterTodayBroadcasts()
    {
        await RunProductionMigrationAsync();
        var today = AnimeListPresentation.ToBangumiWeekday(DateTime.Today.DayOfWeek);
        Anime Item(int id, AnimeMediaFormat format, int weekday) => new(
            id, $"作品{id}", null, [], DateOnly.FromDateTime(DateTime.Today), null,
            string.Empty, DateTime.Today.Year, DateTime.Today.Month, weekday, MediaFormat: format);
        var source = new OfflineSource
        {
            Schedule = [Item(1, AnimeMediaFormat.Television, today),
                Item(2, AnimeMediaFormat.Ona, today),
                Item(3, AnimeMediaFormat.Ova, today),
                Item(4, AnimeMediaFormat.Movie, today),
                Item(5, AnimeMediaFormat.Unknown, today),
                Item(6, AnimeMediaFormat.Television, today % 7 + 1)],
        };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        var calendar = new CurrentSeasonViewModel(source, page.Tracking, page.FeatureState, NullLogger.Instance);
        await calendar.LoadSeasonalAnimeCommand.ExecuteAsync(null);
        await calendar.PendingOthersLoad;
        Assert.Equal(1, Assert.Single(calendar.VisibleEntries).Anime.ID);
        calendar.SelectDay(CalendarDay.OtherKey);
        Assert.Equal(new[] { 2, 3, 4, 5 }, calendar.VisibleEntries.Select(entry => entry.Anime.ID));

        var vm = page.ViewModel;
        await LoadAndDrainThemeAsync(vm);

        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, vm.AllBroadcasts.Select(anime => anime.ID));
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task DetailFailure_StillShowsLocalPlansWithoutCover()
    {
        // 离线且没有详情缓存时，封面拿不到，但本地补番计划必须照常显示。
        await RunProductionMigrationAsync();
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, new OfflineSource());
        await page.ActionCenter.UpsertPlanAsync(80, "离线老番", AnimePlanPriority.Normal, null, 0);
        await page.Tracking.SetStatusAsync(80, AnimeTrackingStatus.PlanToWatch);
        var vm = page.ViewModel;

        await LoadAndDrainThemeAsync(vm);

        var entry = Assert.Single(vm.Plans);
        Assert.Equal(80, entry.Plan.AnimeId);
        Assert.Null(entry.Anime);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task NewCatchUpStatusAfterFirstLoad_AppearsOnNextLoad()
    {
        await RunProductionMigrationAsync();
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, new OfflineSource());
        await page.ActionCenter.UpsertPlanAsync(80, "原有计划", AnimePlanPriority.Normal, null, 0);
        await page.Tracking.SetStatusAsync(80, AnimeTrackingStatus.PlanToWatch);
        var vm = page.ViewModel;

        await LoadAndDrainThemeAsync(vm);
        Assert.Single(vm.Plans);

        // 关注管理新增补番状态时没有对应计划记录；下一次加载必须补齐。
        await page.Tracking.SetStatusAsync(81, AnimeTrackingStatus.PlanToWatch);
        await LoadAndDrainThemeAsync(vm);

        Assert.Equal(2, vm.Plans.Count);
        Assert.Contains(vm.Plans, entry => entry.Plan.AnimeId == 81);
        Assert.Equal(2, (await page.ActionCenter.GetPlansAsync()).Count);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MissingPlanTitleArrivingLateCannotOverrideANewerPlanOrStatus(bool edit, bool complete)
    {
        await RunProductionMigrationAsync();
        var entered = NewCompletion();
        var reply = NewCompletion<Anime?>();
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, new OfflineSource
        {
            DetailRequest = (_, _) => { entered.TrySetResult(); return reply.Task; },
        });
        await page.Tracking.SetStatusAsync(81, AnimeTrackingStatus.PlanToWatch);
        var loading = page.ViewModel.RefreshAfterStatusChangeAsync();
        try
        {
            await entered.Task.WaitAsync(Budget);
            if (edit)
                await page.ActionCenter.UpsertPlanAsync(81, "周末看", AnimePlanPriority.High, new DateOnly(2027, 1, 2), 7);
            if (complete)
                await page.Tracking.SetStatusAsync(81, AnimeTrackingStatus.Completed);
            var expected = await page.ActionCenter.GetPlansAsync(includeArchived: true);

            reply.SetResult(Broadcast(81));
            await loading.WaitAsync(Budget);
            Assert.Equal(expected, await page.ActionCenter.GetPlansAsync(includeArchived: true));
            Assert.Equal(expected.Where(p => p.ArchivedAt is null), page.ViewModel.Plans.Select(entry => entry.Plan));
        }
        finally
        {
            reply.TrySetResult(null);
            await loading.WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task Reload_KeepsPlanCollectionWhenNothingChanged()
    {
        // 整体替换计划集合会重建全部卡片并收起卡包；内容没变时必须保留原集合。
        await RunProductionMigrationAsync();
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, new OfflineSource());
        await page.Tracking.SetStatusAsync(80, AnimeTrackingStatus.PlanToWatch);
        var vm = page.ViewModel;

        await LoadAndDrainThemeAsync(vm);
        var plans = vm.Plans;
        await LoadAndDrainThemeAsync(vm);

        Assert.Same(plans, vm.Plans);
        Assert.Single(vm.Plans);
    }

    [Fact]
    public async Task RefreshAfterStatusChange_ShowsNewPlan()
    {
        await RunProductionMigrationAsync();
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, new OfflineSource());
        await page.Tracking.SetStatusAsync(80, AnimeTrackingStatus.PlanToWatch);
        var vm = page.ViewModel;
        await LoadAndDrainThemeAsync(vm);

        // 今日主题里点“补番”会写入补番状态并建立计划。
        await page.Tracking.SetStatusAsync(81, AnimeTrackingStatus.PlanToWatch);
        await vm.RefreshAfterStatusChangeAsync();

        Assert.Equal(2, vm.Plans.Count);
        Assert.Contains(vm.Plans, entry => entry.Plan.AnimeId == 81);
    }

    [Fact]
    public async Task CancelledLoad_IsReportedAsInterruptedUntilNextFullLoad()
    {
        // 离开页面会取消主加载；按原实例返回时靠这个标记决定是否重新加载。
        await RunProductionMigrationAsync();
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, new OfflineSource());
        var vm = page.ViewModel;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await LoadAndDrainThemeAsync(vm, cancellation.Token);
        Assert.True(vm.IsLoadInterrupted);

        await LoadAndDrainThemeAsync(vm);
        Assert.False(vm.IsLoadInterrupted);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("metadata")]
    [InlineData("json")]
    [InlineData("invalid")]
    public async Task LateScheduleFailure_DoesNotChangeReplacementLoadErrorOrBroadcastSummary(string failure)
    {
        await RunProductionMigrationAsync();
        var oldStarted = NewCompletion();
        var replacementStarted = NewCompletion();
        var oldSchedule = NewCompletion<List<Anime>>();
        var replacementSchedule = NewCompletion<List<Anime>>();
        var calls = 0;
        var source = new OfflineSource
        {
            ScheduleRequest = _ =>
            {
                if (++calls == 1)
                {
                    oldStarted.TrySetResult();
                    return oldSchedule.Task;
                }
                replacementStarted.TrySetResult();
                return replacementSchedule.Task;
            },
        };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        await page.Tracking.SetStatusAsync(2, AnimeTrackingStatus.Following);
        var vm = page.ViewModel;
        using var cancellation = new CancellationTokenSource();
        var oldLoad = vm.LoadAsync(cancellation.Token);
        Task replacement = Task.CompletedTask;
        try
        {
            await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            replacement = vm.LoadAsync();
            await replacementStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // 已发出的旧请求故意不理会取消，并在新加载开始之后失败。
            oldSchedule.SetException(LoadFailure(failure));
            await oldLoad;

            Assert.Null(vm.ErrorMessage);
            Assert.True(vm.IsLoading);
            Assert.True(vm.IsLoadInterrupted);
        }
        finally
        {
            oldSchedule.TrySetResult([]);
            replacementSchedule.TrySetResult([Broadcast(2)]);
            await Task.WhenAll(oldLoad, replacement);
            vm.Theme.CancelLoad();
            await vm.Theme.PendingLoad;
        }

        Assert.Equal(2, Assert.Single(vm.AllBroadcasts).ID);
        Assert.Equal(2, Assert.Single(vm.PersonalBroadcasts).Anime.ID);
        Assert.Equal("今天有 1 部你标记的作品放送。", vm.BroadcastMessage);
        Assert.Equal(7, vm.BroadcastDays.Count);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsLoading);
        Assert.False(vm.IsLoadInterrupted);
    }

    [Fact]
    public async Task CancelledLoad_LateScheduleFailureKeepsInterruptionWithoutShowingAnError()
    {
        await RunProductionMigrationAsync();
        var started = NewCompletion();
        var schedule = NewCompletion<List<Anime>>();
        var source = new OfflineSource
        {
            ScheduleRequest = _ =>
            {
                started.TrySetResult();
                return schedule.Task;
            },
        };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        var vm = page.ViewModel;
        using var cancellation = new CancellationTokenSource();
        var loading = vm.LoadAsync(cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            schedule.SetException(new HttpRequestException("late cancelled schedule"));
            await loading;

            Assert.Null(vm.ErrorMessage);
            Assert.True(vm.IsLoadInterrupted);
            Assert.False(vm.IsLoading);
        }
        finally
        {
            schedule.TrySetResult([]);
            await loading;
            vm.Theme.CancelLoad();
            await vm.Theme.PendingLoad;
        }
    }

    [Theory]
    [InlineData("http")]
    [InlineData("metadata")]
    [InlineData("json")]
    [InlineData("invalid")]
    public async Task ReentrantReplacement_OldSynchronousSourceFailureCannotPublishOuterError(string failure)
    {
        await RunProductionMigrationAsync();
        var replacementSchedule = NewCompletion<List<Anime>>();
        var source = new OfflineSource();
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        await page.Tracking.SetStatusAsync(2, AnimeTrackingStatus.Following);
        var vm = page.ViewModel;
        var calls = 0;
        Task replacement = Task.CompletedTask;
        source.ScheduleRequest = _ =>
        {
            if (++calls != 1)
                return replacementSchedule.Task;

            // 数据源可以在返回 Task 前同步失败；替代加载已接管页面时，外层 catch 也要守住所有权。
            replacement = vm.LoadAsync();
            throw LoadFailure(failure);
        };
        try
        {
            await vm.LoadAsync();

            Assert.Equal(2, calls);
            Assert.True(vm.IsLoading);
            Assert.True(vm.IsLoadInterrupted);
            Assert.Null(vm.ErrorMessage);
        }
        finally
        {
            replacementSchedule.TrySetResult([Broadcast(2)]);
            await replacement;
            vm.Theme.CancelLoad();
            await vm.Theme.PendingLoad;
        }
        Assert.Equal(2, Assert.Single(vm.AllBroadcasts).ID);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsLoading);
        Assert.False(vm.IsLoadInterrupted);
    }

    private static async Task LoadAndDrainThemeAsync(
        TodayViewModel viewModel,
        CancellationToken cancellationToken = default)
    {
        var loading = viewModel.LoadAsync(cancellationToken);
        var theme = viewModel.Theme.PendingLoad;
        try
        {
            await loading.WaitAsync(Budget);
        }
        finally
        {
            viewModel.Theme.CancelLoad();
            await Task.WhenAll(loading, theme).WaitAsync(Budget);
        }
    }

    private static TaskCompletionSource NewCompletion()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource<T> NewCompletion<T>()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Anime Broadcast(int id) => new(
        id, $"作品{id}", null, [], DateOnly.FromDateTime(DateTime.Today), null,
        string.Empty, DateTime.Today.Year, DateTime.Today.Month,
        AnimeListPresentation.ToBangumiWeekday(DateTime.Today.DayOfWeek));

    private static Exception LoadFailure(string kind) => kind switch
    {
        "http" => new HttpRequestException("late schedule failure"),
        "metadata" => new MetadataServiceException("late schedule failure"),
        "json" => new System.Text.Json.JsonException("late schedule failure"),
        "invalid" => new InvalidOperationException("late schedule failure"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private sealed class OfflineSource : IAnimeDataSource
    {
        public List<Anime> Schedule { get; init; } = [];

        public Func<CancellationToken, Task<List<Anime>>>? ScheduleRequest { get; set; }
        public Func<int, Season, CancellationToken, Task<List<Anime>>>? SeasonRequest { get; init; }
        public Func<int, CancellationToken, Task<Anime?>>? DetailRequest { get; init; }

        private static Task<T> Offline<T>()
            => Task.FromException<T>(new MetadataServiceException("offline"));

        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
            => SeasonRequest?.Invoke(year, season, ct) ?? Offline<List<Anime>>();
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct)
            => ScheduleRequest?.Invoke(ct) ?? Task.FromResult(Schedule);
        public Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct)
            => DetailRequest?.Invoke(animeID, ct) ?? Offline<Anime?>();
        public Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct) => Offline<List<Studio>>();
        public Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct) => Offline<List<Tag>>();
        public Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct) => Offline<List<VoiceActor>>();
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct) => Offline<List<CharacterRole>>();
        public Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct) => Offline<List<PersonWork>>();
        public Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort, CancellationToken ct,
            string? airDateFrom = null, string? airDateTo = null) => Offline<(List<Anime>, int)>();
        public Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(string keyword, int offset, CancellationToken ct)
            => Offline<(List<Anime>, int, int)>();
    }
}
