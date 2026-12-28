using AniMeido.App.Services;
using AniMeido.Contracts;
using AniMeido.Updates.Install;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace AniMeido.App
{

    public partial class App : Application
    {
        private MainWindow? _window;
        private bool _isUiErrorDialogShown;
        private readonly DesktopLifetime _lifetime = new();
        private TrayPreference? _trayPreference;
        private ServiceProvider? _serviceProvider;
        private AppWindowActivationService? _activationService;
        private readonly InstalledAppContext _installedApp;
        private Task _themeStartup = Task.CompletedTask;
        private Task _trayStartup = Task.CompletedTask;
        private Task _dataStartup = Task.CompletedTask;
        private Task _startupNotices = Task.CompletedTask;
        private Task _updateStartup = Task.CompletedTask;

        public App()
        {
            try
            {
                StartupLogger.Initialize();
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // 数据路径无效时不能初始化日志，更不能回退后打开日常数据。
                GlobalExceptionHandler.NativeMethods.MessageBox(
                    IntPtr.Zero, ex.Message, "AniMeido 无法启动", 0x00000010);
                Environment.Exit(1);
            }
            _installedApp = new InstalledAppContext();
            var identityResult = AppDataRoots.IsIsolated ? 0 : _installedApp.SetNotificationIdentity();
            if (identityResult < 0)
            {
                Log.Warning("设置 AniMeido.Desktop AppUserModelID 失败：{HResult}", identityResult);
            }
            GlobalExceptionHandler.Register();
            UnhandledException += OnAppUnhandledException;
            InitializeComponent();
        }

        public static IServiceProvider? Services { get; private set; }
        public static Window? MainWindow { get; private set; }
        public static IReadOnlyList<IPlugin>? Plugins { get; private set; }
        public static string? LatestVersion { get; internal set; }

        protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            try
            {
                await InitializeApplicationAsync();
            }
#pragma warning disable CA1031 // 启动失败无法继续，显示独立于 WinUI 的错误对话框。
            catch (Exception ex)
            {
                GlobalExceptionHandler.ShowFatalError(
                    ex is InstallException ? ex.Message : "AniMeido 启动失败，请查看错误日志。", IntPtr.Zero, ex);
                Exit();
            }
#pragma warning restore CA1031
        }

        private async Task InitializeApplicationAsync()
        {
            if (!_installedApp.CanStartWithPendingRestore(
                new AniMeido.App.Services.AppDataPaths().DatabasePath, ConfirmCancelPendingRestore))
            {
                Exit();
                return;
            }
            ShowRestoreNoticeBeforeDatabaseInitialization();
            var services = new ServiceCollection()
                .AddAppServices(_installedApp);

            var pluginPackageManager = PluginPackageManager.CreateDefault();
            services.AddSingleton(pluginPackageManager);

            // Base 插件在构建 ServiceProvider 前注册自己的服务。
            var (navItems, plugins) = await PluginStartup.LoadPluginsAsync(services);
            App.Plugins = plugins;

            var provider = services.BuildServiceProvider();
            _serviceProvider = provider;
            Services = provider;
            var notificationInitialization = provider
                .GetRequiredService<WindowsAppNotificationService>()
                .InitializeAsync(isolated: AppDataRoots.IsIsolated);
            var databaseInitialization = DatabaseStartup.InitializeAsync(provider);
            var desktopSettingsLoad = LoadDesktopSettingsAsync(provider);
            await Task.WhenAll(
                notificationInitialization,
                databaseInitialization,
                desktopSettingsLoad);
            var desktopSettings = await desktopSettingsLoad;

            var contributionRegistry =
                provider.GetRequiredService<PluginContributionRegistry>();
            contributionRegistry.SetBuiltInItems(navItems);
            _window = new MainWindow(
                contributionRegistry,
                provider.GetRequiredService<NavigationService>(),
                provider.GetRequiredService<ThemeService>(),
                provider.GetRequiredService<StartupDialogCoordinator>(),
                new MainWindowDragDropAdapter(
                    () => provider.GetRequiredService<
                        AniMeido.Plugin.Base.Services.DragDropService>()),
                new StartupMigrationGate(ct => provider.GetRequiredService<
                    AniMeido.Plugin.Base.Services.PublicIdMigrationService>().MigrateAsync(ct)),
                provider.GetRequiredService<DatabaseService>().BackupDir,
                closeRequested: OnMainAppWindowClosing);
            MainWindow = _window;

            _activationService =
                provider.GetRequiredService<AppWindowActivationService>();
            _activationService.Attach(_window);
            _window.Activate();
            // 数据库初始化已完成，主窗口已经 Activate；这不是首帧或全部后台功能的健康保证。
            MarkInstalledAppHealthy();
            _window.ShowLegacyInstallationNotice(provider.GetRequiredService<LegacyInstallationService>());
            _dataStartup = StartDataServicesWhenReadyAsync(provider, _window.DataReady.Task);
            if (desktopSettings.KeepInTrayOnClose)
            {
                _trayStartup = GetTrayPreference(provider).RestoreAsync(_lifetime.Token);
                await _trayStartup;
            }

            if (_lifetime.IsStopping)
            {
                return;
            }

            if (_window.Content is FrameworkElement root)
            {
                _themeStartup = provider.GetRequiredService<ThemeService>().InitializeThemeAsync(root, _window.FeedbackSurface);
                await _themeStartup;
            }
            if (_lifetime.IsStopping)
            {
                return;
            }

            _startupNotices = ShowStartupNoticesAsync(provider, _lifetime.Token);
            _updateStartup = UpdateStartupTask.CheckForUpdateSilentlyAsync(
                provider, _window, _startupNotices, _lifetime.Token);
        }

        private static async Task<DesktopSettings> LoadDesktopSettingsAsync(IServiceProvider provider)
        {
            try
            {
                return await provider.GetRequiredService<LegacyDesktopSettingsImporter>().ImportAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                Log.Warning(ex, "旧桌面设置尚未导入，下次启动重试");
                return await provider.GetRequiredService<DesktopSettingsStore>().LoadAsync();
            }
        }

        private static bool ConfirmCancelPendingRestore(PendingRestoreRequest request)
        {
            var message = $"以下恢复请求尚未执行：\n{request.Directory}\n\n"
                + "是否取消恢复并继续使用当前数据？\n"
                + "选“否”会保留请求并退出。请关闭所有 AniMeido 实例，再从开始菜单启动。"
                + "如果仍有此提示，请更新启动器。";
            // 默认选择“否”；弹窗失败也保留请求。
            return GlobalExceptionHandler.NativeMethods.MessageBox(IntPtr.Zero, message,
                "AniMeido - 数据恢复未执行", 0x00000134u) == 6;
        }

        private void ShowRestoreNoticeBeforeDatabaseInitialization()
        {
            try
            {
                _installedApp.ShowRestoreNotice(notice =>
                {
                    var message = notice.Success
                        ? $"已从以下数据恢复：\n{notice.Directory}\n\n恢复前的当前数据已另存到：\n{notice.Archive}"
                        : $"未能恢复所选数据：\n{notice.Directory}\n\n原因：{notice.Error}"
                            + (notice.Archive is null ? "\n当前数据库未变。" : $"\n恢复前数据另存到：\n{notice.Archive}");
                    // 这时还没有 WinUI 窗口；先提示再初始化/迁移数据库，避免初始化失败吞掉结果。
                    if (GlobalExceptionHandler.NativeMethods.MessageBox(IntPtr.Zero, message,
                        notice.Success ? "AniMeido - 数据已恢复" : "AniMeido - 数据恢复失败",
                        notice.Success ? 0x00000040u : 0x00000030u) == 0)
                        throw new InvalidOperationException("无法显示数据恢复结果，结果已保留。");
                });
            }
#pragma warning disable CA1031 // 结果提示失败保留通知，不阻止正常数据库初始化。
            catch (Exception ex)
            {
                Log.Warning(ex, "无法显示数据恢复结果");
            }
#pragma warning restore CA1031
        }

        private async Task StartDataServicesWhenReadyAsync(IServiceProvider provider, Task dataReady)
        {
            try
            {
                await dataReady.WaitAsync(_lifetime.Token);
                if (_lifetime.IsStopping) return;
                await provider.GetRequiredService<AniMeido.Plugin.Base.Services.CacheService>().CleanExpiredAsync();
                _lifetime.Token.ThrowIfCancellationRequested();
                provider.GetRequiredService<AniMeido.Plugin.Base.Services.PublicIdCheckService>().Start();
                await provider.GetRequiredService<GlobalShortcutManager>().StartAsync(_lifetime.Token);
                await StartPluginHostSafelyAsync(provider.GetRequiredService<PluginHostSupervisor>(), _lifetime.Token);
            }
            catch (OperationCanceledException) when (_lifetime.IsStopping) { }
#pragma warning disable CA1031 // 数据就绪后的后台初始化失败不能使可用窗口退出。
            catch (Exception ex) { Log.Warning(ex, "资料迁移后的后台服务初始化失败"); }
#pragma warning restore CA1031
        }

        private void MarkInstalledAppHealthy()
        {
            if (!_installedApp.IsInstalled)
            {
                return;
            }
            try
            {
                _installedApp.MarkHealthy();
                _serviceProvider!.GetRequiredService<InstallationRegistrationService>().UpdateDisplayVersion();
                // 更新服务等待这次启动清理结束，避免 zip 或刚解压的版本目录被并发清理。
                _installedApp.StartupCleanup = Task.Run(() =>
                {
                    try
                    {
                        foreach (var error in _installedApp.CleanupObsolete())
                        {
                            Log.Warning("无法清理旧版本 {Path}：{Message}", error.Path, error.Message);
                        }
                    }
#pragma warning disable CA1031 // 后台清理的意外异常也不能影响已显示的主窗口。
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "后台清理旧版本失败");
                    }
#pragma warning restore CA1031
                });
            }
#pragma warning disable CA1031 // 健康标记/清理失败不能影响主程序启动。
            catch (Exception ex)
            {
                Log.Warning(ex, "无法写入安装健康标记");
            }
#pragma warning restore CA1031
        }

        private async Task ShowStartupNoticesAsync(
            IServiceProvider provider,
            CancellationToken cancellationToken)
        {
            try
            {
                await provider.GetRequiredService<StartupDialogCoordinator>()
                    .WaitForCompletionAsync(cancellationToken);
                if (!_installedApp.IsInstalled)
                    return;

                if (_window?.Content is not FrameworkElement element || element.XamlRoot is not { } root)
                    return;

                await _installedApp.ShowRolledBackNoticeAsync(async notice =>
                {
                    var message = $"已恢复到上一版本 {_installedApp.Version}，新版本 {notice.Version} 未能正常启动。";
                    if (notice.Reason == AniMeido.Updates.Install.RolledBackNotice.UserRestored)
                    {
                        message += "\n新版本期间的数据已另存到 Backups\\update 的 AniMeido-rollback-from-* 目录。";
                    }
                    var dialog = new ContentDialog
                    {
                        Title = "已恢复上一版本",
                        Content = message,
                        CloseButtonText = "知道了",
                        DefaultButton = ContentDialogButton.Close,
                        XamlRoot = root,
                    };
                    cancellationToken.ThrowIfCancellationRequested();
                    using var closing = cancellationToken.Register(() =>
                        dialog.DispatcherQueue.TryEnqueue(dialog.Hide));
                    await dialog.ShowAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
#pragma warning disable CA1031 // 回滚提示不能中断已经成功启动的应用。
            catch (Exception ex)
            {
                Log.Warning(ex, "无法显示版本回滚提示");
            }
#pragma warning restore CA1031
        }

        private async void OnMainAppWindowClosing(WindowEventArgs args)
        {
            if (_lifetime.IsClosed)
            {
                MainWindow = null;
                return;
            }

            args.Handled = true;
            await _lifetime.CloseAsync(TryHideInTray, BeginShutdown, FinishShutdown);
        }

        private bool TryHideInTray()
        {
            if (_serviceProvider is null || _trayPreference?.CanHideOnClose != true) return false;
            _serviceProvider.GetRequiredService<AppWindowActivationService>().HideMainWindow();
            return true;
        }

        private Task BeginShutdown()
        {
            _window?.BeginShutdown();
            var restorePreparation = _installedApp.StopRestorePreparationAsync();
            var provider = _serviceProvider;
            _serviceProvider = null;
            return provider is null ? Task.CompletedTask : StopApplicationServicesAsync(provider, restorePreparation);
        }

        private void FinishShutdown()
        {
            Services = null;
            _activationService?.Detach();
            _activationService = null;
            _trayPreference = null;
            Log.CloseAndFlush();
            _window?.QueueFinalClose();
        }

        private async Task StopApplicationServicesAsync(ServiceProvider provider, Task restorePreparation)
        {
            await DesktopShutdown.StopAsync(
                provider.GetRequiredService<WindowsAppNotificationService>(),
                provider,
                finishStartup: () =>
                [
                    _dataStartup, _startupNotices, _updateStartup, _trayStartup, _themeStartup,
                    restorePreparation,
                    provider.GetRequiredService<TrayIconService>().DisposeAsync().AsTask(),
                    _window?.WaitForStartupAsync() ?? Task.CompletedTask,
                ],
                resolveProducers: () =>
                {
                    var supervisor = provider.GetRequiredService<PluginHostSupervisor>();
                    var checks = provider.GetRequiredService<AniMeido.Plugin.Base.Services.PublicIdCheckService>();
                    var shortcuts = provider.GetRequiredService<GlobalShortcutManager>();
                    return new(shortcuts, checks, supervisor.StopAndDrainAsync);
                },
                drainAndStopPlugins: () => PluginStartup.StopAfterDataDrainAsync(
                    Plugins ?? [],
                    provider.GetRequiredService<AniMeido.Plugin.Base.Services.SqliteConnectionFactory>()));
        }

        internal async Task SetKeepInTrayOnCloseAsync(bool enabled)
        {
            if (_serviceProvider is { } provider)
                await GetTrayPreference(provider).SetEnabledAsync(enabled);
        }

        private TrayPreference GetTrayPreference(IServiceProvider provider)
            => _trayPreference ??= new TrayPreference(
                provider.GetRequiredService<TrayIconService>(),
                provider.GetRequiredService<DesktopSettingsStore>(),
                provider.GetRequiredService<AppWindowActivationService>().ActivateMainWindow,
                RequestExit,
                () => _lifetime.IsExiting);

        internal void RequestExit()
        {
            // 托盘“退出”和更新重启共用：触发 Closing，释放 DI/PluginHost，不走托盘隐藏分支。
            _lifetime.RequestExit();
            _window?.Close();
        }

        private static async Task StartPluginHostSafelyAsync(
            PluginHostSupervisor supervisor,
            CancellationToken cancellationToken)
        {
            try
            {
                await supervisor.StartAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
#pragma warning disable CA1031 // Optional plugins must not prevent the core App from running.
            catch (Exception ex)
            {
                Log.Warning(ex, "PluginHost 启动失败，可选插件已跳过");
            }
#pragma warning restore CA1031
        }

        private void OnAppUnhandledException(object? sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            if (_window is null)
            {
                GlobalExceptionHandler.ShowFatalError(
                    "AniMeido 无法创建主窗口，请查看错误日志。", IntPtr.Zero, e.Exception);
                e.Handled = true;
                Exit();
                return;
            }

            Log.Warning(
                e.Exception,
                "[UI] Uno 未处理异常，目标页面 {TargetPage}",
                e.Exception.Data["AniMeido.TargetPage"]);
            e.Handled = true;
            ShowUiErrorDialog();
        }

        private void ShowUiErrorDialog()
        {
            if (_isUiErrorDialogShown) return;
            _isUiErrorDialogShown = true;

            if (_window?.DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    if (_window?.Content is FrameworkElement fe && fe.XamlRoot is { } root)
                    {
                        var dialog = new ContentDialog
                        {
                            Title = "发生异常",
                            Content = "本次界面操作可能未完成，你可以继续使用应用。若问题重复出现，请查看错误日志。",
                            CloseButtonText = "继续使用",
                            DefaultButton = ContentDialogButton.Close,
                            XamlRoot = root
                        };
                        await dialog.ShowAsync();
                    }
                }
#pragma warning disable CA1031 // 弹窗异常不应影响应用状态
                catch (Exception ex)
                {
                    Log.Warning(ex, "无法显示 UI 错误提示");
                }
#pragma warning restore CA1031
                finally { _isUiErrorDialogShown = false; }
            }) != true)
                _isUiErrorDialogShown = false;
        }
    }
}
