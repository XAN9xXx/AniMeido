using Serilog;

namespace AniMeido.App.Services;

// 窗口线程拥有关闭流程。托盘退出和安装重启先表达退出意图，实际收尾仍从窗口关闭事件开始。
internal sealed class DesktopLifetime
{
    private enum Phase { Running, Stopping, Closed }

    private readonly CancellationTokenSource _shutdown = new();
    private Phase _phase;
    private bool _exitRequested;

    internal CancellationToken Token => _shutdown.Token;
    internal bool IsStopping => _phase != Phase.Running;
    internal bool IsClosed => _phase == Phase.Closed;
    internal bool IsExiting => _exitRequested || IsStopping;

    internal void RequestExit() => _exitRequested = true;

    internal async Task CloseAsync(Func<bool> tryHide, Func<Task> beginShutdown, Action finalClose)
    {
        if (IsClosed || (!_exitRequested && tryHide())) return;
        if (IsStopping) return;

        // Cancel 可能同步重入窗口关闭事件，必须先发布状态。
        _phase = Phase.Stopping;
        _shutdown.Cancel();
        var stopping = beginShutdown();
        try
        {
            await stopping;
        }
#pragma warning disable CA1031 // 所有服务收尾后的失败要报告，但不能让窗口永远关不掉。
        catch (Exception error)
        {
            Log.Error(error, "应用关闭清理失败");
        }
#pragma warning restore CA1031
        finally
        {
            _shutdown.Dispose();
            _phase = Phase.Closed;
            finalClose();
        }
    }
}
