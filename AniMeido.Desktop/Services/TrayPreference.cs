using Serilog;

namespace AniMeido.App.Services;

// 磁盘上的选择不等于本次会话可以隐藏窗口。托盘不可用时始终保留关闭窗口的退出路径。
internal sealed class TrayPreference(
    TrayIconService icon, DesktopSettingsStore store, Action open, Action exit, Func<bool> exiting)
{
    private bool _enabled;

    internal bool CanHideOnClose => _enabled && icon.IsRunning;

    internal async Task RestoreAsync(CancellationToken shutdown)
    {
        _enabled = true;
        try
        {
            await StartAsync();
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException)
        {
            Log.Warning(error, "托盘图标启动失败，已关闭托盘驻留设置");
            _enabled = false;
            try
            {
                await SaveAsync(false);
            }
            catch (Exception saveError) when (saveError is IOException or UnauthorizedAccessException)
            {
                Log.Warning(saveError, "无法保存托盘驻留降级设置");
            }
        }
    }

    internal async Task SetEnabledAsync(bool enabled)
    {
        if (enabled)
            await StartAsync();
        else
            await icon.StopAsync();

        try
        {
            var saved = await SaveAsync(enabled);
            // 写入期间图标可能已经失效，迟到的保存不能重新启用隐藏。
            _enabled = saved.KeepInTrayOnClose && icon.IsRunning;
        }
        catch
        {
            if (enabled)
                await icon.StopAsync();
            else if (_enabled)
                await StartAsync();
            throw;
        }
    }

    private Task<DesktopSettings> SaveAsync(bool enabled)
        => store.UpdateAsync(value => value with { KeepInTrayOnClose = enabled });

    private Task StartAsync() => icon.StartAsync(open, exit, OnUnavailable);

    private void OnUnavailable()
    {
        if (exiting()) return;

        // 运行中丢失图标只影响当前会话，下次启动仍按用户的选择尝试恢复。
        _enabled = false;
        open();
    }
}
