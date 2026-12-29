using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;

namespace AniMeido.Tests;

public sealed class SeasonGuideProjectionTests
{
    [Fact]
    public void SectionsUseOriginOrderAndKeepTheSameRowsAsThePopularityList()
    {
        var guide = new SeasonGuideProjection(new[]
        {
            Work(1, SeasonGuideOrigin.Unknown, 100), Work(2, SeasonGuideOrigin.Game, null),
            Work(3, SeasonGuideOrigin.Doujin, 12), Work(4, SeasonGuideOrigin.Original, 1),
            Work(5, SeasonGuideOrigin.LiveAction, 9), Work(6, SeasonGuideOrigin.Novel, 8),
            Work(7, SeasonGuideOrigin.Manga, 10), Work(8, SeasonGuideOrigin.Anime, 0),
            Work(9, SeasonGuideOrigin.Manga, 10), Work(10, SeasonGuideOrigin.Manga, 30),
        }.Reverse(), _ => 0);

        Assert.Equal(["原创", "漫画改编", "小说改编", "游戏改编", "动画改编", "真人作品改编", "同人作品改编", "类型待补"],
            guide.Sections.Select(section => section.Category));
        Assert.Equal([10, 7, 9], guide.Sections[1].Works.Select(row => row.Anime.ID));
        Assert.Equal([1, 10, 3, 7, 9, 5, 6, 4, 8, 2], guide.Rows.Select(row => row.Anime.ID));
        foreach (var row in guide.Sections.SelectMany(section => section.Works))
            Assert.Same(row, Assert.Single(guide.Rows, item => item.Anime.ID == row.Anime.ID));
    }

    [Fact]
    public void SpotlightCanIncludeZeroButNeverInventsAnAudienceForMissingCounts()
    {
        var unknown = Work(1, SeasonGuideOrigin.Manga, null);
        var guide = new SeasonGuideProjection([unknown, Work(2, SeasonGuideOrigin.Game, 0)], count => count - 1);

        var zero = Assert.IsType<SeasonGuideRow>(guide.Featured);
        Assert.Same(zero, guide.Rows[0]);
        Assert.Same(zero, guide.Selected);
        Assert.Equal("0 人", zero.TileCount);
        Assert.Empty(guide.Rows[1].Popularity);
        var missing = new SeasonGuideProjection([unknown], _ => 0);
        Assert.Null(missing.Featured);
        Assert.Same(Assert.Single(missing.Rows), missing.Selected);
        var empty = new SeasonGuideProjection([], _ => 0);
        Assert.Empty(empty.Sections);
        Assert.Null(empty.Selected);
        Assert.Null(empty.Featured);
    }

    [Theory]
    [InlineData(false, 12)]
    [InlineData(true, 9)]
    public void SpotlightPicksFromTheGlobalTopTenWithIdBreakingTies(bool pickLast, int expectedId)
    {
        var guide = new SeasonGuideProjection(Enumerable.Range(1, 12).Reverse().Select(id =>
            Work(id, id % 2 == 0 ? SeasonGuideOrigin.Game : SeasonGuideOrigin.Manga, id == 12 ? 11 : 10)),
            count => pickLast ? count - 1 : 0);

        var hit = Assert.IsType<SeasonGuideRow>(guide.Featured);
        Assert.Equal(expectedId, hit.Anime.ID);
        Assert.Same(hit, Assert.Single(guide.Rows, row => row.IsSelected));
        Assert.Equal("本季热门", hit.PreviewHeading);
        var other = guide.Rows[^1];
        Assert.True(guide.Select(other));
        Assert.False(guide.Select(other));
        Assert.Same(other, Assert.Single(guide.Rows, row => row.IsSelected));
        Assert.Same(other, guide.Selected);
        Assert.Equal("作品预览", other.PreviewHeading);
        Assert.Same(hit, guide.Featured);
    }

    private static SeasonGuideEntry Work(int id, SeasonGuideOrigin origin, long? wishes)
        => new(new Anime(id, $"作品{id}", null, [], null, null, "", 2027, 1), origin, null, "tv", wishes);
}
