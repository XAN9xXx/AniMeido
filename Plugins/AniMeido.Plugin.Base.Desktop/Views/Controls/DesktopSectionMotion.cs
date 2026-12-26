using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>页内分区的短入场，只作用于专用正文容器，不参与数据加载或导航。</summary>
public sealed class DesktopSectionMotion
{
    private FrameworkElement? _host;
    private CompositeTransform? _transform;
    private long _sample;
    private double _elapsed;
    private double _x;
    private double _y;
    private double _shrink;

    public void Play(FrameworkElement host, bool backward = false)
    {
        var resources = Application.Current.Resources;
        if (!host.IsLoaded || !resources.TryGetValue("DesktopMotionEnabled", out var enabled) || enabled is not true
            || !resources.TryGetValue("DesktopSectionMotionStyle", out var style))
        {
            Stop();
            return;
        }
        if (host == _host) return;
        if (_host != null)
        {
            // 搜索范围切换会换掉正文容器。交给新容器同一个变换和相位，不从另一侧再次入场。
            Detach(_host);
        }
        else
        {
            _x = style is "Paper" ? (backward ? -18 : 18) : 0;
            _y = style is "Fluent11" ? 14 : 0;
            _shrink = style is "Fluent10" ? .025 : 0;
            if (_x == 0 && _y == 0 && _shrink == 0) return;
            _transform = new CompositeTransform();
            _elapsed = 0;
            _sample = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnRendering;
            DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
        }
        _host = host;
        host.RenderTransformOrigin = new Point(.5, .5);
        host.RenderTransform = _transform;
        host.Unloaded += OnUnloaded;
        Apply();
    }

    private void OnRendering(object? sender, object args)
    {
        if (_host == null) return;
        var now = Stopwatch.GetTimestamp();
        _elapsed += Math.Min(32, Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds);
        _sample = now;
        if (_elapsed >= 210) Stop();
        else Apply();
    }

    private void Apply()
    {
        var t = 1 - _elapsed / 210;
        var remaining = t * t * t;
        _transform!.TranslateX = _x * remaining;
        _transform.TranslateY = _y * remaining;
        _transform.ScaleX = _transform.ScaleY = 1 - _shrink * remaining;
        _host!.Opacity = _x != 0 ? 1 : 1 - .22 * remaining;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => Stop();
    private void OnAppearanceChanged(object? sender, EventArgs args) => Stop();

    private void Detach(FrameworkElement host)
    {
        host.Unloaded -= OnUnloaded;
        host.ClearValue(UIElement.RenderTransformProperty);
        host.ClearValue(UIElement.RenderTransformOriginProperty);
        host.ClearValue(UIElement.OpacityProperty);
    }

    internal void Stop()
    {
        if (_host == null) return;
        CompositionTarget.Rendering -= OnRendering;
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        Detach(_host);
        _transform = null;
        _host = null;
    }
}
