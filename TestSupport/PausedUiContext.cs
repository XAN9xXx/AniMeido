namespace AniMeido.Tests;

/// <summary>暂存 UI 续体；失败收尾时恢复调度，避免把测试失败变成遗留任务。</summary>
internal sealed class PausedUiContext : SynchronizationContext
{
    private readonly object _gate = new();
    private readonly List<(SendOrPostCallback Callback, object? State)> _pending = [];
    private readonly TaskCompletionSource _firstPost = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _resumed;
    private int _postCount;
    public int PostCount => Volatile.Read(ref _postCount);
    public Task FirstPost => _firstPost.Task;

    // 只在发起调用时模拟 UI 线程。返回的任务可以被扣住，测试本身不能留在暂停的上下文里。
    internal TTask Start<TTask>(Func<TTask> call) where TTask : Task
    {
        var previous = Current;
        SetSynchronizationContext(this);
        try { return call(); }
        finally { SetSynchronizationContext(previous); }
    }

    // 独立线程允许测试在方法同步阻塞时释放数据库锁。保留外层任务，区分“已返回任务”和“已完成操作”。
    internal Invocation<TTask> StartOnThread<TTask>(Func<TTask> call, TimeSpan completionBudget) where TTask : Task
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = Task.Factory.StartNew(() => Start(() =>
        {
            started.SetResult();
            return call();
        }), CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);

        return new(started.Task, returned, completionBudget);
    }

    internal sealed class Invocation<TTask>(Task started, Task<TTask> returned, TimeSpan completionBudget) where TTask : Task
    {
        internal async Task<TTask> WaitForReturnAsync(TimeSpan returnBudget)
        {
            // 线程启动可能较慢；只给实际调用留短期限。
            await started.WaitAsync(completionBudget);
            return await returned.WaitAsync(returnBudget);
        }

        internal async Task FinishAsync()
        {
            // finally 只收尾。异步操作的结果或异常由调用方断言，不覆盖之前的失败。
            Task operation = await returned.WaitAsync(completionBudget);
            await Task.WhenAny(operation).WaitAsync(completionBudget);
            await operation.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    public override void Post(SendOrPostCallback callback, object? state)
    {
        lock (_gate)
        {
            _postCount++;
            if (!_resumed)
            {
                _pending.Add((callback, state));
                _firstPost.TrySetResult();
                return;
            }
        }
        ThreadPool.QueueUserWorkItem(_ => callback(state));
        _firstPost.TrySetResult();
    }

    public void Resume()
    {
        List<(SendOrPostCallback Callback, object? State)> pending;
        lock (_gate)
        {
            _resumed = true;
            pending = [.. _pending];
            _pending.Clear();
        }
        foreach (var (callback, state) in pending)
            ThreadPool.QueueUserWorkItem(_ => callback(state));
    }
}
