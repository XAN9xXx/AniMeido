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
        }.Reverse());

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
        var guide = new SeasonGuideProjection([unknown, Work(2, SeasonGuideOrigin.Game, 0)]);

        var zero = Assert.Single(guide.FeaturedCandidates);
        Assert.Same(zero, guide.Rows[0]);
        Assert.Equal("0 人", zero.TileCount);
        Assert.Empty(guide.Rows[1].Popularity);
        Assert.Empty(new SeasonGuideProjection([unknown]).FeaturedCandidates);
        Assert.Empty(new SeasonGuideProjection([]).Sections);
    }

    [Fact]
    public void SpotlightPoolIsTheGlobalTopTenWithIdBreakingTies()
    {
        var guide = new SeasonGuideProjection(Enumerable.Range(1, 12).Reverse().Select(id =>
            Work(id, id % 2 == 0 ? SeasonGuideOrigin.Game : SeasonGuideOrigin.Manga, id == 12 ? 11 : 10)));

        Assert.Equal([12, 1, 2, 3, 4, 5, 6, 7, 8, 9], guide.FeaturedCandidates.Select(row => row.Anime.ID));
        Assert.All(guide.FeaturedCandidates, row => Assert.False(row.IsFeatured));
    }

    private static SeasonGuideEntry Work(int id, SeasonGuideOrigin origin, long? wishes)
        => new(new Anime(id, $"作品{id}", null, [], null, null, "", 2027, 1), origin, null, "tv", wishes);
}
