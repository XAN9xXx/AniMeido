using System.Diagnostics;

namespace AniMeido.Plugin.Base.Services;

/// <summary>一次只接纳一个操作。取消只影响排队，不会替已经进入的操作释放资格。</summary>
[DebuggerDisplay("Held = {IsHeld}, Waiting = {WaitingCount}")]
internal sealed class AsyncGate : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _waiting;

    // 仅供诊断。观察值不参与准入判断，避免观察状态与实际获取之间的竞态。
    internal bool IsHeld => _gate.CurrentCount == 0;
    internal int WaitingCount => Volatile.Read(ref _waiting);

    internal async ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
    {
        var entry = _gate.WaitAsync(cancellationToken);
        if (!entry.IsCompletedSuccessfully)
        {
            Interlocked.Increment(ref _waiting);
            try { await entry.ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref _waiting); }
        }
        return new Lease(_gate);
    }

    public void Dispose() => _gate.Dispose();

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _owner = gate;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }
}
