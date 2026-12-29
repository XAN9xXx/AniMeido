using AniMeido.App.Services;
using AniMeido.Updates;
using AniMeido.Updates.Install;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog.Events;
using System.ComponentModel;
using System.Text;

namespace AniMeido.Tests;

[Collection(DevDataRootCollection.Name)]
public sealed class InstalledUpdateLoggingTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("signature")]
    [InlineData("cleanup")]
    public async Task CheckReturnsItsFailureWithoutLoggingBeforeTheFinalBoundary(string failure)
    {
        using var fixture = new InstalledUpdateFixture();
        Exception? original = failure switch
        {
            "http" => new HttpRequestException("isolated offline failure"),
            "timeout" => new OperationCanceledException("isolated request timeout"),
            "cleanup" => new IOException("isolated cleanup failure"),
            "signature" => null,
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };
        switch (failure)
        {
            case "http":
            case "timeout":
                fixture.Response = _ => throw original!;
                break;
            case "signature":
                fixture.Signature = Encoding.ASCII.GetBytes("invalid");
                break;
            case "cleanup":
                fixture.SetStartupCleanup(Task.FromException(original!));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(failure));
        }

        using var logs = new CapturedLog();

        var result = await fixture.Service.CheckAsync("stable").WaitAsync(Budget);

        var expected = failure switch
        {
            "signature" => InstalledUpdateStatus.SignatureInvalid,
            "cleanup" => InstalledUpdateStatus.InvalidManifest,
            _ => InstalledUpdateStatus.NetworkError,
        };
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Manifest);
        Assert.Null(result.LatestVersion);
        Assert.False(string.IsNullOrWhiteSpace(result.FailureReason));
        if (failure == "signature")
        {
            Assert.Equal(UpdateErrorKind.InvalidSignature, Assert.IsType<UpdateException>(result.Failure).Kind);
            Assert.DoesNotContain("2.3.0", result.FailureReason!);
            Assert.DoesNotContain("https://", result.FailureReason!);
        }
        else
        {
            Assert.Same(original, result.Failure);
        }
        Assert.Empty(logs.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessfulAndPendingChecksDoNotCarryAFailure(bool pending)
    {
        using var fixture = new InstalledUpdateFixture();
        if (pending)
        {
            fixture.AddVersion("2.3.0");
            fixture.Store.Write(fixture.Store.Read() with { Pending = "2.3.0" });
        }
        using var logs = new CapturedLog();

        var result = await fixture.Service.CheckAsync("stable").WaitAsync(Budget);

        Assert.Equal(pending ? InstalledUpdateStatus.PendingReady : InstalledUpdateStatus.UpdateAvailable,
            result.Status);
        Assert.Equal("2.3.0", result.LatestVersion);
        Assert.Null(result.Failure);
        Assert.Null(result.FailureReason);
        Assert.Empty(logs.Events);
    }

    [Fact]
    public async Task UserCancellationPropagatesWithoutLoggingAFailure()
    {
        using var fixture = new InstalledUpdateFixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Response = _ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        };
        using var logs = new CapturedLog();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Service.CheckAsync("stable", cancellation.Token).WaitAsync(Budget));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Single(fixture.Requests);
        Assert.Empty(logs.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartPropagatesFailureWithoutLoggingBeforeTheCaller(bool throwWin32)
    {
        using var fixture = new InstalledUpdateFixture();
        fixture.AddVersion("2.3.0");
        fixture.Store.Write(fixture.Store.Read() with { Pending = "2.3.0" });
        File.WriteAllText(Path.Combine(fixture.Root, "AniMeido.exe"), "never executed");
        var original = new Win32Exception("isolated launcher failure");
        var service = fixture.CreateService(_ => throwWin32 ? throw original : false);
        var exitRequested = false;
        using var logs = new CapturedLog();

        var error = await Record.ExceptionAsync(() =>
            service.RestartAsync(() => exitRequested = true).WaitAsync(Budget));

        if (throwWin32)
            Assert.Same(original, error);
        else
            Assert.IsType<InstallException>(error);
        Assert.False(exitRequested);
        Assert.Equal("2.3.0", fixture.Store.Read().Pending);
        Assert.Empty(logs.Events);
    }

    [Fact]
    public async Task StartupReportsTheOriginalCheckFailureOnceAsAWarning()
    {
        using var fixture = new InstalledUpdateFixture();
        using var paths = new MockAppDataPaths();
        var original = new HttpRequestException("isolated startup offline failure");
        fixture.Response = _ => throw original;
        using var provider = StartupServices(fixture, new DesktopSettingsStore(paths));
        using var logs = new CapturedLog();

        await UpdateStartupTask.CheckForUpdateSilentlyAsync(
            provider, window: null!, startupNoticesCompleted: Task.CompletedTask).WaitAsync(Budget);

        var entry = Assert.Single(logs.Events);
        Assert.Equal(LogEventLevel.Warning, entry.Level);
        Assert.Same(original, entry.Exception);
        Assert.Null(provider.GetRequiredService<AppUpdateCheckService>().LatestVersionFor("stable"));
    }

    [Fact]
    public async Task StartupDropsFailedCheckFromAnObsoleteChannelWithoutChangingTheVersion()
    {
        using var fixture = new InstalledUpdateFixture();
        using var paths = new MockAppDataPaths();
        var settings = new DesktopSettingsStore(paths);
        using var provider = StartupServices(fixture, settings);
        using var logs = new CapturedLog();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        fixture.Response = _ =>
        {
            entered.TrySetResult();
            if (!resume.Wait(Budget)) throw new TimeoutException();
            throw new HttpRequestException("obsolete channel");
        };

        var updates = provider.GetRequiredService<AppUpdateCheckService>();
        updates.Accept(new AppUpdateCheckResult.Installed(
            new(InstalledUpdateStatus.PendingReady, PendingVersion: "2.1.0"), "stable"));
        var check = UpdateStartupTask.CheckForUpdateSilentlyAsync(provider, null!, Task.CompletedTask);
        try
        {
            await entered.Task.WaitAsync(Budget);
            await settings.UpdateAsync(current => current with { UpdateChannel = "preview" });
            resume.Set();
            await check.WaitAsync(Budget);

            Assert.EndsWith("/stable/release.json", Assert.Single(fixture.Requests).Uri);
            Assert.Equal("2.1.0", updates.LatestVersionFor("stable"));
            Assert.Empty(logs.Events);
        }
        finally
        {
            resume.Set();
            await check.WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task StartupPublishesASkippedVersionWithoutWaitingForOtherDialogs()
    {
        using var fixture = new InstalledUpdateFixture(channel: "preview");
        using var paths = new MockAppDataPaths();
        var settings = new DesktopSettingsStore(paths);
        await settings.SaveAsync(new() { UpdateChannel = "preview", SkippedUpdateVersion = "2.3.0" });
        using var provider = StartupServices(fixture, settings);
        using var logs = new CapturedLog();
        var notices = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = provider.GetRequiredService<AppUpdateCheckService>();
        try
        {
            await UpdateStartupTask.CheckForUpdateSilentlyAsync(provider, null!, notices.Task).WaitAsync(Budget);

            Assert.Equal("2.3.0", updates.LatestVersionFor("preview"));
            Assert.All(fixture.Requests, request => Assert.Contains("/preview/", request.Uri));
            Assert.Empty(logs.Events);
        }
        finally
        {
            notices.TrySetResult();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StartupRechecksTheChannelAfterOtherNoticesBeforeOpeningTheUpdateDialog(bool switchChannel)
        => Desktop.Tests.UnoHeadlessTestHost.RunAsync(async _ =>
        {
            using var fixture = new InstalledUpdateFixture();
            using var paths = new MockAppDataPaths();
            var settings = new DesktopSettingsStore(paths);
            using var provider = StartupServices(fixture, settings);
            var updates = provider.GetRequiredService<AppUpdateCheckService>();
            using var logs = new CapturedLog();
            var notices = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var lifetime = new CancellationTokenSource();
            using var timeout = new CancellationTokenSource(Budget);
            var content = new Grid();
            var window = new Window { Content = content };
            window.Activate();
            ContentDialog? Prompt() => VisualTreeHelper.GetOpenPopupsForXamlRoot(content.XamlRoot)
                .Where(popup => popup.IsOpen).Select(popup => popup.Child).OfType<ContentDialog>().SingleOrDefault();

            var check = UpdateStartupTask.CheckForUpdateSilentlyAsync(provider, window, notices.Task, lifetime.Token);
            try
            {
                // 版本已发布，说明请求和第一次通道复核都已结束，此时才切换通道。
                while (updates.LatestVersionFor("stable") is null && !check.IsCompleted) await Task.Delay(10, timeout.Token);
                Assert.Equal("2.3.0", updates.LatestVersionFor("stable"));
                Assert.False(check.IsCompleted);
                Assert.Null(Prompt());
                if (switchChannel)
                    await settings.UpdateAsync(current => current with { UpdateChannel = "preview" });
                notices.SetResult();

                while (!check.IsCompleted && Prompt() is not { IsLoaded: true }) await Task.Delay(10, timeout.Token);
                if (switchChannel)
                    Assert.Null(Prompt());
                else
                {
                    var dialog = Assert.IsType<ContentDialog>(Prompt());
                    Assert.Equal("下载并更新", dialog.PrimaryButtonText);
                    dialog.Hide();
                }
                await check.WaitAsync(Budget);
                Assert.Empty(logs.Events);
            }
            finally
            {
                lifetime.Cancel();
                try { await check.WaitAsync(Budget); }
                finally { window.Close(); }
            }
        });

    private static ServiceProvider StartupServices(InstalledUpdateFixture fixture, DesktopSettingsStore settings)
        => new ServiceCollection()
            .AddSingleton(fixture.Context)
            .AddSingleton(fixture.Service)
            .AddSingleton(settings)
            .AddSingleton(new UpdateService(fixture.ClientFactory, "https://example.invalid/version.json"))
            .AddSingleton<AppUpdateCheckService>()
            .BuildServiceProvider();
}
