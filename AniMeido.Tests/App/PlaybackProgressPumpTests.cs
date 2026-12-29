using AniMeido.App.Services;
using AniMeido.Contracts.Playback;
using AniMeido.PluginProtocol;
using Microsoft.Extensions.Logging;

namespace AniMeido.Tests;

public sealed class PlaybackProgressPumpTests
{
    private static readonly DateTimeOffset ObservedAt = new(2026, 3, 1, 17, 20, 42, TimeSpan.FromHours(8));

    [Fact]
    public async Task RecordsInSequenceOrderAndAcknowledgesEvenAnInvalidLastEvent()
    {
        var invalid = new ArgumentException("bad progress");
        var host = new Exchange([Event(9), Event(4), Event(7)],
            progress => progress.EventId == "event-9" ? invalid : null);
        await host.RunAsync();

        Assert.Equal(1, host.Fetches);
        Assert.Equal([9L], host.Acknowledgements);
        Assert.Equal([
            new AnimePlaybackProgress("event-4", 101, 4, 12.5, 1350.25, true, ObservedAt),
            new AnimePlaybackProgress("event-7", 101, 7, 12.5, 1350.25, false, ObservedAt),
            new AnimePlaybackProgress("event-9", 101, 9, 12.5, 1350.25, false, ObservedAt),
        ], host.Deliveries);
        var warning = Assert.Single(host.Logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Same(invalid, warning.Exception);
        Assert.Contains("event-9", warning.Message);
    }

    [Fact]
    public async Task PersistenceFailureRetriesTheWholeBatchWithoutAcknowledgingAPrefix()
    {
        var busy = new InvalidOperationException("busy");
        var failed = false;
        var host = new Exchange([Event(3), Event(1), Event(2)], progress =>
        {
            if (progress.EpisodeNumber != 2 || failed) return null;
            failed = true;
            return busy;
        }, successfulFetches: 2);
        await host.RunAsync();

        Assert.Equal(2, host.Fetches);
        Assert.Equal([1, 2, 1, 2, 3], host.Deliveries.Select(p => p.EpisodeNumber));
        Assert.Equal([3L], host.Acknowledgements);
        var warning = Assert.Single(host.Logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Same(busy, warning.Exception);
    }

    [Fact]
    public async Task EmptyBatchIsNotAcknowledgedAndRemoteFailureEndsPolling()
    {
        var host = new Exchange([]);
        await host.RunAsync();

        Assert.Equal(2, host.Fetches);
        Assert.Empty(host.Deliveries);
        Assert.Empty(host.Acknowledgements);
        var entry = Assert.Single(host.Logger.Entries);
        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.IsType<JsonPipeRpcException>(entry.Exception);
    }

    [Fact]
    public async Task CancellingTheIdleWaitDoesNotPollAgainOrLogAFailure()
    {
        var host = new Exchange([]);
        await host.RunAsync(stopWhileIdle: true);

        Assert.Equal(1, host.Fetches);
        Assert.Empty(host.Acknowledgements);
        Assert.Empty(host.Logger.Entries);
    }

    private static HostedPlaybackProgressEvent Event(int sequence)
        => new(sequence, $"event-{sequence}", 101, sequence, 12.5, 1350.25, sequence == 4, ObservedAt);

    private sealed class Exchange(
        HostedPlaybackProgressEvent[] batch,
        Func<AnimePlaybackProgress, Exception?>? reject = null,
        int successfulFetches = 1) : IAnimePlaybackProgressSink
    {
        public RecordingLogger Logger { get; } = new();
        public List<AnimePlaybackProgress> Deliveries { get; } = [];
        public List<long> Acknowledgements { get; } = [];
        public int Fetches { get; private set; }

        public Task RecordAsync(AnimePlaybackProgress progress, CancellationToken cancellationToken = default)
        {
            Deliveries.Add(progress);
            return reject?.Invoke(progress) is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }

        public async Task RunAsync(bool stopWhileIdle = false)
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var pipes = await PipePair.OpenAsync(budget.Token);

            using var rpc = new JsonPipeRpcClient(pipes.Client);
            var clock = new ServiceTestTime();
            var interval = TimeSpan.FromSeconds(2);
            var closed = false;
            var server = new JsonPipeRpcServer(pipes.Server, Dispatch,
                shouldStopAfterResponse: () => closed || stopWhileIdle || Acknowledgements.Count != 0).RunAsync(budget.Token);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            var startup = new PluginManifest
            {
                PluginId = "fixture.plugin",
                ActivationEvents = [PluginHostProtocol.StartupFinishedActivationEvent],
            };
            var pump = new PlaybackProgressPump(startup, this, Logger, clock).RunAsync(rpc, stop.Token);

            // 让真实管道跑完这一轮，再推进虚拟时钟。墙上时间只用于限制整个测试的等待。
            for (var round = 1; round <= successfulFetches; round++)
            {
                await clock.WaitForDelayAsync(interval).WaitAsync(budget.Token);
                Assert.Equal(round, Fetches);
                if (stopWhileIdle || Acknowledgements.Count != 0) break;
                clock.Advance(interval);
            }

            await server.WaitAsync(budget.Token);
            if (!closed) stop.Cancel();
            await pump.WaitAsync(budget.Token);
            Assert.Empty(clock.OpenTimerPeriods);

            Task<object?> Dispatch(JsonPipeRpcRequest request)
            {
                if (request.Method == PluginHostRpcTargetNames.AcknowledgePlaybackProgressEventsAsync)
                {
                    Acknowledgements.Add(Assert.Single(request.Arguments).GetInt64());
                    return Task.FromResult<object?>(null);
                }

                if (request.Method == PluginHostRpcTargetNames.GetPlaybackProgressEventsAsync && ++Fetches <= successfulFetches)
                    return Task.FromResult<object?>(batch);

                closed = true;
                throw new InvalidOperationException("host unavailable");
            }
        }
    }
}
