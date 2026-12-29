using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

public sealed class TagFavoriteStateTests
{
    private static Task UnexpectedWrite(string tag) => throw new InvalidOperationException($"Unexpected write: {tag}");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LastReadOwnsTheButtonEvenWhenAnOlderReadFinishesLater(bool failOld)
    {
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new RecordingLogger();
        var state = new TagFavoriteState(tag => tag == "A" ? reply.Task : Task.FromResult(true),
            UnexpectedWrite, UnexpectedWrite, log);

        var old = state.RefreshAsync("A");
        Assert.False(state.CanInvoke);
        await state.InvokeAsync();
        await state.RefreshAsync("B");
        Assert.True(state.CanInvoke);
        Assert.Equal("已收藏", state.Caption);
        if (failOld) reply.SetException(new IOException());
        else reply.SetResult(false);
        await old;

        Assert.Equal("已收藏", state.Caption);
        Assert.Empty(state.Message);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task RefreshAfterReturningWaitsForAcceptedSaveAndDoesNotResubmitIt()
    {
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        var state = new TagFavoriteState(
            tag => { calls.Add($"read {tag}"); return Task.FromResult(save.Task.IsCompletedSuccessfully); },
            tag => { calls.Add($"save {tag}"); return save.Task; }, UnexpectedWrite, NullLogger.Instance);
        await state.RefreshAsync("A");

        var pending = state.InvokeAsync();
        Assert.False(state.CanInvoke);
        Assert.Same(pending, state.InvokeAsync());
        state.Suspend();
        var returning = state.RefreshAsync("A");
        Assert.False(returning.IsCompleted);
        Assert.Equal(["read A", "save A"], calls);
        save.SetResult();
        await Task.WhenAll(pending, returning).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["read A", "save A", "read A"], calls);
        Assert.True(state.CanInvoke);
        Assert.Equal("已收藏", state.Caption);
    }

    [Fact]
    public async Task FailedRemoveRetainsTheSavedValueAndNextClickRetriesRemoval()
    {
        var log = new RecordingLogger();
        var failure = new IOException("remove");
        var attempts = 0;
        var state = new TagFavoriteState(_ => Task.FromResult(true), UnexpectedWrite,
            _ => ++attempts == 1 ? Task.FromException(failure) : Task.CompletedTask, log);
        await state.RefreshAsync("A");

        await state.InvokeAsync();
        Assert.Equal("已收藏", state.Caption);
        Assert.True(state.CanInvoke);
        Assert.NotEmpty(state.Message);
        var error = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Same(failure, error.Exception);

        await state.InvokeAsync();
        Assert.Equal(2, attempts);
        Assert.Equal("收藏标签", state.Caption);
        Assert.Empty(state.Message);
    }

    [Fact]
    public async Task FailedReadRetriesOnlyTheReadAndAReplyAfterLeavingDoesNotPublish()
    {
        var log = new RecordingLogger();
        var failure = new IOException("read");
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var state = new TagFavoriteState(_ => ++reads == 1 ? Task.FromException<bool>(failure) : reply.Task,
            UnexpectedWrite, UnexpectedWrite, log);
        await state.RefreshAsync("A");
        Assert.Equal("重试", state.Caption);
        var warning = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Same(failure, warning.Exception);

        var retry = state.InvokeAsync();
        Assert.Equal(2, reads);
        Assert.False(state.CanInvoke);
        state.Suspend();
        var changes = 0;
        state.Changed += () => ++changes;
        reply.SetResult(true);
        await retry;
        Assert.Equal(0, changes);
        Assert.False(state.CanInvoke);
        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task SwitchingTagsWaitsForTheAcceptedWriteAndReadsOnlyTheLastDestination()
    {
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new List<string>();
        var state = new TagFavoriteState(tag => { reads.Add(tag); return Task.FromResult(false); },
            _ => save.Task, UnexpectedWrite, NullLogger.Instance);
        await state.RefreshAsync("A");
        var pending = state.InvokeAsync();
        var intermediate = state.RefreshAsync("B");
        var destination = state.RefreshAsync("C");
        Assert.Equal(["A"], reads);

        save.SetResult();
        await Task.WhenAll(pending, intermediate, destination).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["A", "C"], reads);
        Assert.Equal("收藏标签", state.Caption);
        Assert.True(state.CanInvoke);
    }
}
