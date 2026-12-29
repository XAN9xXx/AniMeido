using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class PageActionGateTests
{
    [Fact]
    public async Task ReentryIsIgnoredEvenBeforeTheFirstAwaitAndDoesNotQueueAnotherAction()
    {
        var gate = new PageActionGate();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task Click() => gate.RunAsync(() => { calls++; return Task.CompletedTask; });

        var first = gate.RunAsync(async () =>
        {
            await Click();
            await release.Task;
        });
        try
        {
            Assert.False(first.IsCompleted);
            Assert.True(Click().IsCompletedSuccessfully);
        }
        finally
        {
            release.SetResult();
            await first;
        }
        Assert.Equal(0, calls);
        await Click();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task FailureAndCancellationReleaseTheActionWithoutSwallowingTheOutcome()
    {
        var gate = new PageActionGate();
        await Assert.ThrowsAsync<IOException>(() => gate.RunAsync(() => throw new IOException()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            gate.RunAsync(() => Task.FromCanceled(new CancellationToken(canceled: true))));

        var accepted = false;
        await gate.RunAsync(() => { accepted = true; return Task.CompletedTask; });
        Assert.True(accepted);
    }
}
