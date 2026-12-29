using AniMeido.Plugin.Base.Services;
using Microsoft.Data.Sqlite;

namespace AniMeido.Tests;

public sealed partial class BrowseHistorySchedulingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public async Task HistoryWrite_ReturnsWhileSqliteIsLocked_AndCompletesWithoutTheCallingContext(bool clear)
    {
        await _history.RecordAsync(1, "原记录");
        using var blocker = await _database.LockExclusiveAsync();
        var before = DateTime.UtcNow;
        var batch = new ScheduledWrites(CompletionBudget, () =>
            [clear ? _history.ClearAsync() : _history.RecordAsync(9, "新记录")]);
        try
        {
            var (writes, completion) = await batch.WaitForReturnAsync(ReturnBudget);
            Assert.False(Assert.Single(writes).IsCompleted);
            blocker.Dispose();
            await completion.WaitAsync(CompletionBudget);
        }
        finally
        {
            blocker.Dispose();
            await batch.FinishAsync();
        }

        var rows = await _history.GetHistoryAsync();
        if (clear)
        {
            Assert.Empty(rows);
        }
        else
        {
            var written = Assert.Single(rows, row => row.AnimeId == 9);
            Assert.Equal("新记录", written.Title);
            Assert.Equal(1, written.ViewCount);
            Assert.InRange(written.LastViewed.ToUniversalTime(), before, DateTime.UtcNow);
            Assert.Contains(rows, row => row.AnimeId == 1);
        }
    }

    [Theory]
    [InlineData("titles")]
    [InlineData("record-clear-record")]
    [InlineData("clear-record")]
    [Trait("Category", "Mechanism")]
    public async Task QueuedHistoryWrites_PreserveSubmissionOrderTitleRetentionAndCounts(string scenario)
    {
        await _history.RecordAsync(99, "已有记录");
        using var blocker = await _database.LockExclusiveAsync();
        var batch = new ScheduledWrites(CompletionBudget, () => scenario switch
        {
            "titles" =>
            [
                _history.RecordAsync(1, "第一标题"),
                _history.RecordAsync(1, null),
                _history.RecordAsync(1, "最后标题"),
                _history.RecordAsync(1, null),
            ],
            "record-clear-record" =>
            [
                _history.RecordAsync(1, "先写入"),
                _history.ClearAsync(),
                _history.RecordAsync(2, null),
            ],
            "clear-record" => [_history.ClearAsync(), _history.RecordAsync(2, "清空后")],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        });
        try
        {
            var (writes, completion) = await batch.WaitForReturnAsync(ReturnBudget);
            Assert.All(writes, write => Assert.False(write.IsCompleted));
            blocker.Dispose();
            await completion.WaitAsync(CompletionBudget);
        }
        finally
        {
            blocker.Dispose();
            await batch.FinishAsync();
        }

        var rows = await _history.GetHistoryAsync();
        if (scenario == "titles")
        {
            var written = Assert.Single(rows, row => row.AnimeId == 1);
            Assert.Equal("最后标题", written.Title);
            Assert.Equal(4, written.ViewCount);
            Assert.Equal(2, rows.Count);
            Assert.Contains(rows, row => row.AnimeId == 99);
        }
        else
        {
            var written = Assert.Single(rows);
            Assert.Equal(2, written.AnimeId);
            Assert.Equal(scenario == "clear-record" ? "清空后" : null, written.Title);
            Assert.Equal(1, written.ViewCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public async Task QueuedHistoryWrites_HoldAdmissionUntilEveryWriteFinishesBeforeImportOrStop(bool stop)
    {
        using var blocker = await _database.LockExclusiveAsync();
        var batch = new ScheduledWrites(CompletionBudget, () =>
        [
            _history.RecordAsync(1, "先写入"),
            _history.ClearAsync(),
            _history.RecordAsync(2, "最后写入"),
        ]);
        PersonalDataAccess.Operation? import = null;
        Task? drained = null;
        try
        {
            var (writes, completion) = await batch.WaitForReturnAsync(ReturnBudget);
            Assert.All(writes, write => Assert.False(write.IsCompleted));
            if (stop)
            {
                drained = _database.Factory.StopAsync();
            }
            else
            {
                import = _database.Factory.Access.BeginExclusive();
                drained = import.WaitForDrainAsync(CancellationToken.None);
            }
            Assert.False(drained.IsCompleted);

            var rejectedRecord = IndependentDataOperation.RunAsync(() => _history.RecordAsync(999, "不得写入"));
            var rejectedClear = IndependentDataOperation.RunAsync(() => _history.ClearAsync());
            if (stop)
            {
                await Assert.ThrowsAsync<ObjectDisposedException>(() => rejectedRecord.WaitAsync(CompletionBudget));
                await Assert.ThrowsAsync<ObjectDisposedException>(() => rejectedClear.WaitAsync(CompletionBudget));
            }
            else
            {
                await Assert.ThrowsAsync<PersonalDataBusyException>(
                    () => rejectedRecord.WaitAsync(CompletionBudget));
                await Assert.ThrowsAsync<PersonalDataBusyException>(
                    () => rejectedClear.WaitAsync(CompletionBudget));
            }

            blocker.Dispose();
            await completion.WaitAsync(CompletionBudget);
            await drained.WaitAsync(CompletionBudget);
        }
        finally
        {
            blocker.Dispose();
            try
            {
                await batch.FinishAsync();
            }
            finally
            {
                import?.Dispose();
                if (drained is not null)
                    await drained.WaitAsync(CompletionBudget);
            }
        }

        // 停机后普通服务读入口已拒绝新请求，只用本测试库的独立连接核对已提交结果。
        using var verification = _database.Factory.CreateConnection();
        await verification.OpenAsync();
        using var command = verification.CreateCommand();
        command.CommandText = "SELECT AnimeID, TitleSnapshot, ViewCount FROM browse_history";
        using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.Equal("最后写入", reader.GetString(1));
        Assert.Equal(1, reader.GetInt32(2));
        Assert.False(await reader.ReadAsync());
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task CancellingQueuedClear_DoesNotReleaseAnotherWriteOrDeleteItsResult()
    {
        using var cancellation = new CancellationTokenSource();
        using var blocker = await _database.LockExclusiveAsync();
        var batch = new ScheduledWrites(CompletionBudget, () =>
        [
            _history.RecordAsync(1, "第一条"),
            _history.ClearAsync(cancellation.Token),
            _history.RecordAsync(2, "后续记录"),
        ]);
        try
        {
            var (writes, _) = await batch.WaitForReturnAsync(ReturnBudget);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writes[1].WaitAsync(CompletionBudget));
            Assert.False(writes[0].IsCompleted);
            Assert.False(writes[2].IsCompleted);
            blocker.Dispose();
            await Task.WhenAll(writes[0], writes[2]).WaitAsync(CompletionBudget);
        }
        finally
        {
            cancellation.Cancel();
            blocker.Dispose();
            await batch.FinishAsync();
        }

        var rows = await _history.GetHistoryAsync();
        Assert.Equal(new[] { 1, 2 }, rows.Select(row => row.AnimeId).Order());
        Assert.All(rows, row => Assert.Equal(1, row.ViewCount));
        Assert.Contains(rows, row => row.Title == "第一条");
        Assert.Contains(rows, row => row.Title == "后续记录");
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task FailedHistoryWrite_ReleasesItsGateAndAllowsTheNextQueuedWriteToCommit()
    {
        using (var connection = await _database.Factory.OpenAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER reject_fixture_history BEFORE INSERT ON browse_history
                WHEN NEW.AnimeID = 1 BEGIN
                    SELECT RAISE(ABORT, 'fixture history write failure');
                END;
                """;
            await command.ExecuteNonQueryAsync();
        }
        using var blocker = await _database.LockExclusiveAsync();
        var batch = new ScheduledWrites(CompletionBudget, () =>
            [_history.RecordAsync(1, "失败记录"), _history.RecordAsync(2, "成功记录")]);
        try
        {
            var (writes, _) = await batch.WaitForReturnAsync(ReturnBudget);
            Assert.All(writes, write => Assert.False(write.IsCompleted));
            blocker.Dispose();
            var failure = await Assert.ThrowsAsync<SqliteException>(() => writes[0].WaitAsync(CompletionBudget));
            Assert.Equal(19, failure.SqliteErrorCode);
            await writes[1].WaitAsync(CompletionBudget);
        }
        finally
        {
            blocker.Dispose();
            await batch.FinishAsync();
        }

        var row = Assert.Single(await _history.GetHistoryAsync());
        Assert.Equal(2, row.AnimeId);
        Assert.Equal("成功记录", row.Title);
        Assert.Equal(1, row.ViewCount);
        await _database.Factory.StopAsync().WaitAsync(CompletionBudget);
    }
}
