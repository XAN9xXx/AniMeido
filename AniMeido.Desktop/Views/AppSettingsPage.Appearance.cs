using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.App.Views;

public sealed partial class AppSettingsPage
{
    private bool _syncingAppearance;
    private bool _appearanceSubscribed;
    private bool _retryingSettingsSave;
    private int _pendingAppearanceChanges;

    internal void SetDesktopSection(string section)
    {
        AppearanceSection.Visibility = section == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        WindowSection.Visibility = section == "window" ? Visibility.Visible : Visibility.Collapsed;
        PluginSection.Visibility = section == "plugins" ? Visibility.Visible : Visibility.Collapsed;
        AboutSection.Visibility = section == "about" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAppearanceLoaded(object sender, RoutedEventArgs args)
    {
        if (!_appearanceSubscribed)
        {
            _themeService.PreferencesChanged += OnPreferencesChanged;
            _themeService.SettingsSaveStateChanged += OnSettingsSaveStateChanged;
            _appearanceSubscribed = true;
        }
        SynchronizeAppearance();
    }

    private void OnAppearanceUnloaded(object sender, RoutedEventArgs args)
    {
        if (_appearanceSubscribed)
        {
            _themeService.PreferencesChanged -= OnPreferencesChanged;
            _themeService.SettingsSaveStateChanged -= OnSettingsSaveStateChanged;
            _appearanceSubscribed = false;
        }
    }

    private void OnPreferencesChanged(object? sender, EventArgs args)
    {
        if (_pendingAppearanceChanges == 0)
            SynchronizeAppearance();
        else
            RefreshSettingsSaveFailure();
    }

    private void OnSettingsSaveStateChanged(object? sender, EventArgs args)
    {
        if (IsLoaded)
            RefreshSettingsSaveFailure();
    }

    private void RefreshSettingsSaveFailure()
    {
        var visible = _themeService.HasSettingsSaveFailure
            && _themeService.CurrentAppearance.VisualStyle != DesktopVisualStyle.Paper;
        DesktopSettingsSaveFailure.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        DesktopSettingsSaveFailure.IsOpen = visible;
        DesktopSettingsRetryButton.IsEnabled = !_retryingSettingsSave;
    }

    private void SynchronizeAppearance()
    {
        _syncingAppearance = true;
        try
        {
            var appearance = _themeService.CurrentAppearance;
            ThemeCombo.SelectedIndex = _themeService.GetCurrentTheme() switch
            {
                ElementTheme.Light => 0,
                ElementTheme.Dark => 1,
                _ => 2,
            };
            VisualStyleChoice.SelectedIndex = (int)appearance.VisualStyle;
            FontStyleChoice.SelectedIndex = DesktopAppearanceFont.ToChoiceIndex(appearance.FontStyle);
            CatalogCardsChoice.SelectedIndex = (int)appearance.CatalogCards;
            PlanRemindersToggle.IsOn = _themeService.Preferences.ShowPlanReminders;
        }
        finally
        {
            _syncingAppearance = false;
        }
        RefreshSettingsSaveFailure();
    }

    private async void OnDesktopThemeSelectionChanged(object sender, SelectionChangedEventArgs args)
        => await ApplyChoiceAsync(ThemeCombo.SelectedIndex, index => _themeService.SetThemeAsync(index switch
        {
            0 => ElementTheme.Light,
            1 => ElementTheme.Dark,
            _ => ElementTheme.Default,
        }));

    private async void OnRetryDesktopSettingsSave(object sender, RoutedEventArgs args)
    {
        if (_retryingSettingsSave || !IsLoaded)
            return;
        _retryingSettingsSave = true;
        DesktopSettingsRetryButton.IsEnabled = false;
        try
        {
            await _themeService.RetrySettingsSaveAsync();
        }
        finally
        {
            _retryingSettingsSave = false;
            if (IsLoaded)
                SynchronizeAppearance();
        }
    }

    private async void OnVisualStyleChanged(object sender, SelectionChangedEventArgs args)
        => await ApplyChoiceAsync(VisualStyleChoice.SelectedIndex, index =>
            _themeService.SetVisualStyleAsync((DesktopVisualStyle)index));

    private async void OnFontStyleChanged(object sender, SelectionChangedEventArgs args)
        => await ApplyChoiceAsync(FontStyleChoice.SelectedIndex, index =>
            _themeService.SetFontStyleAsync(DesktopAppearanceFont.FromChoiceIndex(index)));

    private async void OnCatalogCardsChanged(object sender, SelectionChangedEventArgs args)
        => await ApplyChoiceAsync(CatalogCardsChoice.SelectedIndex, index =>
            _themeService.SetCatalogCardStyleAsync((DesktopCatalogCardStyle)index));

    private async Task ApplyChoiceAsync(int selectedIndex, Func<int, Task> apply)
    {
        if (_syncingAppearance || !IsLoaded || selectedIndex < 0)
            return;

        // 先记下本次选择，等原生弹出层关闭再替换主题或模板。
        await Task.Yield();
        if (IsLoaded)
            await ChangeAppearanceAsync(() => apply(selectedIndex));
    }

    private async void OnPlanRemindersChanged(object sender, RoutedEventArgs args)
    {
        if (_syncingAppearance || !IsLoaded)
            return;
        var visible = PlanRemindersToggle.IsOn;
        await ChangeAppearanceAsync(() => _themeService.PlanReminders.SetEnabledAsync(visible), "补番提醒");
    }

    private async Task ChangeAppearanceAsync(Func<Task> change, string setting = "桌面外观")
    {
        ++_pendingAppearanceChanges;
        try
        {
            var task = change();
            DesktopUiWork.Track(task);
            await task;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException
            or InvalidOperationException)
        {
            Serilog.Log.Error(ex, "更新{Setting}设置失败", setting);
        }
        finally
        {
            --_pendingAppearanceChanges;
            if (_pendingAppearanceChanges == 0 && IsLoaded)
                SynchronizeAppearance();
        }
    }
}
