using AniMeido.App.Services;
using AniMeido.Contracts.Desktop;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;

namespace AniMeido.Tests;

public sealed class GlobalShortcutLifetimeTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispose_DrainsInitializationBeforeReportingCancellationFailureAndNeverStartsListening(
        bool failCancellation)
    {
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = Signal();
        var error = new InvalidOperationException("shortcut cancellation callback failed");
        var action = new ShortcutAction
        {
            Initialize = async token =>
            {
                using var registration = token.Register(() => { if (failCancellation) throw error; });
                entered.SetResult(token);
                await finish.Task;
            },
        };
        using var loop = new TestLoop();
        var manager = Manager(loop, action);
        var startup = manager.StartAsync();
        Task? stopping = null;
        try
        {
            var token = await entered.Task.WaitAsync(Budget);
            stopping = manager.DisposeAsync().AsTask();
            Assert.True(token.IsCancellationRequested);
            Assert.False(stopping.IsCompleted);
            Assert.Same(stopping, manager.DisposeAsync().AsTask());
            finish.SetResult();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup.WaitAsync(Budget));
            if (failCancellation)
            {
                var failure = await Assert.ThrowsAsync<AggregateException>(() => stopping.WaitAsync(Budget));
                Assert.Contains(error, failure.Flatten().InnerExceptions);
                Assert.True(stopping.IsFaulted);
            }
            else await stopping.WaitAsync(Budget);
            Assert.Same(stopping, manager.DisposeAsync().AsTask());
            Assert.False(loop.Preparing.Task.IsCompleted);
        }
        finally
        {
            finish.TrySetResult();
            var cleanup = Task.WhenAll(startup, stopping ?? manager.DisposeAsync().AsTask());
            await ObserveAsync(cleanup).WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task EmptyManager_DisposalIsIdempotentAndRejectsNewStartup()
    {
        using var loop = new TestLoop();
        var manager = Manager(loop);
        await manager.StartAsync();
        await manager.DisposeAsync();
        await manager.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.StartAsync());
        Assert.False(loop.Preparing.Task.IsCompleted);
    }

    [Fact]
    public async Task Dispose_DuringQueueCreationWaitsForTheThreadWithoutPostingToAnUnreadyQueue()
    {
        using var release = new ManualResetEventSlim();
        using var loop = new TestLoop(() => release.Wait(Budget));
        await using var manager = Manager(loop, new ShortcutAction());
        await manager.StartAsync();
        try
        {
            await loop.Preparing.Task.WaitAsync(Budget);
            Assert.False(manager.DisposeAsync().AsTask().IsCompleted);
        }
        finally
        {
            release.Set();
            await manager.DisposeAsync().AsTask().WaitAsync(Budget);
        }
        Assert.False(loop.Listening.Task.IsCompleted);
        Assert.Equal(0, loop.QuitCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LiveShortcut_FiltersKeysAndRepetitionThenDrainsTheAcceptedAction(bool suppress)
    {
        using var loop = new TestLoop();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = Signal();
        var calls = 0;
        var action = new ShortcutAction
        {
            IsEnabled = false,
            SuppressInput = suppress,
            Execute = token =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult(token);
                return finish.Task;
            },
        };
        await using var manager = Manager(loop, action);
        var startup = manager.StartAsync();
        Assert.Same(startup, manager.StartAsync());
        await startup;
        await loop.Listening.Task.WaitAsync(Budget);
        try
        {
            Assert.False(await loop.SendAsync(action.VirtualKey, ShortcutKeyChange.Down));
            action.IsEnabled = true;
            Assert.False(await loop.SendAsync(action.VirtualKey + 1, ShortcutKeyChange.Down));
            Assert.Equal(suppress, await loop.SendAsync(action.VirtualKey, ShortcutKeyChange.Down));
            var token = await entered.Task.WaitAsync(Budget);
            Assert.Equal(suppress, await loop.SendAsync(action.VirtualKey, ShortcutKeyChange.Down));
            Assert.Equal(suppress, await loop.SendAsync(action.VirtualKey, ShortcutKeyChange.Up));
            Assert.Equal(suppress, await loop.SendAsync(action.VirtualKey, ShortcutKeyChange.Down));

            var stopping = manager.DisposeAsync().AsTask();
            Assert.True(token.IsCancellationRequested);
            await loop.Stopped.Task.WaitAsync(Budget);
            Assert.False(stopping.IsCompleted);
        }
        finally
        {
            finish.TrySetResult();
            await manager.DisposeAsync().AsTask().WaitAsync(Budget);
        }

        Assert.Equal(1, calls);
        Assert.Equal(1, loop.QuitCount);
    }

    [Fact]
    public async Task ActionFailure_IsLoggedOnceAndDoesNotFailShutdown()
    {
        using var loop = new TestLoop();
        var logger = new RecordingLogger<GlobalShortcutManager>();
        var error = new IOException("fixture");
        var action = new ShortcutAction { Execute = _ => Task.FromException(error) };
        await using var manager = new GlobalShortcutManager([action], logger, loop);

        await manager.StartAsync();
        Assert.True(await loop.SendAsync(action.VirtualKey, ShortcutKeyChange.Down));
        await manager.DisposeAsync().AsTask().WaitAsync(Budget);

        var log = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Same(error, log.Exception);
        Assert.Contains(action.Id, log.Message);
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public void OnlyAReleasedKeyAndACompletedActionAllowAnotherPress()
    {
        var gate = new ShortcutInputGate();
        Assert.True(gate.TryBegin());
        Assert.False(gate.TryBegin());
        gate.ReleaseKey();
        Assert.False(gate.TryBegin());
        gate.CompleteAction();
        Assert.False(gate.TryBegin());
        gate.ReleaseKey();
        Assert.True(gate.TryBegin());
    }

    private static async Task ObserveAsync(Task task) =>
        await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static GlobalShortcutManager Manager(TestLoop loop, params IGlobalShortcutAction[] actions) =>
        new(actions, NullLogger<GlobalShortcutManager>.Instance, loop);

    private sealed class ShortcutAction : IGlobalShortcutAction
    {
        public string Id => "fixture";
        public int VirtualKey => 123;
        public bool IsEnabled { get; set; } = true;
        public bool SuppressInput { get; init; } = true;
        internal Func<CancellationToken, Task> Initialize { get; init; } = _ => Task.CompletedTask;
        internal Func<CancellationToken, Task> Execute { get; init; } = _ => Task.CompletedTask;
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Initialize(cancellationToken);
        public Task ExecuteAsync(CancellationToken cancellationToken = default) => Execute(cancellationToken);
    }

    // 由生产代码启动的监听线程消费合成消息，不安装系统钩子。
    private sealed class TestLoop(Action? prepare = null) : IShortcutMessageLoop, IDisposable
    {
        private readonly BlockingCollection<(int Key, ShortcutKeyChange Change, TaskCompletionSource<bool> Result)> _queue = new();
        internal TaskCompletionSource Preparing { get; } = Signal();
        internal TaskCompletionSource Listening { get; } = Signal();
        internal TaskCompletionSource Stopped { get; } = Signal();
        internal int QuitCount { get; private set; }

        public Action CreateQueue()
        {
            Preparing.SetResult();
            prepare?.Invoke();
            return () => { QuitCount++; _queue.CompleteAdding(); };
        }

        public void Run(Func<int, ShortcutKeyChange, bool> dispatch, CancellationToken shutdown)
        {
            Listening.SetResult();
            foreach (var input in _queue.GetConsumingEnumerable())
                input.Result.SetResult(!shutdown.IsCancellationRequested && dispatch(input.Key, input.Change));
            Stopped.SetResult();
        }

        internal Task<bool> SendAsync(int key, ShortcutKeyChange change)
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add((key, change, result));
            return result.Task.WaitAsync(Budget);
        }

        public void Dispose() => _queue.Dispose();
    }
}
