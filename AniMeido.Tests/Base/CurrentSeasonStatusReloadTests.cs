using AniMeido.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Data.Sqlite;

namespace AniMeido.Tests;

/// <summary>放送日历在拖放结束或返回页面时重新读取本地标记。</summary>
[Collection(CurrentSeasonSessionCollection.Name)]
public sealed class CurrentSeasonStatusReloadTests : DbTestBase
{
    private readonly PersonalFeatureStateStore _featureState;

    private static readonly DateOnly TestDay = new(2026, 9, 18);

    public CurrentSeasonStatusReloadTests()
    {
        _featureState = new PersonalFeatureStateStore(DbFactory);
        CurrentSeasonViewModel.ResetTimeMachineSession();
    }

    [Theory]
    [InlineData(AnimeTrackingStatus.None, "追番", "补番", "关注")]
    [InlineData(AnimeTrackingStatus.Watching, "追番中 ✓", "补番", "关注")]
    [InlineData(AnimeTrackingStatus.PlanToWatch, "追番", "补番中 ✓", "关注")]
    [InlineData(AnimeTrackingStatus.Following, "追番", "补番", "关注中 ✓")]
    [InlineData(AnimeTrackingStatus.Completed, "追番", "补番", "关注")]
    public void QuickMarksShowOnlyTheMatchingCheckAndKeepTheirLabelsWhileSaving(
        AnimeTrackingStatus status, string watch, string plan, string follow)
    {
        var vm = CreateViewModel(new ScheduleSource(), new TrackingService(DbFactory));
        var anime = new Anime(1, "作品", null, [], null, null, "", 2026, 7, 1);
        var daily = new CalendarEntry(anime) { Status = status };
        vm.DailyPick = daily;
        var past = new TimeMachineEntry(1, anime) { Status = status };
        var theme = new TodayThemeItem(anime, "", "", TodayThemeRowKind.Mark) { Status = status };
        foreach (var saving in new[] { false, true, false })
        {
            daily.IsSavingStatus = past.IsSavingStatus = theme.IsSavingStatus = saving;
            Assert.Equal((watch, follow), (vm.DailyPickWatchLabel, vm.DailyPickFollowLabel));
            Assert.Equal((plan, follow), (past.PlanLabel, past.FollowLabel));
            Assert.Equal((plan, follow), (theme.PrimaryLabel, theme.SecondaryLabel));
            Assert.Equal(saving ? .55 : 1, vm.DailyPickActionOpacity);
            Assert.Equal(vm.DailyPickActionOpacity, past.ActionOpacity);
            Assert.Equal(past.ActionOpacity, theme.ActionOpacity);
        }
    }

    [Fact]
    public void SundayIsTheSeventhCalendarDayAndOtherWorksHaveTheirOwnFinalSlot()
    {
        var sunday = new CalendarTestTime(new(2026, 4, 5));
        var vm = new CurrentSeasonViewModel(new ScheduleSource(), new TrackingService(DbFactory),
            _featureState, sunday, NullLogger.Instance);

        Assert.Equal(["周一", "周二", "周三", "周四", "周五", "周六", "周日", "其他"],
            vm.Days.Select(day => day.Label));
        Assert.Equal(7, vm.SelectedWeekday);
        Assert.Equal(7, Assert.Single(vm.Days, day => day.IsToday).Weekday);
        Assert.Equal(CalendarDay.OtherKey, vm.Days[^1].Weekday);
    }

    [Fact]
    public async Task ReloadStatuses_UpdatesOnlyTheDayWhoseDotsChanged()
    {
        await RunProductionMigrationAsync();
        var tracking = new TrackingService(DbFactory);
        await tracking.SetStatusAsync(1, AnimeTrackingStatus.Watching);
        var vm = await LoadAsync(tracking);
        var today = vm.Days.Single(day => day.IsToday);
        Assert.True(Assert.Single(today.Dots).IsWatching);
        var changes = new List<CalendarDay>();
        foreach (var day in vm.Days)
            day.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CalendarDay.Dots)) changes.Add(day);
            };

        await vm.ReloadStatusesAsync();
        vm.SelectDay(CalendarDay.OtherKey);
        vm.SelectDay(today.Weekday);
        Assert.Empty(changes);

        await tracking.SetStatusAsync(1, AnimeTrackingStatus.Following);
        await vm.ReloadStatusesAsync();
        Assert.Same(today, Assert.Single(changes));
        Assert.True(Assert.Single(today.Dots).IsFollowing);
        vm.ShowMineOnly = true;
        Assert.Empty(today.Dots);
        vm.ShowMineOnly = false;
        Assert.True(Assert.Single(today.Dots).IsFollowing);
    }

    [Fact]
    public async Task ReloadStatuses_RestoresAnimeAfterUnblocking()
    {
        // 屏蔽的作品不显示；解除屏蔽后应从原始日程中重新出现，而不是永久丢失。
        await RunProductionMigrationAsync();
        var tracking = new TrackingService(DbFactory);
        await tracking.SetStatusAsync(2, AnimeTrackingStatus.Blocked);
        var vm = await LoadAsync(tracking);
        Assert.Equal("1", vm.TotalCountText);

        await tracking.RemoveStatusAsync(2);
        await vm.ReloadStatusesAsync();

        Assert.Equal("2", vm.TotalCountText);
    }

    [Fact]
    public async Task ReloadStatuses_KeepsExistingStatusesWhenReadFails()
    {
        // 读取失败时保留屏幕上的标记，不能全部显示成“未设置”。
        await RunProductionMigrationAsync();
        var tracking = new TrackingService(DbFactory);
        await tracking.SetStatusAsync(1, AnimeTrackingStatus.Watching);
        var vm = await LoadAsync(tracking);
        Assert.Equal("1", vm.MineCountText);

        // 只释放本测试工厂的连接池，不影响其他并行测试的数据库。
        using (var poolConnection = DbFactory.CreateConnection())
            SqliteConnection.ClearPool(poolConnection);
        CorruptDatabase();
        await vm.ReloadStatusesAsync();

        Assert.Equal("1", vm.MineCountText);
        Assert.Contains(
            vm.VisibleEntries,
            entry => entry.Anime.ID == 1 && entry.Status == AnimeTrackingStatus.Watching);
    }

    [Theory]
    [InlineData(AnimeTrackingStatus.None)]
    [InlineData(AnimeTrackingStatus.Blocked)]
    public async Task ReadDuringSave_CannotClearOrHideANewMark(AnimeTrackingStatus stale)
    {
        await RunProductionMigrationAsync();
        var vm = await LoadAsync(new TrackingService(DbFactory));
        var calendar = vm.VisibleEntries.Single(entry => entry.Anime.ID == 1);
        var past = Assert.Single(vm.TimeMachinePicks);

        // 状态已经发布，但保存尚未结束。此时发起的回读也可能拿到旧值。
        SeasonStatusRead? calendarRead = null;
        SeasonStatusRead? pastRead = null;
        calendar.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(calendar.Status) && calendar.IsSavingStatus)
                calendarRead = vm.BeginStatusRead();
        };
        past.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(past.Status) && past.IsSavingStatus)
                pastRead = vm.BeginStatusRead();
        };

        await vm.ToggleStatusAsync(1, AnimeTrackingStatus.Watching);
        Assert.NotNull(calendarRead);
        vm.ApplyStatuses(new Dictionary<int, AnimeTrackingStatus> { [1] = stale }, calendarRead);
        Assert.Same(calendar, vm.VisibleEntries.Single(entry => entry.Anime.ID == 1));
        Assert.Equal(AnimeTrackingStatus.Watching, calendar.Status);

        await vm.ToggleTimeMachineStatusAsync(101, AnimeTrackingStatus.PlanToWatch);
        Assert.NotNull(pastRead);
        var statuses = new Dictionary<int, AnimeTrackingStatus>
        {
            [1] = AnimeTrackingStatus.Watching,
            [101] = stale,
        };
        vm.ApplyStatuses(statuses, pastRead);

        Assert.Same(past, Assert.Single(vm.TimeMachinePicks));
        Assert.Equal("补番中 ✓", past.PlanLabel);

        // 下一次正常回读仍能接收外部修改。
        statuses[1] = statuses[101] = AnimeTrackingStatus.Following;
        vm.ApplyStatuses(statuses, vm.BeginStatusRead());
        Assert.Equal(AnimeTrackingStatus.Following, calendar.Status);
        Assert.Equal("关注中 ✓", past.FollowLabel);
    }

    [Fact]
    public async Task ClickingAgainWhileSaving_DoesNotPublishASecondMark()
    {
        await RunProductionMigrationAsync();
        var vm = await LoadAsync(new TrackingService(DbFactory));
        var calendar = vm.VisibleEntries.Single(entry => entry.Anime.ID == 1);
        var past = Assert.Single(vm.TimeMachinePicks);
        var clicks = new List<Task>();
        var published = new List<AnimeTrackingStatus>();
        calendar.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(calendar.IsSavingStatus) && calendar.IsSavingStatus)
                clicks.Add(vm.ToggleStatusAsync(1, AnimeTrackingStatus.Following));
            if (args.PropertyName == nameof(calendar.Status))
                published.Add(calendar.Status);
        };
        past.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(past.IsSavingStatus) && past.IsSavingStatus)
                clicks.Add(vm.ToggleTimeMachineStatusAsync(101, AnimeTrackingStatus.Following));
            if (args.PropertyName == nameof(past.Status))
                published.Add(past.Status);
        };

        await vm.ToggleStatusAsync(1, AnimeTrackingStatus.Watching);
        await vm.ToggleTimeMachineStatusAsync(101, AnimeTrackingStatus.PlanToWatch);
        await Task.WhenAll(clicks);

        Assert.Equal(2, clicks.Count);
        Assert.Equal([AnimeTrackingStatus.Watching, AnimeTrackingStatus.PlanToWatch], published);
        Assert.False(calendar.IsSavingStatus);
        Assert.False(past.IsSavingStatus);
    }

    [Fact]
    public async Task ApplyStatuses_KeepsWriteThatStartedDuringTheRead()
    {
        await RunProductionMigrationAsync();
        var vm = await LoadAsync(new TrackingService(DbFactory));

        var snapshot = vm.BeginStatusRead();
        await vm.ToggleStatusAsync(1, AnimeTrackingStatus.Watching);
        vm.ApplyStatuses(new Dictionary<int, AnimeTrackingStatus>(), snapshot);

        Assert.Equal(
            AnimeTrackingStatus.Watching,
            vm.VisibleEntries.Single(item => item.Anime.ID == 1).Status);
    }

    [Fact]
    public async Task FailedWrites_KeepBothMarksAndAllowRetry()
    {
        await RunProductionMigrationAsync();
        var tracking = new TrackingService(DbFactory);
        await tracking.SetStatusAsync(1, AnimeTrackingStatus.Following);
        await tracking.SetStatusAsync(101, AnimeTrackingStatus.Following);
        var vm = await LoadAsync(tracking);
        var calendar = vm.VisibleEntries.Single(entry => entry.Anime.ID == 1);
        var past = Assert.Single(vm.TimeMachinePicks);

        using var connection = DbFactory.CreateConnection();
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TRIGGER reject_plan BEFORE INSERT ON tracking
            WHEN NEW.Status = {(int)AnimeTrackingStatus.PlanToWatch}
            BEGIN SELECT RAISE(ABORT, 'synthetic write failure'); END;
            """;
        await command.ExecuteNonQueryAsync();

        await Assert.ThrowsAsync<SqliteException>(() => vm.ToggleStatusAsync(1, AnimeTrackingStatus.PlanToWatch));
        await Assert.ThrowsAsync<SqliteException>(() => vm.ToggleTimeMachineStatusAsync(101, AnimeTrackingStatus.PlanToWatch));

        Assert.False(calendar.IsSavingStatus);
        Assert.False(past.IsSavingStatus);
        Assert.Equal(AnimeTrackingStatus.Following, calendar.Status);
        Assert.Equal("关注中 ✓", past.FollowLabel);

        await vm.ToggleStatusAsync(1, AnimeTrackingStatus.Following);
        await vm.ToggleTimeMachineStatusAsync(101, AnimeTrackingStatus.Following);
        Assert.Equal(AnimeTrackingStatus.None, calendar.Status);
        Assert.False(past.HasStatus);
        Assert.Equal("0", vm.MineCountText);
        Assert.Empty(await tracking.GetAllTrackingAsync());
    }

    private CurrentSeasonViewModel CreateViewModel(IAnimeDataSource source, TrackingService tracking)
        => new(source, tracking, _featureState, new CalendarTestTime(TestDay), NullLogger.Instance);

    private async Task<CurrentSeasonViewModel> LoadAsync(TrackingService tracking)
    {
        var vm = CreateViewModel(new ScheduleSource(), tracking);
        vm.SetDiscoverCapacity(1);
        await vm.LoadSeasonalAnimeCommand.ExecuteAsync(null);
        await Task.WhenAll(vm.PendingOthersLoad, vm.PendingTimeMachineLoad)
            .WaitAsync(TimeSpan.FromSeconds(10));
        await vm.PendingTimeMachineShownSave.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.HasData);
        return vm;
    }

    private sealed class ScheduleSource : StrictAnimeDataSource
    {
        // 两部作品都排在今天，按天视图的列表里就能看到它们。
        private static readonly int Today =
            AnimeListPresentation.ToBangumiWeekday(TestDay.DayOfWeek);

        public override Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct)
            => Task.FromResult(new List<Anime> { Item(1), Item(2) });

        // 当前季度不补充“其他”，往年同一季给时光机留一部。
        public override Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
            => Task.FromResult<List<Anime>>(year < TestDay.Year ? [Item(101)] : []);

        private static Anime Item(int id) => new(
            id,
            $"作品{id}",
            null,
            [],
            null,
            null,
            string.Empty,
            2026,
            7,
            Today,
            7.0,
            MediaFormat: AnimeMediaFormat.Television);
    }
}
