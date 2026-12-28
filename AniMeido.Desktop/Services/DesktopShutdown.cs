namespace AniMeido.App.Services;

/// <summary>各阶段按资源依赖顺序停止。同组任务一起等待，失败统一留到最后报告。</summary>
internal static class DesktopShutdown
{
    internal sealed record DataProducers(
        IAsyncDisposable Shortcuts, IAsyncDisposable PublicIdChecks, Func<Task> DrainHost);

    internal static async Task StopAsync(
        WindowsAppNotificationService notifications,
        IAsyncDisposable services,
        Func<Task[]> finishStartup,
        Func<DataProducers> resolveProducers,
        Func<Task> drainAndStopPlugins)
    {
        var failures = new List<Exception>();

        await WaitForGroupAsync(finishStartup);
        await AttemptAsync(StopProducersAsync);
        await AttemptAsync(drainAndStopPlugins);
        await AttemptAsync(() => notifications.DisposeAsync().AsTask());
        await AttemptAsync(() => services.DisposeAsync().AsTask());

        if (failures.Count > 0)
        {
            // DI 释放时可能再次等候同一个失败的收尾任务。
            var errors = new AggregateException(failures).Flatten().InnerExceptions.Distinct();
            throw new AggregateException("应用关闭清理未全部完成。", errors);
        }

        async Task StopProducersAsync()
        {
            // 宿主依赖第一次解析时可能注册提醒。点击先停，出站撤销能力保留到插件停止后。
            var producers = resolveProducers();
            await AttemptAsync(notifications.StopActivationsAsync);
            await WaitForGroupAsync(() =>
            [
                producers.Shortcuts.DisposeAsync().AsTask(),
                producers.PublicIdChecks.DisposeAsync().AsTask(),
                producers.DrainHost(),
            ]);
        }

        async Task AttemptAsync(Func<Task> stop)
        {
            try { await stop(); }
#pragma warning disable CA1031 // 任一步失败都不能跳过数据排空屏障或后续资源释放。
            catch (Exception error) { failures.Add(error); }
#pragma warning restore CA1031
        }

        async Task WaitForGroupAsync(Func<Task[]> start)
        {
            Task? group = null;
            try
            {
                group = Task.WhenAll(start());
                await group;
            }
#pragma warning disable CA1031 // await 只抛出其中一项失败；还要保留同组其余错误和启动任务时的同步异常。
            catch (Exception error) { failures.Add(group?.Exception ?? error); }
#pragma warning restore CA1031
        }
    }
}
