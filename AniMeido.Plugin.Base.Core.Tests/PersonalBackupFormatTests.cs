using AniMeido.Plugin.Base.Services;
using System.Text.Json;

namespace AniMeido.Tests;

public sealed class PersonalBackupFormatTests
{
    [Theory]
    [InlineData("null", "导入文件格式无效")]
    [InlineData("""{"schemaVersion":5,"tracking":null}""", "导入文件格式无效")]
    [InlineData("""{"schemaVersion":5,"savedTags":[null]}""", "空记录")]
    [InlineData("""{"schemaVersion":5,"p4Tables":{"anime_archives":null}}""", "空记录")]
    [InlineData("""{"schemaVersion":6,"idSpace":"wrong"}""", "ID 空间")]
    [InlineData("""{"schemaVersion":7,"idSpace":"animeido-public","tracking":[{"animeId":-9}]}""", "缺少旧条目引用")]
    public Task InvalidDocument_IsRejectedBeforeOpeningTheDatabase(string json, string reason) =>
        AssertRejectedAsync(json, reason);

    [Theory]
    [InlineData(-9, 8, "conflict")]
    [InlineData(0, 0, "not_found")]
    [InlineData(-9, 9, "unknown")]
    public Task InvalidLegacyReference_IsNotAnAliasForAnotherWork(int localId, int oldId, string reason) =>
        AssertRejectedAsync(Document(new { localId, legacyBangumiId = oldId, reason }), "旧条目引用登记无效");

    [Fact]
    public Task ASecondReasonDoesNotPermitTwoRegistrationsForOneWork() =>
        AssertRejectedAsync(Document(Reference("conflict"), Reference("deactivated")), "旧条目引用登记重复");

    [Theory]
    [InlineData("not_found")]
    [InlineData("deactivated")]
    [InlineData("conflict")]
    public async Task RegisteredLegacyWork_KeepsItsLocalIdentityInBothPreviewAndImport(string reason)
    {
        var json = Document(Reference(reason));
        using var db = new PersonalDatabaseFixture();
        var preview = Assert.IsType<ExportData>(ExportService.Preview(json));
        var prepared = await new ExportService(db.Factory).PrepareImportAsync(json);

        foreach (var data in new[] { preview, prepared.Data })
        {
            Assert.Equal(reason, Assert.Single(data.LegacyAnimeRefs!).Reason);
            Assert.Equal(-9, Assert.Single(data.Tracking).AnimeId);
            Assert.Equal("-9", Assert.Single(data.P4Tables!["anime_archives"])["AnimeId"]);
        }
        Assert.Empty(prepared.WorkIds);
        Assert.False(File.Exists(db.Factory.DatabasePath));
    }

    [Theory]
    [InlineData("""{"schemaVersion":5,}""")]
    [InlineData("""{"schemaVersion":5,"extra":""")]
    public async Task MalformedJson_LeavesTheParserErrorAvailableToTheImporter(string json)
    {
        using var db = new PersonalDatabaseFixture();
        Assert.Null(ExportService.Preview(json));
        await Assert.ThrowsAsync<JsonException>(() => new ExportService(db.Factory).ImportAsync(json));
        Assert.False(File.Exists(db.Factory.DatabasePath));
    }

    [Fact]
    public void UnknownFieldsStillRespectTheMaximumJsonDepth()
    {
        static string Nested(int depth) =>
            """{"schemaVersion":5,"ignored":""" + new string('[', depth) + new string(']', depth) + "}";

        Assert.NotNull(ExportService.Preview(Nested(31)));
        Assert.Null(ExportService.Preview(Nested(32)));
    }

    [Fact]
    public async Task TrackingAndActionTablesHaveIndependentInclusiveLimits()
    {
        static string Rows(int count) => string.Join(',', Enumerable.Repeat("{}", count));
        static string Json(int tracking, int plans) => $$$"""
            {"schemaVersion":7,"idSpace":"animeido-public","tracking":[{{{Rows(tracking)}}}],
             "p4Tables":{"anime_plans":[{{{Rows(plans)}}}],"anime_archives":[{}]}}
            """;

        var data = Assert.IsType<ExportData>(ExportService.Preview(Json(10_000, 99_999)));
        Assert.Equal(10_000, data.Tracking.Count);
        Assert.Equal(99_999, data.P4Tables!["anime_plans"].Count);
        await AssertRejectedAsync(Json(10_001, 0), "追番记录数量");
        await AssertRejectedAsync(Json(0, 100_000), "行动中心记录数量");
    }

    private static object Reference(string reason) => new { localId = -9, legacyBangumiId = 9, reason };

    private static string Document(params object[] references) => JsonSerializer.Serialize(new
    {
        schemaVersion = 7,
        idSpace = "animeido-public",
        legacyAnimeRefs = references,
        tracking = new[] { new { animeId = -9, status = 1 } },
        p4Tables = new { anime_archives = new[] { new { AnimeId = "-9" } } },
    });

    private static async Task AssertRejectedAsync(string json, string reason)
    {
        using var db = new PersonalDatabaseFixture();
        Assert.Null(ExportService.Preview(json));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new ExportService(db.Factory).ImportAsync(json));
        Assert.Contains(reason, error.Message);
        Assert.False(File.Exists(db.Factory.DatabasePath));
    }
}
