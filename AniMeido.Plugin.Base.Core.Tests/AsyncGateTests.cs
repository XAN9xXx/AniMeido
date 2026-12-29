using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class AsyncGateTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task CancellingAQueuedRequestNeitherReleasesTheOwnerNorCancelsItsNeighbor()
    {
        using var gate = new AsyncGate();
        Assert.False(gate.IsHeld);
        using var owner = await gate.EnterAsync();
        Assert.True(gate.IsHeld);
        using var lifetime = new CancellationTokenSource();
        var cancelled = gate.EnterAsync(lifetime.Token).AsTask();
        var next = gate.EnterAsync().AsTask();
        Assert.Equal(2, gate.WaitingCount);

        lifetime.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Budget));
        Assert.Equal(lifetime.Token, error.CancellationToken);
        Assert.False(next.IsCompleted);
        Assert.True(gate.IsHeld);
        Assert.Equal(1, gate.WaitingCount);

        owner.Dispose();
        using var second = await next.WaitAsync(Budget);
        Assert.Equal(0, gate.WaitingCount);
        owner.Dispose();
        var third = gate.EnterAsync().AsTask();
        Assert.False(third.IsCompleted);
        second.Dispose();
        using var final = await third.WaitAsync(Budget);
    }

    [Fact]
    public async Task CancellationAppliesOnlyToAdmissionAndFailureReleasesTheLease()
    {
        using var gate = new AsyncGate();
        using var lifetime = new CancellationTokenSource();
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var lease = await gate.EnterAsync(lifetime.Token);
            lifetime.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.EnterAsync(lifetime.Token).AsTask());
            Assert.Equal(0, gate.WaitingCount);
            throw new InvalidOperationException("模拟临界区中的操作失败");
        });
        Assert.False(gate.IsHeld);
        using var next = await gate.EnterAsync().AsTask().WaitAsync(Budget);
    }
}
