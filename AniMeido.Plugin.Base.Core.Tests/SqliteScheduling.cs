using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

internal static class SqliteScheduling
{
    private static readonly TimeSpan ReturnBudget = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CompletionBudget = TimeSpan.FromSeconds(5);

    internal static Task AssertNonBlockingAsync(this PersonalDatabaseFixture database, Func<Task> call)
        => RunLockedAsync(database, call, requireAdmission: false).Unwrap();

    internal static Task<T> AssertNonBlockingAsync<T>(this PersonalDatabaseFixture database, Func<Task<T>> call)
        => RunLockedAsync(database, call, requireAdmission: false).Unwrap();

    internal static Task AssertAdmittedWriteAsync(this PersonalDatabaseFixture database, Func<Task> write)
        => RunLockedAsync(database, write, requireAdmission: true).Unwrap();

    internal static Task<T> AssertAdmittedWriteAsync<T>(this PersonalDatabaseFixture database, Func<Task<T>> write)
        => RunLockedAsync(database, write, requireAdmission: true).Unwrap();

    // 分开观察“返回任务”和“完成操作”。不能用 async 包装业务调用，否则测到的可能是包装层捕获的 UI。
    private static async Task<TTask> RunLockedAsync<TTask>(
        PersonalDatabaseFixture database, Func<TTask> call, bool requireAdmission) where TTask : Task
    {
        using var blocker = await database.LockExclusiveAsync();
        var ui = new PausedUiContext();
        var invocation = ui.StartOnThread(call, CompletionBudget);
        PersonalDataAccess.Operation? import = null;
        try
        {
            var pending = await invocation.WaitForReturnAsync(ReturnBudget);
            Assert.False(pending.IsCompleted);
            Task? drained = null;
            if (requireAdmission)
            {
                import = database.Factory.Access.BeginExclusive();
                drained = import.WaitForDrainAsync(CancellationToken.None);
                Assert.False(drained.IsCompleted);
            }

            blocker.Dispose();
            await pending.WaitAsync(CompletionBudget);
            if (drained is not null)
                await drained.WaitAsync(CompletionBudget);
            Assert.Equal(0, ui.PostCount);
            return pending;
        }
        finally
        {
            blocker.Dispose();
            ui.Resume();
            try { await invocation.FinishAsync(); }
            finally { import?.Dispose(); }
        }
    }
}
