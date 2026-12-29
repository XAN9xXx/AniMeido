using AniMeido.Contracts.Desktop;
using AniMeido.Contracts.Playback;
using AniMeido.Plugin.Base.Services;
using Microsoft.Data.Sqlite;

namespace AniMeido.Tests;

public sealed class ScreenshotCaptureTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _database = new();
    private readonly DesktopStub _desktop = new();
    private ArchiveService Archive => new(_database.Factory);
    private ScreenshotArchiveService Service => new(Archive, _desktop, _desktop, _desktop);
    private string Root => Path.Combine(Path.GetDirectoryName(_database.Factory.DatabasePath)!, "captures");

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
        await Archive.SaveScreenshotSettingsAsync(new(true, Root, false, false));
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task CaptureSavesTheFrameAndPlaybackSnapshotAsOneGalleryItem()
    {
        var shot = await Service.CaptureAsync();

        Assert.Equal(shot, Assert.Single(await Archive.GetScreenshotsAsync(animeId: 42)));
        Assert.Equal("示例作品", shot.AnimeTitle);
        Assert.Equal(5, shot.EpisodeNumber);
        Assert.Equal(42.5, shot.PlaybackPositionSeconds);
        Assert.Equal(DesktopStub.Frame.CapturedAt, shot.CapturedAt);
        Assert.Equal(DesktopStub.Frame.WindowTitle, shot.WindowTitle);
        Assert.Equal(DesktopStub.Frame.ProcessName, shot.ProcessName);
        Assert.Equal(shot.FilePath, Assert.Single(Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)));
        Assert.Equal(DesktopStub.Frame.PngData, await File.ReadAllBytesAsync(shot.FilePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlaybackUnavailableStillSavesAnUnassignedScreenshot(bool disconnected)
    {
        _desktop.PlaybackFailure = disconnected ? new IOException("disconnected") : new InvalidOperationException();

        var shot = await Service.CaptureAsync();

        Assert.Equal(shot, Assert.Single(await Archive.GetScreenshotsAsync()));
        Assert.Null(shot.AnimeId);
        Assert.Null(shot.AnimeTitle);
        Assert.Null(shot.EpisodeNumber);
        Assert.Null(shot.PlaybackPositionSeconds);
        Assert.True(File.Exists(shot.FilePath));
    }

    [Fact]
    public async Task DisabledCaptureDoesNotReadTheForegroundWindowOrCreateFiles()
    {
        await Archive.SaveScreenshotSettingsAsync(new(false, Root, false, false));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Service.CaptureAsync());

        Assert.Equal(0, _desktop.Captures);
        Assert.Empty(await Archive.GetScreenshotsAsync());
        Assert.False(Directory.Exists(Root));
    }

    [Fact]
    public async Task FailedGalleryInsertRemovesOnlyTheNewFileEvenWhenCaptureTimesMatch()
    {
        var previous = await Service.CaptureAsync();
        await using (var connection = await _database.Factory.OpenAsync())
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER reject_capture BEFORE INSERT ON screenshots
                BEGIN SELECT RAISE(ABORT, 'fixture rejects new capture'); END;
                """;
            await command.ExecuteNonQueryAsync();
        }

        await Assert.ThrowsAsync<SqliteException>(() => Service.CaptureAsync());

        Assert.Equal(previous, Assert.Single(await Archive.GetScreenshotsAsync()));
        Assert.Equal(previous.FilePath, Assert.Single(Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)));
    }

    private sealed class DesktopStub : IForegroundWindowCaptureService, IActiveAnimePlaybackContextProvider, IScreenshotRecycleBin
    {
        internal static readonly ForegroundWindowCapture Frame = new(
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+rR7sAAAAASUVORK5CYII="),
            "合成窗口", "fixture", 1, 1, new DateTimeOffset(2026, 4, 30, 22, 30, 0, TimeSpan.Zero));

        internal Exception? PlaybackFailure { get; set; }
        internal int Captures { get; private set; }
        public bool IsSupported => true;

        public Task<ForegroundWindowCapture> CaptureAsync(CancellationToken cancellationToken)
        {
            ++Captures;
            return Task.FromResult(Frame);
        }

        public Task<ActiveAnimePlaybackContext?> GetActiveContextAsync(CancellationToken cancellationToken) =>
            PlaybackFailure is null
                ? Task.FromResult<ActiveAnimePlaybackContext?>(new(42, "示例作品", 5, 42.5, Frame.CapturedAt))
                : Task.FromException<ActiveAnimePlaybackContext?>(PlaybackFailure);

        public void MoveToRecycleBin(string path) => throw new NotSupportedException();
    }
}
