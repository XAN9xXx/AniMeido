using AniMeido.App.Services;

namespace AniMeido.Tests;

public sealed class UpdatePromptTests
{
    [Fact]
    public void BrowserDownloadExplainsManualInstallationAndHowToResumeSkippedVersion()
    {
        var result = new UpdateService.UpdateCheckResult(UpdateCheckStatus.UpdateAvailable,
            "2.3.0", "https://example.invalid/setup", " ", Size: 12345, ReleaseDate: new(2026, 10, 4));

        var prompt = UpdatePrompt.From(result, UpdatePromptPolicy.Decide(result, "2.3.0.0", UpdatePromptTrigger.Manual));

        Assert.Equal(UpdatePromptAction.DownloadInBrowser, prompt.Primary);
        Assert.True(prompt.PreferPrimary);
        Assert.Equal("跳过此版本", prompt.SecondaryText);
        Assert.Contains("12,345 字节", prompt.Message);
        Assert.Contains("2026-10-04", prompt.Message);
        Assert.Contains("未提供更新说明", prompt.Message);
        Assert.Contains("取消跳过", prompt.Message);
        Assert.Contains("自行运行安装包", prompt.Message);
    }

    [Fact]
    public void RequiredBrowserUpdateCannotBeSkippedEvenIfPreviouslySkipped()
    {
        var result = new UpdateService.UpdateCheckResult(UpdateCheckStatus.UpdateRequired,
            "2.3.0", "https://example.invalid/setup", "说明");

        var prompt = UpdatePrompt.From(result, UpdatePromptPolicy.Decide(result, "2.3.0", UpdatePromptTrigger.Startup));

        Assert.Equal("下载更新", prompt.PrimaryText);
        Assert.Empty(prompt.SecondaryText);
        Assert.Contains("不能跳过", prompt.Message);
        Assert.DoesNotContain("取消跳过", prompt.Message);
        Assert.DoesNotContain("安装包大小", prompt.Message);
    }

    [Theory]
    [InlineData(UpdateCheckStatus.NetworkError, null, "网络")]
    [InlineData(UpdateCheckStatus.UnknownCurrentVersion, null, "程序版本")]
    [InlineData(UpdateCheckStatus.InvalidManifest, null, "清单无效")]
    [InlineData(UpdateCheckStatus.NetworkError, "离线", "离线")]
    [InlineData(UpdateCheckStatus.NoUpdate, null, "已是最新版本")]
    public void BrowserCheckWithoutDownloadCanOnlyBeDismissed(UpdateCheckStatus status, string? reason, string expected)
    {
        var result = new UpdateService.UpdateCheckResult(status, null, null, null, FailureReason: reason);
        var prompt = UpdatePrompt.From(result, UpdatePromptPolicy.Decide(result, null, UpdatePromptTrigger.Manual));

        Assert.Equal(UpdatePromptAction.None, prompt.Primary);
        Assert.False(prompt.PreferPrimary);
        Assert.Empty(prompt.PrimaryText);
        Assert.Empty(prompt.SecondaryText);
        Assert.Equal("确定", prompt.CloseText);
        Assert.Contains(expected, prompt.Message);
    }

    [Fact]
    public async Task InstalledDownloadAndRetryShareThePackageButNotSkipOrRollbackAdvice()
    {
        using var fixture = new InstalledUpdateServiceTests.Fixture();
        var result = await fixture.Service.CheckAsync("stable");
        var download = ForManualCheck(result, result.LatestVersion);
        var retry = ForManualCheck(result with { Status = InstalledUpdateStatus.PreviouslyFailed }, result.LatestVersion);

        Assert.Equal(UpdatePromptAction.Prepare, download.Primary);
        Assert.Equal("下载并更新", download.PrimaryText);
        Assert.Equal("跳过此版本", download.SecondaryText);
        Assert.Contains("取消跳过", download.Message);
        Assert.Contains("test notes", download.Message);
        Assert.DoesNotContain("回滚", download.Message);
        Assert.Equal(UpdatePromptAction.Prepare, retry.Primary);
        Assert.True(retry.PreferPrimary);
        Assert.Empty(retry.SecondaryText);
        Assert.Contains("回滚", retry.Message);
        Assert.DoesNotContain("取消跳过", retry.Message);
    }

    [Fact]
    public async Task ReinstallationOffersTheSiteButDefaultsToDismiss()
    {
        using var fixture = new InstalledUpdateServiceTests.Fixture(minimum: "2.3.0");
        var prompt = ForManualCheck(await fixture.Service.CheckAsync("stable"));

        Assert.Equal(UpdatePromptAction.Reinstall, prompt.Primary);
        Assert.Equal("打开官网", prompt.PrimaryText);
        Assert.False(prompt.PreferPrimary);
        Assert.Equal("稍后再说", prompt.CloseText);
        Assert.Contains("重新安装", prompt.Message);
    }

    [Fact]
    public void ReadyUpdateOffersRestartNowOrOnNextLaunchWithoutManifest()
    {
        var prompt = ForManualCheck(new(InstalledUpdateStatus.PendingReady, PendingVersion: "2.3.0-preview.1"));

        Assert.Equal(UpdatePromptAction.Restart, prompt.Primary);
        Assert.True(prompt.PreferPrimary);
        Assert.Equal("立即重启", prompt.PrimaryText);
        Assert.Equal("下次启动时更新", prompt.CloseText);
        Assert.Contains("2.3.0-preview.1", prompt.Message);
    }

    [Fact]
    public void InstalledCheckFailureShowsReasonWithoutOfferingActions()
    {
        var prompt = ForManualCheck(new(InstalledUpdateStatus.SignatureInvalid, FailureReason: "签名无效"));

        Assert.Equal("签名无效", prompt.Message);
        Assert.Equal(UpdatePromptAction.None, prompt.Primary);
        Assert.Empty(prompt.SecondaryText);
    }

    private static UpdatePrompt ForManualCheck(InstalledUpdateResult result, string? skipped = null)
        => UpdatePrompt.From(result, UpdatePromptPolicy.Decide(result, skipped, UpdatePromptTrigger.Manual));
}
