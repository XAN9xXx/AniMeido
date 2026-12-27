using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Numerics;
using Windows.Foundation;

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
        if (presenter is FlyoutPresenter or MenuFlyoutPresenter)
        {
            DesktopInvocation.Attach(presenter);
            presenter.Unloaded += DetachInput;
        }
        if (MotionEnabled && presenter.Opacity == 1)
            _ = new DesktopFlyoutMotion(presenter);
    }

    private static void DetachInput(object sender, RoutedEventArgs args)
    {
        var presenter = (FrameworkElement)sender;
        presenter.Unloaded -= DetachInput;
        DesktopInvocation.Detach(presenter);
    }

    private readonly FrameworkElement _presenter;
    private readonly BrushTransition? _hover;
    private List<(MenuFlyoutItem, Grid, Setter, TargetPropertyPath)>? _rows;
    private readonly double _from, _duration;
    private readonly Point? _origin;
    private readonly Vector2 _inset;
    private Visual? _visual;
    private InsetClip? _aperture;
    private Vector2 _pivot;
    private long _sample;
    private double _elapsed;

    private DesktopFlyoutMotion(FrameworkElement presenter)
    {
        _presenter = presenter;
        _origin = DesktopInvocation.Take(presenter, DesktopChoicePopupMotion.OwnerOf(presenter));
        if (presenter is MenuFlyoutPresenter) _hover = new BrushTransition { Duration = TimeSpan.FromMilliseconds(105) };
        _sample = Stopwatch.GetTimestamp();
        Application.Current.Resources.TryGetValue("DesktopSectionMotionStyle", out var style);
        (_from, _duration, _inset) = style switch
        {
            "Paper" => (.35, 165, new Vector2(.23f, .46f)),
            "Fluent10" => (.45, 120, new Vector2(.08f, .24f)),
            _ => (.4, 145, new Vector2(.16f, .35f)),
        };
        presenter.Opacity = _from;
        if (_origin != null) presenter.LayoutUpdated += OnPlaced;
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
        else
        {
            _presenter.Opacity = _from + (1 - _from) * t * t * (3 - 2 * t);
            if (_origin != null)
            {
                if (_visual == null) Place();
                Draw(t);
            }
        }
    }

    private void OnPlaced(object? sender, object args)
    {
        if (_sample == 0) return;
        Place();
        Draw(_elapsed / _duration);
    }

    private void Place()
    {
        if (_presenter.XamlRoot?.Content is not { } root || _presenter.ActualWidth <= 0 || _presenter.ActualHeight <= 0
            || _origin is not { } origin) return;
        if (_visual == null)
        {
            _visual = ElementCompositionPreview.GetElementVisual(_presenter);
            if (_visual.Clip != null) return;
            _aperture = _visual.Compositor.CreateInsetClip();
            _visual.Clip = _aperture;
        }
        // 下拉框可能向上翻转，原生列表也可能覆盖输入框。把真实触点投到最终矩形，不假设固定方向。
        var point = root.TransformToVisual(_presenter).TransformPoint(origin);
        _pivot = new Vector2((float)Math.Clamp(point.X, 0, _presenter.ActualWidth),
            (float)Math.Clamp(point.Y, 0, _presenter.ActualHeight));
    }

    private void Draw(double progress)
    {
        if (_aperture == null) return;
        // Uno 的合成缩放也影响 TransformToVisual，干扰列表的二次定位。只裁切画面，不缩放文字或移动列表。
        var size = new Vector2((float)_presenter.ActualWidth, (float)_presenter.ActualHeight);
        var delta = Vector2.Min(_inset, new Vector2(44, 72) / size) * (float)Math.Pow(1 - progress, 3);
        _aperture.LeftInset = _pivot.X * delta.X;
        _aperture.TopInset = _pivot.Y * delta.Y;
        _aperture.RightInset = (size.X - _pivot.X) * delta.X;
        _aperture.BottomInset = (size.Y - _pivot.Y) * delta.Y;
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
            DesktopPointerSurface.Enable(surface, true);
        }
    }

    private void RestoreItems()
    {
        if (_rows == null || _hover == null) return;
        _hover.Duration = TimeSpan.Zero;
        foreach (var (item, surface, fill, original) in _rows)
        {
            DesktopPointerSurface.Enable(surface, false);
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
        _presenter.LayoutUpdated -= OnPlaced;
        if (_visual != null && _aperture != null && _visual.Clip == _aperture) _visual.Clip = null;
        _visual = null;
        _aperture = null;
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
