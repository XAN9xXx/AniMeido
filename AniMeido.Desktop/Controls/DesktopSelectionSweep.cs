using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;

namespace AniMeido.App.Controls;

/// <summary>只在真实选择时展开底色或下划线。首屏绑定、刷新计数和恢复状态都直接显示最终样式。</summary>
public sealed class DesktopSelectionSweep : DependencyObject
{
    public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
        "Enable", typeof(bool), typeof(DesktopSelectionSweep), new PropertyMetadata(false, OnEnableChanged));
    private static readonly DependencyProperty ActiveProperty = DependencyProperty.RegisterAttached(
        "Active", typeof(DesktopSelectionSweep), typeof(DesktopSelectionSweep), new PropertyMetadata(null));

    public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject element, bool enabled) => element.SetValue(EnableProperty, enabled);

    private static void OnEnableChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not ToggleButton button) return;
        button.Click -= OnClick;
        if (args.NewValue is true) button.Click += OnClick;
    }

    private static void OnClick(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton { IsChecked: true, IsLoaded: true, IsEnabled: true } button
            || button.XamlRoot?.Content is not { } root || VisualTreeHelper.GetChildrenCount(button) == 0
            || !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var on) || on is not true) return;
        var template = VisualTreeHelper.GetChild(button, 0);
        var surface = template is Grid grid
            ? grid.Children.OfType<ContentPresenter>().FirstOrDefault() : template as ContentPresenter;
        if (surface == null || !DesktopButtonSurfaceMotion.GetEnable(surface) || surface.ActualWidth <= 0) return;
        var marker = (template as Grid)?.Children.OfType<Border>().FirstOrDefault(b => b.Name == "SelectionMarker");
        if (marker == null && DesktopButtonSurfaceMotion.GetFill(surface) is not SolidColorBrush) return;
        if (DesktopInvocation.Take(button, button) is not { } contact) return;
        (surface.GetValue(ActiveProperty) as DesktopSelectionSweep)?.Stop();
        var x = root.TransformToVisual(button).TransformPoint(contact).X;
        _ = new DesktopSelectionSweep(button, surface, marker, Math.Clamp(x / button.ActualWidth, 0, 1));
    }

    private readonly ToggleButton _button;
    private readonly ContentPresenter _surface;
    private readonly LinearGradientBrush? _fill;
    private readonly Visual? _marker;
    private readonly InsetClip? _reveal;
    private readonly double _origin, _duration, _feather;
    private long _sample;
    private double _elapsed;

    private DesktopSelectionSweep(ToggleButton button, ContentPresenter surface, Border? marker, double origin)
    {
        _button = button;
        _surface = surface;
        _origin = origin;
        var resources = Application.Current.Resources;
        resources.TryGetValue("DesktopSectionMotionStyle", out var style);
        (_duration, _feather) = style switch
        {
            "Paper" => (205, 18 / surface.ActualWidth),
            "Fluent10" => (124, 3 / surface.ActualWidth),
            _ => (170, 13 / surface.ActualWidth),
        };
        if (marker != null)
        {
            _marker = ElementCompositionPreview.GetElementVisual(marker);
            if (_marker.Clip != null) return;
            _marker.Clip = _reveal = _marker.Compositor.CreateInsetClip();
        }
        else
        {
            // 标签字色会立即切到选中态，强调色按钮的远端也要托住白字。
            var outside = (SolidColorBrush)resources[style is not "Paper" && surface.Name == "Surface"
                ? "DesktopCheckedButtonPressedBrush" : "DesktopButtonPressedBrush"];
            var target = (SolidColorBrush)DesktopButtonSurfaceMotion.GetFill(surface)!;
            // Uno 下一帧才会画出渐变。终止旧的颜色过渡时先停在按下色，避免完整选中色抢先出现一帧。
            surface.Background = outside;
            DesktopSurfaceMotion.Stop(surface);
            _fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, .5), EndPoint = new Point(1, .5),
                GradientStops =
                {
                    new GradientStop { Color = outside.Color }, new GradientStop { Color = target.Color },
                    new GradientStop { Color = target.Color }, new GradientStop { Color = outside.Color },
                },
            };
        }
        surface.SetValue(ActiveProperty, this);
        surface.Unloaded += OnEnd;
        button.Unchecked += OnEnd;
        button.Indeterminate += OnEnd;
        button.IsEnabledChanged += EnabledChanged;
        DesktopPresentationPreferences.AppearanceChanged += AppearanceChanged;
        _sample = Stopwatch.GetTimestamp();
        Draw(0);
        if (_fill != null) surface.Background = _fill;
        CompositionTarget.Rendering += Render;
    }

    internal static bool UpdateFill(FrameworkElement surface, Brush? next)
    {
        // 指针已经移出时，向新的 Checked 色继续展开，不让视觉状态把半途的底色换掉。
        if (surface.GetValue(ActiveProperty) is not DesktopSelectionSweep { _fill: { } fill } sweep
            || sweep._button.IsChecked != true || next is not SolidColorBrush brush) return false;
        fill.GradientStops[1].Color = fill.GradientStops[2].Color = brush.Color;
        return true;
    }

    private void Render(object? sender, object args)
    {
        if (_sample == 0) return;
        var now = Stopwatch.GetTimestamp();
        _elapsed += Math.Min(32, Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds);
        _sample = now;
        if (_elapsed >= _duration) Stop();
        else Draw(1 - Math.Pow(1 - _elapsed / _duration, 3));
    }

    private void Draw(double progress)
    {
        var left = Math.Max(0, _origin * (1 - progress) - .036);
        var right = Math.Min(1, _origin + (1 - _origin) * progress + .036);
        if (_reveal != null)
        {
            _reveal.LeftInset = (float)left * _marker!.Size.X;
            _reveal.RightInset = (float)(1 - right) * _marker.Size.X;
        }
        else if (_fill != null)
        {
            var stops = _fill.GradientStops;
            stops[0].Offset = Math.Max(0, left - _feather);
            stops[1].Offset = left;
            stops[2].Offset = right;
            stops[3].Offset = Math.Min(1, right + _feather);
        }
    }

    private void OnEnd(object sender, RoutedEventArgs args) => Stop();
    private void EnabledChanged(object sender, DependencyPropertyChangedEventArgs args) => Stop();
    private void AppearanceChanged(object? sender, EventArgs args) => Stop();

    private void Stop()
    {
        if (_sample == 0) return;
        _sample = 0;
        CompositionTarget.Rendering -= Render;
        DesktopPresentationPreferences.AppearanceChanged -= AppearanceChanged;
        _button.IsEnabledChanged -= EnabledChanged;
        _button.Unchecked -= OnEnd;
        _button.Indeterminate -= OnEnd;
        _surface.Unloaded -= OnEnd;
        _surface.ClearValue(ActiveProperty);
        if (_marker != null && _marker.Clip == _reveal) _marker.Clip = null;
        if (_fill != null && _surface.Background == _fill)
            _surface.Background = DesktopButtonSurfaceMotion.GetFill(_surface);
    }
}
