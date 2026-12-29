using AniMeido.App.Services;
using AniMeido.PluginProtocol;
using System.Text.Json;
using static AniMeido.App.Services.PluginHostRpcTargetNames;

namespace AniMeido.Tests;

public sealed class PluginHostProjectionTests
{
    [Fact]
    public async Task FirstStartAndRunningSessionPublishTheSameOrderedContributions()
    {
        using var paths = new MockAppDataPaths();
        await using var host = new InProcessPluginHost();
        const string id = "fixture.viewer";
        var manifest = Viewer(id);
        var started = await host.InitializeAsync(new HostedPluginDescriptor(paths.RootDirectory, manifest));
        var running = PluginHostSession.CreateManifestSnapshot(manifest);

        foreach (var snapshot in new[] { started, running })
        {
            Assert.Equal([
                new HostedCommandContribution(id, id + ".search", "检索", "search"),
                new HostedCommandContribution(id, id + ".open", "打开", "open"),
            ], snapshot.NavigationCommands);
            Assert.Equal(new HostedSettingsContribution(id, "合成插件", id + ".settings", "偏好", "gear"),
                Assert.Single(snapshot.Settings));
            Assert.Equal(PluginHostProtocol.PersonalAnimeDataCapability, Assert.Single(snapshot.Capabilities));
            Assert.Empty(snapshot.Failures);
        }
        Assert.Null(await host.CallAsync(GetActivePlaybackContextAsync));
    }

    [Fact]
    public async Task DuplicatePluginIsReportedOnceAndSharedCapabilitiesAreNotRepeated()
    {
        using var paths = new MockAppDataPaths();
        await using var host = new InProcessPluginHost();

        var snapshot = await host.InitializeAsync(
            new(paths.RootDirectory, Viewer("first")),
            new(paths.RootDirectory, Viewer("FIRST")),
            new(paths.RootDirectory, Viewer("second")));

        Assert.Equal("FIRST", Assert.Single(snapshot.Failures).PluginId);
        Assert.Equal(["first", "second"], snapshot.Settings.Select(entry => entry.PluginId));
        Assert.Equal(["first", "first", "second", "second"], snapshot.NavigationCommands.Select(entry => entry.PluginId));
        Assert.Equal(PluginHostProtocol.PersonalAnimeDataCapability, Assert.Single(snapshot.Capabilities));
    }

    [Fact]
    public async Task AFailedStartupEntryDoesNotEraseTheOtherContributions()
    {
        using var paths = new MockAppDataPaths();
        await using var host = new InProcessPluginHost();
        var missing = Viewer("missing");
        missing.ActivationEvents.Add(PluginHostProtocol.StartupFinishedActivationEvent);
        missing.EntryAssembly = "missing.dll";

        var snapshot = await host.InitializeAsync(new(paths.RootDirectory, missing),
            new(paths.RootDirectory, Viewer("available")));

        Assert.Equal("missing", Assert.Single(snapshot.Failures).PluginId);
        Assert.Contains(snapshot.Settings, entry => entry.PluginId == "available");
        Assert.Null(await host.CallAsync(GetActivePlaybackContextAsync));
    }

    [Fact]
    public async Task UnknownTargetsFailBeforeOpeningAnyPluginOrReportingProgress()
    {
        await using var host = new InProcessPluginHost();
        await host.InitializeAsync();
        var plugin = JsonSerializer.SerializeToElement("not-loaded");
        var action = JsonSerializer.SerializeToElement("open");
        var playback = JsonSerializer.SerializeToElement(new AnimePlaybackRequest(17, "合成作品", null));

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CallAsync(InvokeCommandAsync, plugin, action));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CallAsync(OpenSettingsAsync, plugin, action));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CallAsync(LaunchAnimePlaybackAsync, playback));
        Assert.Empty(await host.PendingAsync());
        Assert.Null(await host.CallAsync(GetActivePlaybackContextAsync));
    }

    [Fact]
    public async Task MissingAndNullArgumentsCannotBeTreatedAsSuccessfulHostCommands()
    {
        await using var host = new InProcessPluginHost();
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CallAsync("no-such-route"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CallAsync(InitializeAsync));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CallAsync(InitializeAsync,
            JsonSerializer.SerializeToElement<HostedPluginDescriptor[]?>(null)));
        Assert.Empty((await host.InitializeAsync()).Failures);
    }

    private static PluginManifest Viewer(string id) => new()
    {
        PluginId = id,
        DisplayName = "合成插件",
        Contributions = new()
        {
            Commands =
            [
                new() { Id = id + ".open", Title = "打开", Icon = "open" },
                new() { Id = id + ".hidden", Title = "未加入导航" },
                new() { Id = id + ".search", Title = "检索", Icon = "search" },
            ],
            Navigation = [new() { Command = id + ".search" }, new() { Command = id + ".open" }],
            Settings = [new() { Id = id + ".settings", Title = "偏好", Icon = "gear" }],
            Capabilities = [PluginHostProtocol.PersonalAnimeDataCapability],
        },
    };
}
