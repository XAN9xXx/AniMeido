using AniMeido.App.Services;

namespace AniMeido.Tests;

public sealed class ForegroundWindowCaptureFrameTests
{
    [Fact]
    public async Task EmptyFramesLeaveCapturePendingUntilTheFirstRealFrameArrives()
    {
        var capture = new FirstCaptureFrame<Frame>();
        var reading = capture.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        capture.Publish(null);
        Assert.False(reading.IsCompleted);

        var first = new Frame();
        capture.Publish(first);
        using var received = await reading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(first, received);
        Assert.Equal(0, first.DisposeCount);
    }

    [Fact]
    public async Task ConcurrentFramesTransferOnlyOneOwnerAndReleaseEveryUnclaimedFrame()
    {
        var capture = new FirstCaptureFrame<Frame>();
        var reading = capture.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        var frames = Enumerable.Range(0, 16).Select(_ => new Frame()).ToArray();
        Parallel.ForEach(frames, capture.Publish);

        using (var received = await reading.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Assert.Contains(received, frames);
            Assert.Equal(0, received.DisposeCount);
            Assert.All(frames.Where(frame => frame != received), frame => Assert.Equal(1, frame.DisposeCount));
        }
        Assert.All(frames, frame => Assert.Equal(1, frame.DisposeCount));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LateFrameIsReleasedWhetherTheCallerOrTheDeadlineCanceledTheWait(bool callerCancels)
    {
        var capture = new FirstCaptureFrame<Frame>();
        using var caller = new CancellationTokenSource();
        var reading = capture.WaitAsync(callerCancels ? Timeout.InfiniteTimeSpan : TimeSpan.Zero, caller.Token);
        if (callerCancels) caller.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reading.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(error.CancellationToken.IsCancellationRequested);
        Assert.Equal(callerCancels, caller.IsCancellationRequested);

        var late = new Frame();
        capture.Publish(late);
        Assert.Equal(1, late.DisposeCount);
        Assert.True(reading.IsCanceled);
    }

    [Fact]
    public async Task FramePublishedDuringStartWinsBeforeCancellationIsRegistered()
    {
        var capture = new FirstCaptureFrame<Frame>();
        var early = new Frame();
        capture.Publish(early);
        using var received = await capture.WaitAsync(TimeSpan.Zero, new CancellationToken(canceled: true));
        Assert.Same(early, received);
        Assert.Equal(0, early.DisposeCount);
    }

    private sealed class Frame : IDisposable
    {
        private int _disposeCount;
        public int DisposeCount => _disposeCount;
        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }
}
