using AniMeido.App.Services;

namespace AniMeido.Tests;

public sealed class ForegroundWindowCaptureFrameTests
{
    [Theory]
    [InlineData(1264, 792, 1264, 792)]
    [InlineData(1280, 800, 1280, 800)]
    [InlineData(1310, 790, 1280, 790)]
    [InlineData(1220, 820, 1220, 800)]
    public void EncodedSizeKeepsOnlyTheAreaSharedByContentAndSurface(
        int width, int height, int expectedWidth, int expectedHeight)
        => Assert.Equal((expectedWidth, expectedHeight),
            ForegroundWindowCaptureService.EncodedSize((width, height), (1280, 800)));

    [Theory]
    [InlineData(0, 720)]
    [InlineData(1280, 0)]
    public void AnEmptyFrameIsNotAnInstructionToEncodeTheWholeSurface(int width, int height)
        => Assert.Throws<InvalidOperationException>(() =>
            ForegroundWindowCaptureService.EncodedSize((width, height), (1280, 800)));

    [Fact]
    public async Task EmptyFramesLeaveCapturePendingUntilTheFirstRealFrameArrives()
    {
        using var pool = new FramePool();
        var first = new Frame();
        var empty = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pool.Read = () =>
        {
            if (pool.ReadCount > 1) return first;
            empty.SetResult();
            return null;
        };
        var reading = pool.CaptureAsync(Budget, default);
        pool.Signal();
        await empty.Task.WaitAsync(Budget);
        Assert.False(reading.IsCompleted);

        pool.Signal();
        using var received = await reading.WaitAsync(Budget);
        Assert.Same(first, received);
        Assert.Equal(0, first.DisposeCount);
        Assert.False(pool.Subscribed);
    }

    [Fact]
    public async Task ConcurrentNotificationsCheckOutOnlyOneFrameAndTransferItToTheCaller()
    {
        using var pool = new FramePool();
        var reading = pool.CaptureAsync(Budget, default);
        var queued = pool.LastHandler!;
        Parallel.For(0, 16, _ => queued());

        var frame = await reading.WaitAsync(Budget);
        using (frame)
        {
            Assert.Equal(1, pool.ReadCount);
            Assert.Equal(0, frame.DisposeCount);
            Assert.False(pool.Subscribed);
        }
        Assert.Equal(1, frame.DisposeCount);
    }

    [Fact]
    public async Task FramePublishedDuringStartWinsBeforeCancellationIsRegistered()
    {
        using var pool = new FramePool();
        var early = new Frame();
        pool.Read = () => early;
        pool.Start = pool.Signal;
        using var received = await pool.CaptureAsync(TimeSpan.Zero, new CancellationToken(canceled: true));
        Assert.Same(early, received);
        Assert.Equal(0, early.DisposeCount);
        Assert.False(pool.Subscribed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQueuedNotificationAfterCancellationCannotReadFromTheClosedPool(bool cancel)
    {
        var pool = new FramePool();
        using var caller = new CancellationTokenSource();
        var pending = pool.CaptureAsync(cancel ? Timeout.InfiniteTimeSpan : TimeSpan.Zero, caller.Token);
        var queued = pool.LastHandler!;
        if (cancel) caller.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Budget));
        Assert.True(error.CancellationToken.IsCancellationRequested);
        Assert.Equal(cancel, caller.IsCancellationRequested);
        Assert.True(pending.IsCanceled);

        pool.Dispose();
        queued();
        Assert.False(pool.Subscribed);
        Assert.Equal(0, pool.ReadCount);
    }

    [Fact]
    public async Task StartupFailureDetachesEvenIfTheFirstNotificationAlreadyArrived()
    {
        using var pool = new FramePool();
        var failure = new InvalidOperationException("start");
        pool.Start = () => { pool.Signal(); throw failure; };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => pool.CaptureAsync(Budget, default));

        Assert.Same(failure, error);
        Assert.False(pool.Subscribed);
        Assert.Equal(0, pool.ReadCount);
    }

    [Fact]
    public async Task AFailedUnsubscribeReturnsTheFrameInsteadOfLosingItsOwner()
    {
        using var pool = new FramePool();
        var frame = new Frame();
        pool.Start = pool.Signal;
        pool.Read = () => frame;
        pool.UnsubscribeFailure = new InvalidOperationException("unsubscribe");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => pool.CaptureAsync(Budget, default));
        Assert.Same(pool.UnsubscribeFailure, error);
        Assert.Equal(1, frame.DisposeCount);
    }

    [Fact]
    public async Task AReadFailureReachesTheWaitingCallerInsteadOfEscapingTheFrameCallback()
    {
        using var pool = new FramePool();
        var failure = new IOException("read");
        pool.Read = () => throw failure;
        using var cancel = new CancellationTokenSource();
        var pending = pool.CaptureAsync(Budget, cancel.Token);

        var callbackFailure = Record.Exception(pool.Signal);
        if (callbackFailure is not null) cancel.Cancel();
        var result = await Record.ExceptionAsync(() => pending.WaitAsync(Budget));

        Assert.Null(callbackFailure);
        Assert.Same(failure, result);
        Assert.False(pool.Subscribed);
    }

    [Fact]
    public async Task CancellationDuringReadWaitsForItAndReturnsTheUnclaimedFrameBeforeClosing()
    {
        using var pool = new FramePool();
        using var cancel = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new Frame();
        pool.Read = () =>
        {
            started.SetResult();
            if (!release.Wait(Budget)) throw new TimeoutException();
            return late;
        };

        var pending = pool.CaptureAsync(Budget, cancel.Token);
        pool.Signal();
        try
        {
            await started.Task.WaitAsync(Budget);
            cancel.Cancel();
            Assert.False(pending.IsCompleted);
        }
        finally
        {
            release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Budget));
        }

        Assert.Equal(1, late.DisposeCount);
        Assert.False(pool.Subscribed);
    }

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    private sealed class FramePool : IDisposable
    {
        private event Action? Arrived;
        private bool _closed;

        internal Action? LastHandler { get; private set; }
        internal bool Subscribed => Arrived is not null;
        internal int ReadCount { get; private set; }
        internal Func<Frame?> Read { get; set; } = () => new Frame();
        internal Action Start { get; set; } = () => { };
        internal Exception? UnsubscribeFailure { get; set; }

        public void Dispose() => _closed = true;
        internal void Signal() => Arrived?.Invoke();

        internal Task<Frame> CaptureAsync(TimeSpan timeout, CancellationToken token)
            => FirstCaptureFrame<Frame>.CaptureAsync(handler =>
            {
                LastHandler = handler;
                Arrived += handler;
                return () =>
                {
                    if (UnsubscribeFailure is { } error) throw error;
                    Arrived -= handler;
                };
            }, Start, Take, timeout, token);

        private Frame? Take()
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            ReadCount++;
            return Read();
        }
    }

    private sealed class Frame : IDisposable
    {
        private int _disposeCount;
        public int DisposeCount => _disposeCount;
        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }
}
