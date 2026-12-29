using AniMeido.Plugin.Base.Services;
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace AniMeido.Tests;

public sealed partial class PublicIdMigrationTests
{
    private static readonly TimeSpan SchedulingReturnBudget = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SchedulingCompletionBudget = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Migration_ReturnsWhileSqliteIsLocked_AndFinishesWithoutTheCallingUiContext()
    {
        await CreateV8Async();
        await ExecuteAsync("INSERT INTO tracking VALUES(1,1,@at)");
        using var handler = new PublicIdMappingHandler();
        using var client = Client(handler);
        using var blocker = await TestDatabaseLock.AcquireAsync(DbFactory);
        var context = new PausedUiContext();
        var service = Service(client);
        var invocation = context.StartOnThread(() => service.MigrateAsync(), SchedulingCompletionBudget);
        try
        {
            var migrating = await invocation.WaitForReturnAsync(SchedulingReturnBudget);
            Assert.False(migrating.IsCompleted);
            Assert.Empty(handler.Paths);

            blocker.Dispose();
            var completed = await Task.WhenAny(migrating, context.FirstPost).WaitAsync(SchedulingCompletionBudget);
            Assert.Same(migrating, completed);
            await migrating;

            Assert.Equal(0, context.PostCount);
            await AssertSchedulingMigrationResultAsync();
        }
        finally
        {
            blocker.Dispose();
            context.Resume();
            await invocation.FinishAsync();
        }
    }

    [Fact]
    public async Task Migration_KeepsAdmissionThroughStopAndThePostCommitMapConnection()
    {
        await CreateV8Async();
        await ExecuteAsync("INSERT INTO tracking VALUES(1,1,@at)");
        using var handler = new GatedMigrationHandler(new PublicIdMappingHandler());
        using var client = Client(handler);
        var migrating = Service(client).MigrateAsync();
        Task? stopping = null;
        try
        {
            await handler.Entered.WaitAsync(SchedulingCompletionBudget);
            stopping = DbFactory.StopAsync();
            Assert.False(migrating.IsCompleted);
            Assert.False(stopping.IsCompleted);

            handler.Release();
            await migrating.WaitAsync(SchedulingCompletionBudget);
            await stopping.WaitAsync(SchedulingCompletionBudget);

            // 工厂已停止；仅用本夹具的独立只读连接核对提交与 map 发布。
            await AssertSchedulingMigrationResultAsync();
        }
        finally
        {
            handler.Release();
            await Task.WhenAny(migrating).WaitAsync(SchedulingCompletionBudget);
            await migrating.ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (stopping is not null)
            {
                await stopping.WaitAsync(SchedulingCompletionBudget);
            }
        }
    }

    private async Task AssertSchedulingMigrationResultAsync()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        }.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(PersonalDatabaseSchema.CurrentVersion, Convert.ToInt32(await command.ExecuteScalarAsync()));
        command.CommandText = "SELECT AnimeId FROM tracking";
        Assert.Equal(101, Convert.ToInt32(await command.ExecuteScalarAsync()));

        var path = Path.Combine(Paths.RootDirectory, "id-migration-v9.json");
        using var map = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        Assert.Equal(101, map.RootElement.GetProperty("workIds").GetProperty("1").GetInt32());
    }

    private sealed class GatedMigrationHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requests;

        internal Task Entered => _entered.Task;

        internal void Release() => _release.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _requests) == 1)
            {
                _entered.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
