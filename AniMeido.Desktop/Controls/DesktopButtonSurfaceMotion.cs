using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using AniMeido.Plugin.Base.Views.Controls;

namespace AniMeido.App.Controls;

public sealed class DesktopButtonSurfaceMotion : DependencyObject
{
    public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
        "Enable", typeof(bool), typeof(DesktopButtonSurfaceMotion), new PropertyMetadata(false, OnEnableChanged));
    public static readonly DependencyProperty FillProperty = DependencyProperty.RegisterAttached(
        "Fill", typeof(Brush), typeof(DesktopButtonSurfaceMotion), new PropertyMetadata(null, OnFillChanged));

    public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject element, bool value) => element.SetValue(EnableProperty, value);
    public static Brush? GetFill(DependencyObject element) => (Brush?)element.GetValue(FillProperty);
    public static void SetFill(DependencyObject element, Brush? value) => element.SetValue(FillProperty, value);

    private static void OnEnableChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not FrameworkElement surface) return;
        DesktopPointerSurface.Enable(surface, args.NewValue is true);
        if (args.NewValue is false) DesktopSurfaceMotion.Stop(surface);
    }

    // Uno 的状态 Setter 直接写 Background 会跳过插值。由 Fill 接收状态刷，再交给普通背景过渡。
    private static void OnFillChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not FrameworkElement surface) return;
        if (DesktopSelectionSweep.UpdateFill(surface, (Brush?)args.NewValue)) return;
        // 侧栏的底色和活动标记一起放在 Grid 内，普通按钮直接使用模板根。
        var parent = VisualTreeHelper.GetParent(surface);
        if (parent is Grid) parent = VisualTreeHelper.GetParent(parent);
        var button = parent as ButtonBase;
        if (button is DesktopShellNavigationItem { SelectionPlate: { } plate })
        {
            plate.Background = (Brush?)args.NewValue;
            return;
        }
        DesktopSurfaceMotion.Apply(surface, (Brush?)args.NewValue,
            button?.IsPointerOver == true && GetEnable(surface), button?.IsPressed == true);
    }
}
