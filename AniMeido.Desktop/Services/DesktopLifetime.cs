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

    internal async Task CloseAsync(
        Func<bool> tryHide, Action stopWindow, Func<Task> stopServices, Action finalClose)
    {
        if (IsStopping || (!_exitRequested && tryHide())) return;

        // Cancel 可能同步重入窗口关闭事件，必须先发布状态。
        _phase = Phase.Stopping;
        var failures = new List<Exception>();
        try
        {
            Attempt(_shutdown.Cancel);
            Attempt(stopWindow);
            try { await stopServices(); }
#pragma warning disable CA1031 // 退出时汇总失败，仍须排空已接纳的工作并关窗。
            catch (Exception error) { failures.Add(error); }
#pragma warning restore CA1031

            if (failures.Count > 0)
                Log.Error(failures.Count == 1 ? failures[0] : new AggregateException(failures), "应用关闭清理失败");
        }
        finally
        {
            _shutdown.Dispose();
            _phase = Phase.Closed;
            finalClose();
        }

        void Attempt(Action stop)
        {
            try { stop(); }
#pragma warning disable CA1031 // 窗口或取消回调失败不能跳过服务收尾。
            catch (Exception error) { failures.Add(error); }
#pragma warning restore CA1031
        }
    }
}
