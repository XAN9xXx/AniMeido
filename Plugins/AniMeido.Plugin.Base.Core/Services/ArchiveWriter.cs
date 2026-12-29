using Microsoft.Data.Sqlite;

namespace AniMeido.Plugin.Base.Services;

/// <summary>在调用方的事务内写档案。由调用方决定何时接纳、提交，以及是否与其他操作一起回滚。</summary>
internal readonly struct ArchiveWriter(
    SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
{
    internal Task SetRatingAsync(int animeId, string title, double? rating, string now)
        => UpsertAsync(animeId, title, rating, "", now, preserveRating: false, preserveSummary: true);

    internal Task SetSummaryAsync(int animeId, string title, string summary, string now)
        => UpsertAsync(animeId, title, null, summary, now, preserveRating: true, preserveSummary: false);

    internal Task SaveAsync(int animeId, string title, double? rating, string summary, string now)
        => UpsertAsync(animeId, title, rating, summary, now, preserveRating: false, preserveSummary: false);

    internal Task EnsureAsync(int animeId, string title, string now)
        => UpsertAsync(animeId, title, null, "", now, preserveRating: true, preserveSummary: true);

    // 打开档案不是编辑：即使另一入口刚刚建档，也不能改动标题和更新时间。
    internal async Task CreateIfMissingAsync(int animeId, string title, string now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO anime_archives(AnimeId, TitleSnapshot, PersonalRating, SummaryNote, CreatedAt, UpdatedAt)
            VALUES(@animeId, @title, NULL, '', @now, @now)
            ON CONFLICT(AnimeId) DO NOTHING
            """;
        command.Parameters.AddWithValue("@animeId", animeId);
        command.Parameters.AddWithValue("@title", title.Trim());
        command.Parameters.AddWithValue("@now", now);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task UpsertAsync(
        int animeId, string title, double? rating, string summary, string now, bool preserveRating, bool preserveSummary)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO anime_archives(
                AnimeId, TitleSnapshot, PersonalRating, SummaryNote,
                CreatedAt, UpdatedAt)
            VALUES(@animeId, @title, @rating, @summary, @now, @now)
            ON CONFLICT(AnimeId) DO UPDATE SET
                TitleSnapshot = excluded.TitleSnapshot,
                PersonalRating = CASE
                    WHEN @preserveRating = 1
                    THEN anime_archives.PersonalRating
                    ELSE excluded.PersonalRating
                END,
                SummaryNote = CASE
                    WHEN @preserveSummary = 1
                    THEN anime_archives.SummaryNote
                    ELSE excluded.SummaryNote
                END,
                UpdatedAt = excluded.UpdatedAt
            """;
        command.Parameters.AddWithValue("@animeId", animeId);
        command.Parameters.AddWithValue("@title", title.Trim());
        command.Parameters.AddWithValue(
            "@rating",
            rating is null ? DBNull.Value : rating.Value);
        command.Parameters.AddWithValue("@summary", summary.Trim());
        command.Parameters.AddWithValue("@now", now);
        command.Parameters.AddWithValue(
            "@preserveRating",
            preserveRating ? 1 : 0);
        command.Parameters.AddWithValue(
            "@preserveSummary",
            preserveSummary ? 1 : 0);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal async Task ReplaceTagsAsync(int animeId, IReadOnlyList<string> normalized)
    {
        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText =
                "DELETE FROM anime_personal_tags WHERE AnimeId = @animeId";
            delete.Parameters.AddWithValue("@animeId", animeId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var tag in normalized)
        {
            await using var insertTag = connection.CreateCommand();
            insertTag.Transaction = transaction;
            insertTag.CommandText = """
                INSERT OR IGNORE INTO personal_tags(Name) VALUES(@name);
                INSERT OR IGNORE INTO anime_personal_tags(AnimeId, TagId)
                SELECT @animeId, TagId FROM personal_tags
                WHERE Name = @name COLLATE NOCASE;
                """;
            insertTag.Parameters.AddWithValue("@name", tag);
            insertTag.Parameters.AddWithValue("@animeId", animeId);
            await insertTag.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    internal async Task AppendToWorkAsync(
        string entryId, int animeId, string title, DateTimeOffset occurredAt, int? episodeNumber, string body, string now)
    {
        await EnsureAsync(animeId, title, now);
        await InsertEntryAsync(entryId, animeId, occurredAt, episodeNumber, body, now);
    }

    internal async Task AppendToExistingAsync(
        int animeId, DateTimeOffset occurredAt, int? episodeNumber, string body, string now)
    {
        using (var check = connection.CreateCommand())
        {
            check.Transaction = transaction;
            check.CommandText = "SELECT EXISTS(SELECT 1 FROM anime_archives WHERE AnimeId = @animeId)";
            check.Parameters.AddWithValue("@animeId", animeId);
            if (Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken)) == 0)
                throw new InvalidOperationException("作品尚未建立档案，无法追加条目。");
        }
        await InsertEntryAsync(Guid.NewGuid().ToString("N"), animeId, occurredAt, episodeNumber, body, now);
    }

    private async Task InsertEntryAsync(
        string entryId, int animeId, DateTimeOffset occurredAt, int? episodeNumber, string body, string now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO archive_entries(
                EntryId, AnimeId, OccurredAt, EpisodeNumber, Body,
                CreatedAt, UpdatedAt)
            VALUES(@id, @animeId, @occurredAt, @episode, @body, @now, @now)
            """;
        command.Parameters.AddWithValue("@id", entryId);
        command.Parameters.AddWithValue("@animeId", animeId);
        command.Parameters.AddWithValue(
            "@occurredAt",
            occurredAt.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue(
            "@episode",
            episodeNumber is null ? DBNull.Value : episodeNumber.Value);
        command.Parameters.AddWithValue("@body", body.Trim());
        command.Parameters.AddWithValue("@now", now);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
