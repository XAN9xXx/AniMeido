using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Views;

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
    public async Task SeasonGuide_UnknownSourceOrFormatAndPartialDatesKeepTheirOwnLabels()
    {
        await CreateBaseTablesAsync();
        using var handler = new StubHandler(_ => Raw("""
            {"total":5,"items":[
              {"id":1,"firstDate":"2027","sourceType":"original","format":"web"},
              {"id":2,"firstDate":"2027-13","sourceType":"game","format":"ova"},
              {"id":3,"firstDate":"2027-04-03","sourceType":"doujin","format":"other"},
              {"id":4,"firstDate":"2027-04","sourceType":"new-type"},
              {"id":5,"firstDate":"2027-04-31","sourceType":"live-action"}]}
            """));
        using var client = Client(handler);
        var guide = await Source(client).GetSeasonGuideAsync(2027, Season.Spring, default);

        Assert.Equal([
            "原创　网络动画　日期待定", "游戏改编　OVA　日期待定", "同人作品改编　其他形式　4 月 3 日开播",
            "类型待补　其他形式　4 月开播", "真人作品改编　其他形式　日期待定",
        ], guide.Select(entry => new SeasonGuideRow(entry).Metadata));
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
        Assert.Equal("漫画改编　电视动画　1 月开播", new SeasonGuideRow(guide[0]).Metadata);
        Assert.Equal("类型待补　动态漫画　2 月 8 日开播", new SeasonGuideRow(guide[1]).Metadata);
        Assert.Equal("类型待补　剧场版　日期待定", new SeasonGuideRow(guide[2]).Metadata);
    }
}
