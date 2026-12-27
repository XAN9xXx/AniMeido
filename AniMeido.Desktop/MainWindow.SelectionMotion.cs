using AniMeido.App.Controls;
using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;

namespace AniMeido.App;

public sealed partial class MainWindow
{
    private DesktopShellNavigationItem? _markedItem;
    private Border? _movingMarker;
    private double _markerTop;
    private DampedAxis _markerOffset;
    private long _markerSample;

    private void MoveSelectionMarker(DesktopShellNavigationItem? next)
    {
        if (next == _markedItem) return;
        var previous = _markedItem;
        var paper = _theme.CurrentAppearance.VisualStyle == DesktopVisualStyle.Paper;
        FrameworkElement? from = paper ? previous : previous?.SelectionMarker;
        FrameworkElement? to = paper ? next : next?.SelectionMarker;
        // 设置项在固定的独立区域，标记不跨越滚动视口。
        if (next == null || previous == _settingsButton || next == _settingsButton
            || from is not { IsLoaded: true, ActualWidth: > 0 }
            || to is not { IsLoaded: true, ActualWidth: > 0 }
            || Application.Current.Resources["DesktopMotionEnabled"] is not true)
        {
            StopSelectionMarker();
            _markedItem = next;
            return;
        }
        var y = from.TransformToVisual(to).TransformPoint(new Point(0, from.ActualHeight / 2)).Y - to.ActualHeight / 2;
        // Fluent 的位移已经包含在行内色条的坐标里。暖纸的底片是独立图层，折返要加上尚未走完的位移。
        if (paper && _movingMarker == PaperSelectionPlate) y += _markerOffset.Value;
        var velocity = _movingMarker != null ? _markerOffset.Velocity : 0;
        StopSelectionMarker();
        _markedItem = next;
        var pose = new CompositeTransform();
        if (paper)
        {
            var origin = next.TransformToVisual(NavigationItems).TransformPoint(default);
            pose.TranslateX = origin.X;
            _markerTop = origin.Y;
            _movingMarker = PaperSelectionPlate;
            PaperSelectionPlate.Width = next.ActualWidth;
            PaperSelectionPlate.Height = next.ActualHeight;
            PaperSelectionPlate.CornerRadius = next.CornerRadius;
            next.MoveBackgroundTo(PaperSelectionPlate);
            PaperSelectionPlate.Visibility = Visibility.Visible;
        }
        else
        {
            // 返回上一行时，防止仍在淡出的悬停底色盖住色条。
            Canvas.SetZIndex(next, 1);
            _movingMarker = (Border)to;
            _movingMarker.RenderTransformOrigin = new Point(.5, .5);
        }
        _markerOffset = new DampedAxis(y, velocity);
        pose.TranslateY = _markerTop + y;
        _movingMarker.RenderTransform = pose;
        _markerSample = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSelectionMarkerRendering;
    }

    private void OnSelectionMarkerRendering(object? sender, object args)
    {
        if (_movingMarker is not { IsLoaded: true, RenderTransform: CompositeTransform transform })
        {
            StopSelectionMarker();
            return;
        }
        var now = Stopwatch.GetTimestamp();
        var elapsed = Math.Min(20, Stopwatch.GetElapsedTime(_markerSample, now).TotalMilliseconds);
        _markerSample = now;
        _markerOffset = _markerOffset.Advance(elapsed, 0, _movingMarker == PaperSelectionPlate ? .036 : .045);
        var speed = Math.Abs(_markerOffset.Velocity);
        if (Math.Abs(_markerOffset.Value) < .25 && speed < .015)
        {
            StopSelectionMarker();
            return;
        }
        transform.TranslateY = _markerTop + _markerOffset.Value;
        if (_theme.CurrentAppearance.VisualStyle == DesktopVisualStyle.Fluent11)
            transform.ScaleY = 1 + Math.Min(.9, speed * .35);
    }

    private void StopSelectionMarker()
    {
        if (_movingMarker == null) return;
        CompositionTarget.Rendering -= OnSelectionMarkerRendering;
        if (_movingMarker == PaperSelectionPlate)
        {
            _markedItem?.MoveBackgroundTo(null);
            PaperSelectionPlate.Visibility = Visibility.Collapsed;
            PaperSelectionPlate.Background = null;
            _markerTop = 0;
        }
        else _markedItem?.ClearValue(Canvas.ZIndexProperty);
        _movingMarker.ClearValue(UIElement.RenderTransformProperty);
        _movingMarker = null;
    }
}
