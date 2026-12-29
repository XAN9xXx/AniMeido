using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

public sealed class DesktopFixtureCleanupTests
{
    [Fact]
    public async Task CleanupFinishesWhenTheLastFileReaderClosesAfterTheDatabaseStops()
    {
        var fixture = await Fixture.CreateAsync();
        var root = Path.GetDirectoryName(fixture.DatabasePath)!;
        try
        {
            Task cleanup;
            using (File.Open(fixture.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                cleanup = fixture.DisposeAsync().AsTask();
                await Assert.ThrowsAsync<ObjectDisposedException>(() => fixture.Factory.OpenAsync());
            }

            await cleanup.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root)) await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task CleanupReportsAPersistentSharingViolationInsteadOfAbandoningTheDatabase()
    {
        var fixture = await Fixture.CreateAsync();
        try
        {
            using var reader = File.Open(fixture.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var failure = await Assert.ThrowsAsync<IOException>(
                () => fixture.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(unchecked((int)0x80070020), failure.HResult);
            Assert.True(File.Exists(fixture.DatabasePath));
        }
        finally { await fixture.DisposeAsync(); }
    }
}
