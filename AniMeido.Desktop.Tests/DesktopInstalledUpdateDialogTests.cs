using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopInstalledUpdateDialogTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false, "重试")]
    [InlineData(true, "重试立即重启")]
    public Task EachActionLocksBeforeTheFirstAwaitAndReportsFailuresWithoutClosing(
        bool restart, string retry)
        => RunAsync(restart ? UpdatePromptAction.Restart : UpdatePromptAction.Prepare, async (dialog, actions, showing, _) =>
        {
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var starts = new List<UpdatePromptAction>();
            Task Begin(UpdatePromptAction action)
            {
                starts.Add(action);
                return pending.Task;
            }
            actions.Resume = () => Begin(UpdatePromptAction.Prepare);
            actions.Restart = _ => Begin(UpdatePromptAction.Restart);

            try
            {
                Click(dialog, "PrimaryButton");
                await WaitForAsync(() => starts.Count > 0);
                Assert.False(dialog.IsPrimaryButtonEnabled);
                Assert.False(showing.IsCompleted);
                Click(dialog, "CloseButton");
                Assert.Equal(restart ? UpdatePromptAction.Restart : UpdatePromptAction.Prepare, Assert.Single(starts));
                Assert.True(dialog.IsLoaded);
            }
            finally { pending.TrySetException(new IOException("模拟准备失败")); }

            await WaitForAsync(() => dialog.IsPrimaryButtonEnabled);
            Assert.Equal(retry, dialog.PrimaryButtonText);
            Assert.Equal("关闭", dialog.CloseButtonText);
            Assert.True(HasText(dialog, "模拟准备失败"));
            Assert.True(HasText(dialog, actions.InstallRoot));
            Click(dialog, "CloseButton");
            Assert.False((await showing.WaitAsync(Budget)).RestartRequested);
        });

    [Fact]
    public Task CloseCancelsOnlyTheDownloadAndRetryCanReachRestart()
        => RunAsync(UpdatePromptAction.Prepare, async (dialog, actions, showing, _) =>
        {
            var attempts = 0;
            var resumed = 0;
            actions.Resume = () => { resumed++; return Task.CompletedTask; };
            var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            IProgress<long>? progress = null;
            actions.Prepare = (report, token) =>
            {
                progress = report;
                return ++attempts == 1 ? Task.Delay(Timeout.Infinite, token) : finish.Task.WaitAsync(token);
            };
            Click(dialog, "PrimaryButton");
            await WaitForAsync(() => attempts == 1);
            Assert.False(dialog.IsPrimaryButtonEnabled);
            Assert.Equal("取消", dialog.CloseButtonText);
            Click(dialog, "CloseButton");
            await WaitForAsync(() => dialog.IsPrimaryButtonEnabled);
            Assert.True(HasText(dialog, "下载已取消"));
            Assert.Equal("重试", dialog.PrimaryButtonText);
            Assert.False(showing.IsCompleted);

            Click(dialog, "PrimaryButton");
            await WaitForAsync(() => attempts == 2);
            var bar = Find<ProgressBar>(dialog, control => control.Visibility == Visibility.Visible);
            progress!.Report(25);
            await WaitForAsync(() => bar.Value == 25);
            progress.Report(actions.PackageSize);
            await WaitForAsync(() => bar.Value == 100 && HasText(dialog, "收尾阶段不可取消"));
            finish.SetResult();
            await WaitForAsync(() => dialog.IsPrimaryButtonEnabled);
            Assert.Equal("立即重启", dialog.PrimaryButtonText);
            Assert.Equal(Visibility.Collapsed, bar.Visibility);
            Assert.True(HasText(dialog, actions.LatestVersion));

            var restarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var requests = 0;
            actions.Restart = async requested =>
            {
                requests++;
                await restarted.Task;
                requested();
            };
            Click(dialog, "PrimaryButton");
            try
            {
                await WaitForAsync(() => requests == 1);
                Assert.False(dialog.IsPrimaryButtonEnabled);
                Assert.False(showing.IsCompleted);
            }
            finally { restarted.TrySetResult(); }
            // 假会话只通知重启已请求，不会退出无头宿主。等命令完成后由测试收起窗口。
            await WaitForAsync(() => dialog.IsPrimaryButtonEnabled);
            dialog.Hide();
            Assert.True((await showing.WaitAsync(Budget)).RestartRequested);
            Assert.Equal(1, requests);
            Assert.Equal(2, attempts);
            Assert.Equal(attempts, resumed);
        });

    [Fact]
    public Task PageCancellationHidesTheDialogButWaitsForTheDownloadToExit()
        => RunAsync(UpdatePromptAction.Prepare, async (dialog, actions, showing, lifetime) =>
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            actions.Prepare = async (_, token) =>
            {
                started.SetResult(token);
                await release.Task;
                token.ThrowIfCancellationRequested();
            };
            Click(dialog, "PrimaryButton");
            try
            {
                var download = await started.Task.WaitAsync(Budget);
                lifetime.Cancel();
                await WaitForAsync(() => !dialog.IsLoaded);
                Assert.True(download.IsCancellationRequested);
                Assert.False(showing.IsCompleted);
            }
            finally { release.TrySetResult(); }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => showing.WaitAsync(Budget));
        });

    private static void Click(ContentDialog dialog, string name)
        => Invoke(Find<Button>(dialog, button => button.Name == name));

    private static bool HasText(ContentDialog dialog, string text)
        => Descendants(dialog).OfType<TextBlock>().Any(block => block.Text?.Contains(text, StringComparison.Ordinal) == true);

    private static Task RunAsync(UpdatePromptAction action,
        Func<ContentDialog, OfflineSession, Task<(ContentDialogResult Choice, bool RestartRequested)>,
            CancellationTokenSource, Task> exercise)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var actions = new OfflineSession();
            var prompt = new UpdatePrompt("测试更新", "可用更新", action, AllowSkip: false);
            var view = new InstalledUpdateDialog(prompt, root.XamlRoot!, actions);
            var showing = view.ShowAsync(lifetime.Token);
            try { await exercise(await WaitForDialogAsync(root), actions, showing, lifetime); }
            finally
            {
                lifetime.Cancel();
                OpenDialog(root)?.Hide();
                try { await showing.WaitAsync(Budget); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            }
        });

    private sealed class OfflineSession : IInstalledUpdateSession
    {
        public string LatestVersion => "2.3.0";
        public string InstallRoot => "测试安装目录";
        public long PackageSize => 100;
        internal Func<Task> Resume { get; set; } = () => Task.CompletedTask;
        internal Func<IProgress<long>, CancellationToken, Task> Prepare { get; set; } =
            (_, _) => throw new Xunit.Sdk.XunitException("不应准备更新。");
        internal Func<Action, Task> Restart { get; set; } =
            _ => throw new Xunit.Sdk.XunitException("不应请求重启。");

        public Task ResumeSkippedAsync() => Resume();
        public Task PrepareAsync(IProgress<long> progress, CancellationToken token) => Prepare(progress, token);
        public Task RestartAsync(Action requested) => Restart(requested);
    }
}
