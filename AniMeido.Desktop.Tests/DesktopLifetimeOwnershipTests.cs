using AniMeido.Tests;
using System.Xml.Linq;
using AniMeido.App.Services;
using AniMeido.Contracts;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using AniMeido.App.Views;
using AniMeido.PluginProtocol;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Trait("Category", "Mechanism")]
public sealed class DesktopLifetimeOwnershipTests
{
    [Fact]
    public void TheAppDoesNotExposeItsWindowOrRootContainerAsGlobalState()
    {
        var properties = typeof(AniMeido.App.App).GetProperties(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.DoesNotContain(properties, property =>
            typeof(IServiceProvider).IsAssignableFrom(property.PropertyType) ||
            typeof(Microsoft.UI.Xaml.Window).IsAssignableFrom(property.PropertyType));
    }

    [Theory]
    [InlineData("AniMeido.Desktop/AniMeido.Desktop.csproj", "../AniMeido.App/**/*.cs")]
    [InlineData("Plugins/AniMeido.Plugin.Base.Desktop/AniMeido.Plugin.Base.Desktop.csproj", "../AniMeido.Plugin.Base/**/*.cs")]
    public void DesktopCompileSetsSeparateOwnedUiFromReusableServices(string project, string legacyWildcard)
    {
        var document = XDocument.Load(Path.Combine(TestBuild.RepositoryRoot, project));
        Assert.DoesNotContain(document.Descendants("Compile"), element => (string?)element.Attribute("Include") == legacyWildcard);
        Assert.DoesNotContain(document.Descendants("Page"), element => ((string?)element.Attribute("Include"))?.Contains("../", StringComparison.Ordinal) == true);
    }
}

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopUiLifetimeTests
{
    [Fact]
    public Task ShutdownWaitsForAnAcceptedQueuedSaveBeforeStoppingTheDatabaseAndPlugin()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Mine(new Source());
            var tracking = new TrackingService(fixture.Factory);
            await tracking.SetStatusAsync(1, AniMeido.Contracts.Models.AnimeTrackingStatus.Watching);
            await AttachAsync(root, page); await page.PendingActivation;
            var plugin = new DisposalProbe();
            Task stopping;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                _ = page.ChangeEntriesAsync(page.ViewModel.Entries.ToArray(), AniMeido.Contracts.Models.AnimeTrackingStatus.Completed);
                _ = page.ChangeEntriesAsync(page.ViewModel.Entries.ToArray(), AniMeido.Contracts.Models.AnimeTrackingStatus.Following);
                await DetachAsync(root, page);
                stopping = PluginStartup.StopAfterDataDrainAsync([plugin], fixture.Factory);
                Assert.False(stopping.IsCompleted); Assert.False(plugin.Disposed);
            }
            await stopping;
            Assert.True(plugin.Disposed);
            await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fixture.DatabasePath};Pooling=False");
            await connection.OpenAsync();
            using var command = connection.CreateCommand(); command.CommandText = "SELECT Status FROM tracking WHERE AnimeId=1";
            Assert.Equal((long)AniMeido.Contracts.Models.AnimeTrackingStatus.Following, await command.ExecuteScalarAsync());
        });

    [Fact]
    public Task WorkAddedWhileDrainingIsAlsoAwaited()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            // 首批在当前 UI 线程直接完成，让排空循环继续接纳下一批，不靠毫秒延迟猜进度。
            var first = new TaskCompletionSource();
            var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            DesktopUiWork.Track(first.Task);
            var draining = DesktopUiWork.DrainAsync();
            try
            {
                Assert.False(draining.IsCompleted);
                DesktopUiWork.Track(second.Task);
                first.SetResult();
                await Task.Yield();
                Assert.False(draining.IsCompleted);

                var failure = new IOException("第二批保存失败");
                second.SetException(failure);
                var error = await Assert.ThrowsAsync<AggregateException>(() => draining);
                Assert.Same(failure, Assert.Single(error.InnerExceptions));
            }
            finally
            {
                first.TrySetResult();
                second.TrySetResult();
                await draining.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            }
        });

    [Fact]
    public Task DesktopCompositionKeepsRequiredPagesAndOptionalPlayerBoundary()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            var services = new ServiceCollection();
            var (items, plugins) = await PluginStartup.LoadPluginsAsync(services);
            Assert.Single(plugins); Assert.True(plugins[0].IsRequired);
            Assert.Equal(11, items.Count);
            Assert.Single(items, item => item.PageType == typeof(SeasonGuidePage) && !item.IsSettingsPage);
            Assert.All(items, item => Assert.Equal(typeof(TodayPage).Assembly, item.PageType!.Assembly));
            Assert.Equal(3, items.Count(item => item.IsSettingsPage));
            Assert.Single(items, item => item.PageType == typeof(FeedbackSettingsPage) && item.IsSettingsPage);
            Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(ArchiveService));
            Assert.DoesNotContain(services, descriptor => descriptor.ServiceType.FullName?.Contains("Plugin.Player", StringComparison.Ordinal) == true);
        });

    [Fact]
    public Task ScreenshotDisposalWaitsForItsUiQueueWithoutChangingData()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            fixture.Archives(new Source());
            var action = fixture.ScreenshotShortcut!;
            await Task.Run(() => action.DisposeAsync().AsTask());
            Assert.False(action.IsEnabled);
            await action.DisposeAsync();
            Assert.Empty(await new ArchiveService(fixture.Factory).GetScreenshotsAsync());
        });

    [Fact]
    public Task HostedSettingsOpenIsExclusiveAndOldFeedbackStaysDetached()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var contributions = new PluginContributionRegistry { SettingsInvoker = (_, _) => { calls++; return pending.Task; } };
            var page = new HostedPluginSettingsPage(contributions, new("fixture", "合成插件", "settings", "插件设置", ""));
            try
            {
                await AttachAsync(root, page);
                var open = (Button)page.FindName("OpenButton");
                Invoke(open);
                var accepted = page.PendingOperation;
                Assert.False(open.IsEnabled);
                // 模拟第二次点击已经进入队列。即使绕过按钮禁用，页面也不能再开一个请求。
                open.IsEnabled = true;
                Invoke(open);
                Assert.Equal(1, calls);
                Assert.Same(accepted, page.PendingOperation);
                open.IsEnabled = false;

                await DetachAsync(root, page);
                await AttachAsync(root, page);
                var draining = DesktopUiWork.DrainAsync();
                Assert.False(draining.IsCompleted);
                pending.SetResult();
                await draining;
                Assert.True(accepted.IsCompletedSuccessfully);
                var status = (InfoBar)page.FindName("StatusBar");
                Assert.False(status.IsOpen);
                Assert.True(open.IsEnabled);

                Invoke(open);
                await page.PendingOperation;
                Assert.Equal(2, calls);
                Assert.True(status.IsOpen);
                Assert.Equal(InfoBarSeverity.Success, status.Severity);
            }
            finally { pending.TrySetResult(); await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task HostedSettingsFailureRestoresTheOpenAction()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var contributions = new PluginContributionRegistry { SettingsInvoker = (_, _) => Task.FromException(new IOException("合成通信错误")) };
            var page = new HostedPluginSettingsPage(contributions, new("fixture", "合成插件", "settings", "插件设置", ""));
            try
            {
                await AttachAsync(root, page); Invoke((Button)page.FindName("OpenButton")); await page.PendingOperation;
                Assert.Equal(InfoBarSeverity.Error, ((InfoBar)page.FindName("StatusBar")).Severity);
                Assert.Contains("合成通信错误", ((InfoBar)page.FindName("StatusBar")).Message);
                Assert.True(((Button)page.FindName("OpenButton")).IsEnabled);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    private sealed class DisposalProbe : IPlugin, IAsyncDisposable
    {
        internal bool Disposed { get; private set; }
        public string PluginID => "fixture";
        public string DisplayName => "合成插件";
        public string Version => "1.0.0";
        public bool IsRequired => true;
        public Task InitializeAsync(IServiceCollection services) => Task.CompletedTask;
        public IEnumerable<PluginNavigationItem> GetNavigationItems() => [];
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
