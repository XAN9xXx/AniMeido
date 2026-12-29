using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

public sealed partial class MetadataDataSourceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StudioDiscoveryUsesProductionCreditsEvenAfterVoiceCreditsWereCached(bool today)
    {
        await RunProductionMigrationAsync();
        using var handler = new StubHandler(r =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path == "/v1/participants/7/works")
            {
                if (!r.RequestUri.Query.Contains("relation=staff", StringComparison.Ordinal))
                    return Reply(new { total = 0, items = Array.Empty<object>() });
                return Reply(new { total = 4, items = new[] {
                    new { work = Brief(40, "2020-01-01", 8, 500), role = "animation-production" },
                    new { work = Brief(41, "2021-01-01", 8, 500), role = "animation-production" },
                    new { work = Brief(41, "2021-01-01", 8, 500), role = "planning" },
                    new { work = Brief(42, "2022-01-01", 8, 500), role = "op-ed-animation-production" },
                } });
            }
            if (path == "/v1/vocab")
            {
                if (Query(r, "category") != "staff_role") return Vocab(r);
                return Reply(new { items = new[] { new { code = "animation-production", nameZh = "动画制作" },
                    new { code = "op-ed-animation-production", nameZh = "OP・ED 动画制作" } } });
            }
            Assert.Contains(path, new[] { "/v1/works/40", "/v1/works/41" });
            return Reply(new { data = new { id = int.Parse(path.Split('/')[^1]), format = "tv", firstDate = "2021-01-01",
                names = new[] { new { kind = "main", lang = "ja", text = "测试作品" } },
                staff = new[] { new { role = "animation-production", participants = new[] { new { id = 7, mainNames = new { ja = "制作公司" } } } } } } });
        });
        using var client = Client(handler);
        var personal = new PersonalAnimeDataSource(Source(client), DbFactory);
        Assert.Empty(await personal.GetPersonWorksAsync(7, default));

        if (today)
        {
            var archive = new ArchiveService(DbFactory);
            await archive.UpsertArchiveAsync(40, "出发作品", 9, "");
            var service = new TodayThemeService(personal, new TrackingService(DbFactory), new BrowseHistoryService(DbFactory),
                archive, new ActionCenterService(DbFactory), NullLogger.Instance);
            var content = await service.BuildAsync(TodayThemeKind.SameStudio,
                new TodayThemeContext(new(2026, 11, 25), new Dictionary<int, AnimeTrackingStatus>(), null), default);
            Assert.Equal(41, Assert.Single(Assert.IsType<TodayThemeContent>(content).Candidates).Anime.ID);
        }
        else
        {
            await using var provider = new RecommendationCandidateProvider(personal, NullLogger<RecommendationCandidateProvider>.Instance);
            var round = new CandidateRound([new(new(RecommendationFeatureKind.Studio, "7", "制作公司"), 6, null, [])], new HashSet<int> { 40 },
                new(2026, 11, 12), TasteRanking.WithoutHistory());
            var result = Assert.Single(await provider.GetNextWindowAsync(round, 10, default));
            Assert.Equal(41, result.Anime.ID);
            Assert.Contains(result.Features, f => f.Kind == RecommendationFeatureKind.Studio && f.Key == "7");
        }

        Assert.Single(handler.GetPaths, p => p.Contains("relation=staff", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.GetPaths, p => p.StartsWith("/v1/works/42", StringComparison.Ordinal));
        Assert.Empty(await personal.GetPersonWorksAsync(7, default));
    }
}
