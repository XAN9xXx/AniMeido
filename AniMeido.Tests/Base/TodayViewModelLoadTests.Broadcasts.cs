using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

public sealed partial class TodayViewModelLoadTests
{
    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(null, true)]
    public void HasAiredBy_UsesInclusivePremiereDateAndKeepsMissingDates(int? airDateOffset, bool expected)
    {
        var date = new DateOnly(2026, 10, 6);
        var anime = new Anime(1, "首播日期边界", null, [],
            airDateOffset is { } offset ? date.AddDays(offset) : null,
            null, string.Empty, 2026, 10);

        Assert.Equal(expected, TodayBroadcastWeek.HasAiredBy(anime, date));
    }

    [Fact]
    public void HasAiredBy_PremiereOnThirdDayIsExcludedOnlyBeforeThatDay()
    {
        var today = new DateOnly(2026, 10, 4);
        var anime = new Anime(1, "第三天首播", null, [], today.AddDays(2),
            null, string.Empty, 2026, 10);

        Assert.Equal(new[] { false, false, true, true, true, true, true },
            Enumerable.Range(0, 7).Select(offset => TodayBroadcastWeek.HasAiredBy(anime, today.AddDays(offset))));
    }

    [Fact]
    public async Task Load_FiltersTodayBroadcastsAndSummaryByPremiereDate()
    {
        await RunProductionMigrationAsync();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var weekday = AnimeListPresentation.ToBangumiWeekday(today.DayOfWeek);
        Anime Item(int id, DateOnly? airDate) => new(
            id, $"作品{id}", null, [], airDate, null,
            string.Empty, today.Year, today.Month, weekday);
        var source = new OfflineSource
        {
            Schedule = [Item(1, today.AddDays(-1)), Item(2, today),
                Item(3, today.AddDays(1)), Item(4, null)],
        };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        foreach (var anime in source.Schedule)
            await page.Tracking.SetStatusAsync(anime.ID, AnimeTrackingStatus.Following);
        var vm = page.ViewModel;

        await vm.LoadAsync();
        await vm.Theme.PendingLoad;

        Assert.Equal(new[] { 1, 2, 4 }, vm.AllBroadcasts.Select(anime => anime.ID));
        Assert.Equal(new[] { 1, 2, 4 }, vm.PersonalBroadcasts.Select(entry => entry.Anime.ID));
        Assert.Equal(new[] { 1, 2, 4 }, vm.BroadcastDays[0].Items.Select(anime => anime.ID));
        Assert.Equal("今天有 3 部你标记的作品放送。", vm.BroadcastMessage);
        Assert.Empty(vm.NextBroadcastText);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task WeekStrip_UsesEachDaysDateAndSkipsPrePremiereNextBroadcast()
    {
        await RunProductionMigrationAsync();
        var today = DateOnly.FromDateTime(DateTime.Today);
        // 同一个首播日期配合七个不同星期，确认每格用自己的日期，而不是统一用今天。
        var source = new OfflineSource
        {
            Schedule = Enumerable.Range(0, 7).Select(offset => new Anime(
                offset + 1, $"作品{offset + 1}", null, [], today.AddDays(2), null,
                string.Empty, today.Year, today.Month,
                AnimeListPresentation.ToBangumiWeekday(today.AddDays(offset).DayOfWeek))).ToList(),
        };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        foreach (var anime in source.Schedule)
            await page.Tracking.SetStatusAsync(anime.ID, AnimeTrackingStatus.Following);
        var vm = page.ViewModel;

        await vm.LoadAsync();
        await vm.Theme.PendingLoad;

        Assert.Empty(vm.AllBroadcasts);
        Assert.Empty(vm.PersonalBroadcasts);
        Assert.Equal(7, vm.BroadcastDays.Count);
        for (var offset = 0; offset < 7; offset++)
        {
            var items = vm.BroadcastDays[offset].Items;
            if (offset < 2)
                Assert.Empty(items);
            else
                Assert.Equal(offset + 1, Assert.Single(items).ID);
        }
        Assert.Equal("今天没有你标记的作品放送。", vm.BroadcastMessage);
        Assert.Equal($"预计下次：{vm.BroadcastDays[2].Label} · 作品3", vm.NextBroadcastText);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public void WeekStrip_CrossesSundayAndNewYearWithoutTreatingTheNextWeekdayAsAlreadyAired()
    {
        var sunday = new DateOnly(2023, 12, 31);
        var monday = new Anime(1, "新年首播", null, [], sunday.AddDays(1), null, "", 2024, 1, Weekday: 1);
        var later = monday with { ID = 2, AirDate = sunday.AddDays(8) };
        var week = TodayBroadcastWeek.Create(sunday, [later, monday], new HashSet<int> { 1, 2 }, 0, false);

        Assert.Equal(new[] { "12/31", "1/1", "1/2", "1/3", "1/4", "1/5", "1/6" },
            week.Days.Select(day => day.ShortDate));
        Assert.Same(monday, Assert.Single(week.Days[1].Items));
        Assert.Equal($"预计下次：明天 {week.Days[1].Label} · 新年首播", week.NextBroadcast);
        Assert.Same(monday, Assert.Single(TodayBroadcastWeek.AiringOn([later, monday], sunday.AddDays(1))));
    }

    [Fact]
    public async Task SlowScheduleShowsDatesBeforeCountsAndThenSummarizesTheNextPersonalBroadcasts()
    {
        await RunProductionMigrationAsync();
        var response = NewCompletion<List<Anime>>();
        var source = new OfflineSource { ScheduleRequest = _ => response.Task };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        foreach (var id in new[] { 1, 2, 3 })
            await page.Tracking.SetStatusAsync(id, AnimeTrackingStatus.Following);
        await page.Tracking.SetStatusAsync(4, AnimeTrackingStatus.Completed);
        var vm = page.ViewModel;
        var datesPublished = NewCompletion();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.BroadcastDays)) datesPublished.TrySetResult();
        };

        var loading = page.LoadAsync();
        try
        {
            await datesPublished.Task.WaitAsync(Budget);
            Assert.False(loading.IsCompleted);
            Assert.Equal(7, vm.BroadcastDays.Count);
            Assert.Equal("今天", vm.BroadcastDays[0].DisplayLabel);
            Assert.All(vm.BroadcastDays, day =>
            {
                Assert.Empty(day.CountText);
                Assert.Equal($"{day.DisplayLabel}，{day.ShortDate}", day.Description);
            });

            var tomorrow = DateOnly.FromDateTime(DateTime.Today).AddDays(1);
            Anime AiringTomorrow(int id) => Broadcast(id) with
            {
                AirDate = tomorrow,
                Weekday = AnimeListPresentation.ToBangumiWeekday(tomorrow.DayOfWeek),
            };
            response.SetResult([AiringTomorrow(3), AiringTomorrow(4), AiringTomorrow(2), AiringTomorrow(1)]);
            await loading.WaitAsync(Budget);

            Assert.True(vm.HasNoBroadcasts);
            Assert.False(vm.HasBroadcasts);
            Assert.True(vm.HasNextBroadcast);
            Assert.Equal("今天，0 部", vm.BroadcastDays[0].Description);
            var next = vm.BroadcastDays[1];
            Assert.True(next.HasBroadcasts);
            Assert.Equal("3 部", next.CountText);
            Assert.Equal(new[] { "作品3", "作品2" }, next.PreviewTitles);
            Assert.Equal($"{next.Label}，3 部：作品3、作品2、作品1", next.Description);
            Assert.Equal($"预计下次：明天 {next.Label} · 作品3 等 3 部", vm.NextBroadcastText);
        }
        finally
        {
            response.TrySetResult([]);
            await loading.WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task StatusChangeDuringScheduleLoadStartsANewVisitAndIgnoresLateSuccess()
    {
        await RunProductionMigrationAsync();
        var slow = NewCompletion<List<Anime>>();
        var plansReady = NewCompletion();
        int reads = 0;
        var source = new OfflineSource
        {
            ScheduleRequest = _ => Interlocked.Increment(ref reads) == 1
                ? slow.Task : Task.FromResult(new List<Anime> { Broadcast(2) }),
        };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        await page.Tracking.SetStatusAsync(1, AnimeTrackingStatus.Following);
        var vm = page.ViewModel;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.PlansReady) && vm.PlansReady) plansReady.TrySetResult();
        };

        var original = vm.LoadAsync();
        var originalTheme = vm.Theme.PendingLoad;
        try
        {
            await plansReady.Task.WaitAsync(Budget);
            Assert.True(vm.IsLoading);
            Assert.Equal(7, vm.BroadcastDays.Count);
            Assert.All(vm.BroadcastDays, day => Assert.True(day.Pending));
            await page.Tracking.SetStatusAsync(2, AnimeTrackingStatus.Watching);
            await vm.RefreshAfterStatusChangeAsync().WaitAsync(Budget);

            Assert.False(original.IsCompleted);
            Assert.False(vm.IsLoading);
            Assert.False(vm.IsLoadInterrupted);
            var current = Assert.Single(vm.PersonalBroadcasts);
            Assert.Equal(2, current.Anime.ID);
            Assert.Equal("追番中", current.Badge);

            slow.SetResult([Broadcast(1)]);
            await original.WaitAsync(Budget);
            Assert.Same(current, Assert.Single(vm.PersonalBroadcasts));
            Assert.Equal(2, Assert.Single(vm.AllBroadcasts).ID);
            Assert.False(vm.IsLoadInterrupted);
            Assert.Equal(2, reads);
        }
        finally
        {
            slow.TrySetResult([]);
            vm.Theme.CancelLoad();
            await Task.WhenAll(original, originalTheme, vm.Theme.PendingLoad).WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task StatusRefreshReusesUnchangedCardsAndUpdatesBadgesAndEmptyStateWithoutRefetching()
    {
        await RunProductionMigrationAsync();
        var reads = 0;
        var source = new OfflineSource
        {
            ScheduleRequest = _ =>
            {
                reads++;
                return Task.FromResult(new List<Anime> { Broadcast(1), Broadcast(2) });
            },
        };
        using var page = new TodayPageFixture<OfflineSource>(DbFactory, source);
        await page.Tracking.SetStatusAsync(1, AnimeTrackingStatus.Following);
        await page.LoadAsync();

        var vm = page.ViewModel;
        var cards = vm.PersonalBroadcasts;
        Assert.True(vm.HasBroadcasts);
        var followed = Assert.Single(cards);
        Assert.True(followed.HasBadge);
        Assert.Equal("关注中", followed.Badge);
        await vm.RefreshAfterStatusChangeAsync().WaitAsync(Budget);
        Assert.Same(cards, vm.PersonalBroadcasts);

        await page.Tracking.SetStatusAsync(1, AnimeTrackingStatus.Watching);
        await vm.RefreshAfterStatusChangeAsync().WaitAsync(Budget);
        Assert.Equal("追番中", Assert.Single(vm.PersonalBroadcasts).Badge);
        Assert.Equal("今天有 1 部你标记的作品放送。", vm.BroadcastMessage);
        Assert.False(vm.HasNextBroadcast);

        await page.Tracking.SetStatusAsync(1, AnimeTrackingStatus.Blocked);
        await vm.RemoveBlockedEntriesAsync().WaitAsync(Budget);
        Assert.Equal(2, Assert.Single(vm.AllBroadcasts).ID);
        Assert.True(vm.HasNoBroadcasts);
        Assert.False(vm.HasBroadcastDays);
        Assert.Equal("还没有追番、补番或关注的作品。", vm.BroadcastMessage);
        Assert.Equal(1, reads);
    }
}
