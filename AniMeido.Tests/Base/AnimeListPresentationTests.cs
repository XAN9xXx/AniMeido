using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

public sealed class AnimeListPresentationTests
{
    [Fact]
    public void FilteringByBlockedIdsPreservesTheOrderAndCanReuseTheOriginalResults()
    {
        Anime[] source = [CreateAnime(3), CreateAnime(2), CreateAnime(1)];

        var visible = source.WithoutBlocked(new HashSet<int> { 2 });

        Assert.Equal([3, 1], visible.Select(anime => anime.ID));
        Assert.Equal(source, source.WithoutBlocked(new HashSet<int>()));
    }

    [Theory]
    [InlineData(DayOfWeek.Monday, 1)]
    [InlineData(DayOfWeek.Sunday, 7)]
    public void ToBangumiWeekday_UsesOneThroughSeven(
        DayOfWeek day,
        int expected)
    {
        Assert.Equal(
            expected,
            AnimeListPresentation.ToBangumiWeekday(day));
    }

    private static Anime CreateAnime(int id)
        => new(id, $"作品{id}", null, [], null, null, "", 2026, 7);
}
