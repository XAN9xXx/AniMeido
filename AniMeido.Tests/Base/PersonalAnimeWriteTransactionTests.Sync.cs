using System.Text.Json;
using AniMeido.Contracts.Models;
using AniMeido.Contracts.PersonalAnime;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;
public sealed partial class PersonalAnimeWriteTransactionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SyncGateway_RejectsChangesSincePreviewIncludingOriginallyAbsentFields(bool initiallyEmpty)
    {
        await RunProductionMigrationAsync();
        await using var fixture = new PersonalAnimeGatewayFixture(DbFactory, new NoOpNotificationService());
        var gateway = fixture.Gateway;
        var tracking = new TrackingService(DbFactory);
        var archive = new ArchiveService(DbFactory);
        var status = new PersonalAnimeChange("mark", PersonalAnimeChangeKind.SetTrackingStatus,
            5, "test", "test", TrackingStatus: AnimeTrackingStatus.Completed);
        var score = new PersonalAnimeChange("score", PersonalAnimeChangeKind.SetPersonalRating, 5, "test", "test")
        {
            Rating = 8,
        };
        Assert.False(JsonSerializer.SerializeToElement(status).TryGetProperty("Expected", out _));
        var guardedStatus = WithExpected(status, initiallyEmpty ? null : AnimeTrackingStatus.Watching, null);
        var guardedScore = WithExpected(score, null, initiallyEmpty ? null : 7.5);

        // 插件等网络返回时，主窗口提交了新标记和评分。
        await tracking.SetStatusAsync(5, AnimeTrackingStatus.PlanToWatch);
        await archive.SetPersonalRatingAsync(5, "test", 9);
        var conflict = await gateway.ApplyChangesAsync(new("test", [guardedStatus, guardedScore]));

        Assert.All(conflict.Results, result =>
        {
            Assert.False(result.Applied);
            Assert.True(JsonSerializer.SerializeToElement(result).GetProperty("PreviewChanged").GetBoolean());
        });
        Assert.Equal(AnimeTrackingStatus.PlanToWatch, await tracking.GetStatusAsync(5));
        Assert.Equal(9, (await archive.GetArchiveAsync(5))!.PersonalRating);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM external_change_receipts"));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM tracking_events WHERE AnimeId=5"));
    }

    [Fact]
    public async Task SyncGateway_OnlyChecksWrittenFieldAndHonorsReceiptBeforeCheckingAgain()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new PersonalAnimeGatewayFixture(DbFactory, new NoOpNotificationService());
        var gateway = fixture.Gateway;
        var status = new PersonalAnimeChange("mark", PersonalAnimeChangeKind.SetTrackingStatus,
            5, "test", "test", TrackingStatus: AnimeTrackingStatus.Watching);
        var score = new PersonalAnimeChange("score", PersonalAnimeChangeKind.SetPersonalRating, 5, "test", "test")
        {
            Rating = 8.5,
        };
        var batch = new PersonalAnimeChangeSet("test", [WithExpected(status, null, null), WithExpected(score, null, null)]);
        Assert.All((await gateway.ApplyChangesAsync(batch)).Results, result => Assert.True(result.Applied, result.Message));
        Assert.All((await gateway.ApplyChangesAsync(batch)).Results, result => Assert.True(result.WasAlreadyApplied));
        var clear = WithExpected(score with { ChangeId = "clear", Rating = null }, null, 8.5);
        var cleared = Assert.Single((await gateway.ApplyChangesAsync(new("test", [clear]))).Results);
        Assert.True(cleared.Applied, cleared.Message);
        Assert.Null((await new ArchiveService(DbFactory).GetArchiveAsync(5))!.PersonalRating);
    }

    private static PersonalAnimeChange WithExpected(PersonalAnimeChange change, AnimeTrackingStatus? status, double? rating)
    {
        // 按插件实际使用的 JSON 边界传入；Expected 内的 null 不能在往返时退化为无条件写入。
        var request = JsonSerializer.SerializeToNode(change)!;
        request["Expected"] = JsonSerializer.SerializeToNode(new { TrackingStatus = status, Rating = rating });
        return request.Deserialize<PersonalAnimeChange>()!;
    }

    [Fact]
    public async Task SyncGateway_PagesPositiveTrackedIdsAndPreservesNotesWhenRatingIsImported()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new PersonalAnimeGatewayFixture(DbFactory, new NoOpNotificationService());
        var gateway = fixture.Gateway;
        foreach (var id in new[] { 5, 3, 12 })
            await fixture.Tracking.SetStatusAsync(id, AnimeTrackingStatus.Watching);

        var first = await gateway.QuerySelectionAsync(new(Limit: 2) { AfterTrackingId = 0 });
        Assert.Equal([3, 5], first.Select(x => x.AnimeId));
        var second = await gateway.QuerySelectionAsync(new(Limit: 2) { AfterTrackingId = 5 });
        Assert.Equal(12, Assert.Single(second).AnimeId);

        var note = new PersonalAnimeChange("note", PersonalAnimeChangeKind.ReplaceArchiveSummary, 5, "test", "test", Text: "keep");
        var rate = new PersonalAnimeChange("rate", PersonalAnimeChangeKind.SetPersonalRating, 5, "test", "test") { Rating = 7.5 };
        var result = await gateway.ApplyChangesAsync(new("test", [note, rate]));

        Assert.All(result.Results, r => Assert.True(r.Applied, r.Message));
        Assert.Equal("keep", (await fixture.Archive.GetArchiveAsync(5))!.SummaryNote);
        Assert.Equal(7.5, (await gateway.QuerySelectionAsync(new() { AfterTrackingId = 3 })).First().PersonalRating);
        var replay = await gateway.ApplyChangesAsync(new("test", [rate]));
        Assert.True(Assert.Single(replay.Results).WasAlreadyApplied);
        var invalid = await gateway.ApplyChangesAsync(new("test", [rate with { ChangeId = "bad", Rating = 7.2 }]));
        Assert.False(Assert.Single(invalid.Results).Applied);
    }
}
