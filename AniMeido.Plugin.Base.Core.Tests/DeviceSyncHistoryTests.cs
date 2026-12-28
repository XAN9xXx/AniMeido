using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class DeviceSyncHistoryTests
{
    [Fact]
    public async Task ApplyingRemoteMarks_PreservesLocalEventsWithoutDatingOldCompletionsToToday()
    {
        using var paths = new MockAppDataPaths();
        var library = await Mobile.MobileLibrary.OpenAsync(paths);
        await library.Tracking.SetStatusAsync(42, AnimeTrackingStatus.Watching);
        var original = Assert.Single(await library.Tracking.GetTrackingEventsAsync());
        var completed = new SyncWork((int)AnimeTrackingStatus.Completed, null);

        await DeviceSync.ApplyLocalAsync(library.Database, await DeviceSync.ReadAsync(library.Database),
            new() { [42] = completed, [43] = completed });

        Assert.Equal(AnimeTrackingStatus.Completed, await library.Tracking.GetStatusAsync(42));
        Assert.Equal(AnimeTrackingStatus.Completed, await library.Tracking.GetStatusAsync(43));
        Assert.Equal(original, Assert.Single(await library.Tracking.GetTrackingEventsAsync()));
        Assert.Empty(await library.Archive.GetTrackingChangesAsync(43));
    }
}
