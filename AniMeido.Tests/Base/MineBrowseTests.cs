using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

/// <summary>“我的番剧”的状态分组、行内文字、组装与排序。</summary>
public sealed class MineBrowseTests
{
    private static readonly DateOnly Today = new(2026, 9, 24);

    [Fact]
    public void SectionsCoverAllManagedStatusesInOrderAndMatchTheRowLabels()
    {
        var sections = TrackingStatusSection.CreateDefaults();
        Assert.Equal(Enum.GetValues<AnimeTrackingStatus>().Where(s => s != AnimeTrackingStatus.None).Order(),
            sections.Select(section => section.Status).Order());
        Assert.Equal(
        [
            AnimeTrackingStatus.Watching, AnimeTrackingStatus.PlanToWatch, AnimeTrackingStatus.Following,
            AnimeTrackingStatus.Completed, AnimeTrackingStatus.Dropped, AnimeTrackingStatus.NotInterested,
            AnimeTrackingStatus.Blocked,
        ], sections.Select(section => section.Status));
        Assert.All(sections, section =>
            Assert.Equal(section.Label, (Entry(1) with { Status = section.Status }).StatusLabel));
        Assert.Empty((Entry(1) with { Status = AnimeTrackingStatus.None }).StatusLabel);
    }

    [Fact]
    public void SectionCountsAndSelectionBelongToOnePage()
    {
        var selected = TrackingStatusSection.CreateDefaults()[0];
        selected.Count = 2;
        selected.IsSelected = true;

        var other = TrackingStatusSection.CreateDefaults()[0];

        Assert.True(selected.HasItems);
        Assert.Equal("追番中 (2)", selected.Header);
        Assert.False(other.HasItems);
        Assert.False(other.IsSelected);
        Assert.Equal("追番中 (0)", other.Header);
    }

    [Theory]
    [InlineData(0, "标记于今天")]
    [InlineData(1, "标记于昨天")]
    [InlineData(3, "标记于 3 天前")]
    [InlineData(14, "标记于 2 周前")]
    [InlineData(95, "标记于 3 个月前")]
    [InlineData(800, "标记于 2 年前")]
    [InlineData(-2, "标记于今天")]
    public void MarkedText_UsesRelativeWords(int daysAgo, string expected)
        => Assert.Equal(expected, MineBrowse.MarkedText(Today.AddDays(-daysAgo), Today));

    [Fact]
    public void MarkedText_IsEmptyWithoutTime()
        => Assert.Equal("", MineBrowse.MarkedText(null, Today));

    [Theory]
    [InlineData("2026-09-20T12:30:00.0000000Z", true)]
    [InlineData("2026-09-20 12:30:00", true)]
    [InlineData("", false)]
    [InlineData("not a date", false)]
    public void ParseMarkedAt_AcceptsCommonFormats(string raw, bool parsed)
        => Assert.Equal(parsed, MineBrowse.ParseMarkedAt(raw) is not null);

    [Fact]
    public void MetaText_ListsDateFormatAndScore()
    {
        var tv = Anime(1, "甲", 7.8, new DateOnly(2026, 7, 11), AnimeMediaFormat.Television);
        var unknown = Anime(2, "乙", null, null, AnimeMediaFormat.Unknown);

        Assert.Equal("2026/7/11 · TV动画 · 评分 7.8", (Entry(1) with { Anime = tv }).MetaText);
        Assert.Equal("开播日期未定 · 暂无评分", (Entry(2) with { Anime = unknown }).MetaText);
        Assert.Empty((Entry(1) with { Anime = tv, IsPending = true }).MetaText);
    }

    [Fact]
    public void BuildEntries_SkipsMissingDetailsAndAttachesRatings()
    {
        var at = new DateTimeOffset(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);
        var anime = new Dictionary<int, Anime> { [1] = Anime(1, "甲"), [3] = Anime(3, "丙") };
        var ratings = new Dictionary<int, double> { [3] = 9.5 };

        var entries = MineBrowse.BuildEntries(
            [
                (1, AnimeTrackingStatus.Completed, at),
                (2, AnimeTrackingStatus.Completed, at),
                (3, AnimeTrackingStatus.Completed, null),
            ],
            anime,
            ratings,
            Today);

        Assert.Equal(new[] { 1, 3 }, entries.Select(entry => entry.Anime.ID));
        Assert.False(entries[0].HasMyRating);
        Assert.Equal("我的评分 9.5", entries[1].MyRatingText);
        Assert.Equal("", entries[1].MarkedText);
        Assert.Equal("已看完", entries[0].StatusLabel);
    }

    [Fact]
    public void Sort_RecentlyMarkedPutsMissingTimesLast()
    {
        var entries = new[]
        {
            Entry(1, marked: new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero)),
            Entry(2, marked: null),
            Entry(3, marked: new DateTimeOffset(2026, 9, 20, 0, 0, 0, TimeSpan.Zero)),
            Entry(4, marked: null),
            Entry(5, marked: new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.FromHours(8))),
        };

        var sorted = MineBrowse.Sort(entries, MineSortKey.RecentlyMarked);

        Assert.Equal([3, 1, 5, 2, 4], sorted.Select(entry => entry.Anime.ID));
    }

    [Fact]
    public void Sort_ByScoreKeepsUnratedLast()
    {
        MineEntry[] entries =
        [
            Entry(1, score: 7.1), Entry(2, score: null), Entry(3, score: 8.4), Entry(4, score: 0),
            Entry(5, score: -1), Entry(6, score: 8.4), Entry(7, score: double.NaN),
        ];

        var sorted = MineBrowse.Sort(entries, MineSortKey.Score);

        Assert.Equal([3, 6, 1, 2, 4, 5, 7], sorted.Select(entry => entry.Anime.ID));
    }

    [Fact]
    public void Sort_ByTitleMixesChinesePinyinAndEnglish()
    {
        var titles = TitleSamples.MixedInSortOrder;
        var entries = titles.Select((title, index) => Entry(index + 1, title: title)).Reverse();

        var sorted = MineBrowse.Sort(entries, MineSortKey.Title);

        Assert.Equal(titles, sorted.Select(entry => entry.Anime.Title));
    }

    [Fact]
    public void Sort_ByTitleBreaksIdenticalTitlesByAscendingId()
    {
        var entries = new[] { Entry(3, title: "银魂"), Entry(1, title: "银魂"), Entry(2, title: "银魂") };

        Assert.Equal(new[] { 1, 2, 3 }, MineBrowse.Sort(entries, MineSortKey.Title)
            .Select(entry => entry.Anime.ID));
        Assert.Equal(new[] { 1, 2, 3 }, MineBrowse.Sort(entries.Reverse(), MineSortKey.Title)
            .Select(entry => entry.Anime.ID));
    }

    private static Anime Anime(
        int id,
        string title,
        double? score = null,
        DateOnly? airDate = null,
        AnimeMediaFormat format = AnimeMediaFormat.Television)
        => new(id, title, null, [], airDate, null, "", 2026, 7, Score: score, MediaFormat: format);

    private static MineEntry Entry(
        int id,
        string? title = null,
        double? score = null,
        DateTimeOffset? marked = null)
        => new(Anime(id, title ?? $"作品{id}", score), AnimeTrackingStatus.Watching, marked, null, "");
}
