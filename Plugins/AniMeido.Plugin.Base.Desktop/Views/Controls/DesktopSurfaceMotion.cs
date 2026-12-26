using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>按钮和作品卡片只在指针真正进入后启用背景过渡，首次挂载直接显示静态底色。</summary>
public sealed class DesktopSurfaceMotion : DependencyObject
{
    private static readonly DependencyProperty ActiveProperty = DependencyProperty.RegisterAttached(
        "Active", typeof(DesktopSurfaceMotion), typeof(DesktopSurfaceMotion), new PropertyMetadata(null));
    private readonly FrameworkElement _surface;
    private readonly BrushTransition _transition = new();
    private readonly Brush? _transparent;

    private DesktopSurfaceMotion(FrameworkElement surface, SolidColorBrush hover)
    {
        _surface = surface;
        // 海报的静止态原本没有画刷。用悬停色自身的透明版本，避免深色背景上闪过白边。
        if (Background(surface) == null)
        {
            var color = hover.Color;
            _transparent = new SolidColorBrush(Color.FromArgb(0, color.R, color.G, color.B));
            Paint(surface, _transparent);
        }
        surface.SetValue(ActiveProperty, this);
        SetTransition(_transition);
        surface.Unloaded += OnUnloaded;
        DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
    }

    public static void Apply(FrameworkElement surface, Brush? brush, bool pointerOver, bool pressed)
    {
        if (surface is not ContentPresenter and not Border) return;
        var motion = surface.GetValue(ActiveProperty) as DesktopSurfaceMotion;
        if (motion == null && pointerOver && surface.IsLoaded && brush is SolidColorBrush hover
            && Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled) && enabled is true)
            motion = new(surface, hover);
        if (motion != null)
        {
            motion._transition.Duration = TimeSpan.FromMilliseconds(pressed ? 60 : 120);
            brush ??= motion._transparent;
        }
        if (!ReferenceEquals(Background(surface), brush)) Paint(surface, brush);
    }

    public static void Stop(FrameworkElement surface)
    {
        if (surface.GetValue(ActiveProperty) is not DesktopSurfaceMotion motion) return;
        DesktopPresentationPreferences.AppearanceChanged -= motion.OnAppearanceChanged;
        surface.Unloaded -= motion.OnUnloaded;
        surface.ClearValue(ActiveProperty);
        if (Background(surface) is SolidColorBrush target)
        {
            // 清空 BackgroundTransition 不会取消合成器已排入的渐变。切换偏好或复用时立即落到目标色。
            motion._transition.Duration = TimeSpan.Zero;
            Paint(surface, null);
            Paint(surface, target);
            if (ReferenceEquals(target, motion._transparent)) Paint(surface, null);
        }
        motion.SetTransition(null);
    }

    private void OnAppearanceChanged(object? sender, EventArgs args) => Stop(_surface);
    private void OnUnloaded(object sender, RoutedEventArgs args) => Stop(_surface);

    private static Brush? Background(FrameworkElement surface)
        => surface is ContentPresenter presenter ? presenter.Background : ((Border)surface).Background;

    private static void Paint(FrameworkElement surface, Brush? brush)
    {
        if (surface is ContentPresenter presenter) presenter.Background = brush;
        else ((Border)surface).Background = brush;
    }

    private void SetTransition(BrushTransition? transition)
    {
        if (_surface is ContentPresenter presenter) presenter.BackgroundTransition = transition;
        else ((Border)_surface).BackgroundTransition = transition;
    }
}
