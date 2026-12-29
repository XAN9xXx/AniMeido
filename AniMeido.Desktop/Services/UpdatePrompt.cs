using System.Globalization;
using System.Text;

namespace AniMeido.App.Services;

internal enum UpdatePromptAction
{
    None,
    DownloadInBrowser,
    Prepare,
    Restart,
    Reinstall
}

internal sealed record UpdatePrompt(string Title, string Message, UpdatePromptAction Primary, bool AllowSkip)
{
    public string PrimaryText => Primary switch
    {
        UpdatePromptAction.DownloadInBrowser => "下载更新",
        UpdatePromptAction.Prepare => "下载并更新",
        UpdatePromptAction.Restart => "立即重启",
        UpdatePromptAction.Reinstall => "打开官网",
        _ => string.Empty,
    };

    public string SecondaryText => AllowSkip ? "跳过此版本" : string.Empty;

    public string CloseText => Primary switch
    {
        UpdatePromptAction.Restart => "下次启动时更新",
        UpdatePromptAction.None => "确定",
        _ => "稍后再说",
    };

    public bool PreferPrimary => Primary is UpdatePromptAction.DownloadInBrowser
        or UpdatePromptAction.Prepare or UpdatePromptAction.Restart;

    public static UpdatePrompt From(UpdateService.UpdateCheckResult result, UpdatePromptDecision decision)
    {
        var (title, primary) = result.Status switch
        {
            UpdateCheckStatus.UpdateRequired => ("当前版本过旧，需要更新", UpdatePromptAction.DownloadInBrowser),
            UpdateCheckStatus.UpdateAvailable => ("发现新版本", UpdatePromptAction.DownloadInBrowser),
            _ => ("检查更新", UpdatePromptAction.None),
        };
        return new(title, BuildMessage(result, decision), primary, decision.AllowSkip);
    }

    public static UpdatePrompt From(InstalledUpdateResult result, UpdatePromptDecision decision)
    {
        var primary = result.Status switch
        {
            InstalledUpdateStatus.PendingReady => UpdatePromptAction.Restart,
            InstalledUpdateStatus.UpdateAvailable or InstalledUpdateStatus.PreviouslyFailed => UpdatePromptAction.Prepare,
            InstalledUpdateStatus.ReinstallRequired => UpdatePromptAction.Reinstall,
            _ => UpdatePromptAction.None,
        };
        return new(primary == UpdatePromptAction.Restart ? "更新已就绪" : "检查更新",
            BuildInstalledMessage(result, decision), primary, decision.AllowSkip);
    }

    private static string BuildInstalledMessage(InstalledUpdateResult result, UpdatePromptDecision decision)
    {
        if (result.Status == InstalledUpdateStatus.PendingReady)
            return $"版本 {result.PendingVersion} 已下载，重启即可更新。";
        if (result.Status == InstalledUpdateStatus.NoUpdate)
            return "已是最新版本。稳定版未追上当前预览版时，不会降级。";
        if (result.Manifest is not { } manifest)
            return result.FailureReason ?? "无法检查更新，请稍后重试。";
        var message = new StringBuilder();
        if (result.Status == InstalledUpdateStatus.ReinstallRequired)
            message.AppendLine("当前安装版本过旧，无法直接更新，请到官网重新安装。").AppendLine();
        if (result.Status == InstalledUpdateStatus.PreviouslyFailed)
            message.AppendLine("该版本曾在本机启动失败并已回滚。仍可下载重试，请谨慎选择。").AppendLine();
        message.AppendLine($"最新版本：{manifest.Version}")
            .AppendLine($"更新包大小：{manifest.Package.Size:N0} 字节")
            .AppendLine($"发布日期：{manifest.ReleaseDate:yyyy-MM-dd}")
            .AppendLine().AppendLine("更新说明：")
            .AppendLine(string.IsNullOrWhiteSpace(manifest.Notes) ? "未提供更新说明。" : manifest.Notes);
        if (decision.CanResumeSkippedVersion)
            message.AppendLine().Append("此版本之前已跳过。下载或稍后再说将取消跳过；再次点跳过则继续跳过。");
        return message.ToString();
    }

    private static string BuildMessage(UpdateService.UpdateCheckResult result, UpdatePromptDecision decision)
    {
        if (result.Status == UpdateCheckStatus.NoUpdate)
            return $"已是最新版本。\n最新版本：{result.LatestVersion}";
        if (result.Status is not (UpdateCheckStatus.UpdateAvailable or UpdateCheckStatus.UpdateRequired))
            return result.FailureReason ?? result.Status switch
            {
                UpdateCheckStatus.NetworkError => "无法连接更新服务，请检查网络后重试。",
                UpdateCheckStatus.InvalidManifest => "更新清单无效，请稍后重试或联系维护者。",
                _ => "无法读取当前程序版本，无法判断是否需要更新。",
            };

        var message = new StringBuilder();
        if (result.Status == UpdateCheckStatus.UpdateRequired)
            message.AppendLine("当前版本过旧，需要更新。此更新不能跳过，请下载安装最新版本。").AppendLine();
        message.AppendLine($"最新版本：{result.LatestVersion}");
        if (result.Size is { } size)
            message.AppendLine($"安装包大小：{size.ToString("N0", CultureInfo.InvariantCulture)} 字节");
        if (result.ReleaseDate is { } date)
            message.AppendLine($"发布日期：{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        message.AppendLine().AppendLine("更新说明：")
            .AppendLine(string.IsNullOrWhiteSpace(result.ReleaseNotes) ? "未提供更新说明。" : result.ReleaseNotes);
        if (decision.CanResumeSkippedVersion)
            message.AppendLine().AppendLine("此版本之前已跳过。选择“下载更新”或“稍后再说”将取消跳过，恢复下次启动提示；选择“跳过此版本”则继续跳过。");
        message.AppendLine().Append("下载将通过浏览器打开，你需要自行运行安装包。");
        return message.ToString();
    }
}
