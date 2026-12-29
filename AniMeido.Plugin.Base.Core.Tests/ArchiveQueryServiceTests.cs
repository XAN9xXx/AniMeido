using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class ArchiveQueryServiceTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _database = new();
    private SqliteConnectionFactory DbFactory => _database.Factory;

    public Task InitializeAsync() => _database.InitializeAsync();
    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task AnnualStatisticsAndMomentsUseTheSameLocalYearWithoutMovingTheRecordingStart()
    {
        var archive = new ArchiveService(DbFactory);
        await archive.UpsertArchiveAsync(42, "作品", 8, "感想");
        var start = new DateTimeOffset(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Local));
        var end = new DateTimeOffset(new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Local));
        await archive.AddEntryAsync(42, start.AddTicks(-1), null, "去年");
        await archive.AddEntryAsync(42, start, 1, "第一刻");
        await archive.AddEntryAsync(42, end.AddTicks(-1), null, "最后一刻");
        await archive.AddEntryAsync(42, end, 2, "明年");

        var review = await new ArchiveQueryService(archive).LoadReviewAsync(2020);
        Assert.Equal(2, review.Statistics.EntryCount);
        Assert.Equal(start.AddTicks(-1), review.Statistics.RecordingStartedAt);
        Assert.Equal(["最后一刻", "第一刻"], review.Moments.Select(item => item.Entry.Body));
        Assert.All(review.Moments, moment => Assert.Equal("作品", moment.AnimeTitle));
        Assert.Null(review.Moments[0].Entry.EpisodeNumber);
        Assert.Equal(1, review.Moments[1].Entry.EpisodeNumber);
        Assert.Equal(review.Moments[0], Assert.Single(await archive.GetReviewMomentsAsync(2020, limit: 1)));
        Assert.Equal(4, (await archive.GetStatisticsAsync()).EntryCount);
    }

    [Fact]
    public async Task ReviewSelectsTheThreeMostRecentlyCreatedCoversNotTheMostRecentlyEdited()
    {
        var archive = new ArchiveService(DbFactory);
        for (var id = 1; id <= 5; id++)
            await archive.UpsertArchiveAsync(id, $"作品{id}", null, "");

        using (var connection = await DbFactory.OpenAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                UPDATE anime_archives
                SET CreatedAt = CASE WHEN AnimeId = 5 THEN '2024-06-01T00:00:00.0000000+00:00'
                                     ELSE printf('2025-06-%02dT00:00:00.0000000+00:00', AnimeId) END,
                    UpdatedAt = printf('2025-08-%02dT00:00:00.0000000+00:00', 6 - AnimeId)
                """;
            await command.ExecuteNonQueryAsync();
        }

        var review = await new ArchiveQueryService(archive).LoadReviewAsync(2025);
        Assert.Equal(4, review.Statistics.ArchiveCount);
        Assert.Equal([4, 3, 2], review.Covers.Select(cover => cover.AnimeId));
        Assert.Equal(["作品4", "作品3", "作品2"], review.Covers.Select(cover => cover.Title));
    }

    [Fact]
    public async Task DetailAndTimeline_ReturnValidChangesNewestFirstForTheRequestedWorkOnly()
    {
        var queries = new ArchiveQueryService(new ArchiveService(DbFactory));
        using (var connection = await DbFactory.OpenAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO tracking_events(EventId, AnimeId, NewStatus, ChangedAt) VALUES
                    ('middle', 42, @watching, '2026-06-03T13:00:00+08:00'),
                    ('other', 43, @finished, '2026-06-05T12:00:00Z'),
                    ('end', 42, @finished, '2026-06-04T10:00:00Z'),
                    ('broken', 42, @finished, 'not a date'),
                    ('start', 42, @planned, '2026-06-02T12:00:00')
                """;
            command.Parameters.AddWithValue("@planned", (int)AnimeTrackingStatus.PlanToWatch);
            command.Parameters.AddWithValue("@watching", (int)AnimeTrackingStatus.Watching);
            command.Parameters.AddWithValue("@finished", (int)AnimeTrackingStatus.Completed);
            await command.ExecuteNonQueryAsync();
        }

        ArchiveTrackingChange[] expected =
        [
            new(new(2026, 6, 4, 10, 0, 0, TimeSpan.Zero), AnimeTrackingStatus.Completed),
            new(new(2026, 6, 3, 5, 0, 0, TimeSpan.Zero), AnimeTrackingStatus.Watching),
            new(new(2026, 6, 2, 12, 0, 0, TimeSpan.Zero), AnimeTrackingStatus.PlanToWatch),
        ];
        Assert.Equal(expected, (await queries.LoadTimelineAsync(42)).TrackingChanges);
        Assert.Equal(expected, (await queries.LoadDetailAsync(42)).Timeline.TrackingChanges);
    }

    [Fact]
    public async Task PanelQueries_ReturnCompleteDataIncludingManualWatching()
    {
        var archive = new ArchiveService(DbFactory);
        await archive.UpsertArchiveAsync(42, "作品", 8, "感想");
        using (var connection = await DbFactory.OpenAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                UPDATE anime_archives
                SET CreatedAt = '2025-06-01T00:00:00.0000000+00:00',
                    UpdatedAt = '2025-06-01T00:00:00.0000000+00:00'
                WHERE AnimeId = 42
                """;
            await command.ExecuteNonQueryAsync();
        }
        await archive.AddManualWatchEventAsync(new("manual", 42, "作品", DateTimeOffset.Now, 1, 2, 24, "手动补录", DateTimeOffset.Now));
        var queries = new ArchiveQueryService(archive);

        Assert.Equal(42, Assert.Single(await queries.LoadArchivesAsync()).Archive.AnimeId);
        var review = await queries.LoadReviewAsync(2025);
        Assert.Equal(42, Assert.Single(review.Covers).AnimeId);
        Assert.Equal(1, review.Statistics.ArchiveCount);
        var detail = await queries.LoadDetailAsync(42);
        Assert.Equal("手动补录", Assert.Single(detail.Timeline.WatchHistory).Note);
        Assert.Empty(detail.Screenshots);
        var gallery = await queries.LoadScreenshotsAsync();
        Assert.Empty(gallery.Screenshots);
        Assert.Empty(gallery.Tags);
    }
}
