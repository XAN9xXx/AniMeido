using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace AniMeido.Tests;

public sealed partial class MetadataDataSourceTests
{
    [Fact]
    public async Task LateCorruptCacheCleanupPreservesAConcurrentReplacementWithoutAnotherDownload()
    {
        await CreateBaseTablesAsync();
        const string key = "metadata:detail:42";
        var budget = TimeSpan.FromSeconds(5);
        var cache = new CacheService(DbFactory);
        await cache.SetCacheAsync(key, "broken-json", TimeSpan.FromDays(1));
        using var handler = new StubHandler(_ => Raw(DetailJson));
        using var client = Client(handler);
        using var pause = new PausedInvalidCacheWarning(budget);
        var log = new RecordingLogger<MetadataDataSource>(onWrite: pause.OnLog);
        var source = new MetadataDataSource(log, client, cache, new TestTime());
        var oldRead = Task.Run(() => source.GetAnimeDetailAsync(42, CancellationToken.None));
        Task<Anime?>? replacementRead = null;
        Exception? primaryFailure = null;
        try
        {
            await pause.Paused.WaitAsync(budget);
            Assert.False(oldRead.IsCompleted);

            replacementRead = source.GetAnimeDetailAsync(42, CancellationToken.None);
            var replacement = Assert.IsType<Anime>(await replacementRead.WaitAsync(budget));
            Assert.Equal(42, replacement.ID);
            Assert.Equal("中文名", replacement.Title);
            var replacementJson = await cache.GetCacheAsync(key).WaitAsync(budget);
            Assert.NotNull(replacementJson);
            Assert.Equal("/v1/works/42", Assert.Single(handler.GetPaths));
            Assert.False(oldRead.IsCompleted);

            pause.Resume();
            var restored = Assert.IsType<Anime>(await oldRead.WaitAsync(budget));

            Assert.Equal(JsonSerializer.Serialize(replacement, JsonOptions),
                JsonSerializer.Serialize(restored, JsonOptions));
            Assert.Equal("/v1/works/42", Assert.Single(handler.GetPaths));
            Assert.Equal(replacementJson, await cache.GetCacheAsync(key).WaitAsync(budget));
            var restartedCache = new CacheService(DbFactory);
            Assert.Equal(replacementJson, await restartedCache.GetCacheAsync(key).WaitAsync(budget));
            Assert.Equal(2, log.Entries.Count);
            Assert.All(log.Entries, entry =>
            {
                Assert.Equal(LogLevel.Warning, entry.Level);
                Assert.IsAssignableFrom<JsonException>(entry.Exception);
                Assert.Contains("Removing invalid metadata cache", entry.Message);
            });
        }
#pragma warning disable CA1031 // 主断言失败时仍释放真实日志门闩，并保留排空失败信息。
        catch (Exception ex)
        {
            primaryFailure = ex;
            throw;
        }
#pragma warning restore CA1031
        finally
        {
            pause.Resume();
            Task pending = replacementRead is null ? oldRead : Task.WhenAll(oldRead, replacementRead);
            await WaitForObservedCompletionAsync(pending, budget, primaryFailure);
        }
    }

    private sealed class PausedInvalidCacheWarning(TimeSpan budget) : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _invalidWarnings;
        internal Task Paused => _paused.Task;

        internal void Resume() => _release.Set();

        internal void OnLog(RecordedLog entry)
        {
            if (entry is not { Level: LogLevel.Warning, Exception: JsonException }
                || !entry.Message.StartsWith("Removing invalid metadata cache", StringComparison.Ordinal)
                || Interlocked.Increment(ref _invalidWarnings) != 1)
            {
                return;
            }

            _paused.TrySetResult();
            if (!_release.Wait(budget))
                throw new TimeoutException("The test did not release the first invalid-cache warning.");
        }

        public void Dispose() => _release.Dispose();
    }
}
