using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

public sealed class ArchiveBrowseTests
{
    private static readonly DateTimeOffset Date = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(1, 2, 100)]
    public void AnnualCoverageKeepsRawCountsWhenOlderTitlesWereRatedThisYear(int created, int rated, double coverage)
    {
        var display = new ArchiveStatisticsDisplay(new ArchiveStatistics(
            null, created, rated, 0, 0, 0, 0, 0, new Dictionary<string, int>()));

        Assert.Equal(coverage, display.Coverage);
        Assert.Equal($"{rated} / {created} 部", display.CoverageCounts);
        Assert.Equal("0 部未评分", display.UnratedCount);
    }

    [Fact]
    public void ArchiveFilters_CombineCriteriaAndPreserveOrder()
    {
        var first = Archive(1, "第一部", AnimeTrackingStatus.Completed, ["奇幻"]);
        var second = Archive(2, "奇幻作品", AnimeTrackingStatus.Watching, []);
        var blocked = Archive(3, "屏蔽", AnimeTrackingStatus.Blocked, ["奇幻"]);
        ArchiveListItem[] all = [second, blocked, first];

        Assert.Equal([second, first], ArchiveBrowse.FilterArchives(all, "奇幻", null, null, null));
        Assert.Equal([first], ArchiveBrowse.FilterArchives(all, "奇幻", AnimeTrackingStatus.Completed, 8, 2026));
        Assert.Empty(ArchiveBrowse.FilterArchives(all, "", null, 9, null));
        Assert.Empty(ArchiveBrowse.FilterArchives(all, "", null, null, 2025));
    }

    [Fact]
    public void ScreenshotCaptionPreservesUserTextAndOnlyFallsBackForBlankValues()
    {
        Assert.Equal("未关联作品", ArchiveScreenshotText.Title("  "));
        Assert.Equal("作品", ArchiveScreenshotText.Title("作品"));
        Assert.Equal("  备注原文  ", ArchiveScreenshotText.Caption("  备注原文  ", Date));
        Assert.Equal(Date.ToLocalTime().ToString("yyyy/MM/dd HH:mm"), ArchiveScreenshotText.Caption("", Date));
    }

    [Theory]
    [InlineData("作品")]
    [InlineData("备注")]
    [InlineData("PLAYER")]
    [InlineData("标签")]
    public void ScreenshotFilter_SearchesAllExistingFields(string filter)
    {
        var screenshot = new AnimeScreenshot("shot", "fixture.png", "", Date, "", "player", 1, 1,
            1, "作品", null, null, "备注", true);
        var tags = new Dictionary<string, IReadOnlyList<string>> { ["shot"] = ["标签"] };
        Assert.Equal([screenshot], ArchiveBrowse.FilterScreenshots([screenshot], tags, new(filter, 2026)));
        Assert.Empty(ArchiveBrowse.FilterScreenshots([screenshot], tags, new(filter, 2025)));
    }

    [Theory]
    [InlineData(AnimeTrackingStatus.Watching, "追番中")]
    [InlineData(AnimeTrackingStatus.PlanToWatch, "补番中")]
    [InlineData(AnimeTrackingStatus.Following, "关注")]
    [InlineData(AnimeTrackingStatus.Completed, "已看完")]
    [InlineData(AnimeTrackingStatus.Dropped, "弃坑")]
    [InlineData(AnimeTrackingStatus.NotInterested, "不感兴趣")]
    [InlineData(AnimeTrackingStatus.Blocked, "屏蔽")]
    [InlineData(AnimeTrackingStatus.None, null)]
    public void ListAndTimeline_ShareLabelsButDescribeAnUnsetMarkInContext(AnimeTrackingStatus status, string? label)
    {
        var item = Archive(1, "作品", status, []);
        var timeline = ArchiveBrowse.BuildTimeline([], [], [new ArchiveTrackingChange(Date, status)]);

        Assert.Equal(label ?? "未标记状态", new ArchiveListDisplay(item).StatusText);
        Assert.Equal($"标记为{label ?? "无标记"}", Assert.Single(timeline).Heading);
    }

    [Fact]
    public void Timeline_KeepsSourceOrderForSimultaneousRecordsAndDistinguishesPlayerEntries()
    {
        var entry = new ArchiveEntry("entry", 1, Date, 4, "感想", Date, Date);
        var history = new WatchHistoryItem("watch", 1, "作品", Date, 4, 4, 24, "备注", false);
        var change = new ArchiveTrackingChange(Date, AnimeTrackingStatus.Following);

        var timeline = ArchiveBrowse.BuildTimeline([entry], [history], [change]);

        Assert.Equal(["第 4 集", "第 4 集 · 播放器记录", "标记为关注"], timeline.Select(item => item.Heading));
        Assert.Equal(["感想", "备注", ""], timeline.Select(item => item.Body));
        Assert.All(timeline, row => Assert.Equal(Date.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), row.DisplayTime));
    }

    [Fact]
    public void Timeline_PreservesChronologyAcrossPersonalRecords()
    {
        var entry = new ArchiveEntry("entry", 1, Date, 2, "感想", Date, Date);
        var history = new WatchHistoryItem("watch", 1, "作品", Date.AddDays(1), 1, 2, null, "", true);
        var change = new ArchiveTrackingChange(Date.AddDays(2), AnimeTrackingStatus.Completed);

        var timeline = ArchiveBrowse.BuildTimeline([entry], [history], [change]);
        Assert.Equal(["状态变更", "观看记录", "感想"], timeline.Select(item => item.KindText));
        Assert.Equal("标记为已看完", timeline[0].Heading);
        Assert.Equal(entry, timeline[2].Entry);
    }

    private static ArchiveListItem Archive(int id, string title, AnimeTrackingStatus status, string[] tags)
        => new(new AnimeArchive(id, title, 8, "", Date, Date), tags, 0, 0, status);
}
