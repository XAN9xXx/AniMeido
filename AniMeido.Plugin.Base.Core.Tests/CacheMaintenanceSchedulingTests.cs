using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class CacheMaintenanceSchedulingTests : IAsyncLifetime
{
    private static readonly TimeSpan CompletionBudget = TimeSpan.FromSeconds(5);
    private readonly PersonalDatabaseFixture _database = new();
    private SqliteConnectionFactory Factory => _database.Factory;

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task CleanExpired_ReturnsWhileSqliteIsLocked_AndFinishesWithoutResumingTheCallingContext()
    {
        var cache = new CacheService(Factory);
        await cache.SetCacheAsync("expired", "old", TimeSpan.FromDays(-31));
        await cache.SetCacheAsync("retained", "offline", TimeSpan.FromDays(-1));
        await _database.AssertNonBlockingAsync(cache.CleanExpiredAsync);

        Assert.Equal(0L, await RowCountAsync("expired"));
        Assert.Equal(1L, await RowCountAsync("retained"));
        Assert.Equal("offline", await cache.GetCacheAllowExpiredAsync("retained"));
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task CleanExpired_QueuesBehindAnAlreadyRegisteredFreshWrite_AndKeepsItsNewValue()
    {
        var cache = new CacheService(Factory);
        await cache.SetCacheAsync("fixture", "expired", TimeSpan.FromDays(-31));
        await CacheQueue.RunBehindWriteAsync(Factory, cache,
            () => cache.SetCacheAsync("fixture", "fresh", TimeSpan.FromDays(1)),
            cache.CleanExpiredAsync);
        Assert.Equal("fresh", await cache.GetCacheAsync("fixture"));
        Assert.Equal("fresh", await new CacheService(Factory).GetCacheAsync("fixture"));
    }

    [Theory]
    [InlineData(-31, false)]
    [InlineData(-29, true)]
    [Trait("Category", "Mechanism")]
    public async Task CleanExpired_UsesTheSameThirtyDayRetentionForSqliteAndHotMemory(int expiresInDays, bool retained)
    {
        var cache = new CacheService(Factory);
        await cache.SetCacheAsync("fixture", "cached-data", TimeSpan.FromDays(expiresInDays));
        Assert.Equal(1L, await RowCountAsync("fixture"));

        await cache.CleanExpiredAsync();

        Assert.Equal(retained ? 1L : 0L, await RowCountAsync("fixture"));
        Assert.Equal(retained, cache.IsInMemory("fixture"));
        Assert.Null(await cache.GetCacheAsync("fixture"));
        Assert.Equal(retained ? "cached-data" : null, await cache.GetCacheAllowExpiredAsync("fixture"));
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task CleanExpired_ImportBusyLeavesSqliteAndMemoryUntouched()
    {
        var cache = new CacheService(Factory);
        await cache.SetCacheAsync("fixture", "expired", TimeSpan.FromDays(-31));
        using var import = Factory.Access.BeginExclusive();
        await import.WaitForDrainAsync(CancellationToken.None);
        var cleaning = IndependentDataOperation.RunAsync(cache.CleanExpiredAsync);

        await cleaning.WaitAsync(CompletionBudget);

        Assert.Equal(1L, await RowCountAsync("fixture"));
        Assert.True(cache.IsInMemory("fixture"));
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task CleanExpired_SqlFailureKeepsObservedData_AndDoesNotBlockLaterMutationOrRetry()
    {
        var cache = new CacheService(Factory);
        await cache.SetCacheAsync("expired", "old", TimeSpan.FromDays(-31));
        await ExecuteAsync("""
            CREATE TRIGGER reject_fixture_cleanup BEFORE DELETE ON cache
            WHEN OLD.CacheKey='expired'
            BEGIN SELECT RAISE(ABORT, 'fixture cleanup failure'); END;
            """);

        await cache.CleanExpiredAsync().WaitAsync(CompletionBudget);

        Assert.Equal(1L, await RowCountAsync("expired"));
        Assert.True(cache.IsInMemory("expired"));
        await cache.SetCacheAsync("fresh", "new", TimeSpan.FromDays(1)).WaitAsync(CompletionBudget);
        Assert.Equal("new", await cache.GetCacheAsync("fresh"));

        await ExecuteAsync("DROP TRIGGER reject_fixture_cleanup;");
        await cache.CleanExpiredAsync().WaitAsync(CompletionBudget);
        Assert.Equal(0L, await RowCountAsync("expired"));
        Assert.False(cache.IsInMemory("expired"));
        Assert.Equal("new", await cache.GetCacheAsync("fresh"));
    }

    private async Task<long> RowCountAsync(string key)
    {
        using var connection = await Factory.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM cache WHERE CacheKey=@key";
        command.Parameters.AddWithValue("@key", key);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task ExecuteAsync(string sql)
    {
        using var connection = await Factory.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
