using AniMeido.Contracts.Models;
using AniMeido.Mobile;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace AniMeido.Tests;

public sealed class MobileLibraryTests
{
    private static Anime Work(int id, int? day = null, DateOnly? start = null) =>
        new(id, $"作品 {id}", null, [], start, null, "", 2026, 10, day);

    [Fact]
    public async Task MarkAndUnmark_AreReadBackAfterReopeningWithoutNetwork()
    {
        using var paths = new MockAppDataPaths();
        var store = await MobileLibrary.OpenAsync(paths);
        await store.MarkAsync(Work(24), AnimeTrackingStatus.Watching);
        var reopened = await MobileLibrary.OpenAsync(paths);
        var item = Assert.Single(await reopened.ReadAsync(default));
        Assert.Equal((24, "作品 24", AnimeTrackingStatus.Watching), (item.Work.ID, item.Work.Title, item.Status));
        await reopened.MarkAsync(item.Work, AnimeTrackingStatus.None);
        Assert.Empty(await (await MobileLibrary.OpenAsync(paths)).ReadAsync(default));
    }

    [Fact]
    public void Schedule_UsesOnlyTrackedAiringWorksAndSeparatesNextKnownDay()
    {
        var sunday = new DateOnly(2026, 11, 29);
        var items = MobileLibrary.Schedule([Work(1, 7), Work(2, 1), Work(3, 7), Work(4), Work(5, 7, sunday.AddDays(14))],
            new HashSet<int> { 1, 2, 4, 5 }, sunday);
        Assert.Equal([1], items.Where(x => x.Date == sunday).Select(x => x.Work.ID));
        Assert.Equal(2, items[1].Work.ID);
        Assert.Equal(sunday.AddDays(1), items[1].Date);
    }

    [Fact]
    public async Task CatalogSelection_CanBeMarkedAndDisplayedOnItsBroadcastDay()
    {
        using var paths = new MockAppDataPaths();
        using var client = new HttpClient(new CatalogHandler());
        var mobile = await MobileLibrary.OpenAsync(paths);
        var catalog = MetadataDataSource.Create(client, mobile.Cache, NullLogger<MetadataDataSource>.Instance);
        var (hits, total, _) = await catalog.SearchByKeywordAsync("合成作品", 0, default);
        Assert.Equal(1, total);
        var detail = await catalog.GetAnimeDetailAsync(Assert.Single(hits).ID, default);
        Assert.Equal("合成作品", detail!.Title);
        await mobile.MarkAsync(detail, AnimeTrackingStatus.Watching);
        var tracked = await mobile.Tracking.GetAnimeIdsByStatusAsync(AnimeTrackingStatus.Watching);
        var result = MobileLibrary.Schedule(await catalog.GetCurrentBroadcastScheduleAsync(default),
            tracked.ToHashSet(), new DateOnly(2026, 11, 29));
        Assert.Equal(42, Assert.Single(result).Work.ID);
    }

    private sealed class CatalogHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            const string work = """{"id":42,"broadcastWeekday":7,"names":[{"kind":"main","lang":"zh-Hans","text":"合成作品"}]}""";
            var json = (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("HEAD", "/v1/works") => "",
                ("GET", "/v1/search") => """{"total":1,"items":[{"id":42}]}""",
                ("GET", "/v1/works/42") => "{\"data\":" + work + "}",
                ("GET", "/v1/works" or "/v1/works/airing") => "{\"total\":1,\"items\":[" + work + "]}",
                _ => throw new InvalidOperationException("Unexpected catalog request")
            };
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
            response.Headers.Add("X-Data-Version", "test");
            return Task.FromResult(response);
        }
    }
}
