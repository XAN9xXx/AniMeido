namespace AniMeido.Tests;

internal sealed class ScheduledWrites
{
    private readonly PausedUiContext.Invocation<Task> _invocation;
    private Task[] _writes = [];

    internal PausedUiContext Context { get; } = new();

    internal ScheduledWrites(TimeSpan completionBudget, Func<Task[]> submit)
    {
        _invocation = Context.StartOnThread(() =>
        {
            _writes = submit();
            return Task.WhenAll(_writes);
        }, completionBudget);
    }

    // 提交完成后才发布各项任务。即使其中一次被取消或失败，收尾也要等整批写入。
    internal async Task<(Task[] Writes, Task Completion)> WaitForReturnAsync(TimeSpan returnBudget)
    {
        var completion = await _invocation.WaitForReturnAsync(returnBudget);
        return (_writes, completion);
    }

    internal Task FinishAsync()
    {
        Context.Resume();
        return _invocation.FinishAsync();
    }
}
