namespace AniMeido.App.Services;

internal abstract record AppUpdateCheckResult(string? LatestVersion)
{
    internal sealed record Installed(InstalledUpdateResult Result, string Channel)
        : AppUpdateCheckResult(Result.LatestVersion);

    internal sealed record Legacy(UpdateService.UpdateCheckResult Result)
        : AppUpdateCheckResult(Result.LatestVersion);
}

/// <summary>启动与设置共用同一检查路径。安装版结果保留发起请求时的通道。</summary>
public sealed class AppUpdateCheckService(
    InstalledAppContext context,
    DesktopSettingsStore settings,
    InstalledUpdateService installedUpdates,
    UpdateService legacyUpdates)
{
    // 检查结束时通道或页面可能已变，只有调用方确认结果仍然适用时才发布。
    private (string? Channel, string? Version) _accepted;

    internal string? LatestVersionFor(string? channel)
        => _accepted.Channel == channel ? _accepted.Version : null;

    internal void Accept(AppUpdateCheckResult result)
        => _accepted = ((result as AppUpdateCheckResult.Installed)?.Channel, result.LatestVersion);

    internal Task<AppUpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
        // 设置和安装状态读取可能同步访问磁盘，整次检查从后台开始。
        => Task.Run(() => CheckCoreAsync(cancellationToken), cancellationToken);

    private async Task<AppUpdateCheckResult> CheckCoreAsync(CancellationToken cancellationToken)
    {
        if (!context.IsInstalled)
        {
            var result = await legacyUpdates.CheckForUpdateAsync(cancellationToken).ConfigureAwait(false);
            return new AppUpdateCheckResult.Legacy(result);
        }

        var currentSettings = await settings.LoadAsync(cancellationToken).ConfigureAwait(false);
        var installedResult = await installedUpdates.CheckAsync(
            currentSettings.UpdateChannel, cancellationToken).ConfigureAwait(false);
        return new AppUpdateCheckResult.Installed(installedResult, currentSettings.UpdateChannel);
    }
}
