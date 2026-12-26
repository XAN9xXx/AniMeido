using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;
using Windows.System;

namespace AniMeido.Plugin.Base.Views.Controls;

// 只移动原控件。仅收起按钮会反向折叠，其余关闭路径立即归位。
internal sealed class DesktopDeckOverlay
{
    private readonly Grid _host;
    private readonly FrameworkElement _surface;
    private readonly ScrollViewer _scroll;
    private readonly Popup _popup;
    private readonly Canvas _canvas;
    private readonly Func<TodayPlanStackPanel?> _panel;
    private readonly Control _button;
    private readonly FrameworkElement _footer;
    private readonly FrameworkElement _viewport;
    private XamlRoot? _root;
    private double _hostHeight;
    private Size _rootSize;
    private double _scale;
    private bool _closeQueued;
    private Rect _foldedClip;
    private Point _foldedOffset;
    private double _foldedListHeight;
    private long _sample;
    private double _shown;
    private double _from;
    private double _duration;
    private bool _closing;
    private string? _style;

    internal DesktopDeckOverlay(Grid host, FrameworkElement surface, ScrollViewer scroll,
        Popup popup, Canvas canvas, Func<TodayPlanStackPanel?> panel,
        Control button, FrameworkElement footer, FrameworkElement viewport)
    {
        _host = host;
        _surface = surface;
        _scroll = scroll;
        _popup = popup;
        _canvas = canvas;
        _panel = panel;
        _button = button;
        _footer = footer;
        _viewport = viewport;
        _popup.IsLightDismissEnabled = true;
        // Uno 延后派发 Closed；上一轮的通知到达时，新一轮可能已经打开。
        _popup.Closed += (_, _) => { if (!_popup.IsOpen) Close(); };
        _surface.KeyDown += OnKeyDown;
        _canvas.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _canvas.PointerPressed += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject source && DismissFrom(source)) args.Handled = true;
        };
        _canvas.PointerWheelChanged += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject source && DismissFrom(source)) args.Handled = true;
        };
    }

    internal bool IsOpen => _popup.IsOpen;
    internal bool IsExpanded => IsOpen && !_closing;
    internal event EventHandler? Closed;

    internal bool DismissFrom(DependencyObject source)
    {
        if (!IsOpen || IsWithin(source, _surface)) return false;
        Close();
        return true;
    }

    internal bool Open()
    {
        if (IsOpen)
        {
            if (_closing) Animate(closing: false);
            return false;
        }
        if (_root != null) Close();
        if (!_host.IsLoaded || _host.XamlRoot is not { } root
            || _panel() is not { } panel || _surface.ActualWidth <= 0) return false;

        var origin = _surface.TransformToVisual(root.Content).TransformPoint(new Point());
        var viewportTop = _viewport.TransformToVisual(root.Content).TransformPoint(default).Y;
        var width = Math.Min(_surface.ActualWidth, Math.Max(1, root.Size.Width - 16));
        var left = Math.Clamp(origin.X, 8, Math.Max(8, root.Size.Width - width - 8));
        var top = Math.Max(Math.Max(8, viewportTop), Math.Min(origin.Y, root.Size.Height - 200));
        var height = Math.Max(1, root.Size.Height - top - 12);
        // 卡片可能只剩下半截可见。弹出后保留原来的视口裁剪，避免越过标题栏。
        var hiddenTop = Math.Max(0, viewportTop - origin.Y);
        var bottom = Math.Min(_host.ActualHeight, viewportTop + _viewport.ActualHeight - origin.Y);
        _foldedClip = new Rect(0, hiddenTop, width, Math.Max(0, bottom - hiddenTop));
        _foldedOffset = new Point(origin.X - left, origin.Y - top);
        _foldedListHeight = Math.Min(_scroll.ActualHeight, panel.ActualHeight);
        var focus = DeckFocus(root);
        _hostHeight = _host.Height;
        _host.Height = _host.ActualHeight;
        _surface.Width = width;
        _surface.MaxHeight = height;
        _canvas.Width = root.Size.Width;
        _canvas.Height = root.Size.Height;
        Canvas.SetLeft(_surface, left);
        Canvas.SetTop(_surface, top);
        _host.Children.Remove(_surface);
        _canvas.Children.Add(_surface);
        panel.Expanded = true;
        _scroll.VerticalScrollMode = ScrollMode.Enabled;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _root = root;
        _rootSize = root.Size;
        _scale = root.RasterizationScale;
        root.Changed += OnRootChanged;
        _popup.XamlRoot = root;
        var offset = _popup.TransformToVisual(root.Content).TransformPoint(new Point());
        _popup.HorizontalOffset = -offset.X;
        _popup.VerticalOffset = -offset.Y;
        _popup.IsOpen = true;
        _shown = 0;
        Animate(closing: false);
        if (focus != FocusState.Unfocused) _button.Focus(focus);
        return true;
    }

    internal void ToggleFold() => Animate(!_closing);

    private void Animate(bool closing)
    {
        _closing = closing;
        var distance = closing ? _shown : 1 - _shown;
        var resources = Application.Current.Resources;
        if (distance <= 0 || _foldedClip.Height <= 0 || !resources.TryGetValue("DesktopMotionEnabled", out var enabled)
            || enabled is not true || !resources.TryGetValue("DesktopSectionMotionStyle", out var style))
        {
            Settle();
            return;
        }
        _style = style as string;
        _from = _shown;
        _duration = _style switch
        {
            "Fluent10" => closing ? 100 : 145,
            "Paper" => closing ? 140 : 210,
            _ => closing ? 120 : 190,
        };
        _duration *= Math.Sqrt(distance);
        if (_sample == 0)
        {
            _surface.Clip = new RectangleGeometry();
            _scroll.Clip = new RectangleGeometry();
            _surface.RenderTransform = new TranslateTransform();
            _button.RenderTransform = new TranslateTransform();
            _footer.RenderTransform = new TranslateTransform();
            _surface.SizeChanged += OnDeckSizeChanged;
            _scroll.SizeChanged += OnDeckSizeChanged;
            DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
            CompositionTarget.Rendering += OnRendering;
        }
        _sample = Stopwatch.GetTimestamp();
        Apply();
    }

    private void OnRendering(object? sender, object args)
    {
        if (_sample == 0) return;
        var t = 1 - Stopwatch.GetElapsedTime(_sample).TotalMilliseconds / _duration;
        if (t <= 0) { Settle(); return; }
        var remaining = _style switch
        {
            "Fluent10" => t * t,
            "Paper" => t * t * (3 - 2 * t),
            _ => t * t * t,
        };
        _shown = _closing ? _from * remaining : 1 - (1 - _from) * remaining;
        Apply();
    }

    private void OnDeckSizeChanged(object sender, SizeChangedEventArgs args) => Apply();

    private void Apply()
    {
        // 列表只按展开尺寸布局。裁剪边缘与按钮、提醒区一起移动，不缩放文字。
        var folded = 1 - _shown;
        var top = _foldedClip.Top * folded;
        var bottom = _foldedClip.Bottom * folded + _surface.ActualHeight * _shown;
        _surface.Clip.Rect = new Rect(0, top, _foldedClip.Width, Math.Max(0, bottom - top));
        _scroll.Clip.Rect = new Rect(0, 0, _scroll.ActualWidth, _foldedListHeight * folded + _scroll.ActualHeight * _shown);
        var offset = (TranslateTransform)_surface.RenderTransform;
        offset.X = _foldedOffset.X * folded;
        offset.Y = _foldedOffset.Y * folded;
        var shift = (_host.Height - _surface.ActualHeight) * folded;
        ((TranslateTransform)_button.RenderTransform).Y = shift;
        ((TranslateTransform)_footer.RenderTransform).Y = shift;
    }

    private void OnAppearanceChanged(object? sender, EventArgs args) => Settle();

    private void Settle()
    {
        if (_closing) Close();
        else StopMotion();
    }

    private void StopMotion()
    {
        _closing = false;
        _shown = 1;
        if (_sample == 0) return;
        _sample = 0;
        CompositionTarget.Rendering -= OnRendering;
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        _surface.SizeChanged -= OnDeckSizeChanged;
        _scroll.SizeChanged -= OnDeckSizeChanged;
        _surface.Clip = _scroll.Clip = null;
        _surface.RenderTransform = _button.RenderTransform = _footer.RenderTransform = null;
    }

    internal void Close()
    {
        if (_root is not { } root) return;
        _root = null;
        StopMotion();
        root.Changed -= OnRootChanged;
        var focus = DeckFocus(root);
        if (_popup.IsOpen) _popup.IsOpen = false;
        _canvas.Children.Remove(_surface);
        _surface.Width = double.NaN;
        _surface.MaxHeight = double.PositiveInfinity;
        _host.Children.Add(_surface);
        _host.Height = _hostHeight;
        if (_panel() is { } panel) panel.Expanded = false;
        _scroll.VerticalScrollMode = ScrollMode.Disabled;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        Closed?.Invoke(this, EventArgs.Empty);
        if (focus != FocusState.Unfocused && _host.IsLoaded && !IsOpen) _button.Focus(focus);
    }

    private FocusState DeckFocus(XamlRoot root)
        => FocusManager.GetFocusedElement(root) is UIElement focused && IsWithin(focused, _surface)
            ? focused.FocusState : FocusState.Unfocused;

    private static bool IsWithin(DependencyObject child, DependencyObject parent)
    {
        for (DependencyObject? current = child; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, parent)) return true;
        return false;
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_closeQueued || !ReferenceEquals(sender, _root)
            || sender.Size == _rootSize && sender.RasterizationScale == _scale) return;
        StopMotion();
        // 根节点通知可能来自正在进行的布局，等当前布局完成后再迁移控件。
        _closeQueued = true;
        if (!_host.DispatcherQueue.TryEnqueue(() =>
        {
            _closeQueued = false;
            if (ReferenceEquals(sender, _root)
                && (sender.Size != _rootSize || sender.RasterizationScale != _scale)) Close();
        })) _closeQueued = false;
    }
    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape || !IsOpen) return;
        args.Handled = true;
        Close();
    }
}
