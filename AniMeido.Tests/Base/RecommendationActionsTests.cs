using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging;

namespace AniMeido.Tests;

public sealed class RecommendationActionsTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAnAcceptedWriteFailureIsReportedWhenTwoActionsOutliveTheVisit(bool writeEndsFirst)
    {
        using var visit = new CancellationTokenSource();
        var logger = new RecordingLogger();
        var messages = new List<string>();
        var actions = new RecommendationActions(logger, () => messages.Add("busy"), messages.Add);
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new IOException("保存失败");
        CancellationToken? accepted = null;

        var write = actions.RunAsync(token => actions.SaveAsync(retained =>
        {
            accepted = retained;
            return saving.Task;
        }, token), visit.Token);
        var read = actions.RunAsync(_ => reading.Task, visit.Token, serialize: false);
        Assert.Equal(CancellationToken.None, accepted);
        Assert.False(read.IsCompleted);

        visit.Cancel();
        if (writeEndsFirst)
        {
            saving.SetException(failure);
            await write.WaitAsync(Budget);
            reading.SetException(new IOException("离页后的旧读取"));
        }
        else
        {
            reading.SetException(new IOException("离页后的旧读取"));
            await read.WaitAsync(Budget);
            saving.SetException(failure);
        }
        await Task.WhenAll(write, read).WaitAsync(Budget);

        Assert.Empty(messages);
        var log = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Same(failure, log.Exception);
    }

    [Fact]
    public async Task AConfirmedWriteReturnsItsResultButCannotStartAnotherWriteAfterLeaving()
    {
        using var visit = new CancellationTokenSource();
        var logger = new RecordingLogger();
        var messages = new List<string>();
        var actions = new RecommendationActions(logger, () => messages.Add("busy"), messages.Add);
        var writes = 0;
        var result = 0;
        await actions.RunAsync(async token =>
        {
            result = await actions.SaveAsync(_ =>
            {
                visit.Cancel();
                return Task.FromResult(++writes);
            }, token);
            await actions.SaveAsync(_ => Task.FromResult(++writes), token);
        }, visit.Token);
        Assert.Equal(1, result);
        Assert.Equal(1, writes);
        Assert.Empty(messages);
        Assert.Empty(logger.Entries);
    }
}
