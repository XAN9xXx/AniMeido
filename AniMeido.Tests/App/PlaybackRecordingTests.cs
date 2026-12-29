using AniMeido.App.Services;
using AniMeido.Contracts.Playback;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.PluginProtocol;

namespace AniMeido.Tests;

public sealed class PlaybackRecordingTests : DbTestBase
{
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
        var pump = new PlaybackProgressPump("fixture", sink, log, clock).RunAsync(client, stop.Token);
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
