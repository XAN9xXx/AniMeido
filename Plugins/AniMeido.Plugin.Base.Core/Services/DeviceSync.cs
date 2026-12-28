using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;

namespace AniMeido.Plugin.Base.Services;

public static class DeviceSync
{
    public static async Task<Dictionary<int, SyncWork>> ReadAsync(SqliteConnectionFactory db, CancellationToken ct = default)
        => (await ReadSnapshotAsync(db, ct)).Library.Works;

    internal static async Task<(SyncLibrary Library, int LocalOnlyCount)> ReadSnapshotAsync(
        SqliteConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        using var tx = conn.BeginTransaction(deferred: true);
        var snapshot = await ReadSnapshotAsync(conn, tx, ct);
        tx.Commit();
        return snapshot;
    }

    private static async Task<(SyncLibrary Library, int LocalOnlyCount)> ReadSnapshotAsync(
        SqliteConnection conn, SqliteTransaction tx, CancellationToken ct)
    {
        var preferences = await PreferenceService.ReadInTransactionAsync(conn, tx, ct);
        var localOnly = preferences.Works.Keys.Where(id => id <= 0).ToHashSet();
        var profile = preferences with { Works = preferences.Works.Where(p => p.Key > 0).ToDictionary() };
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT AnimeId, MAX(Mark), MAX(Rating) FROM (
                SELECT AnimeId, Status AS Mark, NULL AS Rating FROM tracking WHERE Status <> 0
                UNION ALL
                SELECT AnimeId, NULL, PersonalRating FROM anime_archives WHERE PersonalRating IS NOT NULL
            ) GROUP BY AnimeId
            """;
        using var reader = await cmd.ExecuteReaderAsync(ct);
        Dictionary<int, SyncWork> result = [];
        while (await reader.ReadAsync(ct))
        {
            int id = reader.GetInt32(0);
            // 旧库未匹配的编号只在本机有效。预览、提交和写回都用同一份公共作品集合。
            if (id <= 0)
            {
                localOnly.Add(id);
                continue;
            }
            result.Add(id, new(reader.IsDBNull(1) ? null : reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetDouble(2)));
        }
        return (new SyncLibrary(result, profile), localOnly.Count);
    }

    public static IReadOnlyList<SyncDifference> Preview(Dictionary<int, SyncWork> baseline,
        Dictionary<int, SyncWork> local, Dictionary<int, SyncWork> remote)
        => SyncMergePlan.Preview(WithoutProfile(baseline), WithoutProfile(local), WithoutProfile(remote)).Rows;

    private static SyncLibrary WithoutProfile(Dictionary<int, SyncWork> works)
        => new(works, new(default, new Dictionary<int, WorkPreference>()));

    public static Dictionary<int, SyncWork> Resolve(Dictionary<int, SyncWork> local, IReadOnlyList<SyncDifference> rows,
        Dictionary<(int AnimeId, SyncField Field), bool> useRemote)
        => SyncMergePlan.ResolveWorks(local, rows, useRemote);

    public static Task ApplyLocalAsync(SqliteConnectionFactory db, Dictionary<int, SyncWork> expected,
        Dictionary<int, SyncWork> resolved, CancellationToken ct = default)
        => ApplyLibraryAsync(db, WithoutProfile(expected), WithoutProfile(resolved), ct, applyProfile: false);

    internal static Task ApplyLibraryAsync(SqliteConnectionFactory db, SyncLibrary expected,
        SyncLibrary resolved, CancellationToken ct, bool applyProfile = true) => Task.Run(async () =>
    {
        using var operation = db.Access.BeginWrite();
        using var conn = await db.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        var (current, _) = await ReadSnapshotAsync(conn, tx, ct);
        expected.CheckUnchanged(applyProfile ? current : WithoutProfile(current.Works));

        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var id in current.Works.Keys.Union(resolved.Works.Keys))
        {
            var before = current.Works.GetValueOrDefault(id);
            var after = resolved.Works.GetValueOrDefault(id);
            if (id <= 0 || after.Mark is < 1 or > 7) throw new ArgumentOutOfRangeException(nameof(resolved));
            ArchiveService.ValidateRating(after.Rating);
            if (before.Mark != after.Mark)
            {
                // 设备同步只传当前标记，不含标记发生时间。同步时间不能作为回忆和时间线的事件时间。
                if (after.Mark is int mark)
                    await TrackingService.SetStatusInTransactionAsync(conn, tx, id, (AnimeTrackingStatus)mark,
                        now, recordEvent: false, recordOnlyOnChange: true, eventId: null, cancellationToken: ct);
                else
                    await TrackingService.RemoveStatusInTransactionAsync(conn, tx, id, ct);
            }
            if (before.Rating == after.Rating) continue;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            // 不传输标题。已有的标题、笔记和标签全部保留。
            cmd.CommandText = """
                INSERT INTO anime_archives(AnimeId, TitleSnapshot, PersonalRating, SummaryNote, CreatedAt, UpdatedAt)
                VALUES($id, $title, $score, '', $now, $now)
                ON CONFLICT(AnimeId) DO UPDATE SET PersonalRating=excluded.PersonalRating, UpdatedAt=excluded.UpdatedAt
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$title", $"作品 {id}");
            cmd.Parameters.AddWithValue("$score", (object?)after.Rating ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if (applyProfile)
        {
            if (current.Profile.Habits != resolved.Profile.Habits)
                await PreferenceService.SetHabitsInTransactionAsync(conn, tx, resolved.Profile.Habits, ct);
            foreach (int id in current.Profile.Works.Keys.Union(resolved.Profile.Works.Keys))
            {
                var after = resolved.Profile.Works.GetValueOrDefault(id);
                if (after != current.Profile.Works.GetValueOrDefault(id))
                    await PreferenceService.SetWorkInTransactionAsync(conn, tx, id, after, ct);
            }
        }
        tx.Commit();
    }, ct);
}
