using AniMeido.Contracts.Notifications;
using Microsoft.Extensions.Logging;

namespace AniMeido.App.Services;

// 通知激活和通知排期有不同的停止时机。停接点击后，退出流程仍可能取消已排期的通知。
internal sealed class NotificationActivationRouter(ILogger logger, Func<Action, bool> enqueue) : IAsyncDisposable
{
    private const int PendingLimit = 32;
    private readonly object _sync = new();
    private readonly Dictionary<string, Registration> _handlers = new(StringComparer.Ordinal);
    private readonly Queue<AppNotificationActivation> _pending = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly HashSet<Task> _activeHandlers = [];
    private Task? _stopTask;
    private bool _closed;

    internal bool IsClosed
    {
        get { lock (_sync) return _closed; }
    }

    internal IDisposable Register(
        string category, Func<AppNotificationActivation, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentNullException.ThrowIfNull(handler);
        var registration = new Registration(this, category, handler);
        List<AppNotificationActivation> pending = [];
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            _handlers[category] = registration;
            // 只遍历原队列一轮，保留其他分类的先后顺序。
            for (var remaining = _pending.Count; remaining > 0; remaining--)
            {
                var item = _pending.Dequeue();
                if (item.Category == category) pending.Add(item);
                else _pending.Enqueue(item);
            }
        }

        foreach (var activation in pending)
            Dispatch(handler, activation);

        return registration;
    }

    internal void Receive(string arguments)
    {
        var values = ParseArguments(arguments);
        if (!values.Remove("category", out var category)
            || string.IsNullOrWhiteSpace(category))
        {
            logger.LogWarning(
                "Ignored notification activation without a category.");
            return;
        }

        values.Remove("action", out var action);
        var activation = new AppNotificationActivation(
            category,
            string.IsNullOrWhiteSpace(action) ? "open" : action,
            values);
        Registration? registration;
        lock (_sync)
        {
            if (_closed)
            {
                return;
            }
            if (!_handlers.TryGetValue(category, out registration))
            {
                EnqueuePending(activation);
                return;
            }
        }

        Dispatch(registration.Handler, activation);
    }

    private void Dispatch(
        Func<AppNotificationActivation, CancellationToken, Task> handler,
        AppNotificationActivation activation)
    {
        TaskCompletionSource completion;
        CancellationToken cancellationToken;
        lock (_sync)
        {
            if (_closed)
            {
                return;
            }
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeHandlers.Add(completion.Task);
            cancellationToken = _shutdown.Token;
        }

        async void Invoke()
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await handler(activation, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
#pragma warning disable CA1031 // 通知操作在此处理最终结果，不把异常交给 UI 消息循环。
            catch (Exception ex)
            {
                logger.LogError(ex, "Notification action {Action} failed.", activation.Action);
            }
#pragma warning restore CA1031
            finally
            {
                CompleteDispatch(completion);
            }
        }

        if (!enqueue(Invoke))
        {
            lock (_sync)
            {
                if (!_closed)
                {
                    EnqueuePending(activation);
                }
            }
            CompleteDispatch(completion);
        }
    }

    private void CompleteDispatch(TaskCompletionSource completion)
    {
        lock (_sync)
        {
            _activeHandlers.Remove(completion.Task);
            completion.TrySetResult();
        }
    }

    private void EnqueuePending(AppNotificationActivation activation)
    {
        _pending.Enqueue(activation);
        if (_pending.Count > PendingLimit)
        {
            _pending.Dequeue();
        }
    }

    private static Dictionary<string, string> ParseArguments(string arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in arguments.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var key = Uri.UnescapeDataString(separator >= 0 ? pair[..separator] : pair);
            values[key] = separator >= 0 ? Uri.UnescapeDataString(pair[(separator + 1)..]) : string.Empty;
        }

        return values;
    }

    private void Remove(Registration registration)
    {
        lock (_sync)
        {
            if (_handlers.TryGetValue(registration.Category, out var current) && ReferenceEquals(current, registration))
            {
                _handlers.Remove(registration.Category);
            }
        }
    }

    // 先封住接入，再在锁外取消。取消回调可以重入 StopAsync 或上层的 DisposeAsync。
    internal void StopAccepting()
    {
        lock (_sync) _closed = true;
    }

    internal Task StopAsync()
    {
        TaskCompletionSource completion;
        Task[] handlers;
        lock (_sync)
        {
            if (_stopTask is not null)
            {
                return _stopTask;
            }

            _closed = true;
            _handlers.Clear();
            _pending.Clear();
            handlers = _activeHandlers.ToArray();
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _stopTask = completion.Task;
        }

        _ = StopCoreAsync(handlers, completion);
        return completion.Task;
    }

    private async Task StopCoreAsync(Task[] handlers, TaskCompletionSource completion)
    {
        try
        {
            try
            {
                _shutdown.Cancel();
            }
            finally
            {
                await Task.WhenAll(handlers).ConfigureAwait(false);
            }
            completion.TrySetResult();
        }
#pragma warning disable CA1031 // 停止任务向调用方传递原始失败，仍先等待真实回调退出。
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
#pragma warning restore CA1031
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync().ConfigureAwait(false); }
        finally { _shutdown.Dispose(); }
    }

    private sealed class Registration(
        NotificationActivationRouter owner, string category,
        Func<AppNotificationActivation, CancellationToken, Task> handler) : IDisposable
    {
        private NotificationActivationRouter? _owner = owner;
        internal string Category { get; } = category;
        internal Func<AppNotificationActivation, CancellationToken, Task> Handler { get; } = handler;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Remove(this);
    }
}
