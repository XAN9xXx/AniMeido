using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace AniMeido.App.Services;

/// <summary>启动与设置页共用：安装模式应用内更新，其余模式交给浏览器。</summary>
internal static class UpdatePromptDialog
{
    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    public static async Task ShowAsync(
        UpdateService.UpdateCheckResult result,
        DesktopSettingsStore settingsStore,
        UpdatePromptTrigger trigger,
        XamlRoot xamlRoot,
        CancellationToken cancellationToken = default)
    {
        // 两个入口共用一把锁，避免同一窗口同时打开两个 ContentDialog。
        await DialogGate.WaitAsync(cancellationToken);
        try
        {
            string? skippedVersion = null;
            if (result.Status == UpdateCheckStatus.UpdateAvailable)
            {
                try
                {
                    skippedVersion = (await settingsStore.LoadAsync(cancellationToken)).SkippedUpdateVersion;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warning(ex, "无法读取跳过版本设置，将照常显示更新提示");
                }
            }

            var decision = UpdatePromptPolicy.Decide(result, skippedVersion, trigger);
            if (decision.LogWarning)
                Log.Warning("更新检查失败：{Status}，{Reason}", result.Status, result.FailureReason);
            if (!decision.ShouldPrompt)
                return;

            var prompt = UpdatePrompt.From(result, decision);
            var dialog = CreateDialog(prompt, xamlRoot, new ScrollViewer
            {
                MaxHeight = 400,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = new TextBlock { Text = prompt.Message, TextWrapping = TextWrapping.Wrap },
            });

            cancellationToken.ThrowIfCancellationRequested();
            using var closing = cancellationToken.Register(() =>
                dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
            var choice = await dialog.ShowAsync();
            cancellationToken.ThrowIfCancellationRequested();
            await SaveChoiceAsync(settingsStore, result.LatestVersion, decision, choice);

            if (choice == ContentDialogResult.Primary && prompt.Primary == UpdatePromptAction.DownloadInBrowser
                && Uri.TryCreate(result.DownloadUrl, UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps)
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(uri))
                    Log.Warning("无法在浏览器中打开更新下载链接");
            }
        }
        finally
        {
            DialogGate.Release();
        }
    }

    public static async Task ShowAsync(
        InstalledUpdateResult result,
        InstalledUpdateService service,
        DesktopSettingsStore settingsStore,
        UpdatePromptTrigger trigger,
        XamlRoot xamlRoot,
        CancellationToken cancellationToken = default)
    {
        await DialogGate.WaitAsync(cancellationToken);
        try
        {
            var settings = await settingsStore.LoadAsync(cancellationToken);
            var decision = UpdatePromptPolicy.Decide(result, settings.SkippedUpdateVersion, trigger);
            if (trigger == UpdatePromptTrigger.Manual && decision.LogWarning)
                Log.Error(result.Failure, "安装更新检查失败：{Status}，{Reason}", result.Status, result.FailureReason);
            if (!decision.ShouldPrompt)
                return;

            var prompt = UpdatePrompt.From(result, decision);
            var session = new InstalledSession(result, service, settingsStore, decision);
            var dialog = new InstalledUpdateDialog(prompt, xamlRoot, session);
            var (choice, restartRequested) = await dialog.ShowAsync(cancellationToken);
            if (restartRequested)
                return;
            await SaveChoiceAsync(settingsStore, result.LatestVersion, decision, choice);

            if (choice == ContentDialogResult.Primary && prompt.Primary == UpdatePromptAction.Reinstall)
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("https://animeido.com")))
                    Log.Warning("无法在浏览器中打开官网");
            }
        }
        finally
        {
            DialogGate.Release();
        }
    }

    private sealed class InstalledSession(
        InstalledUpdateResult result, InstalledUpdateService service,
        DesktopSettingsStore settings, UpdatePromptDecision decision) : IInstalledUpdateSession
    {
        public string? LatestVersion => result.LatestVersion;
        public string? InstallRoot => service.InstallRoot;
        public long PackageSize => result.Manifest!.Package.Size;

        public Task ResumeSkippedAsync()
            => UpdatePromptDialog.ResumeSkippedAsync(settings, LatestVersion, decision);

        public Task PrepareAsync(IProgress<long> progress, CancellationToken token)
            => service.PrepareAsync(result.Manifest!, progress, token);

        public async Task RestartAsync(Action requested)
        {
            if (Application.Current is not App app)
                throw new InvalidOperationException("应用退出入口不可用。");
            await service.RestartAsync(() =>
            {
                requested();
                app.RequestExit();
            });
        }
    }

    internal static ContentDialog CreateDialog(UpdatePrompt prompt, XamlRoot root, ScrollViewer content)
        => new()
        {
            Title = prompt.Title,
            Content = content,
            PrimaryButtonText = prompt.PrimaryText,
            SecondaryButtonText = prompt.SecondaryText,
            CloseButtonText = prompt.CloseText,
            DefaultButton = prompt.PreferPrimary ? ContentDialogButton.Primary : ContentDialogButton.Close,
            XamlRoot = root,
        };

    private static Task SaveChoiceAsync(
        DesktopSettingsStore store, string? version, UpdatePromptDecision decision, ContentDialogResult choice)
        => choice == ContentDialogResult.Secondary && decision.AllowSkip
            ? store.UpdateAsync(settings => settings with { SkippedUpdateVersion = version })
            : ResumeSkippedAsync(store, version, decision);

    // 手动查看后恢复启动提示。保存时复核，不能清掉其他入口刚写入的不同版本。
    private static Task ResumeSkippedAsync(DesktopSettingsStore store, string? version, UpdatePromptDecision decision)
        => decision.CanResumeSkippedVersion
            ? store.UpdateAsync(settings => UpdatePromptPolicy.IsSameVersion(settings.SkippedUpdateVersion, version)
                ? settings with { SkippedUpdateVersion = null } : settings)
            : Task.CompletedTask;

    public static async Task ShowMessageAsync(XamlRoot xamlRoot, string title, string message)
    {
        await DialogGate.WaitAsync();
        try
        {
            await new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "确定",
                XamlRoot = xamlRoot,
            }.ShowAsync();
        }
        finally
        {
            DialogGate.Release();
        }
    }

    public static async Task<bool> ConfirmAsync(XamlRoot xamlRoot, string title, string message, string confirmText)
    {
        await DialogGate.WaitAsync();
        try
        {
            return await new ContentDialog
            {
                Title = title,
                Content = message,
                PrimaryButtonText = confirmText,
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = xamlRoot,
            }.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            DialogGate.Release();
        }
    }
}
