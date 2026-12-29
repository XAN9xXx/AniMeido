using AniMeido.Contracts.Playback;
using AniMeido.PluginProtocol;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace AniMeido.App.Services;

internal sealed class PlaybackProgressPump(
    PluginManifest manifest, IAnimePlaybackProgressSink sink, ILogger logger, TimeProvider clock)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    internal async Task RunAsync(JsonPipeRpcClient rpc, CancellationToken cancellationToken)
    {
        // 按需激活的插件在首条命令之前尚未运行，必空的查询会占用同一条命令管道。
        // v5 的播放入口不代表进度上报能力；所有会话都保留后续轮询。
        var pollImmediately = manifest.ActivationEvents.Contains(PluginHostProtocol.StartupFinishedActivationEvent);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!pollImmediately)
                    await Task.Delay(PollInterval, clock, cancellationToken);
                pollImmediately = false;
                await ReceiveBatchAsync(rpc, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or JsonPipeRpcException)
            {
                logger.LogDebug(ex, "PluginHost {PluginId} playback progress channel ended.", manifest.PluginId);
                return;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Playback progress persistence failed for {PluginId}; "
                    + "the unacknowledged batch will be retried.", manifest.PluginId);
            }
        }
    }

    private async Task ReceiveBatchAsync(JsonPipeRpcClient rpc, CancellationToken cancellationToken)
    {
        var events = await rpc.InvokeAsync<HostedPlaybackProgressEvent[]>(
            PluginHostRpcTargetNames.GetPlaybackProgressEventsAsync, [], cancellationToken);

        // 序号只在本次连接内有效。持久化中途失败不能确认前缀，重放时用 EventId 去重。
        long acknowledgedSequence = 0;
        foreach (var item in events.OrderBy(item => item.Sequence))
        {
            try
            {
                await sink.RecordAsync(new AnimePlaybackProgress(
                    item.EventId, item.AnimeId, item.EpisodeNumber, item.PositionSeconds,
                    item.DurationSeconds, item.ReachedNaturalEnd, item.ObservedAt), cancellationToken);
            }
            catch (ArgumentException ex)
            {
                logger.LogWarning(ex, "Discarding invalid playback progress event {EventId} at sequence {Sequence}.",
                    item.EventId, item.Sequence);
            }

            acknowledgedSequence = item.Sequence;
        }

        if (acknowledgedSequence > 0)
        {
            await rpc.InvokeAsync(PluginHostRpcTargetNames.AcknowledgePlaybackProgressEventsAsync,
                [acknowledgedSequence], cancellationToken);
        }
    }
}
