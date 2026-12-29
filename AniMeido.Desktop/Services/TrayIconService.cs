using Microsoft.UI.Dispatching;
using Microsoft.Extensions.Logging;

namespace AniMeido.App.Services;

internal interface ITrayIconLoop
{
    void Run();
    void RequestStop();
}

public sealed class TrayIconService : IAsyncDisposable
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(2);
    private readonly TimeProvider _time;
    private readonly ILogger<TrayIconService> _logger;
    private readonly Action<Action> _dispatch;
    private readonly Func<TrayIconSession, Action<Action>, ITrayIconLoop> _createLoop;
    private readonly object _sync = new();
    private TrayIconSession? _session;
    private ITrayIconLoop? _loop;
    private bool _disposed;

    public TrayIconService(ILogger<TrayIconService> logger)
        : this(logger, CaptureDispatcher(), static (session, post) => new TrayIconWindow(session, post), TimeProvider.System)
    {
    }

    internal TrayIconService(ILogger<TrayIconService> logger, Action<Action> dispatch,
        Func<TrayIconSession, Action<Action>, ITrayIconLoop> createLoop, TimeProvider time)
    {
        _time = time;
        _logger = logger;
        _dispatch = dispatch;
        _createLoop = createLoop;
    }

    private static Action<Action> CaptureDispatcher()
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        return action => dispatcher.TryEnqueue(() => action());
    }

    public bool IsRunning
    {
        get
        {
            lock (_sync)
                return _loop is not null && _session?.IsRunning == true;
        }
    }

    public Task StartAsync(Action open, Action exit)
        => StartAsync(open, exit, static () => { });

    internal async Task StartAsync(Action open, Action exit, Action unavailable)
    {
        TrayIconSession session;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_loop is not null && _session is { } running)
            {
                if (running.StopRequested)
                {
                    throw new InvalidOperationException("托盘图标仍在关闭，请稍后重试。");
                }
                session = running;
            }
            else
            {
                session = new TrayIconSession(open, exit, unavailable);
                var loop = _createLoop(session, action => Enqueue(session, action));
                _session = session;
                _loop = loop;
                var thread = new Thread(() => Run(session, loop))
                {
                    IsBackground = true,
                    Name = "AniMeido tray icon",
                };
                thread.Start();
            }
        }

        try
        {
            await session.Ready.WaitAsync(ReadyTimeout, _time);
        }
        catch (TimeoutException)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_session, session))
                {
                    RequestStop();
                }
            }
            throw new TimeoutException("创建托盘图标超时。");
        }
    }

    private void Run(TrayIconSession session, ITrayIconLoop loop)
    {
        try
        {
            loop.Run();
        }
#pragma warning disable CA1031 // 原生线程故障交给本轮所有者，清理后再区分启动失败和运行失效。
        catch (Exception ex)
        {
            session.RecordFailure(ex);
        }
#pragma warning restore CA1031
        finally
        {
            bool unavailable;
            lock (_sync)
            {
                if (ReferenceEquals(_loop, loop))
                    _loop = null;
                unavailable = session.Complete();
            }
            if (unavailable)
            {
                _logger.LogWarning(session.Failure, "Tray icon thread stopped unexpectedly.");
                Enqueue(session, session.NotifyUnavailable);
            }
        }
    }

    private bool IsCurrentSession(TrayIconSession session)
    {
        lock (_sync)
            return !_disposed && ReferenceEquals(_session, session);
    }

    private void Enqueue(TrayIconSession session, Action action)
    {
        if (!IsCurrentSession(session))
            return;

        _dispatch(() =>
        {
            if (IsCurrentSession(session))
            {
                action();
            }
        });
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            _disposed = true;
            RequestStop();
            return new ValueTask(_session?.Stopped ?? Task.CompletedTask);
        }
    }

    public Task StopAsync()
    {
        lock (_sync)
        {
            RequestStop();
            return _session?.Stopped ?? Task.CompletedTask;
        }
    }

    private void RequestStop()
    {
        _session?.RequestStop();
        _loop?.RequestStop();
    }
}
