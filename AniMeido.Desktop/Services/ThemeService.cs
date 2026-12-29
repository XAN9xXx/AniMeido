using AniMeido.App.Controls;
using AniMeido.App.Themes;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.ViewManagement;

namespace AniMeido.App.Services;

public sealed class ThemeService : IAsyncDisposable
{
    private readonly DesktopSettingsStore _settings;
    private readonly SemaphoreSlim _changes = new(1, 1);
    private readonly DesktopThemeLayer _themeLayer;
    private readonly Func<bool> _readAnimationsEnabled;
    private bool _systemAnimationsEnabled;
    private DesktopPreferenceEditor _preferences;
    private FrameworkElement? _root;
    private DesktopToastPresenter? _toasts;
    private ElementTheme _theme = ElementTheme.Default;
    private ElementTheme _savedTheme = ElementTheme.Default;
    private bool _settingsSaveFailed;
    private DesktopAppearance? _appliedAppearance;
    private const string SettingsSaveFailureMessage = "更改已生效，设置未能保存。";
    private const string PlanReminderFailureMessage = "补番提醒尚未完成，请重试。";
    private Task? _disposeTask;
    private bool _applying;
    private bool? _appliedDark;

    public ThemeService(DesktopSettingsStore settings, PlanReminderCoordinator? reminders = null)
        : this(settings, reminders, ReadMotionPreference())
    {
    }

    internal ThemeService(DesktopSettingsStore settings, PlanReminderCoordinator? reminders, Func<bool> readAnimationsEnabled)
    {
        _settings = settings;
        _readAnimationsEnabled = readAnimationsEnabled;
        _preferences = CreateEditor(new());
        PlanReminders = new DesktopPlanReminderSettings(reminders, settings, _changes,
            () => _root is null ? null : Preferences.ShowPlanReminders,
            enabled => ObserveSettingsSaveAsync(_preferences.SetPlanRemindersAsync(enabled)),
            PresentPlanReminderFailure);
        _themeLayer = new DesktopThemeLayer(Application.Current.Resources);
    }

    public event EventHandler<ElementTheme>? ThemeChanged;
    internal event EventHandler? PreferencesChanged;
    internal event EventHandler? SettingsSaveStateChanged;
    internal bool HasSettingsSaveFailure => _settingsSaveFailed;
    internal DesktopPlanReminderSettings PlanReminders { get; }
    internal DesktopPreferences Preferences => _preferences.Current;
    public DesktopAppearance CurrentAppearance => Preferences.Appearance;

    public async Task InitializeThemeAsync(FrameworkElement rootElement, Grid? feedbackHost = null)
    {
        ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
        await _changes.WaitAsync();
        try
        {
            var saved = await _settings.LoadAsync();
            _preferences.Changed -= OnPreferencesChanged;
            _preferences = CreateEditor(DesktopPreferences.From(saved));
            if (_root != null)
            {
                _root.ActualThemeChanged -= OnActualThemeChanged;
                DesktopInvocation.Detach(_root);
            }
            _root = rootElement;
            _root.ActualThemeChanged += OnActualThemeChanged;
            DesktopInvocation.Attach(_root);
            _systemAnimationsEnabled = _readAnimationsEnabled();
            if ((feedbackHost ?? rootElement as Grid) is { } grid)
                _toasts = new DesktopToastPresenter(grid);
            _theme = saved.ThemeSetting switch
            {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
            _savedTheme = _theme;
            Apply();
            if (PlanReminders.HasFailure)
                PresentPlanReminderFailure(true);
        }
        finally
        {
            _changes.Release();
        }
    }

    public Task SetThemeAsync(ElementTheme theme)
    {
        ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
        _theme = theme;
        Apply();
        return ObserveSettingsSaveAsync(SaveThemeAsync(theme));
    }

    private async Task SaveThemeAsync(ElementTheme theme)
    {
        await _changes.WaitAsync();
        try
        {
            await _settings.UpdateAsync(value => value with { ThemeSetting = theme.ToString() });
            _savedTheme = theme;
        }
        finally
        {
            _changes.Release();
        }
    }

    public ElementTheme GetCurrentTheme() => _theme;

    internal void ShowFeedback(string message, bool error = false)
        => _toasts?.Show(message, error, CurrentAppearance.VisualStyle, _themeLayer.Resources);

    public Task SetVisualStyleAsync(DesktopVisualStyle style)
        => ObserveSettingsSaveAsync(_preferences.UpdateAppearanceAsync(value => value with { VisualStyle = style }));

    public Task SetFontStyleAsync(DesktopFontStyle style)
        => ObserveSettingsSaveAsync(_preferences.UpdateAppearanceAsync(value => value with { FontStyle = style }));

    public Task SetCatalogCardStyleAsync(DesktopCatalogCardStyle style)
        => ObserveSettingsSaveAsync(_preferences.UpdateAppearanceAsync(value => value with { CatalogCards = style }));

    private void PresentPlanReminderFailure(bool failed)
    {
        if (failed)
            _toasts?.Show(PlanReminderFailureMessage, true, CurrentAppearance.VisualStyle, _themeLayer.Resources, PlanReminders.RetryAsync);
        else
            _toasts?.Dismiss(PlanReminderFailureMessage, error: true);
    }

    internal async Task<bool> RetrySettingsSaveAsync()
    {
        try
        {
            var preferences = _preferences.RetrySaveAsync();
            var theme = SaveThemeAsync(_theme);
            await Task.WhenAll(preferences, theme);
            if (!_preferences.HasUnsavedChanges && _savedTheme == _theme)
                SetSettingsSaveFailure(false);
            return !_settingsSaveFailed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Serilog.Log.Error(ex, "重试保存桌面设置失败");
            SetSettingsSaveFailure(_preferences.HasUnsavedChanges || _savedTheme != _theme);
            return false;
        }
    }

    private async Task ObserveSettingsSaveAsync(Task save)
    {
        try
        {
            await save;
            if (!_preferences.HasUnsavedChanges && _savedTheme == _theme)
                SetSettingsSaveFailure(false);
        }
        catch
        {
            SetSettingsSaveFailure(_preferences.HasUnsavedChanges || _savedTheme != _theme);
            throw;
        }
    }

    private void SetSettingsSaveFailure(bool failed)
    {
        _settingsSaveFailed = failed;
        if (!failed || CurrentAppearance.VisualStyle != DesktopVisualStyle.Paper)
            _toasts?.Dismiss(SettingsSaveFailureMessage, error: true);
        else if (CurrentAppearance.VisualStyle == DesktopVisualStyle.Paper)
            _toasts?.Show(SettingsSaveFailureMessage, true, CurrentAppearance.VisualStyle, _themeLayer.Resources, RetrySettingsSaveAsync);
        SettingsSaveStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public ValueTask DisposeAsync() => new(_disposeTask ??= DetachAsync());

    private DesktopPreferenceEditor CreateEditor(DesktopPreferences initial)
    {
        var editor = new DesktopPreferenceEditor(initial, (value, token) => _settings.UpdateAsync(value.ApplyTo, token));
        editor.Changed += OnPreferencesChanged;
        return editor;
    }

    private async Task DetachAsync()
    {
        await _preferences.StopAsync();
        await _changes.WaitAsync();
        try
        {
            if (_root is not null)
            {
                _root.ActualThemeChanged -= OnActualThemeChanged;
                DesktopInvocation.Detach(_root);
            }
            DesktopFeedback.Requested -= ShowDesktopFeedback;
            _toasts?.Dispose();
            _toasts = null;
            _root = null;
            _preferences.Changed -= OnPreferencesChanged;
            ThemeChanged = null;
            PreferencesChanged = null;
            SettingsSaveStateChanged = null;
        }
        finally
        {
            _changes.Release();
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_applying && _appliedDark != (sender.ActualTheme == ElementTheme.Dark))
            Apply();
    }

    private void OnPreferencesChanged(object? sender, DesktopPreferences preferences)
    {
        if (_appliedAppearance == preferences.Appearance)
            ApplyPresentationPreferences(preferences);
        else
            Apply();
        SetSettingsSaveFailure(_settingsSaveFailed);
        PreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyPresentationPreferences(DesktopPreferences preferences)
    {
        _appliedAppearance = preferences.Appearance;
        DesktopPresentationPreferences.Apply(
            preferences.Appearance.CatalogCards == DesktopCatalogCardStyle.Detailed,
            preferences.ShowPlanReminders);
    }

    internal void RefreshSystemMotionPreference()
    {
        if (_root is null || _disposeTask is not null)
            return;
        // 从系统设置返回时重新读取；仅变化时通知活动动画，避免切窗时重复遍历整页。
        var enabled = _readAnimationsEnabled();
        if (enabled == _systemAnimationsEnabled)
            return;
        _systemAnimationsEnabled = enabled;
        _themeLayer.ApplyMotion(CurrentAppearance.VisualStyle, enabled);
        DesktopPresentationPreferences.NotifyAppearanceChanged();
        ThemeChanged?.Invoke(this, _theme);
    }

    private static Func<bool> ReadMotionPreference()
    {
        var settings = new UISettings();
        return () => settings.AnimationsEnabled;
    }

    private void Apply()
    {
        if (_root is null || _applying)
            return;
        _applying = true;
        try
        {
            _root.RequestedTheme = _theme;
            var dark = _root.ActualTheme == ElementTheme.Dark;
            _appliedDark = dark;
            var preferences = Preferences;
            _themeLayer.Apply(preferences.Appearance, dark, _systemAnimationsEnabled);
            ApplyPresentationPreferences(preferences);
            DesktopFeedback.Requested -= ShowDesktopFeedback;
            if (preferences.Appearance.VisualStyle == DesktopVisualStyle.Paper)
                DesktopFeedback.Requested += ShowDesktopFeedback;
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            ThemeChanged?.Invoke(this, _theme);
        }
        finally
        {
            _applying = false;
        }
    }

    private void ShowDesktopFeedback(string message, bool error) => ShowFeedback(message, error);
}
