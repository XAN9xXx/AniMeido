using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
    private double _travel, _from, _to;
    internal double TransitionMilliseconds { get; private set; }
    private long _start;

    public DesktopSwitchSurface()
    {
        // 绑定可能在第一次布局后、Loaded 前切换，模板部件就绪时就接管视觉状态。
        Loading += (_, _) =>
        {
            _states = VisualStateManager.GetVisualStateGroups(this).First(group => group.Name == "ToggleStates");
            _thumb = (Thumb)FindName("SwitchThumb");
            var knob = (Grid)FindName("SwitchKnob");
            _knob = (TranslateTransform)knob.RenderTransform;
            _fill = (FrameworkElement)FindName("SwitchKnobBounds");
            _travel = _fill.Width - knob.Width;
            _states.CurrentStateChanged += OnStateChanged;
            _thumb.DragDelta += OnDrag;
            SetPosition(_states.CurrentState?.Name == "On" ? 1 : 0);
        };
        Unloaded += (_, _) =>
        {
            _states.CurrentStateChanged -= OnStateChanged;
            _thumb.DragDelta -= OnDrag;
            Stop();
        };
    }

    // Uno 在松手时先清空原生位移，再切到 On/Off。用同步的轨道进度接续，不能重读已经清零的 X。
    private void OnDrag(object sender, DragDeltaEventArgs args) => _fill.Opacity = Math.Clamp(_knob.X / _travel, 0, 1);

    private void OnStateChanged(object sender, VisualStateChangedEventArgs args)
    {
        Stop();
        _from = _fill.Opacity;
        SetPosition(_from);
        if (args.NewState?.Name == "Dragging") return;
        _to = args.NewState?.Name == "On" ? 1 : 0;
        var resources = Application.Current.Resources;
        if (_to == _from || resources["DesktopMotionEnabled"] is not true)
        {
            SetPosition(_to);
            return;
        }
        resources.TryGetValue("DesktopSectionMotionStyle", out var style);
        TransitionMilliseconds = style switch { "Fluent10" => 110, "Paper" => 150, _ => 130 };
        _start = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
        DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
    }

    private void OnRendering(object? sender, object args)
    {
        if (_start == 0) return;
        var t = Stopwatch.GetElapsedTime(_start).TotalMilliseconds / TransitionMilliseconds;
        if (t >= 1) Finish();
        else SetPosition(_to + (_from - _to) * (1 - t) * (1 - t));
    }

    private void SetPosition(double progress)
    {
        _knob.X = _travel * progress;
        _fill.Opacity = progress;
    }

    private void OnAppearanceChanged(object? sender, EventArgs args) => Finish();

    private void Finish()
    {
        Stop();
        SetPosition(_to);
    }

    private void Stop()
    {
        if (_start == 0) return;
        _start = 0;
        CompositionTarget.Rendering -= OnRendering;
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
    }
}
