using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.App.Services;

public sealed class StartupDialogCoordinator
{
    private readonly PrivacyService _privacy;
    private readonly DesktopSettingsStore _settings;
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public StartupDialogCoordinator(PrivacyService privacy, DesktopSettingsStore settings)
    {
        _privacy = privacy;
        _settings = settings;
    }

    /// <summary>只在隐私和公告都处理成功后报告完成；失败或取消的尝试允许重试。</summary>
    public async Task ShowStartupDialogsAsync(FrameworkElement root, CancellationToken cancellationToken = default)
    {
        await ShowPrivacyDialogAsync(root, cancellationToken);
        await ShowAnnouncementDialogAsync(root, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _completed.TrySetResult();
    }

    /// <summary>取消只结束本次等待，不改变启动弹窗的共享完成状态。</summary>
    public Task WaitForCompletionAsync(CancellationToken cancellationToken = default)
        => _completed.Task.WaitAsync(cancellationToken);

    public async Task ShowPrivacyDialogAsync(FrameworkElement root, CancellationToken cancellationToken = default)
    {
        if (await _privacy.IsAcceptedAsync(cancellationToken)) return;

        var dialog = new ContentDialog
        {
            Title = "隐私声明",
            Content = "AniMeido 会联网获取番剧资料、图片和更新信息。搜索与资料查询会向相应服务发送关键词、作品编号等必要参数。\n\n"
                + "追番记录和设置默认保存在本机。设备配对时会登记设备名。确认同步后，应用会上传作品编号、标记和评分，以及你设置的看番习惯、评分分界和作品偏好。同步服务能读取这些记录。推断的画像、计划、笔记、浏览历史和截图不参与同步。\n\n"
                + "提交反馈时会发送你预览的内容和所选附件。请只安装和使用你信任的插件。",

            PrimaryButtonText = "同意",
            CloseButtonText = "拒绝",
            XamlRoot = root.XamlRoot
        };

        if (await ShowAsync(dialog, cancellationToken) == ContentDialogResult.Primary)
            await _privacy.AcceptAsync(CancellationToken.None);
        else
            (Application.Current as App)?.RequestExit();
    }

    public async Task ShowAnnouncementDialogAsync(FrameworkElement root, CancellationToken cancellationToken = default)
    {
        if ((await _settings.LoadAsync(cancellationToken)).AnnouncementShown == true)
            return;

        var dialog = new ContentDialog
        {
            Title = "开发公告",
            Content = "有新想法或遇到问题，可以在「设置 → 问题与建议」里告诉我们。\n\n"
                    + "官方网站：animeido.com",
            PrimaryButtonText = "知道了",
            XamlRoot = root.XamlRoot
        };

        await ShowAsync(dialog, cancellationToken);
        await _settings.UpdateAsync(value => value with { AnnouncementShown = true }, CancellationToken.None);
    }

    private static async Task<ContentDialogResult> ShowAsync(
        ContentDialog dialog,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var closing = cancellationToken.Register(() =>
            dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
        var result = await dialog.ShowAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
}
