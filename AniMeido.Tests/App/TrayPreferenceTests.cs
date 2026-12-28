using AniMeido.App.Services;

namespace AniMeido.Tests;

public sealed class TrayPreferenceTests : IDisposable
{
    private readonly MockAppDataPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedStartupDisablesHidingEvenIfTheFallbackCannotBeSaved(bool rejectSave)
    {
        var store = await EnabledSettingsAsync();
        var tray = new TrayIconHarness();
        await using var icon = tray.CreateService();
        var preference = Preference(icon, store);
        using var block = rejectSave ? BlockWrites() : null;
        var starting = preference.RestoreAsync(default);
        Assert.Single(tray.Loops).Ready.SetException(new InvalidOperationException("模拟托盘启动失败"));
        await starting;

        Assert.False(preference.CanHideOnClose);
        Assert.False(tray.HasPostedActions);
        var saved = await store.LoadAsync();
        Assert.Equal(rejectSave, saved.KeepInTrayOnClose);
        Assert.Equal("preview", saved.UpdateChannel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnexpectedLossRestoresTheWindowUnlessExitingAndKeepsTheSavedPreference(bool exiting)
    {
        var store = await EnabledSettingsAsync();
        var tray = new TrayIconHarness(autoReady: true);
        await using var icon = tray.CreateService();
        var activations = 0;
        var preference = new TrayPreference(icon, store, () => activations++, Noop, () => exiting);
        await preference.RestoreAsync(default);
        Assert.True(preference.CanHideOnClose);

        Assert.Single(tray.Loops).End.SetException(new InvalidOperationException("模拟任务栏恢复失败"));
        var recovery = await tray.NextAsync();
        Assert.False(preference.CanHideOnClose);
        Assert.Equal(0, activations);
        recovery();

        Assert.Equal(exiting ? 0 : 1, activations);
        Assert.False(preference.CanHideOnClose);
        Assert.Single(tray.Loops);
        Assert.True((await store.LoadAsync()).KeepInTrayOnClose);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPreferenceSaveRestoresThePriorRunningStateAndCanRetry(bool initiallyEnabled)
    {
        var store = initiallyEnabled ? await EnabledSettingsAsync() : new DesktopSettingsStore(_paths);
        var tray = new TrayIconHarness(autoReady: true);
        await using var icon = tray.CreateService();
        var preference = Preference(icon, store);
        if (initiallyEnabled) await preference.RestoreAsync(default);

        using (BlockWrites())
            await Assert.ThrowsAsync<IOException>(() => preference.SetEnabledAsync(!initiallyEnabled));

        Assert.Equal(initiallyEnabled, preference.CanHideOnClose);
        Assert.Equal(initiallyEnabled, icon.IsRunning);
        Assert.Equal(initiallyEnabled, (await store.LoadAsync()).KeepInTrayOnClose);
        await preference.SetEnabledAsync(!initiallyEnabled);
        Assert.Equal(!initiallyEnabled, preference.CanHideOnClose);
        Assert.Equal(!initiallyEnabled, (await store.LoadAsync()).KeepInTrayOnClose);
    }

    [Fact]
    public async Task ShutdownDuringRestoreDoesNotTurnOffTheSavedPreference()
    {
        var store = await EnabledSettingsAsync();
        var tray = new TrayIconHarness();
        await using var icon = tray.CreateService();
        var preference = Preference(icon, store);
        using var shutdown = new CancellationTokenSource();

        var starting = preference.RestoreAsync(shutdown.Token);
        shutdown.Cancel();
        await icon.StopAsync();
        await starting;

        Assert.False(preference.CanHideOnClose);
        Assert.True((await store.LoadAsync()).KeepInTrayOnClose);
        Assert.False(tray.HasPostedActions);
    }

    [Fact]
    public async Task LossDuringSaveCannotReenableHidingOrRestartTheLoopOnALaterSaveFailure()
    {
        var store = new DesktopSettingsStore(_paths);
        var tray = new TrayIconHarness(autoReady: true);
        await using var icon = tray.CreateService();
        var preference = Preference(icon, store);
        using var release = new ManualResetEventSlim();
        var busy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Task.Run(() => store.UpdateAsync(settings =>
        {
            busy.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException();
            return settings with { UpdateChannel = "preview" };
        }));
        await busy.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var enabling = preference.SetEnabledAsync(true);
        try
        {
            var loop = Assert.Single(tray.Loops);
            await loop.SessionReady.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(enabling.IsCompleted);
            loop.End.SetException(new InvalidOperationException("模拟托盘运行失败"));
            (await tray.NextAsync())();
        }
        finally
        {
            release.Set();
            await writer;
            await enabling;
        }

        Assert.False(preference.CanHideOnClose);
        var saved = await store.LoadAsync();
        Assert.True(saved.KeepInTrayOnClose);
        Assert.Equal("preview", saved.UpdateChannel);
        using (BlockWrites())
            await Assert.ThrowsAsync<IOException>(() => preference.SetEnabledAsync(false));
        Assert.Single(tray.Loops);
    }

    [Fact]
    public async Task ActiveSessionRoutesOpenAndExitToTheirOwnWindowActions()
    {
        var tray = new TrayIconHarness(autoReady: true);
        await using var icon = tray.CreateService();
        var calls = new List<string>();
        var preference = new TrayPreference(icon, new DesktopSettingsStore(_paths),
            () => calls.Add("open"), () => calls.Add("exit"), () => false);
        await preference.SetEnabledAsync(true);
        var loop = Assert.Single(tray.Loops);
        loop.Open();
        loop.Exit();
        (await tray.NextAsync())();
        (await tray.NextAsync())();
        Assert.Equal(["open", "exit"], calls);
    }

    private async Task<DesktopSettingsStore> EnabledSettingsAsync()
    {
        var store = new DesktopSettingsStore(_paths);
        await store.SaveAsync(new DesktopSettings { KeepInTrayOnClose = true, UpdateChannel = "preview" });
        return store;
    }

    private FileStream BlockWrites() => new(Path.Combine(_paths.RootDirectory, "desktop-settings.json.tmp"),
        FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    private static void Noop() { }
    private static TrayPreference Preference(TrayIconService icon, DesktopSettingsStore store)
        => new(icon, store, Noop, Noop, () => false);
}
