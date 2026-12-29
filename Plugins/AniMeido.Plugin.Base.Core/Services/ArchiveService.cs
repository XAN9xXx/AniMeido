using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace AniMeido.Plugin.Base.Services;

public sealed class ArchiveService
{
    private readonly SqliteConnectionFactory _dbFactory;
    private readonly ArchiveScreenshotStore _screenshots;
    private readonly ArchiveReviewQueries _review;
    public PreferenceService Preferences { get; }
    internal PersonalDataAccess Access => _dbFactory.Access;

    public ArchiveService(SqliteConnectionFactory dbFactory)
    {
        _dbFactory = dbFactory;
        _screenshots = new ArchiveScreenshotStore(dbFactory);
        _review = new ArchiveReviewQueries(dbFactory);
        Preferences = new PreferenceService(dbFactory);
    }

    public Task<AnimeArchive?> GetArchiveAsync(
        int animeId,
        CancellationToken cancellationToken = default)
        => Task.Run<AnimeArchive?>(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT AnimeId, TitleSnapshot, PersonalRating, SummaryNote,
                       CreatedAt, UpdatedAt
                FROM anime_archives
                WHERE AnimeId = @animeId
                """;
            command.Parameters.AddWithValue("@animeId", animeId);
            await using var reader = await command.ExecuteReaderAsync(
                cancellationToken);
            return await reader.ReadAsync(cancellationToken)
                ? ArchiveRows.Archive(reader)
                : null;
        }, cancellationToken);

    public async Task SetPersonalRatingAsync(int animeId, string title, double? rating, CancellationToken ct = default)
    {
        ValidateRating(rating);
        using var operation = _dbFactory.Access.BeginWrite();
        await using var connection = await _dbFactory.OpenAsync(ct);
        using var transaction = connection.BeginTransaction();
        var writer = new ArchiveWriter(connection, transaction, ct);
        await writer.SetRatingAsync(animeId, title, rating, DateTimeOffset.UtcNow.ToString("O"));
        transaction.Commit();
    }
    public async Task SetSummaryNoteAsync(int animeId, string title, string summary, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        using var operation = _dbFactory.Access.BeginWrite();
        await using var connection = await _dbFactory.OpenAsync(ct);
        using var tx = connection.BeginTransaction();
        var writer = new ArchiveWriter(connection, tx, ct);
        await writer.SetSummaryAsync(animeId, title, summary, DateTimeOffset.UtcNow.ToString("O"));
        tx.Commit();
    }

    public async Task AddEntryForWorkAsync(int animeId, string title, int? episode, string body, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        if (episode is <= 0) throw new ArgumentOutOfRangeException(nameof(episode));
        using var operation = _dbFactory.Access.BeginWrite();
        await using var connection = await _dbFactory.OpenAsync(ct);
        using var tx = connection.BeginTransaction();
        var now = DateTimeOffset.UtcNow;
        var writer = new ArchiveWriter(connection, tx, ct);
        await writer.AppendToWorkAsync(
            Guid.NewGuid().ToString("N"), animeId, title, now, episode, body.Trim(), now.ToString("O"));
        tx.Commit();
    }

    public async Task SaveArchiveWithTagsAsync(
        int animeId,
        string title,
        double? rating,
        string summary,
        IEnumerable<string> tags,
        CancellationToken cancellationToken = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        ValidateRating(rating);
        var normalized = NormalizeTags(tags);
        var now = DateTimeOffset.UtcNow.ToString("O");
        await WriteInBackgroundAsync(async writer =>
        {
            await writer.SaveAsync(animeId, title, rating, summary, now);
            await writer.ReplaceTagsAsync(animeId, normalized);
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task CreateArchiveIfMissingAsync(int animeId, string title, CancellationToken cancellationToken = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        var now = DateTimeOffset.UtcNow.ToString("O");
        await WriteInBackgroundAsync(writer => writer.CreateIfMissingAsync(animeId, title, now),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task UpsertArchiveAsync(
        int animeId,
        string title,
        double? rating,
        string summary,
        CancellationToken cancellationToken = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        ValidateRating(rating);
        var now = DateTimeOffset.UtcNow.ToString("O");
        await WriteInBackgroundAsync(writer => writer.SaveAsync(animeId, title, rating, summary, now),
            cancellationToken).ConfigureAwait(false);
    }

    // 写入资格和参数快照在排队前取得，整个事务结束后才能让独占导入继续。
    private Task WriteInBackgroundAsync(Func<ArchiveWriter, Task> write, CancellationToken cancellationToken)
        => Task.Run(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await write(new ArchiveWriter(connection, (SqliteTransaction)transaction, cancellationToken));
            await transaction.CommitAsync(cancellationToken);
        });

    public async Task<IReadOnlyList<ArchiveListItem>> GetArchiveListAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dbFactory.OpenAsync(
            cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.AnimeId, a.TitleSnapshot, a.PersonalRating,
                   a.SummaryNote, a.CreatedAt, a.UpdatedAt,
                   t.Status,
                   (SELECT COUNT(*) FROM archive_entries e
                    WHERE e.AnimeId = a.AnimeId),
                   (SELECT COUNT(*) FROM screenshots s
                    WHERE s.AnimeId = a.AnimeId),
                   EXISTS(SELECT 1 FROM public_id_issues i WHERE i.AnimeId=a.AnimeId AND i.Kind='deactivated')
            FROM anime_archives a
            LEFT JOIN tracking t ON t.AnimeId = a.AnimeId
            ORDER BY a.UpdatedAt DESC
            """;
        var rows = new List<(
            AnimeArchive Archive,
            int EntryCount,
            int ScreenshotCount,
            AniMeido.Contracts.Models.AnimeTrackingStatus? Status, bool Unavailable)>();
        await using (var reader = await command.ExecuteReaderAsync(
            cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((
                    ArchiveRows.Archive(reader),
                    reader.GetInt32(7),
                    reader.GetInt32(8),
                    reader.IsDBNull(6)
                        ? null
                        : (AniMeido.Contracts.Models.AnimeTrackingStatus)
                            reader.GetInt32(6), reader.GetBoolean(9)));
            }
        }

        var tagsByAnime = new Dictionary<int, List<string>>();
        await using var tagCommand = connection.CreateCommand();
        tagCommand.CommandText = """
            SELECT at.AnimeId, t.Name
            FROM anime_personal_tags at
            JOIN personal_tags t ON t.TagId = at.TagId
            ORDER BY at.AnimeId, t.Name COLLATE NOCASE
            """;
        await using var tagReader = await tagCommand.ExecuteReaderAsync(
            cancellationToken);
        while (await tagReader.ReadAsync(cancellationToken))
        {
            var animeId = tagReader.GetInt32(0);
            if (!tagsByAnime.TryGetValue(animeId, out var tags))
            {
                tags = [];
                tagsByAnime.Add(animeId, tags);
            }

            tags.Add(tagReader.GetString(1));
        }

        return rows.Select(row => new ArchiveListItem(
                row.Archive,
                tagsByAnime.GetValueOrDefault(row.Archive.AnimeId) ?? [],
                row.EntryCount,
                row.ScreenshotCount,
                row.Status, row.Unavailable))
            .ToList();
    }

    // 推荐在完整后台刷新中调用，不读取列表展示所需的正文、标签和计数。
    internal async Task<IReadOnlyList<(int AnimeId, string TitleSnapshot, double PersonalRating)>> GetRatedArchiveSeedsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dbFactory.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT AnimeId, TitleSnapshot, PersonalRating
            FROM anime_archives
            WHERE PersonalRating IS NOT NULL
            ORDER BY UpdatedAt DESC
            """;
        var seeds = new List<(int AnimeId, string TitleSnapshot, double PersonalRating)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            seeds.Add((reader.GetInt32(0), reader.GetString(1), reader.GetDouble(2)));
        }

        return seeds;
    }

    // 今日主题在完整后台读取中调用，更新时间用于保留同评分的种子顺序。
    internal async Task<IReadOnlyList<(
        int AnimeId,
        string TitleSnapshot,
        double PersonalRating,
        DateTimeOffset UpdatedAt)>> GetRatedArchiveThemeSeedsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dbFactory.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT AnimeId, TitleSnapshot, PersonalRating, UpdatedAt
            FROM anime_archives
            WHERE PersonalRating IS NOT NULL
            ORDER BY UpdatedAt DESC
            """;
        var seeds = new List<(
            int AnimeId,
            string TitleSnapshot,
            double PersonalRating,
            DateTimeOffset UpdatedAt)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            seeds.Add((
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetDouble(2),
                ArchiveRows.Timestamp(reader.GetString(3))));
        }

        return seeds;
    }

    /// <summary>所有打过分的作品及个人评分（“我的番剧”列表显示用）。</summary>
    public Task<IReadOnlyDictionary<int, double>> GetPersonalRatingsAsync(
        CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyDictionary<int, double>>(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT AnimeId, PersonalRating
                FROM anime_archives
                WHERE PersonalRating IS NOT NULL
                """;
            var ratings = new Dictionary<int, double>();
            await using var reader = await command.ExecuteReaderAsync(
                cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                ratings[reader.GetInt32(0)] = reader.GetDouble(1);
            }

            return ratings;
        }, cancellationToken);

    public Task<IReadOnlyList<string>> GetAnimeTagsAsync(
        int animeId,
        CancellationToken cancellationToken = default)
        => Task.Run<IReadOnlyList<string>>(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT t.Name
                FROM personal_tags t
                JOIN anime_personal_tags at ON at.TagId = t.TagId
                WHERE at.AnimeId = @animeId
                ORDER BY t.Name COLLATE NOCASE
                """;
            command.Parameters.AddWithValue("@animeId", animeId);
            var tags = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(
                cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                tags.Add(reader.GetString(0));
            }

            return tags;
        }, cancellationToken);

    public async Task SetAnimeTagsAsync(
        int animeId,
        IEnumerable<string> tags,
        CancellationToken cancellationToken = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        var normalized = NormalizeTags(tags);
        await WriteInBackgroundAsync(writer => writer.ReplaceTagsAsync(animeId, normalized),
            cancellationToken).ConfigureAwait(false);
    }

    private static List<string> NormalizeTags(IEnumerable<string> tags)
        => tags
            .Select(tag => tag.Trim())
            .Where(tag => tag.Length is > 0 and <= 50)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(30)
            .ToList();

    public async Task AddEntryAsync(
        int animeId,
        DateTimeOffset occurredAt,
        int? episodeNumber,
        string body,
        CancellationToken cancellationToken = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        if (episodeNumber is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(episodeNumber));
        }

        var now = DateTimeOffset.UtcNow.ToString("O");
        await WriteInBackgroundAsync(writer => writer.AppendToExistingAsync(
            animeId, occurredAt, episodeNumber, body, now), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ArchiveEntry>> GetEntriesAsync(
        int animeId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _dbFactory.OpenAsync(
            cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EntryId, AnimeId, OccurredAt, EpisodeNumber, Body,
                   CreatedAt, UpdatedAt
            FROM archive_entries
            WHERE AnimeId = @animeId
            ORDER BY OccurredAt DESC
            """;
        command.Parameters.AddWithValue("@animeId", animeId);
        var entries = new List<ArchiveEntry>();
        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            entries.Add(ArchiveRows.Entry(reader));
        }

        return entries;
    }

    public async Task UpdateEntryAsync(
        string entryId,
        DateTimeOffset occurredAt,
        int? episodeNumber,
        string body,
        CancellationToken cancellationToken = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ArgumentException("观看感想不能为空。", nameof(body));
        }

        if (episodeNumber is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(episodeNumber));
        }

        await Task.Run(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE archive_entries
                SET OccurredAt = @occurredAt,
                    EpisodeNumber = @episode,
                    Body = @body,
                    UpdatedAt = @updatedAt
                WHERE EntryId = @id
                """;
            command.Parameters.AddWithValue("@id", entryId);
            command.Parameters.AddWithValue(
                "@occurredAt",
                occurredAt.ToUniversalTime().ToString("O"));
            command.Parameters.AddWithValue(
                "@episode",
                episodeNumber is null ? DBNull.Value : episodeNumber.Value);
            command.Parameters.AddWithValue("@body", body.Trim());
            command.Parameters.AddWithValue(
                "@updatedAt",
                DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }).ConfigureAwait(false);
    }

    public async Task DeleteEntryAsync(
        string entryId,
        CancellationToken cancellationToken = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        await Task.Run(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM archive_entries WHERE EntryId = @id";
            command.Parameters.AddWithValue("@id", entryId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }).ConfigureAwait(false);
    }

    public async Task AddManualWatchEventAsync(
        ManualWatchEvent item,
        CancellationToken cancellationToken = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        if (item.EpisodeFrom <= 0 || item.EpisodeTo < item.EpisodeFrom)
        {
            throw new ArgumentException("集数范围无效。", nameof(item));
        }

        if (item.DurationMinutes is <= 0)
        {
            throw new ArgumentException("观看时长必须大于零。", nameof(item));
        }

        await Task.Run(async () =>
        {
            await using var connection = await _dbFactory.OpenAsync(
                cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO manual_watch_events(
                    EventId, AnimeId, TitleSnapshot, OccurredAt, EpisodeFrom,
                    EpisodeTo, DurationMinutes, Note, CreatedAt)
                VALUES(@id, @animeId, @title, @occurredAt, @from, @to,
                       @duration, @note, @createdAt)
                """;
            command.Parameters.AddWithValue("@id", item.EventId);
            command.Parameters.AddWithValue("@animeId", item.AnimeId);
            command.Parameters.AddWithValue("@title", item.TitleSnapshot);
            command.Parameters.AddWithValue(
                "@occurredAt",
                item.OccurredAt.ToUniversalTime().ToString("O"));
            command.Parameters.AddWithValue("@from", item.EpisodeFrom);
            command.Parameters.AddWithValue("@to", item.EpisodeTo);
            command.Parameters.AddWithValue(
                "@duration",
                item.DurationMinutes is null
                    ? DBNull.Value
                    : item.DurationMinutes.Value);
            command.Parameters.AddWithValue("@note", item.Note.Trim());
            command.Parameters.AddWithValue(
                "@createdAt",
                item.CreatedAt.ToUniversalTime().ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WatchHistoryItem>>
        GetWatchHistoryAsync(
            int? animeId = null,
            CancellationToken cancellationToken = default)
    {
        await using var connection = await _dbFactory.OpenAsync(
            cancellationToken);
        await using var command = connection.CreateCommand();
        var playerFilter = animeId is null ? string.Empty : "WHERE w.AnimeId = @animeId";
        var manualFilter = animeId is null ? string.Empty : "WHERE m.AnimeId = @animeId";
        command.CommandText = $"""
            SELECT EventId, AnimeId, Title, OccurredAt, EpisodeFrom,
                   EpisodeTo, EstimatedMinutes, Note, IsManual
            FROM (
                SELECT w.EventId,
                       w.AnimeId,
                       COALESCE(a.TitleSnapshot, @untitled)
                           AS Title,
                       w.ObservedAt AS OccurredAt,
                       w.EpisodeNumber AS EpisodeFrom,
                       w.EpisodeNumber AS EpisodeTo,
                       CAST(w.DurationSeconds / 60 AS INTEGER)
                           AS EstimatedMinutes,
                       '' AS Note,
                       0 AS IsManual
                FROM watch_sessions w
                LEFT JOIN anime_archives a ON a.AnimeId = w.AnimeId
                {playerFilter}
                UNION ALL
                SELECT m.EventId,
                       m.AnimeId,
                       m.TitleSnapshot,
                       m.OccurredAt,
                       m.EpisodeFrom,
                       m.EpisodeTo,
                       m.DurationMinutes,
                       m.Note,
                       1
                FROM manual_watch_events m
                {manualFilter}
            )
            ORDER BY OccurredAt DESC
            """;
        command.Parameters.AddWithValue(
            "@animeId",
            animeId is null ? DBNull.Value : animeId.Value);
        command.Parameters.AddWithValue("@untitled", AnimeTitleFallback.Untitled);
        var results = new List<WatchHistoryItem>();
        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new WatchHistoryItem(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetString(2),
                ArchiveRows.Timestamp(reader.GetString(3)),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.GetString(7),
                reader.GetInt32(8) == 1));
        }

        return results;
    }

    public async Task<IReadOnlyList<ArchiveTrackingChange>>
        GetTrackingChangesAsync(
            int animeId,
            CancellationToken cancellationToken = default)
    {
        await using var connection = await _dbFactory.OpenAsync(
            cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT NewStatus, ChangedAt
            FROM tracking_events
            WHERE AnimeId = @animeId
            ORDER BY ChangedAt DESC
            """;
        command.Parameters.AddWithValue("@animeId", animeId);
        var changes = new List<ArchiveTrackingChange>();
        await using var reader = await command.ExecuteReaderAsync(
            cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(1)
                && DateTimeOffset.TryParse(
                    reader.GetString(1),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,
                    out var changedAt))
            {
                changes.Add(new ArchiveTrackingChange(
                    changedAt,
                    (AniMeido.Contracts.Models.AnimeTrackingStatus)
                        reader.GetInt32(0)));
            }
        }

        return changes;
    }

    internal Task<IReadOnlyList<AnimeScreenshot>> GetReviewScreenshotsAsync(
        int year,
        CancellationToken cancellationToken)
        => _screenshots.GetReviewScreenshotsAsync(year, cancellationToken);

    public Task<IReadOnlyList<AnimeScreenshot>> GetScreenshotsAsync(
        int? animeId = null,
        CancellationToken cancellationToken = default,
        int? year = null)
        => _screenshots.GetScreenshotsAsync(animeId, cancellationToken, year);

    internal static Task<IReadOnlyList<AnimeScreenshot>> ReadScreenshotsAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        int? animeId,
        int? year,
        CancellationToken cancellationToken)
        => ArchiveScreenshotStore.ReadScreenshotsAsync(connection, transaction, animeId, year, cancellationToken);

    public async Task LinkSharedPictureAsync(string screenshotId, int animeId, string title, CancellationToken ct = default)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        using var connection = await _dbFactory.OpenAsync(ct);
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "UPDATE screenshots SET AnimeId=@work, AnimeTitle=@title WHERE ScreenshotId=@id";
        command.Parameters.AddWithValue("@work", animeId);
        command.Parameters.AddWithValue("@title", title);
        command.Parameters.AddWithValue("@id", screenshotId);
        if (await command.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("图片不存在。");
        var writer = new ArchiveWriter(connection, tx, ct);
        await writer.EnsureAsync(animeId, title, DateTimeOffset.UtcNow.ToString("O"));
        tx.Commit();
    }

    public Task InsertScreenshotAsync(
        AnimeScreenshot item,
        CancellationToken cancellationToken = default)
        => _screenshots.InsertScreenshotAsync(item, cancellationToken);

    public Task ImportScreenshotsAsync(
        IReadOnlyList<AnimeScreenshot> items,
        CancellationToken cancellationToken = default)
        => _screenshots.ImportScreenshotsAsync(items, cancellationToken);

    public Task DeleteScreenshotRecordAsync(
        string screenshotId,
        CancellationToken cancellationToken = default)
        => _screenshots.DeleteScreenshotRecordAsync(screenshotId, cancellationToken);

    public Task UpdateScreenshotMetadataAsync(
        string screenshotId,
        int? animeId,
        string? animeTitle,
        int? episodeNumber,
        string contextNote,
        CancellationToken cancellationToken = default)
        => _screenshots.UpdateScreenshotMetadataAsync(
            screenshotId, animeId, animeTitle, episodeNumber, contextNote, cancellationToken);

    public Task AddScreenshotTagsAsync(
        IReadOnlyList<string> screenshotIds,
        IEnumerable<string> tags,
        CancellationToken cancellationToken = default)
        => _screenshots.AddScreenshotTagsAsync(screenshotIds, tags, cancellationToken);

    public Task RemoveScreenshotTagAsync(
        string screenshotId,
        string tag,
        CancellationToken cancellationToken = default)
        => _screenshots.RemoveScreenshotTagAsync(screenshotId, tag, cancellationToken);

    public Task<IReadOnlyList<string>> GetScreenshotTagsAsync(
        string screenshotId,
        CancellationToken cancellationToken = default)
        => _screenshots.GetScreenshotTagsAsync(screenshotId, cancellationToken);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllScreenshotTagsAsync(
        CancellationToken cancellationToken = default)
        => _screenshots.GetAllScreenshotTagsAsync(cancellationToken);

    internal static Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ReadScreenshotTagsAsync(
        SqliteConnection connection, SqliteTransaction? transaction, CancellationToken cancellationToken)
        => ArchiveScreenshotStore.ReadScreenshotTagsAsync(connection, transaction, cancellationToken);

    internal Task<ScreenshotCleanupPreview> PreviewMissingScreenshotsAsync(CancellationToken cancellationToken = default)
        => _screenshots.PreviewMissingScreenshotsAsync(cancellationToken);

    internal Task<int> RemoveMissingScreenshotRecordsAsync(
        ScreenshotCleanupPreview preview, CancellationToken cancellationToken = default)
        => _screenshots.RemoveMissingScreenshotRecordsAsync(preview, cancellationToken);

    public Task<ScreenshotSettings> GetScreenshotSettingsAsync(
        CancellationToken cancellationToken = default)
        => _screenshots.GetScreenshotSettingsAsync(cancellationToken);

    public Task SaveScreenshotSettingsAsync(
        ScreenshotSettings settings,
        CancellationToken cancellationToken = default)
        => _screenshots.SaveScreenshotSettingsAsync(settings, cancellationToken);

    public Task<ArchiveStatistics> GetStatisticsAsync(
        int? year = null, CancellationToken cancellationToken = default)
        => _review.GetStatisticsAsync(year, cancellationToken);

    internal Task<IReadOnlyList<ArchiveReviewCover>> GetReviewCoversAsync(
        int year, CancellationToken cancellationToken = default)
        => _review.GetCoversAsync(year, cancellationToken);

    public Task<IReadOnlyList<AnnualReviewMoment>> GetReviewMomentsAsync(
        int year, int limit = 3, CancellationToken cancellationToken = default)
        => _review.GetMomentsAsync(year, limit, cancellationToken);

    internal static void ValidateRating(double? rating)
    {
        if (rating is { } score && !PersonalRatingScale.IsHalfPoint(score))
        {
            throw new ArgumentOutOfRangeException(
                nameof(rating),
                "个人评分必须是 0.5 到 10.0 之间的半分值。");
        }
    }
}
