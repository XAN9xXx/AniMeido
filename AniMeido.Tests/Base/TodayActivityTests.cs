using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

public sealed class TodayActivityTests
{
    private static readonly DateTime Watched = new(2026, 9, 12, 21, 30, 0, DateTimeKind.Local);
    private static readonly Anime Item = new(1, "作品", null, [], null, null, "", 2026, 9);

    [Theory]
    [InlineData(1438, 1440, "23:58 / 24:00", true, 99.861111)]
    [InlineData(0, 1200, "00:00 / 20:00", true, 0)]
    [InlineData(1201, 1200, "20:01 / 20:00", true, 100)]
    [InlineData(30, 0, "00:30 / 00:00", false, 0)]
    [InlineData(double.NaN, 1200, "— / 20:00", false, 0)]
    [InlineData(60, double.PositiveInfinity, "01:00 / —", false, 0)]
    public void PlaybackEntrySeparatesElapsedTimeFromTheBoundedProgressBar(
        double position, double duration, string clock, bool hasProgress, double percent)
    {
        var progress = new AnimeProgressSnapshot(Item.ID, 5, position, duration, new DateTimeOffset(Watched));
        var entry = TodayActivity.PlaybackEntry(Item, progress, canPlay: false, Watched.AddDays(1));

        Assert.Same(Item, entry.Anime);
        Assert.Equal($"第 5 集 · {clock}", entry.Subtitle);
        Assert.DoesNotContain("看完", entry.Subtitle);
        Assert.Equal("昨天 21:30", entry.Trailing);
        Assert.False(entry.CanPlay);
        Assert.Equal(hasProgress, entry.HasProgress);
        Assert.Equal(percent, entry.ProgressPercent, 6);
    }

    [Fact]
    public void RelativeTimeUsesTodayAndYesterdayBeforeFallingBackToDate()
    {
        Assert.Equal("今天 21:30", TodayActivity.FormatRelativeTime(Watched, Watched.AddHours(1)));
        Assert.Equal("昨天 21:30", TodayActivity.FormatRelativeTime(Watched, Watched.AddDays(1)));
        Assert.Equal("9月12日 21:30", TodayActivity.FormatRelativeTime(Watched, Watched.AddDays(5)));
    }
}
