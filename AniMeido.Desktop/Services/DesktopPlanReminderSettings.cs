using AniMeido.Plugin.Base.Services;

namespace AniMeido.App.Services;

internal sealed class DesktopPlanReminderSettings(
    PlanReminderCoordinator? coordinator,
    DesktopSettingsStore settings,
    SemaphoreSlim changes,
    Func<bool?> currentChoice,
    Func<bool, Task> saveChoice,
    Action<bool> presentFailure)
{
    internal bool HasFailure { get; private set; }

    internal async Task SetEnabledAsync(bool enabled)
    {
        var save = saveChoice(enabled);
        var scheduling = coordinator?.SetEnabledAsync(enabled) ?? Task.CompletedTask;
        try
        {
            await Task.WhenAll(save, scheduling);
            SetFailure(false);
        }
        catch
        {
            if (scheduling.IsFaulted)
                SetFailure(true);
            throw;
        }
    }

    internal async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (coordinator is null)
            return;

        // 与主题初始化共用队列。界面加载后优先使用已选但可能尚未落盘的开关值。
        await changes.WaitAsync(cancellationToken);
        try
        {
            var enabled = currentChoice() ?? (await settings.LoadAsync(cancellationToken)).ShowPlanReminders;
            await coordinator.SetEnabledAsync(enabled, cancellationToken);
            SetFailure(false);
        }
        finally
        {
            changes.Release();
        }
    }

    internal void ReportFailure() => SetFailure(true);

    private void SetFailure(bool failed)
    {
        HasFailure = failed;
        presentFailure(failed);
    }

    internal async Task<bool> RetryAsync()
    {
        var work = InitializeAsync();
        DesktopUiWork.Track(work);
        try
        {
            await work;
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Serilog.Log.Error(error, "重试补番提醒失败");
            return false;
        }
    }
}
