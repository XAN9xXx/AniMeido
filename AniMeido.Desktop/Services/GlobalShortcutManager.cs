using AniMeido.Contracts.Desktop;
using Microsoft.Extensions.Logging;

namespace AniMeido.App.Services;

public sealed class GlobalShortcutManager : IAsyncDisposable
{
    private readonly IReadOnlyList<IGlobalShortcutAction> _actions;
    private readonly ILogger<GlobalShortcutManager> _logger;
    private readonly IShortcutMessageLoop _loop;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ShortcutInputGate _inputGate = new();
    private readonly object _lifecycleSync = new();
    private readonly TaskCompletionSource _listenerStopped = new(
        TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _startTask;
    private Task? _disposeTask;
    private Thread? _thread;
    private Action? _postQuit;
    private Task? _runningAction;
    private bool _disposed;

    public GlobalShortcutManager(
        IEnumerable<IGlobalShortcutAction> actions,
        ILogger<GlobalShortcutManager> logger)
        : this(actions, logger, new WindowsShortcutMessageLoop(logger))
    {
    }

    internal GlobalShortcutManager(
        IEnumerable<IGlobalShortcutAction> actions,
        ILogger<GlobalShortcutManager> logger,
        IShortcutMessageLoop loop)
    {
        _actions = actions.ToList();
        _logger = logger;
        _loop = loop;
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_lifecycleSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _startTask ??= StartCoreAsync(cancellationToken);
        }
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        if (_actions.Count == 0)
        {
            return;
        }

        using var startup = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _shutdown.Token);
        foreach (var action in _actions)
        {
            await action.InitializeAsync(startup.Token);
        }

        lock (_lifecycleSync)
        {
            startup.Token.ThrowIfCancellationRequested();
            _thread = new Thread(RunMessageLoop)
            {
                IsBackground = true,
                Name = "AniMeido global shortcut listener",
            };
            _thread.Start();
        }
    }

    private void RunMessageLoop()
    {
        try
        {
            // 队列可用后才发布退出操作，避免关闭请求丢在创建队列之前。
            var postQuit = _loop.CreateQueue();
            lock (_lifecycleSync)
            {
                if (_disposed) return;
                _postQuit = postQuit;
            }

            _loop.Run(Dispatch, _shutdown.Token);
        }
        finally
        {
            _listenerStopped.TrySetResult();
        }
    }

    private bool Dispatch(int virtualKey, ShortcutKeyChange change)
    {
        var action = _actions.FirstOrDefault(item => item.VirtualKey == virtualKey);
        if (action is null) return false;

        if (change == ShortcutKeyChange.Up)
        {
            _inputGate.ReleaseKey();
            return action.IsEnabled && action.SuppressInput;
        }

        if (!action.IsEnabled) return false;
        if (change == ShortcutKeyChange.Down && _inputGate.TryBegin())
            _runningAction = Task.Run(() => ExecuteAsync(action));

        return action.SuppressInput;
    }

    private async Task ExecuteAsync(IGlobalShortcutAction action)
    {
        try
        {
            await action.ExecuteAsync(_shutdown.Token);
        }
        catch (OperationCanceledException)
            when (_shutdown.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A hook callback action must never terminate the listener process.
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Global shortcut action {ActionId} failed.",
                action.Id);
        }
#pragma warning restore CA1031
        finally
        {
            _inputGate.CompleteAction();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleSync)
        {
            if (_disposeTask is not null)
            {
                return new ValueTask(_disposeTask);
            }

            _disposed = true;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            AggregateException? cancellationFailure = null;
            try
            {
                _shutdown.Cancel();
            }
            catch (AggregateException ex)
            {
                // 取消回调失败不能跳过资源收尾；由共享停止任务在排空后报告。
                cancellationFailure = ex;
            }
            _postQuit?.Invoke();
            _ = CompleteStopAsync(completion, cancellationFailure);
            return new ValueTask(_disposeTask);
        }
    }

    private async Task CompleteStopAsync(
        TaskCompletionSource completion,
        AggregateException? cancellationFailure)
    {
        try
        {
            if (_startTask is not null)
            {
                try
                {
                    await _startTask;
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                }
#pragma warning disable CA1031 // 初始化故障由 StartAsync 的调用方报告；仍需完成资源收尾。
                catch (Exception) when (_startTask.IsFaulted)
                {
                }
#pragma warning restore CA1031
            }

            if (_thread is not null)
            {
                await _listenerStopped.Task;
            }
            if (_runningAction is not null)
            {
                await _runningAction;
            }

            _shutdown.Dispose();
            if (cancellationFailure is null)
            {
                completion.SetResult();
            }
            else
            {
                completion.SetException(cancellationFailure);
            }
        }
#pragma warning disable CA1031 // 关闭调用方接收收尾失败；任务未完成时不提前释放取消源。
        catch (Exception ex)
        {
            completion.SetException(cancellationFailure is null
                ? ex
                : new AggregateException(cancellationFailure, ex));
        }
#pragma warning restore CA1031
    }
}
