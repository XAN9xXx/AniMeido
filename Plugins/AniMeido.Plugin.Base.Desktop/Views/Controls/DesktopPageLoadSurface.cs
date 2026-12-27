using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace AniMeido.Plugin.Base.Views.Controls;

public interface IDesktopLoadingPage
{
    DesktopPageLoadSurface LoadSurface { get; }
}

public sealed class DesktopPageLoadSurface
{
    private enum State { Hidden, Loading, Error }

    private readonly FrameworkElement _body;
    private readonly FrameworkElement? _placeholder;
    private readonly ProgressRing? _ring;
    private readonly bool _acceptsInput;
    private State _state;
    private Storyboard? _fade;
    private int _revision;

    // 已有页头进度指示的列表只报告首次正文就绪，不接管其后续刷新。
    internal DesktopPageLoadSurface(FrameworkElement body) => _body = body;

    public DesktopPageLoadSurface(FrameworkElement body, FrameworkElement placeholder, ProgressRing? ring = null) : this(body)
    {
        _placeholder = placeholder;
        _ring = ring;
        _acceptsInput = placeholder.IsHitTestVisible;
        Settle();
    }

    public FrameworkElement? ReadyTarget { get; private set; }
    public event EventHandler? Ready;

    internal void PresentAfterLayout()
    {
        if (ReadyTarget != null) return;
        // 数据已到不代表 GridView 已经生成首屏卡片。空结果也要等一次布局。
        _body.LayoutUpdated -= OnFirstLayout;
        _body.LayoutUpdated += OnFirstLayout;
        _body.InvalidateArrange();
    }

    private void OnFirstLayout(object? sender, object args)
    {
        if (!_body.IsLoaded || _body.ActualWidth <= 0) return;
        _body.LayoutUpdated -= OnFirstLayout;
        Present();
    }

    public void Present(FrameworkElement? target = null)
    {
        var first = ReadyTarget is null;
        ReadyTarget = target ?? _body;
        // 刷新可把空结果换成列表。下次返回用新的可见区域，本次不重复入场。
        if (first) Ready?.Invoke(this, EventArgs.Empty);
    }

    public void Reset()
    {
        ReadyTarget = null;
        Settle();
    }

    public void Unload()
    {
        _body.LayoutUpdated -= OnFirstLayout;
        _state = State.Hidden;
        Settle();
    }

    public void SetPlaceholder(bool visible, bool error = false)
    {
        if (_placeholder == null) return;
        var next = !visible ? State.Hidden : error ? State.Error : State.Loading;
        if (next == _state) return;
        var shown = _placeholder.Visibility == Visibility.Visible;
        var from = shown ? _placeholder.Opacity : 0;
        // 首屏已经交给用户时，迟到的正文只需从加载层下显现，包括暖纸。
        // 尚未交接的页面沿用整页转场，不再叠一轮。
        var reveal = !visible && shown && _state == State.Loading && ReadyTarget is not null;
        _state = next;
        StopFade();
        // 正文刚排好时，画面仍可能全是加载提示。等正文比遮罩更清楚再交出点击。
        _placeholder.IsHitTestVisible = visible ? _acceptsInput || error : reveal && _acceptsInput && from > .5;
        var resources = Application.Current.Resources;
        var motionKey = reveal ? "DesktopMotionEnabled" : "DesktopFluentPageMotionEnabled";
        if (error || !shown && !visible || reveal && (from == 0 || HasHiddenAncestor(_placeholder))
            || !resources.TryGetValue(motionKey, out var motion) || motion is not true)
        {
            Settle();
            return;
        }

        DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
        if (visible && !shown || reveal)
        {
            // 同一轮内命中缓存时直接显示正文，不先闪出一个加载环。
            // 撤下已显示的加载层也等正文的首次排版，避免卡片创建吃掉淡出的前半段。
            var revision = _revision;
            if (reveal) _placeholder.Opacity = from;
            if (!_placeholder.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (revision == _revision) Fade(from, visible ? 1 : 0, reveal);
            })) Settle();
        }
        else Fade(from, visible ? 1 : 0);
    }

    private static bool HasHiddenAncestor(FrameworkElement placeholder)
    {
        // 新页仍然透明时，随整页转场直接呈现正文，不把加载提示一起带进来。
        for (var node = VisualTreeHelper.GetParent(placeholder); node != null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement element && (element.Opacity == 0 || element.Visibility == Visibility.Collapsed)) return true;
        return false;
    }

    private void Fade(double from, double to, bool reveal = false)
    {
        if (_placeholder == null) return;
        if (to == 1) SetRing(true);
        _placeholder.Visibility = Visibility.Visible;
        _placeholder.Opacity = from;
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromMilliseconds(reveal ? 165 : 120),
            EasingFunction = new CubicEase { EasingMode = reveal ? EasingMode.EaseInOut : EasingMode.EaseOut },
        };
        var fade = new Storyboard();
        Storyboard.SetTarget(animation, _placeholder);
        Storyboard.SetTargetProperty(animation, nameof(UIElement.Opacity));
        fade.Children.Add(animation);
        _fade = fade;
        if (reveal && _placeholder.IsHitTestVisible) CompositionTarget.Rendering += OnRevealFrame;
        fade.Completed += (_, _) => { if (ReferenceEquals(_fade, fade)) Settle(); };
        fade.Begin();
    }

    private void OnRevealFrame(object? sender, object args)
    {
        if (_placeholder is not { Opacity: <= .5 }) return;
        _placeholder.IsHitTestVisible = false;
        CompositionTarget.Rendering -= OnRevealFrame;
    }

    private void OnAppearanceChanged(object? sender, EventArgs args) => Settle();

    private void StopFade()
    {
        ++_revision;
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        CompositionTarget.Rendering -= OnRevealFrame;
        var fade = _fade;
        _fade = null;
        fade?.Stop();
    }

    private void Settle()
    {
        if (_placeholder == null) return;
        StopFade();
        _placeholder.Visibility = _state == State.Hidden ? Visibility.Collapsed : Visibility.Visible;
        _placeholder.Opacity = 1;
        _placeholder.IsHitTestVisible = _state == State.Error || _state == State.Loading && _acceptsInput;
        SetRing(_state == State.Loading);
    }

    private void SetRing(bool active)
    {
        if (_ring is null) return;
        _ring.IsActive = active;
        _ring.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }
}
