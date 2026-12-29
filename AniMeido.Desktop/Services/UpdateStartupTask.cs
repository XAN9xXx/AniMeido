using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Serilog;

namespace AniMeido.App.Services;

/// <summary>启动流程拥有检查和提示的完整任务；退出时取消并等待，不遗留 UI 回调。</summary>
internal static class UpdateStartupTask
{
    public static async Task CheckForUpdateSilentlyAsync(
        IServiceProvider provider,
        Window window,
        Task startupNoticesCompleted,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var store = provider.GetRequiredService<DesktopSettingsStore>();
            var updates = provider.GetRequiredService<AppUpdateCheckService>();
            var check = await updates.CheckAsync(cancellationToken);
            string? skipped = null;
            if (check is AppUpdateCheckResult.Installed installed)
            {
                var current = await store.LoadAsync(cancellationToken);
                if (current.UpdateChannel != installed.Channel)
                    return;
                skipped = current.SkippedUpdateVersion;
            }

            cancellationToken.ThrowIfCancellationRequested();
            updates.Accept(check);
            if (!ShouldPrompt(check, skipped))
                return;

            await startupNoticesCompleted.WaitAsync(cancellationToken);
            // 等候其他启动提示时，设置页仍可切换通道。
            if (check is AppUpdateCheckResult.Installed pending &&
                (await store.LoadAsync(cancellationToken)).UpdateChannel != pending.Channel)
                return;

            cancellationToken.ThrowIfCancellationRequested();
            if (window.Content is FrameworkElement { XamlRoot: { } root })
            {
                await UpdatePromptDialog.ShowAsync(check, provider.GetRequiredService<InstalledUpdateService>(),
                    store, UpdatePromptTrigger.Startup, root, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // 可选更新提示失败不阻止应用启动，最终边界只记录一次。
        catch (Exception ex)
        {
            Log.Warning(ex, "启动更新检查或提示失败，应用将继续运行");
        }
#pragma warning restore CA1031
    }

    private static bool ShouldPrompt(AppUpdateCheckResult check, string? skipped)
    {
        switch (check)
        {
            case AppUpdateCheckResult.Installed(var result, _):
                var installed = UpdatePromptPolicy.Decide(result, skipped, UpdatePromptTrigger.Startup);
                if (installed.LogWarning)
                    Log.Warning(result.Failure, "启动安装更新检查失败：{Status}，{Reason}", result.Status, result.FailureReason);
                return installed.ShouldPrompt;
            case AppUpdateCheckResult.Legacy(var result):
                var legacy = UpdatePromptPolicy.Decide(result, null, UpdatePromptTrigger.Startup);
                if (legacy.LogWarning)
                    Log.Warning("启动更新检查失败：{Status}，{Reason}", result.Status, result.FailureReason);
                return legacy.ShouldPrompt;
            default:
                throw new ArgumentOutOfRangeException(nameof(check));
        }
    }
}
