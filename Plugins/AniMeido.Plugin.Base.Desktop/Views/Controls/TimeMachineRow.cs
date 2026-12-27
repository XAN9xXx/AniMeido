using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>片名、评分和封面常驻。只有下面一行在简介与操作之间切换。</summary>
public sealed partial class TimeMachineRow : Grid
{
    private FrameworkElement? _actions;
    private FrameworkElement? _summary;
    private bool _hovered;
    private bool _show;
    private double _side;
    private double _progress;
    private long _sample;
    private int _framesUntilHit;

    public TimeMachineRow()
    {
        PointerEntered += (_, args) =>
        {
            if (_progress == 0)
                _side = Math.Clamp(2 * args.GetCurrentPoint(this).Position.X / Math.Max(1, ActualWidth) - 1, -1, 1);
            _hovered = true;
            UpdateActions();
        };
        PointerExited += (_, _) => { _hovered = false; UpdateActions(); };
        GotFocus += OnFocusChanged;
        LostFocus += OnFocusChanged;
        Unloaded += (_, _) =>
        {
            _hovered = _show = false;
            Finish();
        };
    }

    private void OnFocusChanged(object sender, RoutedEventArgs args)
        => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) UpdateActions(); });

    private bool HasKeyboardFocus()
    {
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot)
            is not Control { FocusState: FocusState.Keyboard } focused) return false;
        for (DependencyObject? current = focused; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current == this) return true;
        return false;
    }

    private void UpdateActions()
    {
        if (!IsLoaded) return;
        var keyboard = HasKeyboardFocus();
        var show = keyboard || _hovered;
        if (_show == show && (!keyboard || _sample == 0)) return;
        _actions ??= (FrameworkElement)FindName("PickActions");
        _summary ??= (FrameworkElement)FindName("PickSummary");
        _show = show;
        if (keyboard || !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled) || enabled is not true)
        {
            Finish();
            return;
        }
        if (_sample == 0)
        {
            _sample = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnRendering;
            DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
        }
        Apply();
    }

    private void OnRendering(object? sender, object args)
    {
        if (_sample == 0) return;
        var now = Stopwatch.GetTimestamp();
        var step = Math.Min(32, Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds) / 130;
        _sample = now;
        _progress = Math.Clamp(_progress + (_show ? step : -step), 0, 1);
        if (_progress == (_show ? 1 : 0)) Finish();
        else Apply();
    }

    private void OnAppearanceChanged(object? sender, EventArgs args) => Finish();

    private void OnActionsPresented(object? sender, object args)
    {
        if (_framesUntilHit == 0 || --_framesUntilHit != 0) return;
        CompositionTarget.Rendering -= OnActionsPresented;
        Apply();
    }

    private void Finish()
    {
        if (_sample != 0)
        {
            CompositionTarget.Rendering -= OnRendering;
            DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
            _sample = 0;
        }
        if (!_show && _framesUntilHit != 0)
        {
            CompositionTarget.Rendering -= OnActionsPresented;
            _framesUntilHit = 0;
        }
        else if (_show && _hovered && _progress == 0)
        {
            // 和海报快捷操作一样，关动效时直接显示，但不能抢走同一轮输入对简介的点击。
            // Rendering 发生在绘制前，第二次回调才说明按钮至少显示过一帧。
            _framesUntilHit = 2;
            CompositionTarget.Rendering += OnActionsPresented;
        }
        _progress = _show ? 1 : 0;
        Apply();
    }

    private void Apply()
    {
        if (_actions is null || _summary is null) return;
        var t = _progress * _progress * (3 - 2 * _progress);
        _summary.Opacity = (1 - t) * (1 - t);
        _actions.Opacity = t * t;
        _actions.IsHitTestVisible = _show && _progress == 1 && _framesUntilHit == 0;
        _actions.Visibility = _show || _progress > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_sample == 0) _actions.ClearValue(RenderTransformProperty);
        else ((TranslateTransform)(_actions.RenderTransform ??= new TranslateTransform())).X = _side * (1 - t) * 5;
    }
}
