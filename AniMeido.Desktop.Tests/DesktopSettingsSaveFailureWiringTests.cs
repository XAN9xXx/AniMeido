using AniMeido.App.Services;
using AniMeido.App.Views;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using AniMeido.Tests;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopSettingsSaveFailureWiringTests
{
    private const string Failure = "更改已生效，设置未能保存。";

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task FailedThemeWriteKeepsTheNewPaletteAndLetsTheUserRetryUntilSaved(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Light" });
            var feedback = new Grid();
            root.Children.Add(feedback);
            await using var theme = new ThemeService(store, null, () => false);
            await theme.InitializeThemeAsync(root, feedback);
            var page = fixture.AppSettings(store, theme);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var bar = ErrorBar(page);
                Assert.False(bar.IsOpen);
                Button retry;
                using (BlockWrites(fixture))
                {
                    var choice = Assert.IsType<DesktopChoice>(page.FindName("ThemeCombo"));
                    Find<Selector>(choice, item => item.Visibility == Visibility.Visible).SelectedIndex = 1;
                    Assert.Equal(ElementTheme.Light, theme.GetCurrentTheme());
                    await WaitForAsync(() => theme.HasSettingsSaveFailure);
                    Assert.Equal(ElementTheme.Dark, root.ActualTheme);
                    Assert.Equal("Light", (await store.LoadAsync()).ThemeSetting);
                    if (visual == DesktopVisualStyle.Paper)
                    {
                        Assert.False(bar.IsOpen);
                        retry = await ToastRetryAsync(feedback);
                    }
                    else
                    {
                        Assert.True(bar.IsOpen);
                        Assert.Equal(Visibility.Visible, bar.Visibility);
                        Assert.Equal(InfoBarSeverity.Error, bar.Severity);
                        Assert.False(bar.IsClosable);
                        Assert.Equal(Failure, bar.Message);
                        Assert.Empty(ToastMessages(feedback));
                        retry = Assert.IsType<Button>(page.FindName("DesktopSettingsRetryButton"));
                        Assert.Equal("重试", retry.Content);
                    }

                    var enabled = new List<bool>();
                    var token = retry.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, _) => enabled.Add(retry.IsEnabled));
                    try
                    {
                        Invoke(retry);
                        await WaitForAsync(() => enabled.Count >= 2);
                        Assert.Equal([false, true], enabled);
                    }
                    finally { retry.UnregisterPropertyChangedCallback(Control.IsEnabledProperty, token); }
                    Assert.True(theme.HasSettingsSaveFailure);
                    if (visual == DesktopVisualStyle.Paper)
                        Assert.Same(retry, await ToastRetryAsync(feedback));
                    else
                        Assert.True(bar.IsOpen);
                }

                Invoke(retry);
                await WaitForAsync(() => !theme.HasSettingsSaveFailure && !bar.IsOpen && !ToastMessages(feedback).Any());
                Assert.Equal(Visibility.Collapsed, bar.Visibility);
                Assert.Equal("Dark", (await store.LoadAsync()).ThemeSetting);
            }
            finally
            {
                await DetachAsync(root, page);
                await DesktopUiWork.DrainAsync();
                root.Children.Remove(feedback);
            }
        });

    [Fact]
    public Task UnsavedPreferencesMoveFromTheBarToOneToastAndBackAcrossReentry()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            var feedback = new Grid();
            root.Children.Add(feedback);
            await using var theme = new ThemeService(store, null, () => false);
            await theme.InitializeThemeAsync(root, feedback);
            var page = fixture.AppSettings(store, theme);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var bar = ErrorBar(page);
                using (BlockWrites(fixture))
                {
                    await Assert.ThrowsAsync<IOException>(() => theme.SetFontStyleAsync(DesktopFontStyle.Serif));
                    Assert.True(bar.IsOpen);
                    await Assert.ThrowsAsync<IOException>(() => theme.SetVisualStyleAsync(DesktopVisualStyle.Paper));
                    Assert.False(bar.IsOpen);
                    await ToastRetryAsync(feedback);
                    await DetachAsync(root, page);
                    await Assert.ThrowsAsync<IOException>(() => theme.SetVisualStyleAsync(DesktopVisualStyle.Fluent10));
                    await WaitForAsync(() => !ToastMessages(feedback).Any());
                    Assert.False(bar.IsOpen);
                    await AttachAsync(root, page);
                    await page.PendingActivation;
                    Assert.True(bar.IsOpen);
                }

                Invoke(Assert.IsType<Button>(page.FindName("DesktopSettingsRetryButton")));
                await WaitForAsync(() => !bar.IsOpen && !theme.HasSettingsSaveFailure);
                var saved = await store.LoadAsync();
                Assert.Equal("Serif", saved.FontStyle);
                Assert.Equal("Fluent10", saved.VisualStyle);
            }
            finally
            {
                await DetachAsync(root, page);
                root.Children.Remove(feedback);
            }
        });

    [Fact]
    public Task FailedReminderAndFontWritesKeepBothChoicesForSchedulingAndOneRetry()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            using var reminders = new PlanReminderCoordinator(
                new ActionCenterService(fixture.Factory), new RecordingPlanNotifications(), fixture.Navigation, initiallyEnabled: false);
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { PrivacyAccepted = true });
            await using var theme = new ThemeService(store, reminders);
            await theme.InitializeThemeAsync(root);
            try
            {
                using (BlockWrites(fixture))
                {
                    await Assert.ThrowsAsync<IOException>(() => theme.PlanReminders.SetEnabledAsync(true));
                    await Assert.ThrowsAsync<IOException>(() => theme.SetFontStyleAsync(DesktopFontStyle.Serif));
                    Assert.True(theme.HasSettingsSaveFailure);
                    Assert.True(reminders.NotificationsAvailable);
                    Assert.False((await store.LoadAsync()).ShowPlanReminders);

                    // 已经选了开关，重试排期不能再从磁盘读回旧值。
                    await reminders.SetEnabledAsync(false);
                    await theme.PlanReminders.InitializeAsync();
                    Assert.True(reminders.NotificationsAvailable);
                    Assert.True(theme.HasSettingsSaveFailure);
                }

                Assert.True(await theme.RetrySettingsSaveAsync());
                Assert.False(theme.HasSettingsSaveFailure);
                var saved = await store.LoadAsync();
                Assert.True(saved.ShowPlanReminders);
                Assert.Equal("Serif", saved.FontStyle);
                Assert.True(saved.PrivacyAccepted);
            }
            finally { await theme.PlanReminders.SetEnabledAsync(false); }
        });

    private static InfoBar ErrorBar(AppSettingsPage page)
        => Assert.IsType<InfoBar>(page.FindName("DesktopSettingsSaveFailure"));

    private static IEnumerable<TextBlock> ToastMessages(Grid host)
        => Descendants(host).OfType<TextBlock>().Where(text => text.Text == Failure);

    private static async Task<Button> ToastRetryAsync(Grid host)
    {
        await WaitForAsync(() => ToastMessages(host).Any());
        Assert.Single(ToastMessages(host));
        return Assert.Single(Descendants(host).OfType<Button>(), b => Equals(b.Content, "重试"));
    }

    // 只独占临时写入文件，保留旧设置可读取；释放句柄后由同一个按钮重试。
    private static FileStream BlockWrites(Fixture fixture) => new(
        Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "desktop-settings.json.tmp"),
        FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
}
