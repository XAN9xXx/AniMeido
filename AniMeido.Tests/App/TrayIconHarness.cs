using AniMeido.App.Services;
using System.Threading.Channels;

namespace AniMeido.Tests;

internal sealed class TrayIconHarness(bool autoReady = false)
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(8);
    private readonly Channel<Action> _callbacks = Channel.CreateUnbounded<Action>();
    internal ServiceTestTime Clock { get; } = new();
    internal RecordingLogger<TrayIconService> Logger { get; } = new();
    internal List<Loop> Loops { get; } = [];
    internal bool HasPostedActions => _callbacks.Reader.TryPeek(out _);
    internal Task<Action> NextAsync() => _callbacks.Reader.ReadAsync().AsTask().WaitAsync(Budget);

    internal TrayIconService CreateService() => new(Logger, action => _callbacks.Writer.TryWrite(action), (session, post) =>
    {
        var loop = new Loop(session, post);
        Loops.Add(loop);
        if (autoReady) loop.Ready.SetResult();
        return loop;
    }, Clock);

    // 服务仍创建自己的消息线程。只替换原生窗口和消息泵，用信号精确控制准备、退出和清理。
    internal sealed class Loop(TrayIconSession session, Action<Action> post) : ITrayIconLoop
    {
        private TaskCompletionSource? _cleanup;
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cleaning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task SessionReady => session.Ready;
        internal void Open() => post(session.InvokeOpen);
        internal void Exit() => post(session.InvokeExit);
        internal void TaskbarCreated(Action restore) => session.RecoverIcon(restore, () => End.TrySetResult());
        internal void PauseCleanup() => _cleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void AllowCleanup() => _cleanup?.TrySetResult();

        public void Run()
        {
            Started.SetResult();
            try
            {
                Ready.Task.WaitAsync(Budget).GetAwaiter().GetResult();
                session.MarkReady();
                if (session.IsRunning) End.Task.WaitAsync(Budget).GetAwaiter().GetResult();
            }
            finally
            {
                Cleaning.SetResult();
                _cleanup?.Task.WaitAsync(Budget).GetAwaiter().GetResult();
            }
        }

        public void RequestStop()
        {
            Ready.TrySetResult();
            End.TrySetResult();
        }
    }
}
