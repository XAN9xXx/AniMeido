using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class TodayThemeContextTests
{
    private static readonly DateOnly Start = new(2026, 9, 19);

    [Fact]
    public void AnUnmarkedWorkCanBeDiscoveredUnlessAlreadyPickedForToday()
    {
        var statuses = new Dictionary<int, AnimeTrackingStatus>
        {
            [1] = AnimeTrackingStatus.Watching,
            [2] = AnimeTrackingStatus.Blocked,
            [3] = AnimeTrackingStatus.None,
        };
        var context = new TodayThemeContext(Start, statuses, ExcludedAnimeId: 4);

        Assert.False(context.CanDiscover(1));
        Assert.False(context.CanDiscover(2));
        Assert.True(context.CanDiscover(3));
        Assert.False(context.CanDiscover(4));
        Assert.True(context.CanDiscover(5));
    }

    [Fact]
    public void LeapDayUsesTheSameLocalWindowForSelectionAndCaption()
    {
        var context = new TodayThemeContext(new(2028, 2, 29), new Dictionary<int, AnimeTrackingStatus>(), null);

        Assert.Equal((new DateOnly(2027, 2, 21), new DateOnly(2027, 3, 7)), context.OneYearAgoWindow);
    }

    [Fact]
    public void SelectRevisited_KeepsUnmarkedViewedTwiceNewestFirst()
    {
        var context = new TodayThemeContext(
            Start,
            new Dictionary<int, AnimeTrackingStatus> { [3] = AnimeTrackingStatus.Following },
            ExcludedAnimeId: 4);
        var now = new DateTime(2026, 9, 18, 12, 0, 0, DateTimeKind.Utc);
        (int, string?, DateTime, int)[] history =
        [
            (1, "a", now.AddDays(-3), 2),
            (2, "b", now.AddDays(-1), 5),
            (3, "c", now, 4),
            (4, "d", now, 3),
            (5, "e", now, 1),
        ];

        var picked = context.SelectRevisited(history);

        Assert.Equal(new[] { 2, 1 }, picked.Select(item => item.AnimeId));
    }

    [Fact]
    public void SelectUnrated_PutsFinishedFirstAndSkipsRated()
    {
        var context = new TodayThemeContext(
            Start,
            new Dictionary<int, AnimeTrackingStatus>
            {
                [1] = AnimeTrackingStatus.Watching,
                [2] = AnimeTrackingStatus.Completed,
                [3] = AnimeTrackingStatus.Completed,
                [4] = AnimeTrackingStatus.Following,
            },
            ExcludedAnimeId: null);

        var picked = context.SelectUnrated(
            Enumerable.Range(1, 5).Select(id => new Anime(id, $"作品{id}", null, [], null, null, "", 2026, 9)),
            new HashSet<int> { 3 });

        Assert.Equal(new[] { 2, 1 }, picked.Select(anime => anime.ID));
    }

    [Fact]
    public void SelectOneYearAgo_TakesLatestEventInWindowPerAnime()
    {
        var context = new TodayThemeContext(
            Start,
            new Dictionary<int, AnimeTrackingStatus> { [4] = AnimeTrackingStatus.Blocked },
            ExcludedAnimeId: null);
        var center = new DateTimeOffset(2025, 9, 19, 12, 0, 0, TimeSpan.Zero);
        (int, AnimeTrackingStatus, DateTimeOffset)[] events =
        [
            (1, AnimeTrackingStatus.Watching, center.AddDays(-2)),
            (1, AnimeTrackingStatus.Completed, center.AddDays(3)),
            (2, AnimeTrackingStatus.PlanToWatch, center.AddDays(-1)),
            (3, AnimeTrackingStatus.Watching, center.AddDays(-30)),
            (4, AnimeTrackingStatus.Watching, center),
            (5, AnimeTrackingStatus.Following, center),
        ];

        var picked = context.SelectOneYearAgo(events);

        Assert.Equal(new[] { 2, 1 }, picked.Select(item => item.AnimeId));
        Assert.Equal(AnimeTrackingStatus.Completed, picked.Single(item => item.AnimeId == 1).NewStatus);
    }

    [Fact]
    public void SelectStalled_UsesLatestOfMarkAndPlaybackAndSkipsPendingPlans()
    {
        var now = new DateTimeOffset(2026, 9, 19, 12, 0, 0, TimeSpan.Zero);
        var context = new TodayThemeContext(
            Start,
            new Dictionary<int, AnimeTrackingStatus>
            {
                [1] = AnimeTrackingStatus.Watching,
                [2] = AnimeTrackingStatus.PlanToWatch,
                [3] = AnimeTrackingStatus.Watching,
                [4] = AnimeTrackingStatus.PlanToWatch,
                [5] = AnimeTrackingStatus.Completed,
            },
            ExcludedAnimeId: null)
        {
            UpdatedAt = new Dictionary<int, DateTimeOffset>
            {
                [1] = now.AddDays(-90),
                [2] = now.AddDays(-45),
                [3] = now.AddDays(-90),
                [4] = now.AddDays(-200),
                [5] = now.AddDays(-300),
            },
        };
        // 3 虽然标记得早，但最近还在播放。
        var progress = new Dictionary<int, AnimeProgressSnapshot>
        {
            [3] = new(3, 4, 0, 1440, now.AddDays(-2)),
        };

        var picked = context.SelectStalled(progress, new HashSet<int> { 4 }, now);

        Assert.Equal(new[] { (1, 90), (2, 45) }, picked);
    }
}
