using AniMeido.App.Services;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging;

namespace AniMeido.Tests;

[Collection(DevDataRootCollection.Name)]
public sealed class StartupMigrationLoggingTests : DbTestBase
{
    [Fact]
    public async Task ClosingDuringMigrationDoesNotLogNormalCancellation()
    {
        using var logs = new CapturedLog();
        using var cancellation = new CancellationTokenSource();
        var cancelled = new OperationCanceledException(cancellation.Token);
        var gate = new StartupMigrationGate(_ =>
        {
            cancellation.Cancel();
            return Task.FromException(cancelled);
        });

        Assert.False(await gate.TryRunAsync(cancellation.Token));

        Assert.False(gate.IsRunning);
        Assert.False(gate.IsReady);
        Assert.Empty(logs.Events);
    }

    [Fact]
    public async Task ClosingAfterMigrationReturnsDoesNotLogTheFinalCancellationCheck()
    {
        using var logs = new CapturedLog();
        using var cancellation = new CancellationTokenSource();
        var gate = new StartupMigrationGate(_ =>
        {
            cancellation.Cancel();
            return Task.CompletedTask;
        });

        Assert.False(await gate.TryRunAsync(cancellation.Token));

        Assert.False(gate.IsReady);
        Assert.False(gate.IsRunning);
        Assert.Empty(logs.Events);
    }

    [Fact]
    public async Task FailedMigrationIsLoggedOnceByTheMigrationOperationAsAnError()
    {
        using (var connection = await DbFactory.OpenAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA user_version = 123";
            await command.ExecuteNonQueryAsync();
        }
        using var logs = new CapturedLog();
        using var http = new HttpClient();
        var operationLog = new RecordingLogger<PublicIdMigrationService>();
        var migration = new PublicIdMigrationService(DbFactory, http, operationLog);
        var gate = new StartupMigrationGate(ct => migration.MigrateAsync(ct));

        Assert.False(await gate.TryRunAsync());

        Assert.Empty(logs.Events);
        var entry = Assert.Single(operationLog.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<InvalidDataException>(entry.Exception);
        Assert.False(gate.IsReady);
        Assert.False(gate.IsRunning);
    }
}
