using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>编辑器需要先读数据。位置随这一次请求传给弹窗，不延长整个窗口的点击记录。</summary>
public sealed class DesktopDialogAnchor : DependencyObject
{
    private static readonly DependencyProperty AnchorProperty = DependencyProperty.RegisterAttached(
        "Anchor", typeof(DesktopDialogAnchor), typeof(DesktopDialogAnchor), new PropertyMetadata(null));

    private readonly XamlRoot _window;
    private readonly Point _center;

    private DesktopDialogAnchor(XamlRoot window, Point center) => (_window, _center) = (window, center);

    internal static DesktopDialogAnchor? Capture(object trigger)
    {
        if (trigger is not FrameworkElement { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0, XamlRoot: { } window } button
            || !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var on) || on is not true) return null;
        var center = button.TransformToVisual(window.Content).TransformPoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
        return new(window, center);
    }

    internal void Bind(ContentDialog dialog) => dialog.SetValue(AnchorProperty, this);

    public static Point? Take(ContentDialog dialog)
    {
        if (dialog.GetValue(AnchorProperty) is not DesktopDialogAnchor anchor) return null;
        dialog.ClearValue(AnchorProperty);
        return anchor._window == dialog.XamlRoot ? anchor._center : null;
    }
}
