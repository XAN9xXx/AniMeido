using AniMeido.App.Services;
using AniMeido.Tests;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog.Events;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopUpdatePromptTests
{
    private const string Latest = "2.3.0";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SkippingSuppressesTheNextStartupButManualReviewCanResume(bool installed)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            using var lifetime = new CancellationTokenSource(Budget);
            try
            {
                var prompt = ShowAsync(root, store, installed, UpdatePromptTrigger.Startup, lifetime.Token);
                var dialog = await WaitForDialogAsync(root);
                Assert.Equal("跳过此版本", dialog.SecondaryButtonText);
                Assert.Equal(installed ? "下载并更新" : "下载更新", dialog.PrimaryButtonText);
                Invoke(Find<Button>(dialog, button => button.Name == "SecondaryButton"));
                await prompt;
                Assert.Equal(Latest, (await store.LoadAsync()).SkippedUpdateVersion);

                await ShowAsync(root, store, installed, UpdatePromptTrigger.Startup, lifetime.Token);
                Assert.Null(OpenDialog(root));

                var review = ShowAsync(root, store, installed, UpdatePromptTrigger.Manual, lifetime.Token);
                dialog = await WaitForDialogAsync(root);
                Invoke(Find<Button>(dialog, button => button.Name == "CloseButton"));
                await review;
                Assert.Null((await store.LoadAsync()).SkippedUpdateVersion);
            }
            finally
            {
                lifetime.Cancel();
                OpenDialog(root)?.Hide();
            }
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task DismissingManualReviewPreservesAnUnrelatedVersionAndCancellationPreservesTheOriginal(
        bool installed, bool cancel)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { SkippedUpdateVersion = "2.3.0.0" });
            using var visit = new CancellationTokenSource(Budget);
            var review = ShowAsync(root, store, installed, UpdatePromptTrigger.Manual, visit.Token);
            try
            {
                var dialog = await WaitForDialogAsync(root);
                if (cancel)
                {
                    visit.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => review.WaitAsync(Budget));
                    Assert.Equal("2.3.0.0", (await store.LoadAsync()).SkippedUpdateVersion);
                }
                else
                {
                    await store.UpdateAsync(settings => settings with { SkippedUpdateVersion = "2.4.0" });
                    dialog.Hide();
                    await review;
                    Assert.Equal("2.4.0", (await store.LoadAsync()).SkippedUpdateVersion);
                }
                Assert.Null(OpenDialog(root));
            }
            finally
            {
                visit.Cancel();
                OpenDialog(root)?.Hide();
            }
        });

    [Fact]
    public Task ManualCheckLogsTheOriginalFailureOnceAndShowsOnlyTheUserFacingReason()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            var service = new InstalledUpdateService(new OfflineUpdates(), new InstalledAppContext(null));
            var error = new HttpRequestException("internal diagnostic");
            var failure = new InstalledUpdateResult(InstalledUpdateStatus.NetworkError,
                FailureReason: "无法获取更新清单，请检查网络后重试。", Failure: error);
            using var logs = new CapturedLog();
            using var lifetime = new CancellationTokenSource(Budget);

            // 自动检查的警告已经由启动任务记录，弹窗入口不能再次记录。
            await UpdatePromptDialog.ShowAsync(failure, service, store, UpdatePromptTrigger.Startup,
                root.XamlRoot!, lifetime.Token);
            Assert.Empty(logs.Events);
            Assert.Null(OpenDialog(root));

            var review = UpdatePromptDialog.ShowAsync(failure, service, store, UpdatePromptTrigger.Manual,
                root.XamlRoot!, lifetime.Token);
            try
            {
                var dialog = await WaitForDialogAsync(root);
                var text = Descendants(dialog).OfType<TextBlock>().Select(block => block.Text).ToArray();
                Assert.Contains(failure.FailureReason, text);
                Assert.DoesNotContain(text, value => value?.Contains(error.Message, StringComparison.Ordinal) == true);
                Assert.Equal(string.Empty, dialog.PrimaryButtonText);
                Invoke(Find<Button>(dialog, button => button.Name == "CloseButton"));
                await review;
                var entry = Assert.Single(logs.Events);
                Assert.Equal(LogEventLevel.Error, entry.Level);
                Assert.Same(error, entry.Exception);
            }
            finally
            {
                lifetime.Cancel();
                OpenDialog(root)?.Hide();
            }
        });

    [Fact]
    public Task CancelledWaiterCannotDismissTheActiveDialogOrBlockTheNextConfirmation()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            using var visit = new CancellationTokenSource();
            var notice = UpdatePromptDialog.ShowMessageAsync(root.XamlRoot!, "当前提示", "先处理这条");
            try
            {
                var first = await WaitForDialogAsync(root);
                var queued = ShowAsync(root, store, false, UpdatePromptTrigger.Manual, visit.Token);
                Assert.False(queued.IsCompleted);
                visit.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(Budget));

                var next = UpdatePromptDialog.ConfirmAsync(root.XamlRoot!, "下条提示", "继续吗？", "继续");
                Assert.False(next.IsCompleted);
                Assert.Same(first, OpenDialog(root));
                first.Hide();
                await notice.WaitAsync(Budget);

                var confirmation = await WaitForDialogAsync(root);
                Assert.Equal("下条提示", confirmation.Title);
                Assert.Equal(ContentDialogButton.Close, confirmation.DefaultButton);
                Invoke(Find<Button>(confirmation, button => button.Name == "PrimaryButton"));
                Assert.True(await next.WaitAsync(Budget));
            }
            finally
            {
                visit.Cancel();
                OpenDialog(root)?.Hide();
                await notice.WaitAsync(Budget);
            }
        });

    // 只验证用户的弹窗选择和设置回写，不下载、启动或安装更新。
    private static Task ShowAsync(Grid root, DesktopSettingsStore store, bool installed,
        UpdatePromptTrigger trigger, CancellationToken cancellationToken)
        => installed
            ? UpdatePromptDialog.ShowAsync(
                new InstalledUpdateResult(InstalledUpdateStatus.UpdateAvailable, PendingVersion: Latest),
                new InstalledUpdateService(new OfflineUpdates(), new InstalledAppContext(null)),
                store, trigger, root.XamlRoot!, cancellationToken)
            : UpdatePromptDialog.ShowAsync(
                new UpdateService.UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, Latest, null, "更新说明"),
                store, trigger, root.XamlRoot!, cancellationToken);
}
