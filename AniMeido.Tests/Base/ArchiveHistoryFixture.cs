using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

internal sealed class ArchiveHistoryFixture(SqliteConnectionFactory database, int entries)
{
    private const int ArchiveCount = 100;
    private static readonly string Body = new('x', 512);

    internal async Task SeedAsync()
    {
        using var connection = await database.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE ids(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM ids WHERE n<@count)
            INSERT INTO anime_archives(AnimeId,TitleSnapshot,SummaryNote,CreatedAt,UpdatedAt)
            SELECT n, printf('Fixture %03d',n), '', '2026-10-26', '2026-10-26' FROM ids;
            WITH RECURSIVE ids(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM ids WHERE n<@entries)
            INSERT INTO archive_entries(EntryId,AnimeId,OccurredAt,Body,CreatedAt,UpdatedAt)
            SELECT printf('entry-%d',n), 1 + (n % @count), '2026-10-26', @body, '2026-10-26', '2026-10-26' FROM ids;
            """;
        command.Parameters.AddWithValue("@count", ArchiveCount);
        command.Parameters.AddWithValue("@entries", entries);
        command.Parameters.AddWithValue("@body", Body);
        await command.ExecuteNonQueryAsync();
    }

    internal async Task AssertEntriesAsync(int remappedCount)
    {
        using var connection = await database.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT e.EntryId, e.AnimeId, e.Body, a.TitleSnapshot
            FROM archive_entries e LEFT JOIN anime_archives a ON a.AnimeId = e.AnimeId
            ORDER BY CAST(substr(e.EntryId, 7) AS INTEGER)
            """;
        using var rows = await command.ExecuteReaderAsync();
        for (var n = 1; n <= entries; n++)
        {
            Assert.True(await rows.ReadAsync());
            var original = 1 + n % ArchiveCount;
            Assert.Equal($"entry-{n}", rows.GetString(0));
            Assert.Equal(original <= remappedCount ? original + ArchiveCount : original, rows.GetInt32(1));
            Assert.Equal(Body, rows.GetString(2));
            Assert.Equal($"Fixture {original:000}", rows.GetString(3));
        }
        Assert.False(await rows.ReadAsync());
    }
}
