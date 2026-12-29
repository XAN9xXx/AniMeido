using AniMeido.App.Services;

namespace AniMeido.Tests;

[Collection(DevDataRootCollection.Name)]
public sealed class RollbackDataLoggingTests
{
    [Fact]
    public async Task StorePropagatesDeletionFailureWithoutLoggingItBeforeTheCaller()
    {
        using var paths = new MockAppDataPaths();
        var directory = Path.Combine(paths.BackupDirectory, "update", "AniMeido-before-restore-20261026-120000");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "saved.db");
        await File.WriteAllTextAsync(path, "synthetic data");
        using var logs = new CapturedLog();
        await using var store = new RollbackDataStore(paths);
        using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        var error = await Record.ExceptionAsync(() => store.DeleteAsync(directory));

        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Empty(logs.Events);
        Assert.True(File.Exists(path));
    }
}
