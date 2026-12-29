using AniMeido.App.Services;
using AniMeido.App.Views;
using AniMeido.Updates.Install;
using AniMeido.Contracts.Models;
using AniMeido.Contracts.Notifications;
using Microsoft.Extensions.DependencyInjection;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopSettingsAdmissionTests
{
    [Fact]
    public Task FirstRunPrivacyExplainsOptionalSyncBeforeAcceptance()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            var privacy = new PrivacyService(store);
            var dialogs = new StartupDialogCoordinator(privacy, store);
            using var closing = new CancellationTokenSource();
            var shown = dialogs.ShowPrivacyDialogAsync(root, closing.Token);
            try
            {
                await UnoVisualEvidence.WaitForAsync(() => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot!).Any(p => p.IsOpen));
                var popup = Assert.Single(VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot!), p => p.IsOpen);
                var text = Assert.IsType<string>(Assert.IsType<ContentDialog>(popup.Child).Content);
                Assert.Contains("确认", text);
                Assert.Contains("上传", text);
                Assert.Contains("标记和评分", text);
                Assert.Contains("看番习惯", text);
                Assert.Contains("作品偏好", text);
                Assert.Contains("推断的画像", text);
                Assert.DoesNotContain("不提供", text);
            }
            finally
            {
                closing.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shown);
            }
            Assert.False(await privacy.IsAcceptedAsync());
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MainWindowStillStartsWhenRemindersFailAndTheVisibleRetryCompletesCatchUp(bool supported)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var action = new ActionCenterService(fixture.Factory);
            await action.UpsertPlanAsync(91, "启动补发", AnimePlanPriority.Normal, null, 0);
            var scheduled = DateTimeOffset.Now.AddHours(-1);
            await action.AddReminderAsync(new("startup-reminder", 91, PlanReminderKind.Absolute, null, null,
                scheduled, scheduled, PlanReminderState.Pending, null, null));
            var notifications = new ReminderNotifications
            {
                Supported = supported,
                Scheduling = supported ? Task.FromException(new InvalidOperationException("合成排期失败")) : Task.CompletedTask,
            };
            using var reminders = new PlanReminderCoordinator(action, notifications, fixture.Navigation, initiallyEnabled: false);
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { ShowPlanReminders = true, PrivacyAccepted = true, AnnouncementShown = true, VisualStyle = "Paper" });
            await using var theme = new ThemeService(store, reminders);
            using var provider = new ServiceCollection().BuildServiceProvider();
            var navigation = new NavigationService(new PageFactory(provider), Microsoft.Extensions.Logging.Abstractions.NullLogger<NavigationService>.Instance);
            var registry = new PluginContributionRegistry();
            registry.SetBuiltInItems([AniMeido.Contracts.PluginNavigationItem.CreatePage("合成首页", "", typeof(SearchStatePage).FullName!, typeof(SearchStatePage))]);
            var drag = new DragDropService(new TrackingService(fixture.Factory), new PersonalFeatureStateStore(fixture.Factory),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<DragDropService>.Instance);
            var window = new AniMeido.App.MainWindow(registry, navigation, theme, new StartupDialogCoordinator(new PrivacyService(store), store), new MainWindowDragDropAdapter(drag));
            var shell = Assert.IsType<Grid>(window.Content);
            await theme.InitializeThemeAsync(shell, window.FeedbackSurface);
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            shell.Loaded += (_, _) => loaded.TrySetResult();
            root.Children.Add(shell);
            try
            {
                await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await window.WaitForStartupAsync();
                Assert.True(window.DataReady.Task.IsCompletedSuccessfully);
                Assert.IsType<SearchStatePage>(((Frame)shell.FindName("ContentFrame")).Content);
                Assert.Equal(Visibility.Collapsed, ((Grid)shell.FindName("StartupOverlay")).Visibility);
                TextBlock? message = null;
                await UnoVisualEvidence.WaitForAsync(() => (message = UnoVisualEvidence
                    .Descendants(window.FeedbackSurface).OfType<TextBlock>()
                    .FirstOrDefault(text => text.IsLoaded && text.Text == "补番提醒尚未完成，请重试。")) is not null);
                var toast = Assert.IsType<Grid>(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(message!));
                Assert.Null(Assert.Single(await action.GetRemindersAsync()).CatchUpSentAt);
                notifications.Supported = true;
                notifications.Scheduling = Task.CompletedTask;
                Invoke(toast.Children.OfType<Button>().Single(button => button.Content as string == "重试"));
                await DesktopUiWork.DrainAsync();
                Assert.NotNull(Assert.Single(await action.GetRemindersAsync()).CatchUpSentAt);
                // 补发任务已结束，提示要到退场动画完成时才卸载。
                await UnoVisualEvidence.WaitForAsync(() => !message!.IsLoaded);
                Assert.IsType<SearchStatePage>(((Frame)shell.FindName("ContentFrame")).Content);
            }
            finally { window.BeginShutdown(); await window.WaitForStartupAsync(); root.Children.Remove(shell); window.Close(); await DesktopUiWork.DrainAsync(); }
        });

    [Fact]
    public Task DesktopPluginStartsWithReminderSchedulingDisabled()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var services = new ServiceCollection();
            await new AniMeido.Plugin.Base.BasePlugin().InitializeAsync(services);
            services.AddSingleton(new ActionCenterService(fixture.Factory));
            services.AddSingleton<IAppNotificationService>(new ReminderNotifications());
            services.AddSingleton<AniMeido.Contracts.IPluginNavigator>(fixture.Navigation);
            using var provider = services.BuildServiceProvider();
            Assert.False(provider.GetRequiredService<PlanReminderCoordinator>().NotificationsAvailable);
        });

    [Fact]
    public Task ReminderSettingNotifiesPreferencesAndSavesWithoutRefreshingTheTheme()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(store);
            await theme.InitializeThemeAsync(root);
            var themeChanges = 0;
            var visualChanges = 0;
            var settingsChanges = 0;
            var preferenceChanges = 0;
            theme.ThemeChanged += (_, _) => themeChanges++;
            theme.PreferencesChanged += (_, _) => settingsChanges++;
            EventHandler onVisualChanged = (_, _) => visualChanges++;
            EventHandler onPreferenceChanged = (_, _) => preferenceChanges++;
            DesktopPresentationPreferences.AppearanceChanged += onVisualChanged;
            DesktopPresentationPreferences.Changed += onPreferenceChanged;
            try
            {
                await theme.PlanReminders.SetEnabledAsync(true);
                Assert.True(theme.Preferences.ShowPlanReminders);
                Assert.True(DesktopPresentationPreferences.ShowPlanReminders);
                Assert.True((await store.LoadAsync()).ShowPlanReminders);
                Assert.Equal(1, settingsChanges);
                Assert.Equal(1, preferenceChanges);
                Assert.Equal(0, themeChanges);
                Assert.Equal(0, visualChanges);

                await theme.SetFontStyleAsync(DesktopFontStyle.Serif);
                Assert.Equal(1, themeChanges);
                Assert.Equal(1, visualChanges);
                Assert.True((await store.LoadAsync()).ShowPlanReminders);
            }
            finally
            {
                DesktopPresentationPreferences.AppearanceChanged -= onVisualChanged;
                DesktopPresentationPreferences.Changed -= onPreferenceChanged;
                await theme.PlanReminders.SetEnabledAsync(false);
                await theme.SetFontStyleAsync(DesktopFontStyle.System);
            }
        });

    [Fact]
    public Task ReminderSettingWaitsForSchedulingAndShutdownDrainIncludesRapidDisable()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var action = new ActionCenterService(fixture.Factory);
            await action.UpsertPlanAsync(90, "待提醒作品", AnimePlanPriority.Normal, null, 0);
            await action.AddReminderAsync(new("pending", 90, PlanReminderKind.Absolute, null, null,
                DateTimeOffset.Now.AddDays(1), DateTimeOffset.Now.AddDays(1), PlanReminderState.Pending, null, null));
            var notifications = new ReminderNotifications();
            using var reminders = new PlanReminderCoordinator(action, notifications, fixture.Navigation, initiallyEnabled: false);
            var store = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(store, reminders);
            await theme.InitializeThemeAsync(root);
            await theme.PlanReminders.InitializeAsync();
            Assert.Contains("anime-plan-90", notifications.Cancelled);
            var page = fixture.AppSettings(store, theme);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            notifications.Scheduling = release.Task;
            try
            {
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                var toggle = (ToggleSwitch)page.FindName("PlanRemindersToggle");
                Assert.False(toggle.IsOn);
                toggle.IsOn = true;
                await WaitForLoadAsync(() => notifications.ScheduleEntered);
                toggle.IsOn = false;
                await DetachAsync(root, page);
                var drain = DesktopUiWork.DrainAsync();
                Assert.False(drain.IsCompleted);
                release.SetResult();
                await drain;
                Assert.False((await store.LoadAsync()).ShowPlanReminders);
                Assert.False(reminders.NotificationsAvailable);
                Assert.Empty(notifications.Scheduled);
                Assert.Equal(PlanReminderState.Pending, Assert.Single(await action.GetRemindersAsync()).State);
            }
            finally { release.TrySetResult(); await DetachAsync(root, page); await DesktopUiWork.DrainAsync(); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StartupAppliesTheSavedReminderChoiceBeforeAnyPageLoads(bool enabled)
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var action = new ActionCenterService(fixture.Factory);
            var notifications = new ReminderNotifications();
            using var reminders = new PlanReminderCoordinator(action, notifications, fixture.Navigation, initiallyEnabled: false);
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { ShowPlanReminders = enabled });
            await using var theme = new ThemeService(store, reminders);
            await theme.PlanReminders.InitializeAsync();
            Assert.Equal(enabled, reminders.NotificationsAvailable);
            Assert.Equal(enabled, (await store.LoadAsync()).ShowPlanReminders);
        });

    private sealed class ReminderNotifications : IAppNotificationService
    {
        internal bool Supported { get; set; } = true;
        public bool IsSupported => Supported;
        public bool NotificationsEnabled => true;
        internal List<string> Cancelled { get; } = [];
        internal HashSet<string> Scheduled { get; } = [];
        internal bool ScheduleEntered { get; private set; }
        internal Task Scheduling { get; set; } = Task.CompletedTask;
        public async Task ScheduleAsync(AppNotificationRequest request, CancellationToken cancellationToken = default)
        {
            if (!IsSupported || !NotificationsEnabled) throw new InvalidOperationException("系统通知不可用");
            ScheduleEntered = true; await Scheduling; Scheduled.Add(request.Tag);
        }
        public Task CancelAsync(string group, string tag, CancellationToken cancellationToken = default)
        { Scheduled.Remove(tag); return Task.CompletedTask; }
        public Task CancelGroupAsync(string group, CancellationToken cancellationToken = default)
        { Cancelled.Add(group); Scheduled.Clear(); return Task.CompletedTask; }
        public IDisposable RegisterActivationHandler(string category, Func<AppNotificationActivation, CancellationToken, Task> handler) => new Registration();
        public Task OpenNotificationSettingsAsync() => Task.CompletedTask;
        private sealed class Registration : IDisposable { public void Dispose() { } }
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task AppearanceSelectionMatchesTheRootAndPaletteBeforeAndAfterMounting(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Dark", FontStyle = "Serif" });
            var shell = new Grid();
            await using var theme = new ThemeService(store);
            await theme.InitializeThemeAsync(shell);
            Assert.Equal(DesktopAppearancePalette.For(visual, true).Page,
                "#" + ((Microsoft.UI.Xaml.Media.SolidColorBrush)Application.Current.Resources["DesktopPageBrush"]).Color.ToString().Substring(3));
            var page = fixture.AppSettings(store, theme);
            shell.Children.Add(page);
            root.Children.Add(shell);
            await WaitForAsync(() => page.IsLoaded);
            await WaitForSettingsAsync(page);
            root.UpdateLayout();
            var choice = Assert.IsType<DesktopChoice>(page.FindName("ThemeCombo"));
            try
            {
                foreach (var index in new[] { 1, 0, 1, 0, 1 })
                {
                    var requested = index == 1 ? ElementTheme.Dark : ElementTheme.Light;
                    await SelectAsync(choice, index, () => theme.GetCurrentTheme(), requested);
                    Assert.Equal(requested, shell.ActualTheme);
                    Assert.Equal(DesktopAppearancePalette.For(visual, index == 1).Page,
                        "#" + ((Microsoft.UI.Xaml.Media.SolidColorBrush)Application.Current.Resources["DesktopPageBrush"]).Color.ToString().Substring(3));
                    Assert.Equal(requested.ToString(), (await store.LoadAsync()).ThemeSetting);
                }

                var fontChoice = Assert.IsType<DesktopChoice>(page.FindName("FontStyleChoice"));
                foreach (var index in new[] { 0, 1, 2 })
                {
                    var expected = DesktopAppearanceFont.FromChoiceIndex(index);
                    await SelectAsync(fontChoice, index, () => theme.CurrentAppearance.FontStyle, expected);
                    Assert.Equal(DesktopAppearanceFont.ForStyle(expected).Family,
                        ((Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["DesktopUiFontFamily"]).Source);
                    Assert.Equal(expected.ToString(), (await store.LoadAsync()).FontStyle);
                }

                var cardsChoice = Assert.IsType<DesktopChoice>(page.FindName("CatalogCardsChoice"));
                foreach (var style in new[] { DesktopCatalogCardStyle.Detailed, DesktopCatalogCardStyle.Cover })
                {
                    await SelectAsync(cardsChoice, (int)style, () => theme.CurrentAppearance.CatalogCards, style);
                    Assert.Equal(style.ToString(), (await store.LoadAsync()).CatalogCardStyle);
                }

                var visualChoice = Assert.IsType<DesktopChoice>(page.FindName("VisualStyleChoice"));
                foreach (var style in new[] { DesktopVisualStyle.Fluent10, DesktopVisualStyle.Paper, DesktopVisualStyle.Fluent11 })
                {
                    await SelectAsync(visualChoice, (int)style, () => theme.CurrentAppearance.VisualStyle, style);
                    Assert.Equal(style.ToString(), (await store.LoadAsync()).VisualStyle);
                }

                static async Task SelectAsync<T>(DesktopChoice choice, int index, Func<T> read, T expected)
                {
                    var before = read();
                    var picker = Find<Microsoft.UI.Xaml.Controls.Primitives.Selector>(choice, item => item.Visibility == Visibility.Visible);
                    picker.SelectedIndex = index;
                    Assert.Equal(before, read());
                    await WaitForAsync(() => Equals(read(), expected));
                    await DesktopUiWork.DrainAsync();
                    Assert.Equal(index, choice.SelectedIndex);
                }
            }
            finally { root.Children.Remove(shell); await DesktopUiWork.DrainAsync(); }
        });

    [Theory]
    [InlineData("ThemeCombo")]
    [InlineData("VisualStyleChoice")]
    [InlineData("FontStyleChoice")]
    [InlineData("CatalogCardsChoice")]
    public Task LeavingBeforeThePopupClosesDiscardsTheDeferredChoice(string name)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            var saved = await store.LoadAsync();
            await using var theme = new ThemeService(store, null, () => false);
            await theme.InitializeThemeAsync(root);
            var appearance = theme.CurrentAppearance;
            var mode = theme.GetCurrentTheme();
            var page = fixture.AppSettings(store, theme);
            try
            {
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                var choice = Assert.IsType<DesktopChoice>(page.FindName(name));
                var picker = Find<Microsoft.UI.Xaml.Controls.Primitives.Selector>(choice, item => item.Visibility == Visibility.Visible);
                var index = choice.SelectedIndex;
                picker.SelectedIndex = index == 0 ? 1 : 0;
                Assert.NotEqual(index, choice.SelectedIndex);
                await DetachAsync(root, page);
                await Task.Yield();
                await DesktopUiWork.DrainAsync();
                Assert.Equal(appearance, theme.CurrentAppearance);
                Assert.Equal(mode, theme.GetCurrentTheme());
                Assert.Equal(saved, await store.LoadAsync());
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                Assert.Equal(index, choice.SelectedIndex);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task TraySaveIsIncludedInShutdownDrain()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(store);
            var page = fixture.AppSettings(store, theme);
            var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0; page.ApplyKeepInTrayAsync = async requested =>
            { calls++; await save.Task; await store.UpdateAsync(settings => settings with { KeepInTrayOnClose = requested }); };
            try
            {
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                ((ToggleSwitch)page.FindName("KeepInTrayToggle")).IsOn = true;
                Assert.Equal(1, calls);
                await DetachAsync(root, page);
                var draining = PluginStartup.StopAfterDataDrainAsync([], fixture.Factory); Assert.False(draining.IsCompleted);
                save.SetResult();
                await draining;
                Assert.True((await store.LoadAsync()).KeepInTrayOnClose);
            }
            finally { save.TrySetResult(); await DetachAsync(root, page); await DesktopUiWork.DrainAsync(); }
        });

    [Fact]
    public Task OldTrayFailureDoesNotChangeTheReturnedPageAndRetryWorks()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(store);
            var page = fixture.AppSettings(store, theme);
            var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0; page.ApplyKeepInTrayAsync = _ => { calls++; return calls == 1 ? save.Task : Task.CompletedTask; };
            try
            {
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                var toggle = (ToggleSwitch)page.FindName("KeepInTrayToggle");
                toggle.IsOn = true;
                Assert.Equal(1, calls);
                Assert.False(toggle.IsEnabled);

                await DetachAsync(root, page);
                await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
                save.SetException(new IOException("合成保存失败"));
                await WaitForSettingsAsync(page);
                Assert.False(toggle.IsOn);
                Assert.Null(OpenDialog(root));
                Assert.True(toggle.IsEnabled);

                toggle.IsOn = true;
                await DesktopUiWork.DrainAsync();
                Assert.Equal(2, calls);
            }
            finally { save.TrySetResult(); OpenDialog(root)?.Hide(); await DetachAsync(root, page); await DesktopUiWork.DrainAsync(); }
        });

    [Fact]
    public Task SlowScreenshotReadAdmitsOneEditorAndNoLateSecondPopup()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var page = fixture.Archives(new Source());
            var read = new TaskCompletionSource<ScreenshotSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = new TaskCompletionSource<ScreenshotSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            page.ReadScreenshotSettingsAsync = _ => ++calls == 1 ? read.Task : late.Task;
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                OpenScreenshotSettings(page); OpenScreenshotSettings(page);
                Assert.Equal(1, calls);
                read.SetResult(Settings(fixture));
                (await WaitForDialogAsync(page)).Hide();
                await page.PendingRead;
                late.SetResult(Settings(fixture)); await page.PendingRead;
                Assert.Null(OpenDialog(root)); Assert.Equal(1, calls);
                OpenScreenshotSettings(page); await WaitForDialogAsync(page); Assert.Equal(2, calls);
            }
            finally { read.TrySetResult(Settings(fixture)); late.TrySetResult(Settings(fixture)); await DetachAsync(root, page); await page.PendingRead; }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ScreenshotReadGateRecoversAfterLeavingOrFailure(bool fail)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var page = fixture.Archives(new Source());
            var read = new TaskCompletionSource<ScreenshotSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            page.ReadScreenshotSettingsAsync = _ => ++calls == 1 ? read.Task : Task.FromResult(Settings(fixture));
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                OpenScreenshotSettings(page);
                if (fail) read.SetException(new IOException("合成读取失败"));
                else { await DetachAsync(root, page); read.SetResult(Settings(fixture)); }
                await page.PendingRead; Assert.Null(OpenDialog(root));
                if (!fail) { await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead; }
                OpenScreenshotSettings(page); await WaitForDialogAsync(page); Assert.Equal(2, calls);
            }
            finally { read.TrySetResult(Settings(fixture)); await DetachAsync(root, page); await page.PendingRead; }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ScreenshotSettingsOnlyPublishAnAcceptedValidEdit(bool cancel)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var original = Settings(fixture) with { Enabled = true };
            await archive.SaveScreenshotSettingsAsync(original);
            var page = fixture.Archives(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.PendingRead;
                OpenScreenshotSettings(page);
                var dialog = await WaitForDialogAsync(page);
                Find<ToggleSwitch>(dialog, toggle => Equals(toggle.Header, "F12 全局截图")).IsOn = false;
                var directory = Find<TextBox>(dialog, box => Equals(box.Header, "新截图保存目录"));
                directory.Text = " ";
                var save = Find<Button>(dialog, b => b.Name == "PrimaryButton");
                Invoke(save);
                await page.PendingOperation;
                Assert.Same(dialog, OpenDialog(root));
                Assert.True(dialog.IsPrimaryButtonEnabled);
                Assert.True(fixture.ScreenshotShortcut!.IsEnabled);
                Assert.Equal(original, await archive.GetScreenshotSettingsAsync());

                OpenScreenshotSettings(page);
                Assert.Same(dialog, OpenDialog(root));
                var path = Path.Combine(original.RootDirectory, "other");
                directory.Text = path;
                Invoke(cancel ? Find<Button>(dialog, b => b.Name == "CloseButton") : save);
                await page.PendingRead;
                await page.PendingOperation;
                Assert.Null(OpenDialog(root));
                Assert.Equal(cancel ? original : original with { Enabled = false, RootDirectory = path },
                    await archive.GetScreenshotSettingsAsync());
                Assert.Equal(cancel, fixture.ScreenshotShortcut.IsEnabled);
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingOperation;
                await page.PendingRead;
            }
        });

    [Fact]
    public Task ScreenshotGateStaysHeldUntilTheAcceptedSaveFinishes()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var page = fixture.Archives(new Source());
            var calls = 0;
            page.ReadScreenshotSettingsAsync = _ => { calls++; return Task.FromResult(Settings(fixture)); };
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                OpenScreenshotSettings(page);
                var dialog = await WaitForDialogAsync(page);
                using (var blocker = await LockDatabaseAsync(fixture))
                {
                    Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton"));
                    await WaitForLoadAsync(() => !page.PendingOperation.IsCompleted);
                    Assert.False(page.PendingOperation.IsCompleted);
                    dialog.Hide(); await WaitForLoadAsync(() => OpenDialog(root) is null);
                    OpenScreenshotSettings(page); Assert.Equal(1, calls);
                }
                await page.PendingOperation; await page.PendingRead;
                OpenScreenshotSettings(page); await WaitForDialogAsync(page); Assert.Equal(2, calls);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; await page.PendingRead; }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ChannelIsDisabledWhileReadingOrSavingAndRepeatedSelectionIsRestored(bool pauseSave)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture); await using var theme = new ThemeService(store);
            using var check = new PausedUpdateCheck();
            var page = fixture.AppSettings(store, theme, Installed(fixture), check);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0; var saves = 0;
            page.LoadUpdateChannelSettingsAsync = async () => { reads++; if (!pauseSave) await gate.Task; return new DesktopSettings(); };
            page.SaveUpdateChannelAsync = async channel => { saves++; if (pauseSave) await gate.Task; await store.UpdateAsync(s => s with { UpdateChannel = channel }); };
            try
            {
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                var combo = (DesktopChoice)page.FindName("UpdateChannelCombo"); SelectChannel(page, 1);
                await WaitForLoadAsync(() => reads == 1);
                Assert.False(combo.IsEnabled);
                SelectChannel(page, 0);
                Assert.Equal(1, combo.SelectedIndex);
                gate.SetResult();
                await check.FinishInstalledAsync(page, "preview");
                Assert.Equal("preview", (await store.LoadAsync()).UpdateChannel);
                Assert.Equal(1, saves);
                Assert.True(combo.IsEnabled);
            }
            finally { check.Release(); gate.TrySetResult(); OpenDialog(root)?.Hide(); await DetachAsync(root, page); await DesktopUiWork.DrainAsync(); }
        });

    [Fact]
    public Task AnotherBusyCommandDisablesTheChannelAndRejectsItsVisualChange()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var store = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(store);
            using var check = new PausedUpdateCheck();
            var page = fixture.AppSettings(store, theme, Installed(fixture), check);
            try
            {
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                var combo = (DesktopChoice)page.FindName("UpdateChannelCombo");
                Invoke((Button)page.FindName("UpdateCheckButton"));
                await WaitForLoadAsync(() => !combo.IsEnabled);
                SelectChannel(page, 1);
                Assert.Equal(0, combo.SelectedIndex);

                await check.FinishInstalledAsync(page, "stable");
                Assert.True(combo.IsEnabled);
                Assert.Equal("stable", (await store.LoadAsync()).UpdateChannel);
            }
            finally
            {
                check.Release();
                OpenDialog(root)?.Hide();
                await DetachAsync(root, page);
                await DesktopUiWork.DrainAsync();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ChannelFailureRollsBackOnlyItsOwnVisitAndAllowsRetry(bool leave)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var store = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(store);
            using var check = new PausedUpdateCheck();
            var page = fixture.AppSettings(store, theme, Installed(fixture), check);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var saves = 0;
            page.SaveUpdateChannelAsync = async channel => { if (++saves == 1) await gate.Task; await store.UpdateAsync(s => s with { UpdateChannel = channel }); };
            try
            {
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                var combo = (DesktopChoice)page.FindName("UpdateChannelCombo"); SelectChannel(page, 1); await WaitForLoadAsync(() => saves == 1);
                if (leave)
                {
                    await DetachAsync(root, page);
                    // 离开后设置已经变化；新一轮加载应按落盘值恢复，而非使用上一次选择的回退值。
                    await store.UpdateAsync(settings => settings with { UpdateChannel = "preview" });
                    await AttachAsync(root, page);
                    Assert.False(page.PendingActivation.IsCompleted);
                }
                gate.SetException(new IOException("合成保存失败"));
                if (!leave)
                {
                    var dialog = await WaitForDialogAsync(page);
                    Assert.Equal(0, combo.SelectedIndex);
                    dialog.Hide();
                }
                await DesktopUiWork.DrainAsync();
                if (leave)
                {
                    await WaitForSettingsAsync(page);
                    Assert.Equal(1, combo.SelectedIndex);
                    Assert.Null(OpenDialog(root));
                }

                Assert.True(combo.IsEnabled);
                SelectChannel(page, leave ? 0 : 1);
                await WaitForLoadAsync(() => saves == 2);
                await check.FinishInstalledAsync(page, leave ? "stable" : "preview");
                Assert.True(combo.IsEnabled);
                Assert.Equal(leave ? "stable" : "preview", (await store.LoadAsync()).UpdateChannel);
            }
            finally { check.Release(); gate.TrySetResult(); OpenDialog(root)?.Hide(); await DetachAsync(root, page); await DesktopUiWork.DrainAsync(); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ScreenshotEditorsShareAdmissionAcrossSlowReads(bool settingsFirst)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var page = fixture.Archives(new Source());
            await SeedShotAsync(fixture); await page.OnNavigatedToAsync("audit-shot");
            var targets = new TaskCompletionSource<IReadOnlyList<LocalAnimeTarget>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var settings = new TaskCompletionSource<ScreenshotSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
            var targetCalls = 0; var settingCalls = 0;
            page.ReadScreenshotTargetsAsync = _ => { targetCalls++; return targets.Task; };
            page.ReadScreenshotSettingsAsync = _ => { settingCalls++; return settings.Task; };
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                Action<ArchivePage> first = settingsFirst ? OpenScreenshotSettings : EditScreenshot;
                Action<ArchivePage> second = settingsFirst ? EditScreenshot : OpenScreenshotSettings;
                first(page); first(page); second(page);
                Assert.Equal(settingsFirst ? 0 : 1, targetCalls); Assert.Equal(settingsFirst ? 1 : 0, settingCalls);
                if (settingsFirst) settings.SetResult(Settings(fixture)); else targets.SetResult([]);
                (await WaitForDialogAsync(page)).Hide(); await page.PendingRead;
                targets.TrySetResult([]); settings.TrySetResult(Settings(fixture)); await page.PendingRead;
                Assert.Null(OpenDialog(root));
            }
            finally { targets.TrySetResult([]); settings.TrySetResult(Settings(fixture)); await DetachAsync(root, page); await page.PendingRead; }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EditScreenshotReadRecoversAfterLeavingOrFailure(bool fail)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var page = fixture.Archives(new Source());
            await SeedShotAsync(fixture); await page.OnNavigatedToAsync("audit-shot");
            var read = new TaskCompletionSource<IReadOnlyList<LocalAnimeTarget>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0; page.ReadScreenshotTargetsAsync = _ => ++calls == 1 ? read.Task : Task.FromResult<IReadOnlyList<LocalAnimeTarget>>([]);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                EditScreenshot(page);
                if (fail) read.SetException(new IOException("合成目标读取失败"));
                else { await DetachAsync(root, page); read.SetResult([]); }
                await page.PendingRead; Assert.Null(OpenDialog(root));
                if (!fail) { await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead; }
                EditScreenshot(page); await WaitForDialogAsync(page); Assert.Equal(2, calls);
            }
            finally { read.TrySetResult([]); await DetachAsync(root, page); await page.PendingRead; }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DataSuccessFeedbackStaysWithItsVisitAfterSlowCacheStats(bool import)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var page = fixture.DataSettings();
            var path = Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "audit-import.json");
            await File.WriteAllTextAsync(path, await new ExportService(fixture.Factory).ExportAsync());
            page.SelectFileAsync = (_, _) => Task.FromResult<string?>(path);
            var stats = new TaskCompletionSource<(int, double)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0; var feedback = 0;
            void Feedback(string message, bool error) { if (!error) feedback++; }
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                page.ReadCacheStatsAsync = () => { calls++; return stats.Task; };
                DesktopFeedback.Requested += Feedback;
                Invoke((Button)page.FindName(import ? "ImportButton" : "ClearCacheButton"));
                var dialog = await WaitForDialogAsync(page);
                Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton"));
                await WaitForLoadAsync(() => calls == 1);
                if (import) Assert.Single(Directory.GetFiles(fixture.BackupDirectory, "*.db"));
                else Assert.Equal(0, (await new CacheService(fixture.Factory).GetCacheStatsAsync()).count);
                await DetachAsync(root, page); await AttachAsync(root, page);
                stats.SetResult((0, 0)); await page.PendingOperation; await page.PendingActivation;
                Assert.Equal(0, feedback); Assert.False(((InfoBar)page.FindName("DataStatus")).IsOpen);
            }
            finally { stats.TrySetResult((0, 0)); DesktopFeedback.Requested -= Feedback; await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData("Paper")]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    public Task SettingsTabsMoveTheFrameAndReuseItsCachedPage(string style)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var context = new InstalledAppContext(null);
            var offline = new OfflineUpdates();
            var installed = new InstalledUpdateService(offline, context);
            var legacy = new UpdateService(offline, "https://example.invalid/updates");
            await using var rollback = new RollbackDataStore(fixture);
            using var provider = new ServiceCollection().AddSingleton(store).AddSingleton(theme).AddSingleton(context)
                .AddSingleton(installed).AddSingleton(new AppUpdateCheckService(context, store, installed, legacy))
                .AddSingleton(rollback).AddSingleton(fixture.PluginManager()).BuildServiceProvider();
            var page = new SettingPage(new PageFactory(provider), new PluginContributionRegistry());
            try
            {
                await AttachAsync(root, page);
                var frame = (Frame)page.FindName("SettingsFrame");
                var first = frame.Content;
                var buttons = UnoVisualEvidence.Descendants(page).OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>()
                    .Where(b => b.Tag is DesktopSettingsTarget).ToArray();
                root.UpdateLayout();
                var mouse = new DesktopTestMouse(root);
                var current = buttons.Single(b => b.IsChecked == true);
                var next = buttons.First(b => b != current);
                mouse.Click(next);
                Assert.NotSame(first, frame.Content);
                var transform = Assert.IsType<Microsoft.UI.Xaml.Media.CompositeTransform>(frame.RenderTransform);
                mouse.Click(next);
                Assert.Same(transform, frame.RenderTransform);
                mouse.Click(current);
                Assert.Same(first, frame.Content);
                Assert.Same(transform, frame.RenderTransform);
                await UnoVisualEvidence.WaitForAsync(() => frame.RenderTransform == null);
                Assert.Equal(1, frame.Opacity);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ManualCheckPublishesTheLatestVersionOnlyToItsOwnVisit(bool leave)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(store);
            using var check = new PausedUpdateCheck();
            var page = fixture.AppSettings(store, theme, http: check);
            try
            {
                await AttachAsync(root, page);
                await WaitForSettingsAsync(page);
                var version = (TextBlock)page.FindName("VersionInfoText");
                var before = version.Text;
                var button = (Button)page.FindName("UpdateCheckButton");
                Invoke(button);
                Assert.Equal("/updates", await check.RequestPath);
                Assert.False(button.IsEnabled);
                Assert.Equal("检查中…", button.Content);
                if (leave)
                {
                    await DetachAsync(root, page);
                    await AttachAsync(root, page);
                    Assert.False(page.PendingActivation.IsCompleted);
                    check.Release();
                    await WaitForSettingsAsync(page);
                    Assert.Equal(before, version.Text);
                    Assert.Null(OpenDialog(root));
                }
                else
                {
                    check.Release();
                    (await WaitForDialogAsync(page)).Hide();
                    await DesktopUiWork.DrainAsync();
                    Assert.EndsWith("最新版本 1.2.3", version.Text);
                }
                Assert.True(button.IsEnabled);
                Assert.Equal("检查", button.Content);
                Assert.True(((DesktopChoice)page.FindName("UpdateChannelCombo")).IsEnabled);
            }
            finally
            {
                check.Release();
                OpenDialog(root)?.Hide();
                await DetachAsync(root, page);
                await DesktopUiWork.DrainAsync();
            }
        });

    [Theory]
    [InlineData(null, false, null)]
    [InlineData(11, false, 11)]
    [InlineData(null, true, 22)]
    [InlineData(11, true, 11)]
    public Task ScreenshotTargetSearchKeepsExplicitChoiceAndNeverSelectsAnUnrelatedWork(
        int? currentId, bool hasMatch, int? expectedId)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await SeedShotAsync(fixture);
            if (currentId.HasValue)
                await archive.UpdateScreenshotMetadataAsync("audit-shot", currentId, "原作品", null, "原备注");
            var searched = false;
            var page = fixture.Archives(new Source
            {
                KeywordSearch = (query, _, _) =>
                {
                    Assert.Equal("搜索词", query);
                    searched = true;
                    List<Anime> results = hasMatch ? [Item(22)] : [];
                    return Task.FromResult((results, results.Count, results.Count));
                },
            });
            page.ReadScreenshotTargetsAsync = _ => Task.FromResult<IReadOnlyList<LocalAnimeTarget>>([new(11, "原作品")]);
            await page.OnNavigatedToAsync("audit-shot");
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.PendingRead;
                EditScreenshot(page);
                var dialog = await WaitForDialogAsync(page);
                var fields = Assert.IsType<StackPanel>(dialog.Content).Children;
                fields.OfType<TextBox>().Single(box => box.PlaceholderText == "输入名称搜索其他作品").Text = "搜索词";
                var search = fields.OfType<Button>().Single(button => button.Content as string == "搜索作品");
                Invoke(search);
                await WaitForLoadAsync(() => searched && search.IsEnabled);
                var noMatchNotice = fields.OfType<TextBlock>().Any(text =>
                    text.Visibility == Visibility.Visible && text.Text.Contains("没有找到", StringComparison.Ordinal));
                fields.OfType<TextBox>().Single(box => box.Header as string == "截图备注").Text = "新备注";
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await WaitForLoadAsync(() => OpenDialog(root) is null);
                await page.PendingRead;
                var saved = Assert.Single(await archive.GetScreenshotsAsync());
                Assert.Equal("新备注", saved.ContextNote);
                Assert.Equal(expectedId, saved.AnimeId);
                Assert.Equal(!hasMatch, noMatchNotice);
            }
            finally
            {
                OpenDialog(root)?.Hide();
                await DetachAsync(root, page);
                await page.PendingRead;
            }
        });

    [Fact]
    public Task ScreenshotMetadataSaveKeepsSharedAdmissionUntilCommit()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync(); var page = fixture.Archives(new Source());
            await SeedShotAsync(fixture); await page.OnNavigatedToAsync("audit-shot");
            var targets = 0; var settings = 0;
            page.ReadScreenshotTargetsAsync = _ => { targets++; return Task.FromResult<IReadOnlyList<LocalAnimeTarget>>([]); };
            page.ReadScreenshotSettingsAsync = _ => { settings++; return Task.FromResult(Settings(fixture)); };
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                EditScreenshot(page);
                var dialog = await WaitForDialogAsync(page);
                var fields = Assert.IsType<StackPanel>(dialog.Content).Children;
                fields.OfType<TextBox>().Single(t => t.Header as string == "截图备注").Text = "新备注";
                var episode = Assert.Single(fields.OfType<NumberBox>());
                Assert.Equal(Visibility.Visible, episode.Visibility);
                episode.Value = 3;
                using (var blocker = await LockDatabaseAsync(fixture))
                {
                    Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton"));
                    await WaitForLoadAsync(() => !page.PendingOperation.IsCompleted);
                    Assert.False(page.PendingOperation.IsCompleted); dialog.Hide(); await WaitForLoadAsync(() => OpenDialog(root) is null);
                    EditScreenshot(page); OpenScreenshotSettings(page);
                    Assert.Equal(1, targets); Assert.Equal(0, settings);
                }
                await page.PendingOperation; await page.PendingRead;
                var saved = Assert.Single(await new ArchiveService(fixture.Factory).GetScreenshotsAsync());
                Assert.Equal("新备注", saved.ContextNote);
                Assert.Equal(3, saved.EpisodeNumber);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; await page.PendingRead; }
        });

    private static Task SeedShotAsync(Fixture fixture)
        => new ArchiveService(fixture.Factory).InsertScreenshotAsync(new("audit-shot", Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "missing.png"),
            "fixture", DateTimeOffset.Now, "合成窗口", "fixture", 640, 480, null, null, null, null, "原备注", false));

    private static void SelectChannel(AppSettingsPage page, int index)
        => Find<Microsoft.UI.Xaml.Controls.Primitives.Selector>(
            (FrameworkElement)page.FindName("UpdateChannelCombo"), control => control.Visibility == Visibility.Visible)
            .SelectedIndex = index;

    private sealed class PausedUpdateCheck : HttpMessageHandler, IHttpClientFactory
    {
        private readonly TaskCompletionSource<string> _path = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        internal Task<string> RequestPath => _path.Task.WaitAsync(TimeSpan.FromSeconds(5));
        internal void Release() => _release.TrySetResult();

        internal async Task FinishInstalledAsync(AppSettingsPage page, string channel)
        {
            Assert.Equal($"/updates/win-x64/{channel}/release.json", await RequestPath);
            Release();
            (await WaitForDialogAsync(page)).Hide();
            await DesktopUiWork.DrainAsync();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            _path.SetResult(path);
            // 允许旧请求在页面返回后才结束。安装版模拟清单服务不可用，不发起下载。
            await _release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return path == "/updates"
                ? new HttpResponseMessage { Content = new StringContent("""
                    {"latestVersion":"1.2.3","downloadUrl":"https://example.invalid/download"}
                    """) }
                : new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
        }
    }

    private static InstalledAppContext Installed(Fixture fixture)
    {
        var root = Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "install");
        var version = Directory.CreateDirectory(InstallLayout.VersionDirectory(root, "2.1.2"));
        var app = Path.Combine(version.FullName, InstallLayout.AppFileName);
        File.WriteAllText(app, "isolated test executable; never launched");
        new InstallStateStore(root).Write(new InstallState { Current = "2.1.2" });
        return new InstalledAppContext(app);
    }
    private static Task WaitForSettingsAsync(AppSettingsPage page)
        => page.PendingActivation.WaitAsync(TimeSpan.FromSeconds(10));

    private static ScreenshotSettings Settings(Fixture fixture) => new(false, Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "shots"), false, false);
    private static void OpenScreenshotSettings(ArchivePage page) => InvokeScreenshotMenu(page, "截图设置");

    private static void EditScreenshot(ArchivePage page)
        => Invoke(Find<Button>(page, button => button.Content as string == "编辑信息"));
}
