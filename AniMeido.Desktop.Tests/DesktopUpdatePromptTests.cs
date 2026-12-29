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
                // 已经在排队的检查也应读到本次选择，而不是提前拿到旧的跳过设置。
                var queued = ShowAsync(root, store, !installed, UpdatePromptTrigger.Startup, lifetime.Token);
                Assert.False(queued.IsCompleted);
                Invoke(Find<Button>(dialog, "SecondaryButton"));
                await prompt;
                await queued.WaitAsync(Budget);
                Assert.Null(OpenDialog(root));
                Assert.Equal(Latest, (await store.LoadAsync()).SkippedUpdateVersion);

                await ShowAsync(root, store, installed, UpdatePromptTrigger.Startup, lifetime.Token);
                Assert.Null(OpenDialog(root));

                var review = ShowAsync(root, store, installed, UpdatePromptTrigger.Manual, lifetime.Token);
                dialog = await WaitForDialogAsync(root);
                Invoke(Find<Button>(dialog, "CloseButton"));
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

            var check = new AppUpdateCheckResult.Installed(failure, "stable");
            // 自动检查的警告已经由启动任务记录，弹窗入口不能再次记录。
            await UpdatePromptDialog.ShowAsync(check, service, store, UpdatePromptTrigger.Startup,
                root.XamlRoot!, lifetime.Token);
            Assert.Empty(logs.Events);
            Assert.Null(OpenDialog(root));

            var review = UpdatePromptDialog.ShowAsync(check, service, store, UpdatePromptTrigger.Manual,
                root.XamlRoot!, lifetime.Token);
            try
            {
                var dialog = await WaitForDialogAsync(root);
                var text = Descendants(dialog).OfType<TextBlock>().Select(block => block.Text).ToArray();
                Assert.Contains(failure.FailureReason, text);
                Assert.DoesNotContain(text, value => value?.Contains(error.Message, StringComparison.Ordinal) == true);
                Assert.Equal(string.Empty, dialog.PrimaryButtonText);
                Invoke(Find<Button>(dialog, "CloseButton"));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task QueuedInstalledResultCannotOfferTheOldChannelAfterAnotherDialogCloses(bool manual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            using var lifetime = new CancellationTokenSource(Budget);
            var first = ShowAsync(root, store, false, UpdatePromptTrigger.Manual, lifetime.Token);
            Task? queued = null;
            try
            {
                var active = await WaitForDialogAsync(root);
                queued = ShowAsync(root, store, true,
                    manual ? UpdatePromptTrigger.Manual : UpdatePromptTrigger.Startup, lifetime.Token);
                Assert.False(queued.IsCompleted);
                await store.UpdateAsync(settings => settings with { UpdateChannel = "preview", SkippedUpdateVersion = "9.0.0" });
                active.Hide();
                await first.WaitAsync(Budget);

                await WaitForAsync(() => queued.IsCompleted || OpenDialog(root) is { IsLoaded: true });
                Assert.Null(OpenDialog(root));
                await queued.WaitAsync(Budget);
                Assert.Equal("9.0.0", (await store.LoadAsync()).SkippedUpdateVersion);
            }
            finally
            {
                lifetime.Cancel();
                OpenDialog(root)?.Hide();
                try { await Task.WhenAll(first, queued ?? Task.CompletedTask).WaitAsync(Budget); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task CancelledWaiterCannotDismissTheActiveUpdateOrBlockTheOtherMode(bool installed)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            using var visit = new CancellationTokenSource();
            using var lifetime = new CancellationTokenSource(Budget);
            var first = ShowAsync(root, store, installed, UpdatePromptTrigger.Startup, lifetime.Token);
            Task? next = null;
            try
            {
                var active = await WaitForDialogAsync(root);
                var queued = ShowAsync(root, store, !installed, UpdatePromptTrigger.Manual, visit.Token);
                Assert.False(queued.IsCompleted);
                visit.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(Budget));

                next = ShowAsync(root, store, !installed, UpdatePromptTrigger.Manual, lifetime.Token);
                Assert.False(next.IsCompleted);
                Assert.Same(active, OpenDialog(root));
                active.Hide();
                await first.WaitAsync(Budget);

                var dialog = await WaitForDialogAsync(root);
                Assert.NotSame(active, dialog);
                Assert.Equal(installed ? "下载更新" : "下载并更新", dialog.PrimaryButtonText);
                Assert.Equal(ContentDialogButton.Primary, dialog.DefaultButton);
                Invoke(Find<Button>(dialog, "SecondaryButton"));
                await next.WaitAsync(Budget);
                Assert.Equal(Latest, (await store.LoadAsync()).SkippedUpdateVersion);
            }
            finally
            {
                visit.Cancel();
                lifetime.Cancel();
                OpenDialog(root)?.Hide();
                try { await Task.WhenAll(first, next ?? Task.CompletedTask).WaitAsync(Budget); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            }
        });

    // 只验证用户的弹窗选择和设置回写，不下载、启动或安装更新。
    private static Task ShowAsync(Grid root, DesktopSettingsStore store, bool installed,
        UpdatePromptTrigger trigger, CancellationToken cancellationToken)
    {
        AppUpdateCheckResult check = installed
            ? new AppUpdateCheckResult.Installed(
                new InstalledUpdateResult(InstalledUpdateStatus.UpdateAvailable, PendingVersion: Latest), "stable")
            : new AppUpdateCheckResult.Legacy(new(UpdateCheckStatus.UpdateAvailable, Latest, null, "更新说明"));
        return UpdatePromptDialog.ShowAsync(check,
            new InstalledUpdateService(new OfflineUpdates(), new InstalledAppContext(null)),
            store, trigger, root.XamlRoot!, cancellationToken);
    }
}
