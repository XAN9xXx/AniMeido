using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

internal static class CacheQueue
{
    internal static async Task RunBehindWriteAsync(SqliteConnectionFactory factory,
        CacheService cache, params Func<Task>[] operations)
    {
        var pending = new List<Task>();
        try
        {
            // 保留 SQLite 的写入资格而不阻止读。无关写入先占住缓存队列，其余操作按调用顺序排队。
            using var connection = await factory.OpenAsync();
            using var reservation = connection.BeginTransaction(deferred: false);
            pending.Add(cache.SetCacheAsync("queue-blocker", "unrelated", TimeSpan.FromHours(1)));
            foreach (var start in operations) pending.Add(start());
            Assert.All(pending, task => Assert.False(task.IsCompleted));
        }
        finally
        {
            await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
