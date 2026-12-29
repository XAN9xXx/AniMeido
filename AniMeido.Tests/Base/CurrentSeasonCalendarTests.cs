using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

[Collection(CurrentSeasonSessionCollection.Name)]
public sealed class CurrentSeasonCalendarTests
{
    public CurrentSeasonCalendarTests() => CurrentSeasonViewModel.ResetTimeMachineSession();

    private static IReadOnlyList<CalendarEntry> BuildEntries(
        IEnumerable<Anime> schedule,
        IReadOnlyDictionary<int, AnimeTrackingStatus> statuses)
        => BuildEntries(schedule, [], statuses);

    private static IReadOnlyList<CalendarEntry> BuildEntries(
        IEnumerable<Anime> schedule,
        IEnumerable<Anime> catalog,
        IReadOnlyDictionary<int, AnimeTrackingStatus> statuses)
    {
        var calendar = new SeasonCalendar(TimeProvider.System);
        calendar.SetSchedule(schedule);
        calendar.Supplement(catalog);
        calendar.ApplyStatuses(statuses);
        return calendar.Entries;
    }

    [Fact]
    public void UnblockingRestoresTheRefinedEntryButANewScheduleDoesNotCarryOverTheOldCatalog()
    {
        var calendar = new SeasonCalendar(TimeProvider.System);
        calendar.SetSchedule([Item(1, 4, 7.0) with { MediaFormat = AnimeMediaFormat.Unknown }]);
        calendar.Supplement([Item(1, 1, 8.0), Movie(2, null)]);
        calendar.ApplyStatuses(new Dictionary<int, AnimeTrackingStatus> { [1] = AnimeTrackingStatus.Blocked });
        var movie = Assert.Single(calendar.Entries);

        calendar.ApplyStatuses(new Dictionary<int, AnimeTrackingStatus>(), new(0, new HashSet<int>()));
        Assert.Equal([1, 2], calendar.Entries.Select(entry => entry.Anime.ID));
        Assert.Equal(4, calendar.Entries[0].DayKey);
        Assert.Same(movie, calendar.Entries[1]);

        calendar.SetSchedule([Item(3, 5, 5.0)]);
        calendar.ApplyStatuses(new Dictionary<int, AnimeTrackingStatus>());
        Assert.Equal(3, Assert.Single(calendar.Entries).Anime.ID);
    }

    [Fact]
    public void SearchingAcrossDaysMatchesTrimmedTitlesWithoutReintroducingBlockedWorks()
    {
        var calendar = new SeasonCalendar(TimeProvider.System);
        calendar.SetSchedule([
            Item(1, 7, 8) with { Title = "Alpha" },
            Item(2, 1, 9) with { Title = "ALPHA blocked" },
            Item(3, 1, 7) with { Title = "Beta" },
        ]);
        calendar.Supplement([Movie(4, null) with { Title = "Alpha Movie" }]);
        calendar.ApplyStatuses(new Dictionary<int, AnimeTrackingStatus> { [2] = AnimeTrackingStatus.Blocked });

        var results = new CalendarProjection(calendar, CalendarCatalogState.Loaded, 1, " alpha ", mineOnly: false);

        Assert.Equal([1, 4], results.Ordered(CalendarSort.Title).Select(entry => entry.Anime.ID));
        Assert.Equal("0 / 1 部", results.CountText(1));
        Assert.Equal("1 / 1 部", results.CountText(7));
        Assert.Equal("1 / 1 部", results.CountText(CalendarDay.OtherKey));
    }

    [Fact]
    public void BuildEntries_ExcludesBlockedAndCarriesLocalStatus()
    {
        var entries = BuildEntries(
            [Item(1, 4, 7.0), Item(2, 4, 8.0), Item(3, 5, 6.0)],
            new Dictionary<int, AnimeTrackingStatus>
            {
                [1] = AnimeTrackingStatus.Watching,
                [2] = AnimeTrackingStatus.Blocked,
            });

        Assert.Equal(new[] { 1, 3 }, entries.Select(entry => entry.Anime.ID));
        Assert.Equal(AnimeTrackingStatus.Watching, entries[0].Status);
        Assert.Equal(AnimeTrackingStatus.None, entries[1].Status);
    }

    [Fact]
    public void Order_PutsMarkedFirstThenScoreWithUnscoredLast()
    {
        var entries = BuildEntries(
            [Item(1, 4, 8.5), Item(2, 4, null), Item(3, 4, 6.0), Item(4, 4, 7.0)],
            new Dictionary<int, AnimeTrackingStatus>
            {
                [3] = AnimeTrackingStatus.Following,
            });

        var ordered = CalendarProjection.Order(entries, CalendarSort.Score);

        Assert.Equal(new[] { 3, 1, 4, 2 }, ordered.Select(entry => entry.Anime.ID));
    }

    [Fact]
    public void RankTimeMachine_KeepsMarkedWithStatusAndDropsBlockedOrUnscored()
    {
        // 时光机保留已标记的作品并显示状态；屏蔽的与没有评分的不显示。
        var ranked = CurrentSeasonViewModel.RankTimeMachine(
            [Item(1, 1, 7.5), Item(2, 2, 8.8), Item(3, 3, null), Item(4, 4, 9.1), Item(5, 5, 8.0)],
            new Dictionary<int, AnimeTrackingStatus>
            {
                [2] = AnimeTrackingStatus.Completed,
                [4] = AnimeTrackingStatus.Blocked,
            });

        Assert.Equal(new[] { 2, 5, 1 }, ranked.Select(entry => entry.Anime.ID));
        Assert.Equal(new[] { 1, 2, 3 }, ranked.Select(entry => entry.Rank));
        Assert.Equal(AnimeTrackingStatus.Completed, ranked[0].Status);
        Assert.True(ranked[0].HasStatus);
        Assert.False(ranked[1].HasStatus);
    }

    [Fact]
    public void DuplicateBroadcastAndCatalogRowsKeepFirstDatesAndFormatsAndOnlyAddUnscheduledWorksOnce()
    {
        var first = Item(1, 4, 7.0) with { MediaFormat = AnimeMediaFormat.Unknown };
        var entries = BuildEntries([first, Item(1, 2, 9.0)],
            [Item(1, 3, 8.0), Movie(1, null), Movie(10, new DateOnly(2026, 8, 7)), Movie(10, null)],
            new Dictionary<int, AnimeTrackingStatus>());

        Assert.Equal([1, 10], entries.Select(entry => entry.Anime.ID));
        Assert.Equal(4, entries[0].DayKey);
        Assert.Equal(7.0, entries[0].Anime.Score);
        Assert.Equal(new DateOnly(2026, 8, 7), entries[1].Anime.AirDate);
    }

    [Theory]
    [InlineData(AnimeMediaFormat.Television, false)]
    [InlineData(AnimeMediaFormat.Ona, true)]
    [InlineData(AnimeMediaFormat.Ova, true)]
    [InlineData(AnimeMediaFormat.Movie, true)]
    [InlineData(AnimeMediaFormat.Unknown, true)]
    public void BuildEntries_OnlyConfirmedTvUsesWeekday(AnimeMediaFormat format, bool isOther)
    {
        var entry = Assert.Single(BuildEntries(
            [Item(1, 4, 7.0) with { MediaFormat = format }],
            new Dictionary<int, AnimeTrackingStatus>()));

        Assert.Equal(isOther, entry.IsOther);
        Assert.Equal(isOther ? CalendarDay.OtherKey : 4, entry.DayKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(8)]
    public void BuildEntries_TvWithoutValidWeekdayGoesToOther(int? weekday)
    {
        var entry = Assert.Single(BuildEntries(
            [Item(1, 4, 7.0) with { Weekday = weekday }],
            new Dictionary<int, AnimeTrackingStatus>()));

        Assert.True(entry.IsOther);
        Assert.Equal(CalendarDay.OtherKey, entry.DayKey);
    }

    [Fact]
    public void ResolveScheduleFormats_PreservesCalendarDataAndDoesNotMutateSource()
    {
        var calendar = Item(1, 4, 7.0) with { MediaFormat = AnimeMediaFormat.Unknown };
        var catalog = Item(1, 1, 9.0) with { AirDate = new DateOnly(2026, 7, 20) };
        var resolved = Assert.Single(BuildEntries([calendar], [catalog],
            new Dictionary<int, AnimeTrackingStatus>())).Anime;

        Assert.Equal(calendar with { MediaFormat = AnimeMediaFormat.Television }, resolved);
        Assert.Equal(AnimeMediaFormat.Unknown, calendar.MediaFormat);
        Assert.Equal(4, resolved.Weekday);
        Assert.Equal(7.0, resolved.Score);
    }

    [Fact]
    public void ResolveScheduleFormats_MissingAndUnknownCatalogFormatsAreNotGuessed()
    {
        var schedule = new[]
        {
            Item(1, 4, 7.0) with { MediaFormat = AnimeMediaFormat.Unknown },
            Item(2, 4, 7.0) with { MediaFormat = AnimeMediaFormat.Unknown },
            Item(3, 4, 7.0),
        };
        var entries = BuildEntries(schedule,
            [schedule[0], schedule[2] with { MediaFormat = AnimeMediaFormat.Unknown }],
            new Dictionary<int, AnimeTrackingStatus>());

        Assert.Equal(new[] { 1, 2 }, entries.Where(entry => entry.IsOther).Select(entry => entry.Anime.ID));
        Assert.Equal(3, Assert.Single(entries, entry => !entry.IsOther).Anime.ID);
    }

    [Fact]
    public void BuildEntries_DeduplicatesCalendarAndCatalogAndKeepsUnscheduledTvInOther()
    {
        var entries = BuildEntries(
            [Item(1, 4, 7.0)],
            [Item(1, 4, 7.0), Item(2, 4, 7.0)],
            new Dictionary<int, AnimeTrackingStatus>());

        Assert.Equal(2, entries.Count);
        Assert.False(entries[0].IsOther);
        Assert.True(entries[1].IsOther);
    }

    [Fact]
    public void UpdateAnime_NotifiesFormatAndGroupingWithoutReplacingStatusState()
    {
        var anime = Item(1, 4, 7.0) with { MediaFormat = AnimeMediaFormat.Unknown };
        var entry = new CalendarEntry(anime, isOther: true)
        {
            Status = AnimeTrackingStatus.Following,
            IsSavingStatus = true,
        };
        var changed = new List<string?>();
        entry.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.True(entry.UpdateAnime(anime with { MediaFormat = AnimeMediaFormat.Television }, isOther: false));

        Assert.Contains(nameof(CalendarEntry.Anime), changed);
        Assert.Contains(nameof(CalendarEntry.DayKey), changed);
        Assert.Contains(nameof(CalendarEntry.ShelfBadgeText), changed);
        Assert.Contains(nameof(CalendarEntry.ShowWatchAction), changed);
        Assert.Equal(4, entry.DayKey);
        Assert.Null(entry.ShelfBadgeText);
        Assert.True(entry.IsSavingStatus);
        Assert.Equal(AnimeTrackingStatus.Following, entry.Status);
    }

    [Fact]
    public void Others_AreOrderedByDate()
    {
        // “其他”固定按上映日期排列，没有日期的放最后。
        var entries = BuildEntries(
            [Item(1, 1, 7.0)],
            [Movie(10, null, 9.5), Movie(11, new DateOnly(2026, 9, 1), 9.0), Movie(12, new DateOnly(2026, 7, 20), 8.0)],
            new Dictionary<int, AnimeTrackingStatus>());

        var ordered = CalendarProjection.OrderOthers(entries.Where(entry => entry.IsOther));

        Assert.Equal(new[] { 12, 11, 10 }, ordered.Select(entry => entry.Anime.ID));
    }

    [Fact]
    public void Others_PutWatchingAndFollowingFirstThenDateAndTitle()
    {
        var entries = BuildEntries(
            [],
            [Movie(10, null), Movie(11, new DateOnly(2026, 9, 1)),
                Movie(12, new DateOnly(2026, 7, 20)), Movie(13, new DateOnly(2026, 8, 1)),
                Movie(14, new DateOnly(2026, 11, 1)), Movie(15, new DateOnly(2026, 8, 1))],
            new Dictionary<int, AnimeTrackingStatus>
            {
                [10] = AnimeTrackingStatus.Watching,
                [13] = AnimeTrackingStatus.Following,
                [14] = AnimeTrackingStatus.Watching,
                [15] = AnimeTrackingStatus.Following,
            });

        var ordered = CalendarProjection.OrderOthers(entries);

        Assert.Equal(new[] { 13, 15, 14, 10, 12, 11 }, ordered.Select(entry => entry.Anime.ID));
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(0, false, true)]
    [InlineData(-1, false, true)]
    [InlineData(null, false, false)]
    public void CalendarEntry_NotYetAiredRequiresKnownFutureDate(
        int? airDateOffset, bool expectedBadge, bool expectedReleased)
    {
        var clock = new CalendarTestTime(new DateOnly(2026, 9, 18));
        var today = clock.Today;
        var anime = Item(1, 4, 7.0) with
        {
            AirDate = airDateOffset is { } offset ? today.AddDays(offset) : null,
        };
        var entry = new CalendarEntry(anime, isOther: false, clock);
        var other = new CalendarEntry(anime with { MediaFormat = AnimeMediaFormat.Movie }, isOther: true, clock);

        Assert.Equal(expectedBadge, entry.IsNotYetAired);
        Assert.Equal(expectedBadge, other.IsNotYetAired);
        // 无日期既不显示“未开播”，也不改变原来的“未上映”语义。
        Assert.Equal(expectedReleased, entry.IsReleased);
        Assert.Equal(expectedReleased, other.ShowWatchAction);
    }

    [Fact]
    public void UpdateAnime_RefreshesNotYetAiredBadgeAndNotifiesBindings()
    {
        var clock = new CalendarTestTime(new DateOnly(2026, 9, 18));
        var today = clock.Today;
        var anime = Item(1, 4, 7.0) with { AirDate = today.AddDays(1) };
        var entry = new CalendarEntry(anime, isOther: false, clock);
        var changed = new List<string?>();
        entry.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        Assert.True(entry.IsNotYetAired);

        Assert.True(entry.UpdateAnime(anime with { AirDate = today }, isOther: false));
        Assert.False(entry.IsNotYetAired);
        Assert.Contains(nameof(CalendarEntry.IsNotYetAired), changed);

        changed.Clear();
        Assert.True(entry.UpdateAnime(anime, isOther: false));
        Assert.True(entry.IsNotYetAired);
        Assert.Contains(nameof(CalendarEntry.IsNotYetAired), changed);

        changed.Clear();
        Assert.True(entry.UpdateAnime(anime with { AirDate = null }, isOther: false));
        Assert.False(entry.IsNotYetAired);
        Assert.Contains(nameof(CalendarEntry.IsNotYetAired), changed);
    }

    [Fact]
    public void OtherEntry_OffersWatchOnlyAfterRelease()
    {
        var clock = new CalendarTestTime(new DateOnly(2026, 9, 18));
        var released = new CalendarEntry(Movie(10, clock.Today), isOther: true, clock);
        var upcoming = new CalendarEntry(Movie(11, clock.Today.AddDays(1)), isOther: true, clock);
        var weekly = new CalendarEntry(Item(1, 1, 7.0), isOther: false, clock);

        Assert.True(released.ShowWatchAction);
        Assert.False(upcoming.ShowWatchAction);
        Assert.True(weekly.ShowWatchAction);
        Assert.Equal("剧场版", released.WeekdayText);
        Assert.Equal(CalendarDay.OtherKey, released.DayKey);
    }

    [Theory]
    [InlineData(2026, 3, 31)]
    [InlineData(2026, 12, 31)]
    public void ReleaseFlagsUseTheLocalDateAcrossMidnight(int year, int month, int day)
    {
        var clock = new CalendarTestTime(new DateOnly(year, month, day));
        var entry = new CalendarEntry(Movie(10, clock.Today.AddDays(1)), isOther: true, clock);
        Assert.True(entry.IsNotYetAired);
        Assert.False(entry.ShowWatchAction);

        clock.Today = clock.Today.AddDays(1);

        Assert.False(entry.IsNotYetAired);
        Assert.True(entry.IsReleased);
        Assert.True(entry.ShowWatchAction);
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(0)]
    [InlineData(8)]
    public void ReleaseFlagsUseTheLocalDateRatherThanTheUtcDate(int offsetHours)
    {
        var day = new DateOnly(2027, 1, 1);
        var clock = new CalendarTestTime(day, TimeSpan.FromHours(offsetHours));
        var entry = new CalendarEntry(Movie(10, day), isOther: true, clock);

        Assert.True(entry.IsReleased);
        Assert.False(entry.IsNotYetAired);
    }

    [Theory]
    [InlineData(false, "9 部")]
    [InlineData(true, "2 / 9 部")]
    public void DayCountText_ShowsMatchesOnlyWhileFiltering(bool filtering, string expected)
        => Assert.Equal(
            expected,
            CalendarProjection.BuildDayCountText(2, 9, filtering));

    [Fact]
    public void Order_ByTitleMixesChinesePinyinAndEnglish()
    {
        var titles = TitleSamples.MixedInSortOrder;
        var entries = titles.Select((title, index) => new CalendarEntry(
            Item(index + 1, 4, null) with { Title = title })).Reverse();

        var ordered = CalendarProjection.Order(entries, CalendarSort.Title);

        Assert.Equal(titles, ordered.Select(entry => entry.Anime.Title));
    }

    [Fact]
    public void Order_ByTitleKeepsMarkedFirstAndBreaksIdenticalTitlesByAscendingId()
    {
        var entries = new[]
        {
            new CalendarEntry(Item(4, 4, null) with { Title = "银魂" }) { Status = AnimeTrackingStatus.Watching },
            new CalendarEntry(Item(3, 4, null) with { Title = "阿尔卑斯" }),
            new CalendarEntry(Item(2, 4, null) with { Title = "银魂" }) { Status = AnimeTrackingStatus.Following },
            new CalendarEntry(Item(1, 4, null) with { Title = "阿尔卑斯" }),
        };

        Assert.Equal(new[] { 2, 4, 1, 3 }, CalendarProjection.Order(entries, CalendarSort.Title)
            .Select(entry => entry.Anime.ID));
        Assert.Equal(new[] { 2, 4, 1, 3 }, CalendarProjection.Order(entries.Reverse(), CalendarSort.Title)
            .Select(entry => entry.Anime.ID));
    }

    [Fact]
    public void OrderOthers_UsesSharedTitleOrderAfterEqualDatesThenAscendingId()
    {
        var titles = TitleSamples.MixedInSortOrder;
        var entries = titles.Select((title, index) => new CalendarEntry(
            Movie(index + 1, new DateOnly(2026, 7, 1)) with { Title = title }, isOther: true)).ToArray();
        var duplicate = new CalendarEntry(entries[5].Anime with { ID = 100 }, isOther: true);
        var input = entries.Append(duplicate).Reverse();

        var ordered = CalendarProjection.OrderOthers(input);

        Assert.Equal(titles.Take(6).Append(titles[5]).Concat(titles.Skip(6)),
            ordered.Select(entry => entry.Anime.Title));
        Assert.Equal(new[] { 6, 100 }, ordered.Where(entry => entry.Anime.Title == titles[5])
            .Select(entry => entry.Anime.ID));
    }

    [Fact]
    public void RankTimeMachine_UsesSharedTitleOrderForEqualScoresThenAscendingId()
    {
        var titles = TitleSamples.MixedInSortOrder;
        var season = titles.Select((title, index) => Item(index + 1, 4, 8.0) with { Title = title }).ToArray();
        var input = season.Append(season[5] with { ID = 100 }).Reverse();

        var ranked = CurrentSeasonViewModel.RankTimeMachine(input, new Dictionary<int, AnimeTrackingStatus>());

        Assert.Equal(titles.Take(6).Append(titles[5]).Concat(titles.Skip(6)),
            ranked.Select(entry => entry.Anime.Title));
        Assert.Equal(new[] { 6, 100 }, ranked.Where(entry => entry.Anime.Title == titles[5])
            .Select(entry => entry.Anime.ID));
    }

    private static Anime Item(int id, int weekday, double? score) => new(
        id,
        $"作品{id}",
        null,
        [],
        new DateOnly(2026, 7, weekday),
        null,
        string.Empty,
        2026,
        7,
        weekday,
        score,
        MediaFormat: AnimeMediaFormat.Television);

    private static Anime Movie(int id, DateOnly? airDate, double? score = null) => new(
        id,
        $"剧场版{id}",
        null,
        [],
        airDate,
        null,
        string.Empty,
        2026,
        7,
        Score: score,
        MediaFormat: AnimeMediaFormat.Movie);
}
