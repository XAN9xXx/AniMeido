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
    private readonly DesktopPlanReminderSettings _planReminders;
    private readonly SemaphoreSlim _changes = new(1, 1);
    private readonly DesktopThemeLayer _themeLayer;
    private readonly Func<bool> _readAnimationsEnabled;
    private bool _systemAnimationsEnabled;
    private DesktopAppearanceEditor _appearance;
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
        _planReminders = new DesktopPlanReminderSettings(reminders, settings, _changes,
            () => _root is null ? null : CurrentAppearance.ShowPlanReminders, PresentPlanReminderFailure);
        _readAnimationsEnabled = readAnimationsEnabled;
        _appearance = CreateEditor(new());
        _themeLayer = new DesktopThemeLayer(Application.Current.Resources);
    }

    public event EventHandler<ElementTheme>? ThemeChanged;
    public event EventHandler<DesktopAppearance>? AppearanceChanged;
    internal event EventHandler? SettingsSaveStateChanged;
    internal bool HasSettingsSaveFailure => _settingsSaveFailed;
    public DesktopAppearance CurrentAppearance => _appearance.Current;

    public async Task InitializeThemeAsync(FrameworkElement rootElement, Grid? feedbackHost = null)
    {
        ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
        await _changes.WaitAsync();
        try
        {
            var saved = await _settings.LoadAsync();
            _appearance.Changed -= OnAppearanceChanged;
            _appearance = CreateEditor(new(
                Parse(saved.VisualStyle, DesktopVisualStyle.Fluent11),
                Parse(saved.FontStyle, DesktopFontStyle.System),
                Parse(saved.CatalogCardStyle, DesktopCatalogCardStyle.Cover),
                saved.ShowPlanReminders));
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
            if (_planReminders.HasFailure)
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
        => ObserveSettingsSaveAsync(_appearance.UpdateAsync(value => value with { VisualStyle = style }));

    public Task SetFontStyleAsync(DesktopFontStyle style)
        => ObserveSettingsSaveAsync(_appearance.UpdateAsync(value => value with { FontStyle = style }));

    public Task SetCatalogCardStyleAsync(DesktopCatalogCardStyle style)
        => ObserveSettingsSaveAsync(_appearance.UpdateAsync(value => value with { CatalogCards = style }));

    public async Task SetPlanRemindersAsync(bool enabled)
    {
        var save = ObserveSettingsSaveAsync(_appearance.UpdateAsync(value => value with { ShowPlanReminders = enabled }));
        await _planReminders.SetEnabledAsync(enabled, save);
    }

    internal Task InitializePlanRemindersAsync(CancellationToken cancellationToken = default)
        => _planReminders.InitializeAsync(cancellationToken);

    internal void ReportPlanReminderFailure() => _planReminders.SetFailure(true);

    private void PresentPlanReminderFailure(bool failed)
    {
        if (failed)
            _toasts?.Show(PlanReminderFailureMessage, true, CurrentAppearance.VisualStyle, _themeLayer.Resources, _planReminders.RetryAsync);
        else
            _toasts?.Dismiss(PlanReminderFailureMessage, error: true);
    }

    internal async Task<bool> RetrySettingsSaveAsync()
    {
        try
        {
            var appearance = _appearance.RetrySaveAsync();
            var theme = SaveThemeAsync(_theme);
            await Task.WhenAll(appearance, theme);
            if (!_appearance.HasUnsavedChanges && _savedTheme == _theme)
                SetSettingsSaveFailure(false);
            return !_settingsSaveFailed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Serilog.Log.Error(ex, "重试保存桌面设置失败");
            SetSettingsSaveFailure(_appearance.HasUnsavedChanges || _savedTheme != _theme);
            return false;
        }
    }

    private async Task ObserveSettingsSaveAsync(Task save)
    {
        try
        {
            await save;
            if (!_appearance.HasUnsavedChanges && _savedTheme == _theme)
                SetSettingsSaveFailure(false);
        }
        catch
        {
            SetSettingsSaveFailure(_appearance.HasUnsavedChanges || _savedTheme != _theme);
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

    private DesktopAppearanceEditor CreateEditor(DesktopAppearance initial)
    {
        var editor = new DesktopAppearanceEditor(initial, async (value, token) =>
        {
            await _settings.UpdateAsync(settings => settings with
            {
                VisualStyle = value.VisualStyle.ToString(),
                FontStyle = value.FontStyle.ToString(),
                CatalogCardStyle = value.CatalogCards.ToString(),
                ShowPlanReminders = value.ShowPlanReminders,
            }, token);
        });
        editor.Changed += OnAppearanceChanged;
        return editor;
    }

    private async Task DetachAsync()
    {
        await _appearance.StopAsync();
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
            _appearance.Changed -= OnAppearanceChanged;
            ThemeChanged = null;
            AppearanceChanged = null;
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

    private void OnAppearanceChanged(object? sender, DesktopAppearance appearance)
    {
        // 提醒与外观共用保存队列，单独切换提醒不需要重建全局主题资源。
        if (_appliedAppearance is { } previous && (previous with { ShowPlanReminders = appearance.ShowPlanReminders }) == appearance)
            ApplyPresentationPreferences(appearance);
        else
            Apply();
        SetSettingsSaveFailure(_settingsSaveFailed);
        AppearanceChanged?.Invoke(this, appearance);
    }

    private void ApplyPresentationPreferences(DesktopAppearance appearance)
    {
        _appliedAppearance = appearance;
        DesktopPresentationPreferences.Apply(
            appearance.CatalogCards == DesktopCatalogCardStyle.Detailed,
            appearance.ShowPlanReminders);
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
            var appearance = CurrentAppearance;
            _themeLayer.Apply(appearance, dark, _systemAnimationsEnabled);
            ApplyPresentationPreferences(appearance);
            DesktopFeedback.Requested -= ShowDesktopFeedback;
            if (appearance.VisualStyle == DesktopVisualStyle.Paper)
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

    private static T Parse<T>(string value, T fallback) where T : struct, Enum
        => Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed) ? parsed : fallback;
}
