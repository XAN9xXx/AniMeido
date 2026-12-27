using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;

namespace AniMeido.App.Controls;

/// <summary>开关决定状态、捕获和拖动，模板只负责从当前位置滑到目标。</summary>
public sealed class DesktopSwitchSurface : Grid
{
    private VisualStateGroup _states = null!;
    private Thumb _thumb = null!;
    private TranslateTransform _knob = null!;
    private FrameworkElement _fill = null!;
    private FrameworkElement _ball = null!;
    private DampedAxis _lead;
    private double _direction;
    private double _travel, _from, _to;
    internal double TransitionMilliseconds { get; private set; }
    private long _start, _sample;

    public DesktopSwitchSurface()
    {
        // 绑定可能在第一次布局后、Loaded 前切换，模板部件就绪时就接管视觉状态。
        Loading += (_, _) =>
        {
            _states = VisualStateManager.GetVisualStateGroups(this).First(group => group.Name == "ToggleStates");
            _thumb = (Thumb)FindName("SwitchThumb");
            var knob = (Grid)FindName("SwitchKnob");
            _knob = (TranslateTransform)knob.RenderTransform;
            _ball = (FrameworkElement)FindName("SwitchDot");
            _fill = (FrameworkElement)FindName("SwitchKnobBounds");
            _travel = _fill.Width - knob.Width;
            _states.CurrentStateChanged += OnStateChanged;
            _thumb.DragDelta += OnDrag;
            _thumb.PointerEntered += Aim;
            _thumb.PointerExited += Leave;
            _thumb.AddHandler(PointerMovedEvent, new PointerEventHandler(Aim), true);
            DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
            SetPosition(_states.CurrentState?.Name == "On" ? 1 : 0);
        };
        Unloaded += (_, _) =>
        {
            _states.CurrentStateChanged -= OnStateChanged;
            _thumb.DragDelta -= OnDrag;
            _thumb.PointerEntered -= Aim;
            _thumb.PointerExited -= Leave;
            _thumb.RemoveHandler(PointerMovedEvent, new PointerEventHandler(Aim));
            DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
            Finish();
        };
    }

    private static bool Motion => Application.Current.Resources["DesktopMotionEnabled"] is true;

    // 只让白色圆点向指针靠近，原生滑块的位移、拖动行程和开关判定完全不变。
    private void Aim(object sender, PointerRoutedEventArgs args)
    {
        if (!Motion || _start != 0 || _states.CurrentState?.Name == "Dragging"
            || args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
        var x = args.GetCurrentPoint(_fill).Position.X;
        _direction = Math.Clamp((x - _knob.X - (_fill.Width - _travel) / 2) / 16, -1, 1);
        Wake();
    }

    private void Leave(object sender, PointerRoutedEventArgs args)
    {
        if (_direction == 0) return;
        _direction = 0;
        Wake();
    }

    // Uno 在松手时先清空原生位移，再切到 On/Off。用同步的轨道进度接续，不能重读已经清零的 X。
    private void OnDrag(object sender, DragDeltaEventArgs args)
    {
        var previous = _fill.Opacity;
        _fill.Opacity = Math.Clamp(_knob.X / _travel, 0, 1);
        if (!Motion || _fill.Opacity == previous) return;
        _direction = Math.Sign(_fill.Opacity - previous);
        Wake();
    }

    private void OnStateChanged(object sender, VisualStateChangedEventArgs args)
    {
        _start = 0;
        _from = _fill.Opacity;
        SetPosition(_from);
        if (args.NewState?.Name == "Dragging") return;
        _to = args.NewState?.Name == "On" ? 1 : 0;
        _direction = 0;
        var resources = Application.Current.Resources;
        if (_to == _from || !Motion)
        {
            SetPosition(_to);
            if (_lead.Value != 0) Wake();
            return;
        }
        resources.TryGetValue("DesktopSectionMotionStyle", out var style);
        TransitionMilliseconds = style switch { "Fluent10" => 110, "Paper" => 150, _ => 130 };
        _start = Stopwatch.GetTimestamp();
        Wake();
    }

    private void Wake()
    {
        if (_sample != 0) return;
        _sample = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object args)
    {
        if (_sample == 0) return;
        var now = Stopwatch.GetTimestamp();
        var ms = Math.Min(32, Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds);
        _sample = now;
        if (_start != 0)
        {
            var t = Math.Min(1, Stopwatch.GetElapsedTime(_start, now).TotalMilliseconds / TransitionMilliseconds);
            SetPosition(_to + (_from - _to) * (1 - t) * (1 - t));
            if (t >= 1) _start = 0;
        }
        var (distance, stretch, rate) = Application.Current.Resources["DesktopSectionMotionStyle"] switch
        {
            "Fluent10" => (.65, 0, .088),
            "Fluent11" => (1.0, .055, .072),
            _ => (1.15, .08, .061),
        };
        _lead = _lead.Advance(ms, _direction, rate);
        var settled = Math.Abs(_lead.Value - _direction) < .005 && Math.Abs(_lead.Velocity) < .001;
        if (settled) _lead = new DampedAxis(_direction, 0);
        if (_lead.Value != 0)
        {
            var pose = (CompositeTransform)(_ball.RenderTransform ??= new CompositeTransform());
            pose.TranslateX = _lead.Value * distance;
            pose.ScaleX = 1 + Math.Abs(_lead.Value) * stretch;
            pose.ScaleY = 1 - Math.Abs(_lead.Value) * stretch * .6;
        }
        else if (_ball.RenderTransform != null) _ball.ClearValue(RenderTransformProperty);
        if (settled && _start == 0) Stop();
    }

    private void SetPosition(double progress)
    {
        _knob.X = _travel * progress;
        _fill.Opacity = progress;
    }

    private void OnAppearanceChanged(object? sender, EventArgs args) => Finish();

    private void Finish()
    {
        if (_start != 0) SetPosition(_to);
        _start = 0;
        _lead = default;
        _direction = 0;
        _ball.ClearValue(RenderTransformProperty);
        Stop();
    }

    private void Stop()
    {
        if (_sample == 0) return;
        _sample = 0;
        CompositionTarget.Rendering -= OnRendering;
    }
}
