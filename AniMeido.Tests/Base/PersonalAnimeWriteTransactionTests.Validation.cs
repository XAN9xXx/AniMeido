using AniMeido.Contracts.Models;
using AniMeido.Contracts.PersonalAnime;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed partial class PersonalAnimeWriteTransactionTests
{
    [Fact]
    public async Task ForbiddenCompletionRejectsTheEntireBatchBeforeAnEarlierValidEditCanBeWritten()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new PersonalAnimeGatewayFixture(DbFactory, new NoOpNotificationService());
        var completion = new PersonalAnimeChange("completed", PersonalAnimeChangeKind.SetTrackingStatus,
            82, "另一部", "整部看完", TrackingStatus: AnimeTrackingStatus.Completed);

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Gateway.ApplyChangesAsync(
            new("AniMeido.Plugin.AI", [AppendChange("allowed"), completion])));

        Assert.Empty(await new ArchiveService(DbFactory).GetEntriesAsync(81));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM external_change_receipts"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task BatchSizeIsCheckedBeforeWriting(int count)
    {
        await RunProductionMigrationAsync();
        await using var fixture = new PersonalAnimeGatewayFixture(DbFactory, new NoOpNotificationService());
        var changes = Enumerable.Range(0, count).Select(i => AppendChange($"entry-{i}")).ToArray();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            fixture.Gateway.ApplyChangesAsync(new("test", changes)));

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM external_change_receipts"));
    }

    [Fact]
    public async Task InvalidIndividualChangesDoNotBlockLaterWritesOrConsumeAnIdOnRetry()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new PersonalAnimeGatewayFixture(DbFactory, new NoOpNotificationService());
        var gateway = fixture.Gateway;
        var entry = AppendChange("entry");
        var rating = new PersonalAnimeChange("rating", PersonalAnimeChangeKind.SetPersonalRating,
            entry.AnimeId, entry.Title, "确认评分") { Rating = 7.50001 };
        var summary = new PersonalAnimeChange("summary", PersonalAnimeChangeKind.ReplaceArchiveSummary,
            entry.AnimeId, entry.Title, "确认摘要", Text: "保留");

        var first = await gateway.ApplyChangesAsync(new("test", [entry, rating, summary]));
        Assert.Equal(["entry", "rating", "summary"], first.Results.Select(item => item.ChangeId));
        Assert.Equal([true, false, true], first.Results.Select(item => item.Applied));
        var archive = new ArchiveService(DbFactory);
        var partial = await archive.GetArchiveAsync(entry.AnimeId);
        Assert.Null(partial!.PersonalRating);
        Assert.Equal("保留", partial.SummaryNote);
        Assert.Equal(2, await CountAsync("SELECT COUNT(*) FROM external_change_receipts"));

        var retry = await gateway.ApplyChangesAsync(new("test", [entry, rating with { Rating = 7.5 }, summary]));
        Assert.All(retry.Results, item => Assert.True(item.Applied));
        Assert.Equal([true, false, true], retry.Results.Select(item => item.WasAlreadyApplied));
        Assert.Single(await archive.GetEntriesAsync(entry.AnimeId));
        Assert.Equal(7.5, (await archive.GetArchiveAsync(entry.AnimeId))!.PersonalRating);
        Assert.Equal(3, await CountAsync("SELECT COUNT(*) FROM external_change_receipts"));
    }

    [Fact]
    public async Task InvalidActionPayloadsAreReportedIndividuallyWithoutWritingReceipts()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new PersonalAnimeGatewayFixture(DbFactory, new NoOpNotificationService());
        PersonalAnimeChange[] invalid =
        [
            AppendChange("local") with { AnimeId = -1 },
            AppendChange("kind") with { Kind = (PersonalAnimeChangeKind)999 },
            AppendChange("reason") with { Reason = new string('a', 2001) },
            AppendChange("empty") with { Text = " " },
            AppendChange("length") with { Text = new string('b', 20001) },
            new("status", PersonalAnimeChangeKind.SetTrackingStatus, 81, "作品", "缺少状态"),
            new("priority", PersonalAnimeChangeKind.UpsertPlan, 81, "作品", "超出范围", PlanPriority: 4),
            new("rating", PersonalAnimeChangeKind.SetPersonalRating, 81, "作品", "非数") { Rating = double.NaN },
            AppendChange("preview") with { Expected = new() },
        ];

        var result = await fixture.Gateway.ApplyChangesAsync(new("test", invalid));

        Assert.Equal(invalid.Select(item => item.ChangeId), result.Results.Select(item => item.ChangeId));
        Assert.All(result.Results, item =>
        {
            Assert.False(item.Applied, item.ChangeId);
            Assert.False(item.WasAlreadyApplied);
            Assert.False(item.PreviewChanged);
        });
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM external_change_receipts"));
    }
}
