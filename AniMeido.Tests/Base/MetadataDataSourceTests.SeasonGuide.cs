using AniMeido.Contracts.Models;

namespace AniMeido.Tests;

public sealed partial class MetadataDataSourceTests
{
    [Fact]
    public async Task SeasonGuide_SumsAvailablePlatformWishesFromCatalogCacheAndKeepsUnknownDistinctFromZero()
    {
        await CreateBaseTablesAsync();
        using var handler = new StubHandler(_ => Raw("""
            {"total":4,"items":[
              {"id":1,"collections":[{"platform":"bangumi","breakdown":{"wish":1392}},
                {"platform":"anilist","breakdown":{"wish":6316}},{"platform":"mal","breakdown":{"wish":13115}},
                {"platform":"kitsu","total":120}]},
              {"id":2,"collections":[{"platform":"kitsu","total":250}]},
              {"id":3,"collections":[{"platform":"anilist","breakdown":{"wish":0}}]},
              {"id":4,"collections":[{"platform":"mal","breakdown":{"wish":12}}]}]}
            """));
        using var client = Client(handler);
        var source = Source(client);
        await source.GetAnimeBySeasonAsync(2027, Season.Winter, default);
        var guide = await source.GetSeasonGuideAsync(2027, Season.Winter, default);
        Assert.Equal(new long?[] { 20823, null, 0, 12 }, guide.Select(entry => entry.WishCount));
        Assert.Single(handler.GetPaths);
    }

    [Fact]
    public async Task SeasonGuide_SharesCatalogPagesAndPreservesPartialDatesAndUnclassifiedWorks()
    {
        await CreateBaseTablesAsync();
        using var handler = new StubHandler(req =>
        {
            Assert.Equal("2027-01", Query(req, "season"));
            return Raw("""
                {"total":4,"items":[
                  {"id":1,"firstDate":"2027-01","format":"tv","sourceType":"manga"},
                  {"id":2,"firstDate":"2027-02-08","format":"motion-comic"},
                  {"id":3,"format":"movie"},{"id":2}]}
                """);
        });
        using var client = Client(handler);
        var source = Source(client);
        await source.GetAnimeBySeasonAsync(2027, Season.Winter, default);
        var guide = await source.GetSeasonGuideAsync(2027, Season.Winter, default);
        Assert.Single(handler.GetPaths);
        Assert.Equal(new[] { 1, 2, 3 }, guide.Select(item => item.Anime.ID));
        Assert.Equal(("漫画改编", "1 月开播"), (guide[0].Category, guide[0].DateLabel));
        Assert.Equal(("类型待补", "2 月 8 日开播"), (guide[1].Category, guide[1].DateLabel));
        Assert.Equal("日期待定", guide[2].DateLabel);
    }
}
