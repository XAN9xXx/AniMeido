using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Numerics;
using Windows.UI;

namespace AniMeido.App.Controls;

/// <summary>模板内的局部光和按压。只变换显示层，不缩小控件的命中范围或重排内容。</summary>
internal sealed class DesktopPointerSurface : DependencyObject
{
    private static readonly DependencyProperty ActiveProperty = DependencyProperty.RegisterAttached(
        "Active", typeof(DesktopPointerSurface), typeof(DesktopPointerSurface), new PropertyMetadata(null));

    internal static void Enable(FrameworkElement surface, bool enabled)
    {
        if (enabled) surface.PointerEntered += Enter;
        else
        {
            surface.PointerEntered -= Enter;
            (SurfaceOf(surface)?.GetValue(ActiveProperty) as DesktopPointerSurface)?.Stop();
        }
    }

    // 原生按钮和自定义封面保留各自的模板。只变换模板根，不动外层按钮。
    private static FrameworkElement? SurfaceOf(FrameworkElement element)
        => element is not Control ? element
            : VisualTreeHelper.GetChildrenCount(element) > 0 && VisualTreeHelper.GetChild(element, 0) is FrameworkElement root
                && !DesktopButtonSurfaceMotion.GetEnable(root) ? root : null;

    private static void Enter(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse
            || SurfaceOf((FrameworkElement)sender) is not { IsLoaded: true } surface
            || !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var on) || on is not true) return;
        var state = surface.GetValue(ActiveProperty) as DesktopPointerSurface;
        if (state == null)
        {
            var parent = VisualTreeHelper.GetParent(surface);
            if (parent is Grid) parent = VisualTreeHelper.GetParent(parent);
            if (parent is not Control { IsEnabled: true } owner) return;
            // 仅供排版的外层容器不能和里面的海报一起响应，进入时只判断一次。
            if (owner is ListViewItem or GridViewItem)
            {
                if (ItemsControl.ItemsControlFromItemContainer(owner) is not ListViewBase list
                    || !list.IsItemClickEnabled && list.SelectionMode == ListViewSelectionMode.None) return;
            }
            state = new DesktopPointerSurface(surface, owner);
        }
        state._over = true;
        state.Move(sender, args);
    }

    private readonly FrameworkElement _surface;
    private readonly Control _owner;
    private readonly Visual _visual;
    private readonly Vector3 _center;
    private readonly ShapeVisual _light;
    private readonly CompositionRoundedRectangleGeometry _outline;
    private readonly CompositionRadialGradientBrush _edge;
    private readonly CompositionRadialGradientBrush? _wash;
    private readonly float _depth;
    private readonly double _rate;
    private Vector2 _point, _contact;
    private DampedAxis _pressure, _brightness;
    private bool _over, _held;
    private double _pulse;
    private long _sample;

    private DesktopPointerSurface(FrameworkElement surface, Control owner)
    {
        _surface = surface;
        _owner = owner;
        _visual = ElementCompositionPreview.GetElementVisual(surface);
        _center = _visual.CenterPoint;
        var compositor = _visual.Compositor;
        _light = compositor.CreateShapeVisual();
        _light.Opacity = 0;
        _outline = compositor.CreateRoundedRectangleGeometry();
        _outline.Offset = new Vector2(1.75f);
        var shape = compositor.CreateSpriteShape(_outline);
        var resources = Application.Current.Resources;
        resources.TryGetValue("DesktopSectionMotionStyle", out var style);
        (_depth, var reach, _rate) = style switch
        {
            "Fluent10" => (.013f, 50, .089),
            "Fluent11" => (.024f, 67, .073),
            _ => (.032f, 78, .062),
        };
        var accent = ((SolidColorBrush)resources["DesktopAccentBrush"]).Color;
        var ink = owner.Foreground is SolidColorBrush { Color: { R: > 210, G: > 210, B: > 210 } }
            ? Color.FromArgb(255, 255, 255, 255) : accent;
        _edge = Gradient(ink, style is "Fluent10" ? (byte)180 : (byte)110);
        shape.StrokeBrush = _edge;
        shape.StrokeThickness = style is "Fluent10" ? 1.5f : 1;
        if (style is not "Fluent10")
            shape.FillBrush = _wash = Gradient(ink, style is "Paper" ? (byte)26 : (byte)20, halo: true);
        _light.Shapes.Add(shape);
        ElementCompositionPreview.SetElementChildVisual(surface, _light);

        surface.SetValue(ActiveProperty, this);
        surface.Unloaded += Unloaded;
        owner.IsEnabledChanged += EnabledChanged;
        owner.PointerExited += Exit;
        owner.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Move), true);
        owner.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Press), true);
        owner.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Release), true);
        owner.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(Exit), true);
        owner.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(Release), true);
        DesktopPresentationPreferences.AppearanceChanged += AppearanceChanged;

        CompositionRadialGradientBrush Gradient(Color color, byte alpha, bool halo = false)
        {
            var brush = compositor.CreateRadialGradientBrush();
            brush.MappingMode = CompositionMappingMode.Absolute;
            // 两三个字的快捷菜单也要留出能辨认选中底色的区域。
            brush.EllipseRadius = owner is MenuFlyoutItem
                ? Vector2.Min(new Vector2(reach), new((float)surface.ActualWidth / 3, (float)surface.ActualHeight))
                : new Vector2(reach);
            // 光晕落在鼠标四周，不在指尖和文字下叠加一个亮斑。边缘则在离指针最近的一点最亮。
            var clear = Color.FromArgb(0, color.R, color.G, color.B);
            if (halo) brush.ColorStops.Add(compositor.CreateColorGradientStop(.1f, clear));
            brush.ColorStops.Add(compositor.CreateColorGradientStop(halo ? .35f : 0, Color.FromArgb(alpha, color.R, color.G, color.B)));
            brush.ColorStops.Add(compositor.CreateColorGradientStop(1, clear));
            return brush;
        }
    }

    private void Move(object sender, PointerRoutedEventArgs args)
    {
        if (!_over || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        var p = args.GetCurrentPoint(_surface).Position;
        _point = new((float)p.X, (float)p.Y);
        Wake();
    }

    private void Press(object sender, PointerRoutedEventArgs args)
    {
        if (!_over || !args.GetCurrentPoint(_owner).Properties.IsLeftButtonPressed) return;
        // “我的番剧”行尾另有状态按钮。只让实际按到的那层下沉。
        if (_owner is ListViewItem or GridViewItem && DesktopInvocation.Source(args.OriginalSource) != _owner) return;
        Move(sender, args);
        _contact = _point;
        _held = true;
        // 快点时按下、抬起可能在同一帧到达。只保留视觉脉冲，绝不推迟 Click。
        _pulse = 42;
    }

    private void Release(object sender, PointerRoutedEventArgs args)
    {
        if (!_held) return;
        _held = false;
        Wake();
    }

    private void Exit(object sender, PointerRoutedEventArgs args)
    {
        _over = _held = false;
        _pulse = 0;
        Wake();
    }

    private void Wake()
    {
        if (_sample != 0) return;
        _sample = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += Render;
    }

    private void Render(object? sender, object args)
    {
        if (_sample == 0) return;
        var now = Stopwatch.GetTimestamp();
        var ms = Math.Min(32, Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds);
        _sample = now;
        var size = new Vector2((float)_surface.ActualWidth, (float)_surface.ActualHeight);
        if (size.X <= 4 || size.Y <= 4) { Stop(); return; }
        var pressing = _held || _pulse > 0;
        _pulse -= ms;
        _brightness = Toward(_brightness, _over, _rate * .86);
        var first = _pressure.Value == 0;
        _pressure = Toward(_pressure, pressing, pressing ? _rate : _rate * .75);

        _light.Size = size;
        _outline.Size = size - new Vector2(3.5f);
        _outline.CornerRadius = new Vector2(Math.Max(0, (float)_owner.CornerRadius.TopLeft - 1.75f));
        // Uno 的绝对坐标模式需要同时指定渐变起点，否则左上角会留下第二个光点。
        _edge.GradientOriginOffset = _edge.EllipseCenter = _point;
        if (_wash != null) _wash.GradientOriginOffset = _wash.EllipseCenter = _point;
        _light.Opacity = (float)(_brightness.Value * (1 - .4 * _pressure.Value));
        if (_pressure.Value > 0)
        {
            var pivot = new Vector3(Vector2.Clamp(_contact, Vector2.Zero, size), 0);
            _visual.CenterPoint = first ? pivot : Vector3.Lerp(_visual.CenterPoint, pivot, (float)(1 - Math.Exp(-ms / 19)));
            var scale = 1 - Math.Min(_depth, 4 / Math.Max(size.X, size.Y)) * (float)_pressure.Value;
            _visual.Scale = new Vector3(scale, scale, 1);
        }
        else if (!first) ResetPress();
        if (_brightness.Velocity != 0 || _pressure.Velocity != 0 || _pulse > 0) return;
        Pause();
        if (!_over) Stop();

        DampedAxis Toward(DampedAxis axis, bool active, double rate)
        {
            var target = active ? 1 : 0;
            var next = axis.Advance(ms, target, rate);
            return Math.Abs(next.Value - target) < .002 && Math.Abs(next.Velocity) < .0002 ? new(target, 0) : next;
        }
    }

    private void ResetPress()
    {
        _visual.Scale = Vector3.One;
        _visual.CenterPoint = _center;
    }

    private void Pause()
    {
        if (_sample != 0) CompositionTarget.Rendering -= Render;
        _sample = 0;
    }

    private void EnabledChanged(object sender, DependencyPropertyChangedEventArgs args) => Stop();
    private void Unloaded(object sender, RoutedEventArgs args) => Stop();
    private void AppearanceChanged(object? sender, EventArgs args) => Stop();

    private void Stop()
    {
        Pause();
        DesktopPresentationPreferences.AppearanceChanged -= AppearanceChanged;
        _surface.Unloaded -= Unloaded;
        _owner.IsEnabledChanged -= EnabledChanged;
        _owner.PointerExited -= Exit;
        _owner.RemoveHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Move));
        _owner.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Press));
        _owner.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Release));
        _owner.RemoveHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(Exit));
        _owner.RemoveHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(Release));
        if (_pressure.Value != 0) ResetPress();
        ElementCompositionPreview.SetElementChildVisual(_surface, null);
        _surface.ClearValue(ActiveProperty);
    }
}
