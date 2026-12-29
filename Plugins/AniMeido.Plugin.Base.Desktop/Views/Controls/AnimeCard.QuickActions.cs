using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;

namespace AniMeido.Plugin.Base.Views.Controls;

public sealed partial class AnimeCard
{
    private bool _showActions;
    private double _actionSide;
    private double _actionsProgress;
    private double _scoreExposure = 1;
    private double _upcomingExposure = 1;
    private long _actionsSample;
    private int _framesUntilActionHitTest;

    private void UpdateActionButtons()
    {
        WatchActionButton.Content = TrackingActionDescriptor.ToggleLabel(AnimeTrackingStatus.Watching, TrackingStatus);
        WatchActionButton.Style = (Style)Application.Current.Resources[TrackingStatus == AnimeTrackingStatus.Watching
            ? "DesktopButtonStyle" : "DesktopAccentButtonStyle"];
        FollowActionButton.Content = TrackingActionDescriptor.ToggleLabel(AnimeTrackingStatus.Following, TrackingStatus);
        WatchActionButton.Visibility = Visible(ShowWatchAction);
        Grid.SetColumn(FollowActionButton, ShowWatchAction ? 1 : 0);
        Grid.SetColumnSpan(FollowActionButton, ShowWatchAction ? 1 : 2);
    }

    private void UpdateQuickActions()
    {
        var show = ShowQuickActions && IsLoaded && Anime is not null && (_pointerOver || _keyboardFocus);
        // 只有真正悬停或键盘聚焦才需要操作条，不能在每张海报绑定数据时展开 x:Load。
        if (show && !_hasQuickActions && FindName(nameof(QuickActions)) is Grid)
        {
            _hasQuickActions = true;
            UpdateActionButtons();
        }
        if (_hasQuickActions && (show != _showActions || _actionsSample != 0))
        {
            _showActions = show;
            if (!ShowQuickActions || _keyboardFocus || !IsLoaded ||
                !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled) || enabled is not true)
            {
                FinishQuickActions(show);
                return;
            }
            if (_actionsSample == 0)
            {
                _actionsSample = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += OnActionsRendering;
            }
        }
        ApplyActionVisibility();
    }

    private void OnActionsRendering(object? sender, object args)
    {
        if (_actionsSample == 0) return;
        var now = Stopwatch.GetTimestamp();
        var duration = _motionStyle switch { "Fluent10" => 110, "Fluent11" => 132, _ => 150 };
        var step = Math.Min(32, Stopwatch.GetElapsedTime(_actionsSample, now).TotalMilliseconds) / duration;
        _actionsSample = now;
        _actionsProgress = Math.Clamp(_actionsProgress + (_showActions ? step : -step), 0, 1);
        if (_actionsProgress == (_showActions ? 1 : 0)) FinishQuickActions(_showActions);
        else ApplyActionOpacity();
    }

    private void FinishQuickActions(bool show)
    {
        if (!_hasQuickActions) return;
        if (_actionsSample != 0) CompositionTarget.Rendering -= OnActionsRendering;
        _actionsSample = 0;
        if (!show && _framesUntilActionHitTest != 0)
        {
            _framesUntilActionHitTest = 0;
            CompositionTarget.Rendering -= OnActionsPresented;
        }
        else if (show && _pointerOver && _actionsProgress == 0)
        {
            // 禁动效时按钮立即显示，但重新进入的同一轮输入看到的还是评分。
            // Rendering 在绘制前触发，到第二次才有一帧完整的按钮画面。
            _framesUntilActionHitTest = 2;
            CompositionTarget.Rendering += OnActionsPresented;
        }
        _showActions = show;
        _actionsProgress = show ? 1 : 0;
        ApplyActionVisibility();
    }

    private void OnActionsPresented(object? sender, object args)
    {
        if (_framesUntilActionHitTest == 0 || --_framesUntilActionHitTest != 0) return;
        CompositionTarget.Rendering -= OnActionsPresented;
        ApplyActionVisibility();
    }

    private void ApplyActionVisibility()
    {
        var ready = _showActions && _actionsProgress == 1;
        if (_hasQuickActions)
        {
            // 评分让位后按钮才可操作。已在海报上按下的手势仍由卡片接收松开事件。
            WatchActionButton.IsTabStop = FollowActionButton.IsTabStop = ready && !_pressed;
            QuickActions.IsHitTestVisible = ready && !_pressed && _framesUntilActionHitTest == 0;
            QuickActions.Visibility = Visible(_showActions || _actionsProgress > 0);
            ApplyActionOpacity();
        }
        NotYetAiredBadge.Visibility = Visible(ShowNotYetAiredBadge && !ready);
        ScoreBadge.Visibility = Visible(!ready && DisplayMode == AnimeCardDisplayMode.Poster && Anime?.Score is > 0);
    }

    // 邻卡的操作条可能还在收起。落区只改变自己遮住的角标，不能把悬停的中间帧当作原值。
    internal bool TrySetDropExposure(FrameworkElement badge, double exposure)
    {
        if (badge == ScoreBadge) _scoreExposure = exposure;
        else if (badge == NotYetAiredBadge) _upcomingExposure = exposure;
        else return false;
        ApplyBottomBadges();
        return true;
    }

    private void ApplyBottomBadges()
    {
        // 先让底部文字退下，避免和操作名称叠成两行重影。
        var remaining = _hasQuickActions ? 1 - QuickActions.Opacity : 1;
        var opacity = remaining * remaining;
        ScoreBadge.Opacity = Math.Min(opacity, _scoreExposure);
        NotYetAiredBadge.Opacity = Math.Min(opacity, _upcomingExposure);
    }

    private void ApplyActionOpacity()
    {
        // 评分与渐变操作条共用同一相位，快速反向时沿原曲线返回。
        var t = _actionsProgress;
        var alpha = t * t * (3 - 2 * t);
        QuickActions.Opacity = alpha;
        ApplyBottomBadges();

        // 入场和中途反向共用同一条曲线。靠近来向的按钮先抵达，单按钮不偏向任一侧。
        var lead = ShowWatchAction ? _actionSide * t * (1 - t) : 0;
        var distance = _motionStyle switch { "Fluent10" => 2, "Fluent11" => 4, _ => 6 };
        Position(WatchActionButton, t - lead);
        Position(FollowActionButton, t + lead);

        void Position(Button button, double progress)
        {
            var opacity = TrackingActionDescriptor.ActionOpacity(IsTrackingActionPending);
            if (t is 0 or 1 || button.Visibility == Visibility.Collapsed)
            {
                if (button.RenderTransform is TranslateTransform) button.ClearValue(RenderTransformProperty);
                button.Opacity = opacity;
                return;
            }
            var offset = (1 - progress) * (1 - progress);
            var shift = (TranslateTransform)(button.RenderTransform ??= new TranslateTransform());
            shift.Y = distance * offset;
            shift.X = ShowWatchAction ? distance * offset * _actionSide * .55 : 0;
            button.Opacity = opacity * (.3 + .7 * progress);
        }
    }
}
