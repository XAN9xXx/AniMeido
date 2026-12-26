using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;

namespace AniMeido.App.Controls;

public sealed class DesktopFlyoutMotion : DependencyObject
{
    public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
        "Enable", typeof(bool), typeof(DesktopFlyoutMotion), new PropertyMetadata(false, OnEnableChanged));

    public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject element, bool value) => element.SetValue(EnableProperty, value);

    private static void OnEnableChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not FrameworkElement presenter) return;
        presenter.Loaded -= OnLoaded;
        if (args.NewValue is true)
        {
            presenter.Loaded += OnLoaded;
            if (presenter.IsLoaded) Begin(presenter);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Begin((FrameworkElement)sender);

    private static bool MotionEnabled => Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled)
        && enabled is true;

    private static void Begin(FrameworkElement presenter)
    {
        if (MotionEnabled && presenter.Opacity == 1)
            _ = new DesktopFlyoutMotion(presenter);
    }

    private readonly FrameworkElement _presenter;
    private readonly BrushTransition? _hover;
    private List<(MenuFlyoutItem, Grid, Setter, TargetPropertyPath)>? _rows;
    private readonly double _from, _duration;
    private long _sample;
    private double _elapsed;

    private DesktopFlyoutMotion(FrameworkElement presenter)
    {
        _presenter = presenter;
        if (presenter is MenuFlyoutPresenter) _hover = new BrushTransition { Duration = TimeSpan.FromMilliseconds(105) };
        _sample = Stopwatch.GetTimestamp();
        Application.Current.Resources.TryGetValue("DesktopSectionMotionStyle", out var style);
        (_from, _duration) = style switch
        {
            "Paper" => (.35, 150),
            "Fluent10" => (.45, 120),
            _ => (.4, 135),
        };
        presenter.Opacity = _from;
        presenter.Unloaded += OnUnloaded;
        DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object args)
    {
        if (_sample == 0) return;
        // Presenter.Loaded 发生在菜单项首次套用模板之前。
        if (_elapsed == 0) PrepareItems();
        var now = Stopwatch.GetTimestamp();
        _elapsed += Math.Min(32, Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds);
        _sample = now;
        var t = _elapsed / _duration;
        if (t >= 1)
        {
            FinishEntry();
            if (_hover == null) Stop();
        }
        else _presenter.Opacity = _from + (1 - _from) * t * t * (3 - 2 * t);
    }

    private void PrepareItems()
    {
        if (_presenter is not MenuFlyoutPresenter menu || _hover == null) return;
        foreach (var item in menu.Items.OfType<MenuFlyoutItem>())
        {
            if (VisualTreeHelper.GetChildrenCount(item) == 0 || VisualTreeHelper.GetChild(item, 0) is not Grid surface
                || surface.BackgroundTransition != null || surface.GetBindingExpression(Panel.BackgroundProperty) == null
                || !ReferenceEquals(surface.Background, item.Background)) continue;
            // Uno 的状态 Setter 直写模板根会跳过进入过渡。保留原画刷，改走菜单项已有的背景绑定。
            var hover = VisualStateManager.GetVisualStateGroups(surface).SelectMany(group => group.States)
                .FirstOrDefault(state => state.Name == "PointerOver");
            var fill = hover?.Setters.OfType<Setter>().FirstOrDefault(s => s.Target?.Path?.Path == nameof(Panel.Background));
            if (fill?.Target is not { } original) continue;
            (_rows ??= []).Add((item, surface, fill, original));
            fill.Target = new TargetPropertyPath { Target = item, Path = new PropertyPath(nameof(Control.Background)) };
            surface.BackgroundTransition = _hover;
        }
    }

    private void RestoreItems()
    {
        if (_rows == null || _hover == null) return;
        _hover.Duration = TimeSpan.Zero;
        foreach (var (item, surface, fill, original) in _rows)
        {
            fill.Target = original;
            if (surface.BackgroundTransition != _hover) continue;
            // 清掉过渡本身不会终止已排入合成器的渐变。沿原绑定重放当前值，不替换模板绑定。
            if (item.IsLoaded && item.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue)
            {
                item.Background = null;
                item.ClearValue(Control.BackgroundProperty);
            }
            surface.BackgroundTransition = null;
        }
        _rows = null;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => Stop();

    private void OnAppearanceChanged(object? sender, EventArgs args)
    {
        if (!MotionEnabled) Stop();
    }

    private void FinishEntry()
    {
        if (_sample == 0) return;
        _sample = 0;
        CompositionTarget.Rendering -= OnRendering;
        _presenter.ClearValue(UIElement.OpacityProperty);
    }

    private void Stop()
    {
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        _presenter.Unloaded -= OnUnloaded;
        FinishEntry();
        RestoreItems();
    }
}
