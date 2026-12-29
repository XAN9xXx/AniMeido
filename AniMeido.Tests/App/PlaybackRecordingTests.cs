using AniMeido.App.Services;
using AniMeido.Contracts.Playback;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.PluginProtocol;

namespace AniMeido.Tests;

public sealed class PlaybackRecordingTests : DbTestBase
{
    [Fact]
    public async Task OnDemandActivationRunsBeforeAnyEmptyPollAndCanReportWithoutAPlaybackEntry()
    {
        await RunProductionMigrationAsync();
        var sink = new ActionCenterService(DbFactory);
        await using var host = new InProcessPluginHost();
        var manifest = PluginManifest.LoadFromFile(Path.Combine(TestBuild.RepositoryRoot,
            "Plugins", "AniMeido.Plugin.Bangumi", "plugin.manifest.json"))!;
        var snapshot = await host.InitializeAsync(new HostedPluginDescriptor(Paths.RootDirectory, manifest));
        Assert.Equal(PluginHostProtocol.PersonalAnimeDataCapability, Assert.Single(snapshot.Capabilities));
        var command = Assert.Single(snapshot.NavigationCommands);

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var pipes = await PipePair.OpenAsync(budget.Token);
        using var client = new JsonPipeRpcClient(pipes.Client);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var clock = new ServiceTestTime();
        var interval = TimeSpan.FromSeconds(2);
        var calls = new List<string>();
        var acknowledged = false;
        var server = new JsonPipeRpcServer(pipes.Server, DispatchAsync,
            shouldStopAfterResponse: () => acknowledged).RunAsync(budget.Token);
        var pump = new PlaybackProgressPump(manifest, sink, new RecordingLogger(), clock).RunAsync(client, stop.Token);
        try
        {
            await client.InvokeAsync(PluginHostRpcTargetNames.InvokeCommandAsync, [command.PluginId, command.CommandId], budget.Token);
            await clock.WaitForDelayAsync(interval).WaitAsync(budget.Token);
            for (int round = 0; round < 2; round++)
            {
                clock.Advance(interval);
                await clock.WaitForDelayAsync(interval).WaitAsync(budget.Token);
            }
            var idle = calls.ToArray();

            // v5 不要求进度上报者同时声明播放入口。用宿主的真实队列模拟稍后到达的报告。
            await host.Reporter.ReportAsync(new("late", 17, 2, 32.5, 1440, false, DateTimeOffset.UnixEpoch));
            clock.Advance(interval);
            await server.WaitAsync(budget.Token);
            await clock.WaitForDelayAsync(interval).WaitAsync(budget.Token);
            Assert.Empty(await host.PendingAsync());
            Assert.Equal(32.5, (await sink.GetProgressAsync(budget.Token))[17].PositionSeconds);
            Assert.Equal([
                PluginHostRpcTargetNames.InvokeCommandAsync,
                PluginHostRpcTargetNames.GetPlaybackProgressEventsAsync,
                PluginHostRpcTargetNames.GetPlaybackProgressEventsAsync,
            ], idle);
        }
        finally
        {
            stop.Cancel();
            await pump.WaitAsync(budget.Token);
        }

        Task<object?> DispatchAsync(JsonPipeRpcRequest request)
        {
            calls.Add(request.Method);
            // 不加载账号插件或打开真实窗口，只有首条用户命令使用替身。
            if (request.Method == PluginHostRpcTargetNames.InvokeCommandAsync) return Task.FromResult<object?>(null);
            if (request.Method == PluginHostRpcTargetNames.AcknowledgePlaybackProgressEventsAsync) acknowledged = true;
            return host.Dispatch(request);
        }
    }

    [Fact]
    public async Task AcknowledgementFollowsCommittedProgressAndLeavesLaterReportsForTheNextPoll()
    {
        await RunProductionMigrationAsync();
        var sink = new ActionCenterService(DbFactory);
        await using var host = new InProcessPluginHost();
        var observed = DateTimeOffset.UnixEpoch.AddDays(10);
        var report = new AnimePlaybackProgress("first", 17, 2, 32.5, 1440, false, observed);
        await host.Reporter.ReportAsync(report);
        await host.Reporter.ReportAsync(report with { EpisodeNumber = 8 }); // 同一事件的重放不推进进度。

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var pipes = await PipePair.OpenAsync(budget.Token);
        using var client = new JsonPipeRpcClient(pipes.Client);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        var clock = new ServiceTestTime();
        var log = new RecordingLogger();
        AnimeProgressSnapshot? atAck = null;
        bool acknowledged = false;
        var server = new JsonPipeRpcServer(pipes.Server, DispatchAsync,
            shouldStopAfterResponse: () => acknowledged).RunAsync(budget.Token);
        var startup = new PluginManifest { PluginId = "fixture", ActivationEvents = [PluginHostProtocol.StartupFinishedActivationEvent] };
        var pump = new PlaybackProgressPump(startup, sink, log, clock).RunAsync(client, stop.Token);
        try
        {
            await server.WaitAsync(budget.Token);
            await clock.WaitForDelayAsync(TimeSpan.FromSeconds(2)).WaitAsync(budget.Token);

            Assert.Equal(new AnimeProgressSnapshot(17, 2, 32.5, 1440, observed), atAck);
            var pending = Assert.Single(await host.PendingAsync());
            Assert.Equal(("later", 3L), (pending.EventId, pending.Sequence));
            Assert.Empty(log.Entries);
        }
        finally
        {
            stop.Cancel();
            await pump.WaitAsync(budget.Token);
        }

        async Task<object?> DispatchAsync(JsonPipeRpcRequest request)
        {
            if (request.Method == PluginHostRpcTargetNames.AcknowledgePlaybackProgressEventsAsync)
            {
                acknowledged = true;
                atAck = (await sink.GetProgressAsync(budget.Token)).GetValueOrDefault(17);
                await host.Reporter.ReportAsync(report with { EventId = "later", EpisodeNumber = 3 });
            }
            return await host.Dispatch(request);
        }
    }
}
