using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net.Http.Json;

namespace AniMeido.Tests;

public sealed class PublicIdStatusTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _database = new();
    private SqliteConnectionFactory Db => _database.Factory;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
        var tracking = new TrackingService(Db);
        await tracking.SetStatusAsync(42, AnimeTrackingStatus.Following);
        await tracking.SetStatusAsync(7, AnimeTrackingStatus.Watching);
        using var connection = await Db.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO legacy_anime_refs(LocalId,LegacyBangumiId,Reason,RecordedAt)
            VALUES(-1,25,'not_found','2026-01-01'),(-2,18,'not_found','2026-01-01');
            INSERT INTO config(Key,Value) VALUES('public-id-check-version','previous');
            """;
        await command.ExecuteNonQueryAsync();
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [InlineData("missing-version")]
    [InlineData("changed-version")]
    [InlineData("partial")]
    [InlineData("duplicate")]
    [InlineData("unexpected-id")]
    [InlineData("self-merge")]
    [InlineData("missing-target")]
    [InlineData("unknown-mapping")]
    [InlineData("active-without-target")]
    public async Task InvalidBatchCannotPublishEarlierMappingsOrAdvanceTheVersion(string scenario)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => CheckAsync(scenario));

        Assert.Equal("not_found", await ScalarAsync("SELECT Reason FROM legacy_anime_refs WHERE LocalId=-1"));
        Assert.Equal("previous", await ScalarAsync("SELECT Value FROM config WHERE Key='public-id-check-version'"));
        Assert.Equal(0L, await ScalarAsync("SELECT COUNT(*) FROM public_id_issues"));
        Assert.Equal(AnimeTrackingStatus.Watching, await new TrackingService(Db).GetStatusAsync(7));
    }

    [Fact]
    public async Task OutOfOrderResponsesAndMixedStringAndNumericSourceIdsMatchByIdentity()
    {
        var paths = await CheckAsync("valid");

        Assert.Equal(["/v1/mapping/work?source=bangumi&ids=18,25", "/v1/works?ids=7,42"], paths);
        Assert.Equal("deactivated", await ScalarAsync("SELECT Reason FROM legacy_anime_refs WHERE LocalId=-1"));
        Assert.Equal("not_found", await ScalarAsync("SELECT Reason FROM legacy_anime_refs WHERE LocalId=-2"));
        Assert.Equal(42L, await ScalarAsync("SELECT AnimeId FROM public_id_issues WHERE Kind='deactivated'"));
        Assert.Equal("current", await ScalarAsync("SELECT Value FROM config WHERE Key='public-id-check-version'"));
    }

    private async Task<IReadOnlyList<string>> CheckAsync(string scenario)
    {
        var paths = new List<string>();
        using var http = new HttpClient(new StubHttpHandler(Respond)) { BaseAddress = new Uri("https://fixture.invalid") };
        var cache = new CacheService(Db);
        var source = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, http, cache);
        var remap = new PersonalIdRemapService(Db, NullLogger<PersonalIdRemapService>.Instance, cache);
        await using var checker = new PublicIdCheckService(Db, http, source, remap, NullLogger<PublicIdCheckService>.Instance);
        await checker.CheckAsync("current");
        return paths;

        HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var path = request.RequestUri!.PathAndQuery;
            paths.Add(path);
            var mapping = path.StartsWith("/v1/mapping/", StringComparison.Ordinal);
            var items = mapping ? Mappings(scenario) : Works(scenario);
            var response = new HttpResponseMessage { Content = JsonContent.Create(new { items }) };
            if (mapping || scenario != "missing-version")
                response.Headers.Add("X-Data-Version", !mapping && scenario == "changed-version" ? "other" : "current");
            return response;
        }
    }

    private static object[] Mappings(string scenario) =>
    [
        new { sourceId = "25", status = "deactivated" },
        new { sourceId = 18, status = scenario switch
        {
            "unknown-mapping" => "airing",
            "active-without-target" => "active",
            _ => "not_found",
        } },
    ];

    private static object[] Works(string scenario)
    {
        var first = new { id = 42, status = "deactivated" };
        return scenario switch
        {
            "partial" => [first],
            "duplicate" => [first, first],
            "unexpected-id" => [first, new { id = 99, status = "airing" }],
            "self-merge" => [first, new { id = 7, status = "merged", mergedInto = 7 }],
            "missing-target" => [first, new { id = 7, status = "merged" }],
            _ => [first, new { id = 7, status = "airing" }],
        };
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        using var connection = await Db.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
