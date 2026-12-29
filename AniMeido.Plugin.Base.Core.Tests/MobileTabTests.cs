using AniMeido.Contracts.Models;
using AniMeido.Mobile;

namespace AniMeido.Tests;

public sealed class MobileTabTests
{
    [Fact]
    public void AndroidMenuKeepsTheExistingIdsAndTitles()
    {
        Assert.Equal([(1, "放送日历"), (2, "今天"), (3, "我的番剧"), (4, "搜索")],
            Enum.GetValues<MobileTab>().Select(tab => ((int)tab, tab.Title())));
    }

    [Fact]
    public void ForegroundRefreshUsesOnlyTheDateAlreadyShownOnTheActiveTab()
    {
        var today = new DateOnly(2027, 1, 1);
        var yesterday = today.AddDays(-1);
        Assert.True(MobileTab.Today.NeedsDateRefresh(today, yesterday, today));
        Assert.False(MobileTab.Today.NeedsDateRefresh(today, today, yesterday));
        Assert.True(MobileTab.Calendar.NeedsDateRefresh(today, today, yesterday));
        Assert.False(MobileTab.Calendar.NeedsDateRefresh(today, yesterday, today));
        Assert.False(MobileTab.Calendar.NeedsDateRefresh(today, yesterday, null));
        Assert.False(MobileTab.Today.NeedsDateRefresh(today, null, yesterday));
        Assert.False(MobileTab.Search.NeedsDateRefresh(today, yesterday, yesterday));
        Assert.False(MobileTab.Shelf.NeedsDateRefresh(today, yesterday, yesterday));
    }

    [Fact]
    public void ShelfOnlyPreservesTheCachedTitleWhenReplacingAnExistingMark()
    {
        const AnimeTrackingStatus watching = AnimeTrackingStatus.Watching;
        const AnimeTrackingStatus completed = AnimeTrackingStatus.Completed;
        Assert.True(MobileTab.Shelf.KeepCachedTitle(watching, completed));
        Assert.False(MobileTab.Shelf.KeepCachedTitle(watching, AnimeTrackingStatus.None));
        Assert.False(MobileTab.Shelf.KeepCachedTitle(AnimeTrackingStatus.None, watching));
        Assert.False(MobileTab.Search.KeepCachedTitle(watching, completed));
    }

    [Fact]
    public void OnlySearchCanRefreshOneMarkAndNotWhenVisibilityChanges()
    {
        const AnimeTrackingStatus watching = AnimeTrackingStatus.Watching;
        const AnimeTrackingStatus blocked = AnimeTrackingStatus.Blocked;
        Assert.True(MobileTab.Search.RefreshMarkOnly(watching, AnimeTrackingStatus.None));
        Assert.False(MobileTab.Search.RefreshMarkOnly(blocked, watching));
        Assert.False(MobileTab.Search.RefreshMarkOnly(watching, blocked));
        foreach (var tab in new[] { MobileTab.Shelf, MobileTab.Calendar, MobileTab.Today })
            Assert.False(tab.RefreshMarkOnly(watching, AnimeTrackingStatus.None));
    }
}
