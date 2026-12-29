using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class CacheReadSchedulingTests : IAsyncLifetime
{
    private static readonly TimeSpan ReturnBudget = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CompletionBudget = TimeSpan.FromSeconds(5);
    private readonly PersonalDatabaseFixture _database = new();
    private SqliteConnectionFactory Factory => _database.Factory;

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [InlineData(false, 24, true)]
    [InlineData(false, -24, false)]
    [InlineData(true, 24, true)]
    [InlineData(true, -24, true)]
    [InlineData(true, -744, false)]
    public async Task ColdRead_ReturnsWhileSqliteIsLocked_AndPreservesValidityAndRetention(
        bool allowExpired, int expiresInHours, bool retained)
    {
        await new CacheService(Factory).SetCacheAsync("fixture", "cached-data", TimeSpan.FromHours(expiresInHours));
        var cache = new CacheService(Factory);
        using var blocker = await _database.LockExclusiveAsync();
        var context = new PausedUiContext();
        var invocation = context.StartOnThread(() => Read(cache, "fixture", allowExpired), CompletionBudget);
        Task<string?> operation;
        try
        {
            operation = await invocation.WaitForReturnAsync(ReturnBudget);
            Assert.False(operation.IsCompleted);
            blocker.Dispose();
            await operation.WaitAsync(CompletionBudget);
            Assert.Equal(0, context.PostCount);
        }
        finally
        {
            blocker.Dispose();
            context.Resume();
            await invocation.FinishAsync();
        }

        Assert.Equal(retained ? "cached-data" : null, await operation);
    }

    [Theory]
    [InlineData(false, 24)]
    [InlineData(true, 24)]
    [InlineData(true, -24)]
    public async Task HotRead_CompletesSynchronouslyEvenWhileSqliteIsLocked(bool allowExpired, int expiresInHours)
    {
        var cache = new CacheService(Factory);
        await cache.SetCacheAsync("fixture", "hot-data", TimeSpan.FromHours(expiresInHours));
        using var blocker = await _database.LockExclusiveAsync();

        var operation = Read(cache, "fixture", allowExpired);
        try
        {
            Assert.True(operation.IsCompletedSuccessfully);
            Assert.Equal("hot-data", await operation);
        }
        finally
        {
            blocker.Dispose();
            await Task.WhenAny(operation).WaitAsync(CompletionBudget);
            await ((Task)operation).ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    [Fact]
    public async Task CancellingAMixedBatchInTheQueueDoesNotReleaseTheWriteOrStarveTheNextRead()
    {
        var cache = new CacheService(Factory);
        await cache.SetCacheAsync("hot", "offline", TimeSpan.FromDays(-1));
        await new CacheService(Factory).SetCacheAsync("cold", "old", TimeSpan.FromDays(1));

        using var connection = await Factory.OpenAsync();
        using var reservation = connection.BeginTransaction(deferred: false);
        using var cancellation = new CancellationTokenSource();
        var saving = cache.SetCacheAsync("cold", "new", TimeSpan.FromDays(1));
        var batch = cache.GetCachesAllowExpiredAsync(["hot", "cold"], cancellation.Token);
        var next = cache.GetCacheAsync("cold");
        try
        {
            Assert.False(batch.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batch.WaitAsync(CompletionBudget));
            Assert.False(saving.IsCompleted);
            Assert.False(next.IsCompleted);
            Assert.Equal("offline", await cache.GetCacheAllowExpiredAsync("hot").WaitAsync(CompletionBudget));
        }
        finally
        {
            reservation.Rollback();
            await Task.WhenAll(saving, next).WaitAsync(CompletionBudget);
        }

        Assert.Equal("new", await next);
        var retry = await cache.GetCachesAllowExpiredAsync(["cold", "hot", "missing", "cold"], default);
        Assert.Equal(2, retry.Count);
        Assert.Equal("new", retry["cold"]);
        Assert.Equal("offline", retry["hot"]);
    }

    public enum CacheMutationKind { Set, Remove, Clear }

    [Theory]
    [InlineData(CacheMutationKind.Set)]
    [InlineData(CacheMutationKind.Remove)]
    [InlineData(CacheMutationKind.Clear)]
    [Trait("Category", "Mechanism")]
    public async Task ColdRead_QueuesBehindEarlierMutation_WithoutOverwritingOrRevivingOldData(CacheMutationKind kind)
    {
        await new CacheService(Factory).SetCacheAsync("fixture", "old", TimeSpan.FromDays(1));
        var cache = new CacheService(Factory);
        Task<string?>? read = null;
        await CacheQueue.RunBehindWriteAsync(Factory, cache,
            () => kind switch
            {
                CacheMutationKind.Set => cache.SetCacheAsync("fixture", "new", TimeSpan.FromDays(1)),
                CacheMutationKind.Remove => cache.RemoveCacheAsync("fixture"),
                CacheMutationKind.Clear => cache.ClearAllCacheAsync(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            },
            () => read = cache.GetCacheAsync("fixture"));

        Assert.NotNull(read);
        var expected = kind == CacheMutationKind.Set ? "new" : null;
        Assert.Equal(expected, await read);
        Assert.Equal(expected, await cache.GetCacheAsync("fixture"));
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task ColdRead_CapturesGenerationBeforeQueueing_AndRejectsDataWrittenAfterClear()
    {
        await new CacheService(Factory).SetCacheAsync("fixture", "old", TimeSpan.FromDays(1));
        using var writer = await Factory.OpenAsync();
        var cache = new CacheService(Factory, clearImages: () =>
        {
            // 清空 SQLite 后、清理退出前出现了新值。旧代次的读取不能拿到它。
            using var command = writer.CreateCommand();
            command.CommandText = "INSERT INTO cache (CacheKey, Data, ExpiresAt) VALUES('fixture', 'after-clear', '2099-01-01T00:00:00Z')";
            command.ExecuteNonQuery();
        });

        Task<string?>? read = null;
        await CacheQueue.RunBehindWriteAsync(Factory, cache, cache.ClearAllCacheAsync,
            () => read = cache.GetCacheAsync("fixture"));

        Assert.NotNull(read);
        Assert.Null(await read);
        Assert.Equal("after-clear", await cache.GetCacheAsync("fixture"));
    }

    private static Task<string?> Read(CacheService cache, string key, bool allowExpired)
        => allowExpired ? cache.GetCacheAllowExpiredAsync(key) : cache.GetCacheAsync(key);
}
