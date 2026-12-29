using AniMeido.App.Services;

namespace AniMeido.Tests;

public sealed class ForegroundWindowCaptureFrameTests
{
    [Fact]
    public async Task EmptyFramesLeaveCapturePendingUntilTheFirstRealFrameArrives()
    {
        var completion = NewCapture();
        ForegroundWindowCaptureService.PublishFrame(completion, null);
        Assert.False(completion.Task.IsCompleted);

        var first = new Frame();
        ForegroundWindowCaptureService.PublishFrame(completion, first);
        using var received = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(first, received);
        Assert.Equal(0, first.DisposeCount);
    }

    [Fact]
    public async Task ConcurrentFramesTransferOnlyOneOwnerAndReleaseEveryUnclaimedFrame()
    {
        var completion = NewCapture();
        var frames = Enumerable.Range(0, 16).Select(_ => new Frame()).ToArray();
        Parallel.ForEach(frames, frame => ForegroundWindowCaptureService.PublishFrame(completion, frame));

        using (var received = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Assert.Contains(received, frames);
            Assert.Equal(0, received.DisposeCount);
            Assert.All(frames.Where(frame => frame != received), frame => Assert.Equal(1, frame.DisposeCount));
        }
        Assert.All(frames, frame => Assert.Equal(1, frame.DisposeCount));
    }

    [Fact]
    public async Task FramesArrivingAfterCancellationAreDisposedWithoutReplacingTheCancellation()
    {
        var completion = NewCapture();
        var token = new CancellationToken(canceled: true);
        completion.SetCanceled(token);
        var late = new Frame();

        ForegroundWindowCaptureService.PublishFrame(completion, late);

        Assert.Equal(1, late.DisposeCount);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion.Task);
        Assert.Equal(token, error.CancellationToken);
    }

    private static TaskCompletionSource<Frame> NewCapture()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Frame : IDisposable
    {
        private int _disposeCount;
        public int DisposeCount => _disposeCount;
        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }
}
