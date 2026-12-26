using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;

namespace AniMeido.Plugin.Base.Services;

/// <summary>只保存本人选择。推断结果不回写，清除选择后由推荐重新解释现有记录。</summary>
public sealed class PreferenceService(SqliteConnectionFactory db)
{
    // 今日发现类主题只需展示控制，不读标题、档案正文或隐藏时间。
    internal Task<(HashSet<int> Hidden, HashSet<string> Reduced)> ReadDiscoveryControlsAsync(
        RecommendationFeatureKind kind, CancellationToken ct) => Task.Run(async () =>
    {
        using var connection = await db.OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT AnimeId FROM recommendation_hidden_anime;
            SELECT FeatureKey FROM recommendation_feature_preferences
            WHERE FeatureKind = @kind AND Adjustment = @reduce AND Invalid = 0;
            """;
        command.Parameters.AddWithValue("@kind", (int)kind);
        command.Parameters.AddWithValue("@reduce", (int)RecommendationAdjustment.Reduce);
        var hidden = new HashSet<int>();
        var reduced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) hidden.Add(reader.GetInt32(0));
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct)) reduced.Add(reader.GetString(0));
        return (hidden, reduced);
    }, ct);

    public Task<PreferenceSnapshot> ReadAsync(CancellationToken ct = default) => Task.Run(async () =>
    {
        using var connection = await db.OpenAsync(ct);
        using var tx = connection.BeginTransaction(deferred: true);
        return await ReadInTransactionAsync(connection, tx, ct);
    }, ct);

    public Task<PreferenceHabits> GetHabitsAsync(CancellationToken ct = default) => Task.Run(async () =>
    {
        using var connection = await db.OpenAsync(ct);
        return await ReadHabitsAsync(connection, null, ct);
    }, ct);

    public Task<WorkPreference> GetWorkAsync(int animeId, CancellationToken ct = default) => Task.Run(async () =>
    {
        ArgumentOutOfRangeException.ThrowIfZero(animeId);
        using var connection = await db.OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT AnimeId, Attitude, ExcludeFromLearning FROM work_preferences WHERE AnimeId=@id";
        command.Parameters.AddWithValue("@id", animeId);
        using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadWork(reader) : default;
    }, ct);

    public Task SetHabitsAsync(PreferenceHabits habits, CancellationToken ct = default)
        => WriteAsync((conn, tx) => SetHabitsInTransactionAsync(conn, tx, habits, ct), ct);

    public Task SetWorkAsync(int animeId, WorkPreference preference, CancellationToken ct = default)
        => WriteAsync((conn, tx) => SetWorkInTransactionAsync(conn, tx, animeId, preference, ct), ct);

    private async Task WriteAsync(Func<SqliteConnection, SqliteTransaction, Task> write, CancellationToken ct)
    {
        using var operation = db.Access.BeginWrite();
        await Task.Run(async () =>
        {
            using var connection = await db.OpenAsync(ct);
            using var tx = connection.BeginTransaction();
            await write(connection, tx);
            tx.Commit();
        }, ct).ConfigureAwait(false);
    }

    internal static async Task<PreferenceSnapshot> ReadInTransactionAsync(
        SqliteConnection conn, SqliteTransaction? tx, CancellationToken ct)
    {
        var habits = await ReadHabitsAsync(conn, tx, ct);
        using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT AnimeId, Attitude, ExcludeFromLearning FROM work_preferences";
        using var reader = await command.ExecuteReaderAsync(ct);
        var works = new Dictionary<int, WorkPreference>();
        while (await reader.ReadAsync(ct))
            works.Add(reader.GetInt32(0), ReadWork(reader));
        return new PreferenceSnapshot(habits, works);
    }

    private static WorkPreference ReadWork(SqliteDataReader reader) =>
        new(reader.IsDBNull(1) ? null : (WorkAttitude)reader.GetInt32(1), reader.GetBoolean(2));

    private static async Task<PreferenceHabits> ReadHabitsAsync(
        SqliteConnection conn, SqliteTransaction? tx, CancellationToken ct)
    {
        using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT Completion, LikeFrom, DislikeThrough FROM preference_habits WHERE Id=1";
        using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new PreferenceHabits((CompletionHabit)reader.GetInt32(0),
                reader.IsDBNull(1) ? null : reader.GetDouble(1),
                reader.IsDBNull(2) ? null : reader.GetDouble(2))
            : default;
    }

    internal static async Task SetHabitsInTransactionAsync(
        SqliteConnection conn, SqliteTransaction tx, PreferenceHabits habits, CancellationToken ct)
    {
        habits.Validate();
        using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = habits == default
            ? "DELETE FROM preference_habits WHERE Id=1"
            : """
                INSERT INTO preference_habits(Id, Completion, LikeFrom, DislikeThrough)
                VALUES(1, @completion, @like, @dislike)
                ON CONFLICT(Id) DO UPDATE SET Completion=excluded.Completion,
                    LikeFrom=excluded.LikeFrom, DislikeThrough=excluded.DislikeThrough
                """;
        command.Parameters.AddWithValue("@completion", (int)habits.Completion);
        command.Parameters.AddWithValue("@like", (object?)habits.LikeFrom ?? DBNull.Value);
        command.Parameters.AddWithValue("@dislike", (object?)habits.DislikeThrough ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal static async Task SetWorkInTransactionAsync(SqliteConnection conn, SqliteTransaction tx,
        int animeId, WorkPreference preference, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfZero(animeId);
        preference.Validate();
        using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = preference == default
            ? "DELETE FROM work_preferences WHERE AnimeId=@id"
            : """
                INSERT INTO work_preferences(AnimeId, Attitude, ExcludeFromLearning)
                VALUES(@id, @attitude, @exclude)
                ON CONFLICT(AnimeId) DO UPDATE SET Attitude=excluded.Attitude,
                    ExcludeFromLearning=excluded.ExcludeFromLearning
                """;
        command.Parameters.AddWithValue("@id", animeId);
        command.Parameters.AddWithValue("@attitude", preference.Attitude is { } attitude ? (int)attitude : DBNull.Value);
        command.Parameters.AddWithValue("@exclude", preference.ExcludeFromLearning);
        await command.ExecuteNonQueryAsync(ct);
    }
}
