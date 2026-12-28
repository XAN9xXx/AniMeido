using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;

namespace AniMeido.Plugin.Base.Services;

public readonly record struct SyncWork(int? Mark, double? Rating);
public enum SyncField { Mark, Rating, Attitude, ExcludeFromLearning, Completion, LikeFrom, DislikeThrough }
public sealed record SyncDifference(int AnimeId, SyncField Field, double? Local, double? Remote,
    double? Proposed, bool Conflict)
{
    // 全库习惯只在差异列表中用 0 区别于作品，不写入作品字典或查资料。
    public bool IsHabit => Field is SyncField.Completion or SyncField.LikeFrom or SyncField.DislikeThrough;

    internal double? SelectedValue(Dictionary<(int, SyncField), bool> choices)
    {
        if (!Conflict) return Proposed;
        if (!choices.TryGetValue((AnimeId, Field), out var remote))
            throw new InvalidOperationException("请先选择每项冲突要保留的值。");
        return remote ? Remote : Local;
    }
}

internal sealed record SyncLibrary(Dictionary<int, SyncWork> Works, PreferenceSnapshot Profile)
{
    internal void CheckUnchanged(SyncLibrary current)
    {
        if (!Same(Works, current.Works) || Profile.Habits != current.Profile.Habits ||
            !Same(Profile.Works, current.Profile.Works))
            throw new InvalidOperationException("本机数据已变化，请重新预览。");
    }

    private static bool Same<T>(IReadOnlyDictionary<int, T> a, IReadOnlyDictionary<int, T> b) where T : struct, IEquatable<T>
        => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && v.Equals(p.Value));
}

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
        => PreviewLibrary(WithoutProfile(baseline), WithoutProfile(local), WithoutProfile(remote));

    private static SyncLibrary WithoutProfile(Dictionary<int, SyncWork> works)
        => new(works, new(default, new Dictionary<int, WorkPreference>()));

    internal static IReadOnlyList<SyncDifference> PreviewLibrary(SyncLibrary baseline, SyncLibrary local, SyncLibrary remote)
    {
        List<SyncDifference> rows = [];
        var original = baseline.Profile.Habits;
        var here = local.Profile.Habits;
        var there = remote.Profile.Habits;
        Compare(0, SyncField.Completion, (int)original.Completion, (int)here.Completion, (int)there.Completion);
        // 两端各自的区间都有效。只有跨端取值且两值都改过，才可能合并出重叠区间。
        bool CanOverlap(PreferenceHabits like, PreferenceHabits dislike) =>
            like.LikeFrom != original.LikeFrom && dislike.DislikeThrough != original.DislikeThrough
            && like.LikeFrom <= dislike.DislikeThrough;
        bool thresholdsConflict = CanOverlap(here, there) || CanOverlap(there, here);
        Compare(0, SyncField.LikeFrom, original.LikeFrom, here.LikeFrom, there.LikeFrom, thresholdsConflict);
        Compare(0, SyncField.DislikeThrough, original.DislikeThrough, here.DislikeThrough, there.DislikeThrough, thresholdsConflict);
        foreach (int id in local.Works.Keys.Concat(remote.Works.Keys)
            .Concat(local.Profile.Works.Keys).Concat(remote.Profile.Works.Keys).Distinct().Order())
        {
            var b = baseline.Works.GetValueOrDefault(id);
            var l = local.Works.GetValueOrDefault(id);
            var r = remote.Works.GetValueOrDefault(id);
            Compare(id, SyncField.Mark, b.Mark, l.Mark, r.Mark);
            Compare(id, SyncField.Rating, b.Rating, l.Rating, r.Rating);
            var bp = baseline.Profile.Works.GetValueOrDefault(id);
            var lp = local.Profile.Works.GetValueOrDefault(id);
            var rp = remote.Profile.Works.GetValueOrDefault(id);
            Compare(id, SyncField.Attitude, (int?)bp.Attitude, (int?)lp.Attitude, (int?)rp.Attitude);
            Compare(id, SyncField.ExcludeFromLearning, bp.ExcludeFromLearning ? 1 : 0,
                lp.ExcludeFromLearning ? 1 : 0, rp.ExcludeFromLearning ? 1 : 0);
        }
        return rows;

        void Compare(int id, SyncField field, double? before, double? left, double? right, bool forceChoice = false)
        {
            if (left == right) return;
            bool conflict = forceChoice || (left != before && right != before);
            rows.Add(new(id, field, left, right, conflict ? null : left == before ? right : left, conflict));
        }
    }

    public static Dictionary<int, SyncWork> Resolve(Dictionary<int, SyncWork> local, IReadOnlyList<SyncDifference> rows,
        Dictionary<(int AnimeId, SyncField Field), bool> useRemote)
    {
        var result = new Dictionary<int, SyncWork>(local);
        foreach (var row in rows)
        {
            if (row.Field is not (SyncField.Mark or SyncField.Rating)) continue;
            var value = row.SelectedValue(useRemote);
            var work = result.GetValueOrDefault(row.AnimeId);
            work = row.Field == SyncField.Mark ? work with { Mark = (int?)value } : work with { Rating = value };
            if (work == default) result.Remove(row.AnimeId);
            else result[row.AnimeId] = work;
        }
        return result;
    }

    internal static PreferenceHabits ResolveHabits(PreferenceHabits habits, IReadOnlyList<SyncDifference> rows,
        Dictionary<(int, SyncField), bool> choices)
    {
        foreach (var row in rows.Where(row => row.IsHabit))
        {
            var value = row.SelectedValue(choices);
            habits = row.Field switch
            {
                SyncField.Completion => habits with { Completion = (CompletionHabit)(int)value!.Value },
                SyncField.LikeFrom => habits with { LikeFrom = value },
                SyncField.DislikeThrough => habits with { DislikeThrough = value },
                _ => throw new ArgumentOutOfRangeException(nameof(rows))
            };
        }
        if (habits.LikeFrom <= habits.DislikeThrough)
            throw new InvalidOperationException("喜欢的最低分要高于不喜欢的最高分，请重新选择这两个分值。");
        habits.Validate();
        return habits;
    }

    internal static SyncLibrary ResolveLibrary(SyncLibrary local, IReadOnlyList<SyncDifference> rows,
        Dictionary<(int, SyncField), bool> choices)
    {
        var habits = ResolveHabits(local.Profile.Habits, rows, choices);
        var preferences = new Dictionary<int, WorkPreference>(local.Profile.Works);
        foreach (var row in rows.Where(r => r.Field is SyncField.Attitude or SyncField.ExcludeFromLearning))
        {
            var value = row.SelectedValue(choices);
            var work = preferences.GetValueOrDefault(row.AnimeId);
            work = row.Field == SyncField.Attitude ? work with { Attitude = (WorkAttitude?)(int?)value }
                : work with { ExcludeFromLearning = value == 1 };
            if (work == default) preferences.Remove(row.AnimeId);
            else preferences[row.AnimeId] = work;
        }
        return new(Resolve(local.Works, rows, choices), new(habits, preferences));
    }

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
