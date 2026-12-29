using AniMeido.Plugin.Base.Services;
using Microsoft.Data.Sqlite;

namespace AniMeido.Tests;

/// <summary>每个测试实例独占的个人数据库；复用生产结构，并提供真实 SQLite 锁等待。</summary>
internal sealed class PersonalDatabaseFixture : IAsyncLifetime, IDisposable
{
    private readonly MockAppDataPaths _paths = new();

    internal SqliteConnectionFactory Factory { get; }

    public PersonalDatabaseFixture()
    {
        Factory = new SqliteConnectionFactory(_paths);
    }

    public async Task InitializeAsync()
    {
        await using var connection = await Factory.OpenAsync();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL";
            Assert.Equal("wal", await command.ExecuteScalarAsync());
        }

        await CreateOfflineSchemaAsync(connection);
        await PersonalDatabaseSchema.UpgradeEmptyDatabaseAsync(connection);
    }

    internal static async Task CreateOfflineSchemaAsync(SqliteConnection connection)
    {
        await PersonalDatabaseSchema.CreateInitialBusinessTablesBeforeConfigAsync(connection);
        await using (var command = connection.CreateCommand())
        {
            // config 属于 App；业务表和迁移继续复用 Core 的真实入口。
            command.CommandText = "CREATE TABLE IF NOT EXISTS config(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)";
            await command.ExecuteNonQueryAsync();
        }
        await PersonalDatabaseSchema.CreateInitialBusinessTablesAfterConfigAsync(connection);
        await PersonalDatabaseSchema.RunMigrationsAsync(connection);
    }

    internal Task<SqliteConnection> LockExclusiveAsync() => TestDatabaseLock.AcquireAsync(Factory);

    public void Dispose() => _paths.Dispose();

    public Task DisposeAsync()
    {
        Dispose();
        return Task.CompletedTask;
    }
}
