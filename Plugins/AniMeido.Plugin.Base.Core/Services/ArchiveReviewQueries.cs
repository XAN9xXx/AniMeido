using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace AniMeido.Plugin.Base.Services;

internal sealed class ArchiveReviewQueries(SqliteConnectionFactory database)
{
    internal async Task<IReadOnlyList<ArchiveReviewCover>> GetCoversAsync(
        int year,
        CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT AnimeId, TitleSnapshot, CreatedAt
            FROM anime_archives
            ORDER BY UpdatedAt DESC
            """;
        var covers = new List<ArchiveReviewCover>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var createdAt = ArchiveRows.Timestamp(reader.GetString(2));
            if (createdAt.ToLocalTime().Year == year)
            {
                covers.Add(new ArchiveReviewCover(reader.GetInt32(0), reader.GetString(1), createdAt));
            }
        }

        return covers.OrderByDescending(cover => cover.CreatedAt).Take(3).ToArray();
    }

    internal async Task<IReadOnlyList<AnnualReviewMoment>> GetMomentsAsync(
        int year,
        int limit,
        CancellationToken cancellationToken)
    {
        var range = new ArchiveYearRange(year);
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT e.EntryId, e.AnimeId, e.OccurredAt, e.EpisodeNumber,
                   e.Body, e.CreatedAt, e.UpdatedAt, a.TitleSnapshot
            FROM archive_entries e
            LEFT JOIN anime_archives a ON a.AnimeId = e.AnimeId
            WHERE e.OccurredAt >= @start AND e.OccurredAt < @end
            ORDER BY e.OccurredAt DESC
            LIMIT @limit
            """;
        range.BindTo(command);
        command.Parameters.AddWithValue("@limit", limit);
        var moments = new List<AnnualReviewMoment>();
        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            moments.Add(new AnnualReviewMoment(
                ArchiveRows.Entry(reader),
                reader.IsDBNull(7) ? AnimeTitleFallback.Untitled : reader.GetString(7)));
        }

        return moments;
    }

    internal async Task<ArchiveStatistics> GetStatisticsAsync(int? year, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var range = new ArchiveYearRange(year);
        await using var summaryCommand = connection.CreateCommand();
        summaryCommand.CommandText = SummarySql;
        range.BindTo(summaryCommand);

        var tagCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        ArchiveStatistics statistics;
        await using (var reader = await summaryCommand.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            int Count(int index) => Convert.ToInt32(reader.GetValue(index), CultureInfo.InvariantCulture);

            // 集数和时长合并播放与手工补录；记录起点始终取全部历史。
            var archiveCount = Count(0);
            var ratedCount = Count(1);
            var entryCount = Count(2);
            var screenshotCount = Count(3);
            var trackingChangeCount = Count(4);
            var episodes = Count(5) + Count(6);
            var minutes = Count(7) + Count(8);
            var first = reader.GetValue(9) as string;
            statistics = new ArchiveStatistics(
                string.IsNullOrWhiteSpace(first) ? null : ArchiveRows.Timestamp(first),
                archiveCount, ratedCount, entryCount, screenshotCount, trackingChangeCount,
                episodes, minutes, tagCounts);
        }

        await using var tagCommand = connection.CreateCommand();
        tagCommand.CommandText = """
            SELECT t.Name, COUNT(*)
            FROM personal_tags t
            JOIN anime_personal_tags at ON at.TagId = t.TagId
            JOIN anime_archives a ON a.AnimeId = at.AnimeId
            WHERE @start IS NULL
               OR (a.CreatedAt >= @start AND a.CreatedAt < @end)
            GROUP BY t.TagId, t.Name
            ORDER BY COUNT(*) DESC, t.Name COLLATE NOCASE
            """;
        range.BindTo(tagCommand);
        await using var tagReader = await tagCommand.ExecuteReaderAsync(
            cancellationToken);
        while (await tagReader.ReadAsync(cancellationToken))
        {
            tagCounts[tagReader.GetString(0)] = tagReader.GetInt32(1);
        }

        return statistics;
    }

    private static string DateFilter(string column) =>
        $"(@start IS NULL OR ({column} >= @start AND {column} < @end))";

    private static readonly string SummarySql = $"""
        SELECT
            (SELECT COUNT(*) FROM anime_archives
             WHERE {DateFilter("CreatedAt")}),
            (SELECT COUNT(*) FROM anime_archives
             WHERE PersonalRating IS NOT NULL
               AND {DateFilter("UpdatedAt")}),
            (SELECT COUNT(*) FROM archive_entries
             WHERE {DateFilter("OccurredAt")}),
            (SELECT COUNT(*) FROM screenshots
             WHERE {DateFilter("CapturedAt")}),
            (SELECT COUNT(*) FROM tracking_events
             WHERE {DateFilter("ChangedAt")}),
            playback.CompletedCount,
            manual.EpisodeCount,
            playback.WatchMinutes,
            manual.WatchMinutes,
            (SELECT MIN(Value) FROM (
                SELECT MIN(CreatedAt) Value FROM anime_archives
                UNION ALL SELECT MIN(OccurredAt) FROM archive_entries
                UNION ALL SELECT MIN(ObservedAt) FROM watch_sessions
                UNION ALL SELECT MIN(OccurredAt) FROM manual_watch_events
                UNION ALL SELECT MIN(CapturedAt) FROM screenshots
                UNION ALL SELECT MIN(ChangedAt) FROM tracking_events
            ))
        FROM (
            SELECT COUNT(*) AS CompletedCount,
                   COALESCE(SUM(DurationSeconds) / 60, 0) AS WatchMinutes
            FROM watch_sessions
            WHERE IsCompleted = 1 AND {DateFilter("ObservedAt")}
        ) playback
        CROSS JOIN (
            SELECT COALESCE(SUM(EpisodeTo - EpisodeFrom + 1), 0) AS EpisodeCount,
                   COALESCE(SUM(DurationMinutes), 0) AS WatchMinutes
            FROM manual_watch_events
            WHERE {DateFilter("OccurredAt")}
        ) manual
        """;
}
