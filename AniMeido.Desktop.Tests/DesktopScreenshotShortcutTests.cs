using AniMeido.Contracts.Desktop;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopScreenshotShortcutTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Fact]
    public Task DispatchRechecksTheSavedSwitchAndArchivesOnlyEnabledCaptures()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var desktop = new HeadlessScreenshots { Capture = _ => Task.FromResult(Frame()) };
            await using var shortcut = new ScreenshotShortcutAction(
                desktop.CreateService(archive), archive, desktop, fixture.Navigation);
            var settings = SilentSettings(fixture);
            await archive.SaveScreenshotSettingsAsync(settings with { Enabled = false });
            await shortcut.InitializeAsync();
            Assert.False(shortcut.IsEnabled);

            shortcut.SetEnabled(true);
            await shortcut.ExecuteAsync();
            Assert.False(shortcut.IsEnabled);
            Assert.Equal(0, desktop.Captures);
            Assert.Empty(await archive.GetScreenshotsAsync());

            await archive.SaveScreenshotSettingsAsync(settings);
            await shortcut.ExecuteAsync();
            Assert.True(shortcut.IsEnabled);
            Assert.Equal(1, desktop.Captures);
            var shot = Assert.Single(await archive.GetScreenshotsAsync());
            Assert.Equal("合成画面", shot.WindowTitle);
            Assert.StartsWith(settings.RootDirectory + Path.DirectorySeparatorChar, shot.FilePath);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(shot.FilePath));
            Assert.Null(shot.AnimeId);
            Assert.Equal(0, desktop.Activations);
            Assert.Null(fixture.Navigation.Page);
        });

    [Fact]
    public Task ExpectedCaptureErrorsAllowRetryButCancellationAndUnexpectedErrorsPropagate()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.SaveScreenshotSettingsAsync(SilentSettings(fixture));
            var desktop = new HeadlessScreenshots();
            await using var shortcut = new ScreenshotShortcutAction(
                desktop.CreateService(archive), archive, desktop, fixture.Navigation);

            Exception[] expected = [new InvalidOperationException(), new NotSupportedException(),
                new IOException(), new UnauthorizedAccessException()];
            foreach (var error in expected)
            {
                desktop.Capture = _ => Task.FromException<ForegroundWindowCapture>(error);
                await shortcut.ExecuteAsync();
            }

            using var lifetime = new CancellationTokenSource();
            desktop.Capture = token =>
            {
                lifetime.Cancel();
                return Task.FromCanceled<ForegroundWindowCapture>(token);
            };
            var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shortcut.ExecuteAsync(lifetime.Token));
            Assert.Equal(lifetime.Token, cancelled.CancellationToken);
            desktop.Capture = _ => throw new FormatException();
            await Assert.ThrowsAsync<FormatException>(() => shortcut.ExecuteAsync());
            Assert.Empty(await archive.GetScreenshotsAsync());

            desktop.Capture = _ => Task.FromResult(Frame());
            await shortcut.ExecuteAsync();
            Assert.Equal(expected.Length + 3, desktop.Captures);
            Assert.Single(await archive.GetScreenshotsAsync());
        });

    [Fact]
    public Task ClosingDuringCaptureRejectsNewRequestsButLeavesThePendingArchiveWriteAlone()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.SaveScreenshotSettingsAsync(SilentSettings(fixture));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var capture = new TaskCompletionSource<ForegroundWindowCapture>(TaskCreationOptions.RunContinuationsAsynchronously);
            var desktop = new HeadlessScreenshots { Capture = _ => { entered.SetResult(); return capture.Task; } };
            await using var shortcut = new ScreenshotShortcutAction(
                desktop.CreateService(archive), archive, desktop, fixture.Navigation);

            var pending = shortcut.ExecuteAsync();
            try
            {
                await entered.Task.WaitAsync(Budget);
                await shortcut.DisposeAsync();
                Assert.False(shortcut.IsEnabled);
                await Assert.ThrowsAsync<ObjectDisposedException>(() => shortcut.ExecuteAsync());
            }
            finally
            {
                capture.SetResult(Frame());
                await pending.WaitAsync(Budget);
            }
            Assert.Single(await archive.GetScreenshotsAsync());
            Assert.Equal(1, desktop.Captures);
            Assert.Null(fixture.Navigation.Page);
        });

    private static ForegroundWindowCapture Frame()
        => new([1, 2, 3], "合成画面", "fixture", 1, 1, DateTimeOffset.UnixEpoch);

    private static ScreenshotSettings SilentSettings(Fixture fixture)
        => new(true, Path.Combine(fixture.BackupDirectory, "shots"), SoundEnabled: false, PopupEnabled: false);
}
