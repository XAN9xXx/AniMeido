using AniMeido.Contracts.Playback;
using AniMeido.PluginProtocol;

namespace AniMeido.Tests;

public sealed class PlaybackProgressQueueTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ConcurrentReports_AreDeliveredInSequenceOrder()
    {
        await using var host = new InProcessPluginHost();
        for (var batch = 0; batch < 20; batch++)
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reports = Enumerable.Range(0, 128).Select(index => Task.Run(async () =>
            {
                await start.Task;
                await host.Reporter.ReportAsync(Progress($"{batch}-{index}"));
            })).ToArray();
            start.SetResult();
            await Task.WhenAll(reports).WaitAsync(Budget);

            var events = await host.PendingAsync();
            Assert.Equal(128, events.Length);
            Assert.Equal(events.Select(item => item.Sequence).Order(), events.Select(item => item.Sequence));
            Assert.Equal(128, events.Select(item => item.EventId).Distinct().Count());
            await host.AcknowledgeAsync(events[^1].Sequence);
            Assert.Empty(await host.PendingAsync());
        }
    }

    [Fact]
    public async Task AcknowledgeSnapshot_DoesNotRemoveAnEventReportedAfterSnapshot()
    {
        await using var host = new InProcessPluginHost();
        await host.Reporter.ReportAsync(Progress("delivered"));
        var delivered = Assert.Single(await host.PendingAsync());
        await Task.Run(() => host.Reporter.ReportAsync(Progress("not-delivered"))).WaitAsync(Budget);
        await host.AcknowledgeAsync(delivered.Sequence);

        Assert.Equal("not-delivered", Assert.Single(await host.PendingAsync()).EventId);
    }

    [Fact]
    public async Task QueueRetainsTheNewestEventsAndCancellationConsumesNoSequence()
    {
        await using var host = new InProcessPluginHost();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            host.Reporter.ReportAsync(Progress("ignored"), cancelled.Token));

        for (var id = 1; id <= 257; id++)
            await host.Reporter.ReportAsync(Progress($"event-{id}"));

        var batch = await host.PendingAsync();
        Assert.Equal(256, batch.Length);
        Assert.Equal(2L, batch[0].Sequence);
        Assert.Equal(257L, batch[^1].Sequence);
        await host.AcknowledgeAsync(256);
        Assert.Equal(new HostedPlaybackProgressEvent(257, "event-257", 1, 1, 10, 100, false, DateTimeOffset.UnixEpoch),
            Assert.Single(await host.PendingAsync()));
    }

    private static AnimePlaybackProgress Progress(string id)
        => new(id, 1, 1, 10, 100, false, DateTimeOffset.UnixEpoch);
}
