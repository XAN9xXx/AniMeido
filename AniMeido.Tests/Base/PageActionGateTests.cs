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

        Assert.False(gate.IsActive);
        var first = gate.RunAsync(async () =>
        {
            Assert.True(gate.IsActive);
            await Click();
            await release.Task;
        });
        try
        {
            Assert.True(gate.IsActive);
            Assert.False(first.IsCompleted);
            Assert.True(Click().IsCompletedSuccessfully);
        }
        finally
        {
            release.SetResult();
            await first;
        }
        Assert.False(gate.IsActive);
        Assert.Equal(0, calls);
        await Click();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SavingAfterConfirmationBlocksOtherEditorsOnThisPageOnly()
    {
        var page = new PageActionGate();
        var another = new PageActionGate();
        var confirm = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var edits = new List<string>();
        Task Edit(string label) { edits.Add(label); return Task.CompletedTask; }

        var first = page.RunAsync(async () =>
        {
            await confirm.Task;
            saving.SetResult();
            await saved.Task;
        });
        try
        {
            Assert.True(page.RunAsync(() => Edit("确认前")).IsCompletedSuccessfully);
            confirm.SetResult();
            await saving.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(page.IsActive);
            Assert.True(page.RunAsync(() => Edit("保存中")).IsCompletedSuccessfully);
            await another.RunAsync(() => Edit("其他页面"));
            Assert.True(page.IsActive);
        }
        finally
        {
            confirm.TrySetResult();
            saved.SetResult();
            await first;
        }

        await page.RunAsync(() => Edit("保存后"));
        Assert.Equal(["其他页面", "保存后"], edits);
    }

    [Fact]
    public async Task FailureAndCancellationReleaseTheActionWithoutSwallowingTheOutcome()
    {
        var gate = new PageActionGate();
        await Assert.ThrowsAsync<IOException>(() => gate.RunAsync(() => throw new IOException()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            gate.RunAsync(() => Task.FromCanceled(new CancellationToken(canceled: true))));

        Assert.False(gate.IsActive);
        var accepted = false;
        await gate.RunAsync(() => { accepted = true; return Task.CompletedTask; });
        Assert.True(accepted);
    }
}
