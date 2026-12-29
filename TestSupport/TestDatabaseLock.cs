using AniMeido.Plugin.Base.Services;
using Microsoft.Data.Sqlite;

namespace AniMeido.Tests;

internal static class TestDatabaseLock
{
    internal static async Task<SqliteConnection> AcquireAsync(SqliteConnectionFactory factory)
    {
        // 初始化启用 WAL 后，池中的原生连接仍持有此临时库；先关闭本库的工厂池才能切换模式。
        using (var pooledConnection = factory.CreateConnection())
        {
            SqliteConnection.ClearPool(pooledConnection);
        }

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = factory.DatabasePath,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        }.ToString());
        try
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandTimeout = 2;
            // WAL 允许读者绕过写锁；此夹具明确使用文件独占锁，覆盖真实 busy 等待。
            command.CommandText = "PRAGMA journal_mode=DELETE;";
            Xunit.Assert.Equal("delete", await command.ExecuteScalarAsync());
            command.CommandText = "BEGIN EXCLUSIVE;";
            await command.ExecuteNonQueryAsync();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

internal static class IndependentDataOperation
{
    // 模拟另一个调用方，不继承导入等操作通过 AsyncLocal 获得的嵌套读写资格。
    internal static Task RunAsync(Func<Task> action)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Run(action);
    }
}
