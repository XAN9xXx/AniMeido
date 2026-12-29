namespace AniMeido.App.Services;

// 通知、超时与取消竞争同一份结果。只有胜出的帧交给调用方释放。
internal sealed class FirstCaptureFrame<TFrame> where TFrame : class, IDisposable
{
    private readonly TaskCompletionSource<TFrame> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Publish(TFrame? frame)
    {
        if (frame is not null && !_first.TrySetResult(frame))
            frame.Dispose();
    }

    // 等待从 StartCapture 返回后才开始。启动期间可能已经收到首帧。
    public async Task<TFrame> WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(duration);
        using var registration = timeout.Token.Register(() => _first.TrySetCanceled(timeout.Token));
        return await _first.Task.ConfigureAwait(false);
    }
}
