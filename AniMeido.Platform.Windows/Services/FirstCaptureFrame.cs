using System.Threading.Channels;

namespace AniMeido.App.Services;

internal static class FirstCaptureFrame<TFrame> where TFrame : class, IDisposable
{
    internal static async Task<TFrame> CaptureAsync(
        Func<Action, Action> subscribe,
        Action start,
        Func<TFrame?> take,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        // 帧池只有一个缓冲区。回调只发通知，退订前已经排队的回调也不会再碰帧池。
        var arrivals = Channel.CreateBounded<bool>(1);
        TFrame? frame = null;
        try
        {
            var unsubscribe = subscribe(() => arrivals.Writer.TryWrite(true));
            try
            {
                start();
                // 启动期间已经到达的首帧优先，超时从启动成功之后算起。
                if (arrivals.Reader.TryRead(out _))
                    frame = take();
                if (frame is not null) return frame;

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(duration);
                do
                {
                    await arrivals.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
                    frame = take();
                    timeout.Token.ThrowIfCancellationRequested();
                }
                while (frame is null);
                return frame;
            }
            finally
            {
                unsubscribe();
            }
        }
        catch
        {
            // 取帧期间被取消或退订失败时，所有权尚未交给调用方。
            frame?.Dispose();
            throw;
        }
    }
}
