using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace AniMeido.App.Services;

// 弹窗只控制这一次交互；已验签的清单、安装服务和应用退出入口留在外壳。
internal interface IInstalledUpdateSession
{
    string? LatestVersion { get; }
    string? InstallRoot { get; }
    long PackageSize { get; }
    Task ResumeSkippedAsync();
    Task PrepareAsync(IProgress<long> progress, CancellationToken token);
    Task RestartAsync(Action requested);
}

internal sealed class InstalledUpdateDialog
{
    private readonly IInstalledUpdateSession _session;
    private readonly ContentDialog _dialog;
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
    private readonly TextBlock _bytes = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private UpdatePromptAction _action;
    private CancellationTokenSource? _download;
    private bool _busy;
    private bool _restartRequested;

    internal InstalledUpdateDialog(UpdatePrompt prompt, XamlRoot root, IInstalledUpdateSession session)
    {
        _session = session;
        _action = prompt.Primary;
        _message.Text = prompt.Message;
        var content = new StackPanel { Spacing = 12, Children = { _message, _progress, _bytes } };
        _dialog = UpdatePromptDialog.CreateDialog(prompt, root, new ScrollViewer { MaxHeight = 400, Content = content });
    }

    internal async Task<(ContentDialogResult Choice, bool RestartRequested)> ShowAsync(CancellationToken cancellationToken)
    {
        Task? primaryAction = null;
        _dialog.Closing += (_, args) =>
        {
            if (!_busy || cancellationToken.IsCancellationRequested) return;
            args.Cancel = true;
            _download?.Cancel();
        };
        _dialog.PrimaryButtonClick += (_, args) =>
        {
            if (_action is not (UpdatePromptAction.Prepare or UpdatePromptAction.Restart)) return;
            args.Cancel = true;
            // 不用长时间的按钮 deferral，避免 WinUI 在下载期间禁用“取消”。
            if (!_busy) primaryAction = HandlePrimaryAsync(cancellationToken);
        };

        cancellationToken.ThrowIfCancellationRequested();
        using var closing = cancellationToken.Register(() => _dialog.DispatcherQueue.TryEnqueue(() =>
        {
            _download?.Cancel();
            _dialog.Hide();
        }));
        var choice = await _dialog.ShowAsync();
        if (primaryAction is not null) await primaryAction;
        cancellationToken.ThrowIfCancellationRequested();
        return (choice, _restartRequested);
    }

    private async Task HandlePrimaryAsync(CancellationToken cancellationToken)
    {
        _busy = true;
        _dialog.IsPrimaryButtonEnabled = false;
        try
        {
            if (_action == UpdatePromptAction.Restart)
            {
                await _session.RestartAsync(() =>
                {
                    _restartRequested = true;
                    _dialog.Hide();
                });
                return;
            }
            _download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await PrepareAsync(_download.Token);
        }
        catch (OperationCanceledException)
        {
            _message.Text = "下载已取消，未完成的包已保留。可以重试续传或关闭。";
            _dialog.PrimaryButtonText = "重试";
            _dialog.CloseButtonText = "关闭";
        }
#pragma warning disable CA1031 // 模态对话框事件必须显示失败并允许重试，不让异步异常逃逸。
        catch (Exception ex)
        {
            Log.Error(ex, "应用更新操作失败");
            _message.Text = $"更新失败：{ex.Message}\n安装路径：{_session.InstallRoot}\n可以重试或关闭，当前版本未切换。";
            _dialog.PrimaryButtonText = _action == UpdatePromptAction.Restart ? "重试立即重启" : "重试";
            _dialog.CloseButtonText = "关闭";
        }
#pragma warning restore CA1031
        finally
        {
            _busy = false;
            _download?.Dispose();
            _download = null;
            _dialog.IsPrimaryButtonEnabled = true;
        }
    }

    private async Task PrepareAsync(CancellationToken cancellationToken)
    {
        // 下载前取消跳过；立即重启时不会在释放 DI 后再访问设置存储。
        await _session.ResumeSkippedAsync();
        _dialog.Title = "正在准备更新";
        _dialog.PrimaryButtonText = "";
        _dialog.SecondaryButtonText = "";
        _dialog.CloseButtonText = "取消";
        _message.Text = "下载中；取消后保留未完成的包供下次续传。下载完成后将校验并解压。";
        _progress.Visibility = _bytes.Visibility = Visibility.Visible;
        var total = _session.PackageSize;
        _progress.Value = 0;
        _bytes.Text = $"0 / {total:N0} 字节";
        var progress = new Progress<long>(bytes =>
        {
            if (!_busy) return;
            _progress.Value = (double)bytes / total * 100;
            _bytes.Text = $"{bytes:N0} / {total:N0} 字节";
            if (bytes == total)
                _message.Text = "正在校验并解压更新；收尾阶段不可取消。";
        });
        await _session.PrepareAsync(progress, cancellationToken);

        _action = UpdatePromptAction.Restart;
        _dialog.Title = "更新已就绪";
        _message.Text = $"版本 {_session.LatestVersion} 已下载并准备好，重启即可更新。";
        _dialog.PrimaryButtonText = "立即重启";
        _dialog.CloseButtonText = "下次启动时更新";
        _progress.Visibility = _bytes.Visibility = Visibility.Collapsed;
    }
}
