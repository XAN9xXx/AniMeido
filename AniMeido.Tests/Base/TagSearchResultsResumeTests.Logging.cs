using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging;

namespace AniMeido.Tests;

public sealed partial class TagSearchResultsResumeTests
{
    private const string LoggingPrivateTag = "private-tag-marker-419";

    [Theory]
    [InlineData("http")]
    [InlineData("json")]
    public async Task Logging_CurrentQueryFailureIsOneErrorWithoutTheTag(string kind)
    {
        var error = Failure(kind);
        var logger = new RecordingLogger(LogLevel.Warning);
        var vm = new TagSearchResultsViewModel(
            (_, _, _, _) => Task.FromException<List<Anime>>(error),
            () => Task.FromResult(new HashSet<int>()), logger);

        await vm.InitializeAsync(LoggingPrivateTag, 2023, 2026).WaitAsync(Budget);

        var entry = logger.AssertSingleFailureWithout(LogLevel.Error, LoggingPrivateTag);
        Assert.Same(error, entry.Exception);
        Assert.Empty(vm.Items);
        Assert.False(vm.IsLoading);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logging_OldQueryFailureOrExplicitSuspendIsSilent(bool cancel)
    {
        var pending = ResultsGate();
        var entered = Signal();
        var oldToken = CancellationToken.None;
        var queries = 0;
        var logger = new RecordingLogger(LogLevel.Warning);
        var vm = new TagSearchResultsViewModel((_, _, _, token) =>
        {
            if (++queries != 1)
                return Task.FromResult(Works(2));
            oldToken = token;
            entered.TrySetResult();
            return pending.Task;
        }, () => Task.FromResult(new HashSet<int>()), logger);
        var old = vm.InitializeAsync(LoggingPrivateTag, 2023, 2026);
        Task current = Task.CompletedTask;
        try
        {
            await entered.Task.WaitAsync(Budget);
            if (cancel)
                vm.Suspend();
            else
            {
                current = vm.ChangeYearRangeAsync(2022, 2026);
                await current.WaitAsync(Budget);
            }
            pending.TrySetException(cancel ? new OperationCanceledException(oldToken) : Failure("http"));
            await old.WaitAsync(Budget);

            Assert.Empty(logger.Entries);
            if (!cancel)
                Assert.Equal(2, vm.TotalCount);
        }
        finally
        {
            pending.TrySetResult([]);
            await LoggingObserveAsync(old, current).WaitAsync(Budget);
            vm.Suspend();
        }
    }

    [Fact]
    public async Task Logging_NonExplicitCancellationKeepsTheExistingSilentContract()
    {
        var logger = new RecordingLogger(LogLevel.Warning);
        var vm = new TagSearchResultsViewModel(
            (_, _, _, _) => Task.FromException<List<Anime>>(new OperationCanceledException("existing cancellation contract")),
            () => Task.FromResult(new HashSet<int>()), logger);

        await vm.InitializeAsync(LoggingPrivateTag, 2023, 2026).WaitAsync(Budget);

        Assert.Empty(logger.Entries);
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasPages);
    }

    [Fact]
    public async Task Logging_BlockedReadFailureWarnsButTheQueryStillPublishes()
    {
        var error = new IOException("blocked list unavailable");
        var logger = new RecordingLogger(LogLevel.Warning);
        var vm = new TagSearchResultsViewModel(
            (_, _, _, _) => Task.FromResult(Works(2)),
            () => Task.FromException<HashSet<int>>(error), logger);

        await vm.InitializeAsync(LoggingPrivateTag, 2023, 2026).WaitAsync(Budget);

        var entry = logger.AssertSingleFailureWithout(LogLevel.Warning, LoggingPrivateTag);
        Assert.Same(error, entry.Exception);
        Assert.Equal(2, vm.TotalCount);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task Logging_OldBlockedReadFailureIsSilentAfterANewerQuerySucceeded()
    {
        var blocked = new TaskCompletionSource<HashSet<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = Signal();
        var reads = 0;
        var logger = new RecordingLogger(LogLevel.Warning);
        var vm = new TagSearchResultsViewModel(
            (_, _, _, _) => Task.FromResult(Works(2)),
            () =>
            {
                if (++reads != 1)
                    return Task.FromResult(new HashSet<int>());
                entered.TrySetResult();
                return blocked.Task;
            }, logger);
        var old = vm.InitializeAsync(LoggingPrivateTag, 2023, 2026);
        Task current = Task.CompletedTask;
        try
        {
            await entered.Task.WaitAsync(Budget);
            current = vm.ChangeYearRangeAsync(2022, 2026);
            await current.WaitAsync(Budget);
            blocked.TrySetException(new IOException("old blocked read unavailable"));
            await old.WaitAsync(Budget);

            Assert.Empty(logger.Entries);
            Assert.Equal(2, vm.TotalCount);
        }
        finally
        {
            blocked.TrySetResult([]);
            await LoggingObserveAsync(old, current).WaitAsync(Budget);
            vm.Suspend();
        }
    }

    [Fact]
    public async Task Logging_YearRangeValidationDoesNotProduceAnErrorLog()
    {
        var logger = new RecordingLogger(LogLevel.Warning);
        var vm = new TagSearchResultsViewModel(
            (_, _, _, _) => throw new NotSupportedException("validation must not query"),
            () => throw new NotSupportedException("validation must not read blocked records"), logger);

        await vm.InitializeAsync(LoggingPrivateTag, 2026, 2025).WaitAsync(Budget);

        Assert.Empty(logger.Entries);
        Assert.Equal("起始年份不能晚于结束年份", vm.ResultText);
    }

    private static async Task LoggingObserveAsync(params Task[] tasks)
        => await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
}
