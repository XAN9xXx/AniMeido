using AniMeido.Contracts.PersonalAnime;

namespace AniMeido.Tests;

public sealed partial class PersonalAnimeGatewayReadTests
{
    [Theory]
    [InlineData(1000)]
    [InlineData(10000)]
    [Trait("Category", "Performance")]
    public async Task ContextCost_UnrequestedTrackingAndProgressDoNotChangeTheSnapshot(int count)
    {
        await RunProductionMigrationAsync();
        await using var fixture = new PersonalAnimeGatewayFixture(DbFactory);
        await fixture.Cache.CleanExpiredAsync();
        using (var connection = await DbFactory.OpenAsync())
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                WITH RECURSIVE ids(id) AS (
                    SELECT 1 UNION ALL SELECT id + 1 FROM ids WHERE id < @count
                )
                INSERT INTO tracking(AnimeID, Status, UpdatedAt)
                SELECT id, 1, @at FROM ids;

                INSERT INTO anime_progress(
                    AnimeId, CurrentEpisode, PositionSeconds, DurationSeconds, LastWatchedAt)
                SELECT AnimeID, 3, 420, 1200, @at FROM tracking;
                """;
            command.Parameters.AddWithValue("@count", count);
            command.Parameters.AddWithValue("@at", At.ToString("O"));
            await command.ExecuteNonQueryAsync();
            transaction.Commit();
        }

        await GuardAgainstWritesAsync();
        var before = await SnapshotAsync();
        var request = new PersonalAnimeContextRequest("scope cost", [17], PersonalAnimeDataCategory.None);
        var cost = await OperationSamples.MeasureAsync(() => fixture.Gateway.BuildContextAsync(request), result =>
        {
            var item = Assert.Single(result.Items);
            Assert.Equal(17, item.AnimeId);
            Assert.Equal("未命名作品", item.Title);
            Assert.Null(item.TrackingStatus);
            Assert.Null(item.Progress);
            Assert.Null(item.Plan);
        });

        output.WriteLine("{0} tracking and progress rows: median {1:F3} ms, {2:N0} B",
            count, cost.MedianMilliseconds, cost.MedianBytes);
        Assert.Equal(0, fixture.MetadataCalls);
        Assert.Equal(before, await SnapshotAsync());
    }
}
