namespace AniMeido.App.Services;

/// <summary>各阶段按资源依赖顺序停止。同组任务一起等待，失败统一留到最后报告。</summary>
internal static class DesktopShutdown
{
    internal sealed record DataProducers(
        IAsyncDisposable Shortcuts, IAsyncDisposable PublicIdChecks, Func<Task> DrainHost);

    internal static async Task StopAsync(
        WindowsAppNotificationService notifications,
        IAsyncDisposable services,
        Func<Task>[] finishStartup,
        Func<DataProducers> resolveProducers,
        Func<Task> drainAndStopPlugins)
    {
        var failures = new List<Exception>();

        await WaitForGroupAsync(finishStartup);
        await WaitForGroupAsync(StopProducersAsync);
        await WaitForGroupAsync(drainAndStopPlugins);
        await WaitForGroupAsync(() => notifications.DisposeAsync().AsTask());
        await WaitForGroupAsync(() => services.DisposeAsync().AsTask());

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
            await WaitForGroupAsync(notifications.StopActivationsAsync);
            await WaitForGroupAsync(
                () => producers.Shortcuts.DisposeAsync().AsTask(),
                () => producers.PublicIdChecks.DisposeAsync().AsTask(),
                producers.DrainHost);
        }

        async Task WaitForGroupAsync(params Func<Task>[] steps)
        {
            // 逐项启动，不能因同步异常丢掉同组已启动的任务或跳过下一项。
            var group = Task.WhenAll(steps.Select(Start));
            try { await group; }
#pragma warning disable CA1031 // await 只抛出其中一项失败，同组其余错误也要保留。
            catch (Exception error) { failures.Add(group.Exception ?? error); }
#pragma warning restore CA1031
        }

        static Task Start(Func<Task> step)
        {
            try { return step(); }
#pragma warning disable CA1031 // 同步失败与返回失败任务共用同一组等待和错误报告。
            catch (Exception error) { return Task.FromException(error); }
#pragma warning restore CA1031
        }
    }
}
