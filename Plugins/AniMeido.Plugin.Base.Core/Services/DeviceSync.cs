using AniMeido.Contracts.Models;
using Microsoft.Data.Sqlite;

namespace AniMeido.Plugin.Base.Services;

public readonly record struct SyncWork(int? Mark, double? Rating);
public enum SyncField { Mark, Rating }
public sealed record SyncDifference(int AnimeId, SyncField Field, double? Local, double? Remote,
    double? Proposed, bool Conflict);

public static class DeviceSync
{
    // 一个查询取同一时刻的两种字段。没有标记、只有评分的作品也要送入预览。
    public static async Task<Dictionary<int, SyncWork>> ReadAsync(SqliteConnectionFactory db, CancellationToken ct = default)
        => (await ReadSnapshotAsync(db, ct)).Works;

    internal static async Task<(Dictionary<int, SyncWork> Works, int LocalOnlyCount)> ReadSnapshotAsync(
        SqliteConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await ReadSnapshotAsync(conn, null, ct);
    }

    private static async Task<(Dictionary<int, SyncWork> Works, int LocalOnlyCount)> ReadSnapshotAsync(
        SqliteConnection conn, SqliteTransaction? tx, CancellationToken ct)
    {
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
        int localOnlyCount = 0;
        while (await reader.ReadAsync(ct))
        {
            int id = reader.GetInt32(0);
            // 旧库未匹配的编号只在本机有效。预览、提交和写回都用同一份公共作品集合。
            if (id <= 0)
            {
                localOnlyCount++;
                continue;
            }
            result.Add(id, new(reader.IsDBNull(1) ? null : reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetDouble(2)));
        }
        return (result, localOnlyCount);
    }

    public static IReadOnlyList<SyncDifference> Preview(Dictionary<int, SyncWork> baseline,
        Dictionary<int, SyncWork> local, Dictionary<int, SyncWork> remote)
    {
        List<SyncDifference> rows = [];
        foreach (int id in baseline.Keys.Union(local.Keys).Union(remote.Keys).Order())
        {
            var b = baseline.GetValueOrDefault(id);
            var l = local.GetValueOrDefault(id);
            var r = remote.GetValueOrDefault(id);
            Compare(SyncField.Mark, b.Mark, l.Mark, r.Mark);
            Compare(SyncField.Rating, b.Rating, l.Rating, r.Rating);

            void Compare(SyncField field, double? before, double? here, double? there)
            {
                if (here == there) return;
                bool conflict = here != before && there != before;
                rows.Add(new(id, field, here, there, conflict ? null : here == before ? there : here, conflict));
            }
        }
        return rows;
    }

    public static Dictionary<int, SyncWork> Resolve(Dictionary<int, SyncWork> local, IReadOnlyList<SyncDifference> rows,
        Dictionary<(int AnimeId, SyncField Field), bool> useRemote)
    {
        var result = new Dictionary<int, SyncWork>(local);
        foreach (var row in rows)
        {
            var value = row.Proposed;
            if (row.Conflict)
            {
                if (!useRemote.TryGetValue((row.AnimeId, row.Field), out var remote))
                    throw new InvalidOperationException("请先选择要保留的标记或评分。");
                value = remote ? row.Remote : row.Local;
            }
            var work = result.GetValueOrDefault(row.AnimeId);
            work = row.Field == SyncField.Mark ? work with { Mark = (int?)value } : work with { Rating = value };
            if (work == default) result.Remove(row.AnimeId);
            else result[row.AnimeId] = work;
        }
        return result;
    }

    public static Task ApplyLocalAsync(SqliteConnectionFactory db, Dictionary<int, SyncWork> expected,
        Dictionary<int, SyncWork> resolved, CancellationToken ct = default) => Task.Run(async () =>
    {
        using var operation = db.Access.BeginWrite();
        using var conn = await db.OpenAsync(ct);
        using var tx = conn.BeginTransaction();
        var (current, _) = await ReadSnapshotAsync(conn, tx, ct);
        if (current.Count != expected.Count || expected.Any(p => !current.TryGetValue(p.Key, out var v) || v != p.Value))
            throw new InvalidOperationException("本机数据已变化，请重新预览。");

        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var id in current.Keys.Union(resolved.Keys))
        {
            var before = current.GetValueOrDefault(id);
            var after = resolved.GetValueOrDefault(id);
            if (id <= 0 || after.Mark is < 1 or > 7) throw new ArgumentOutOfRangeException(nameof(resolved));
            ArchiveService.ValidateRating(after.Rating);
            if (before.Mark != after.Mark)
            {
                if (after.Mark is int mark)
                    await TrackingService.SetStatusInTransactionAsync(conn, tx, id, (AnimeTrackingStatus)mark,
                        now, true, true, null, ct);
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
        tx.Commit();
    }, ct);}
