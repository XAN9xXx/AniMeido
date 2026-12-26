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
    private DampedAxis _markerOffset;
    private long _markerSample;

    private void MoveSelectionMarker(DesktopShellNavigationItem? next)
    {
        if (next == _markedItem) return;
        var previous = _markedItem;
        // 设置项在固定的独立区域，标记不跨越滚动视口。暖纸使用底色选择，没有色条。
        if (previous == _settingsButton || next == _settingsButton
            || previous?.SelectionMarker is not { IsLoaded: true, ActualWidth: > 0 } from
            || next?.SelectionMarker is not { IsLoaded: true, ActualWidth: > 0 } to
            || Application.Current.Resources["DesktopMotionEnabled"] is not true)
        {
            StopSelectionMarker();
            _markedItem = next;
            return;
        }
        var y = from.TransformToVisual(to).TransformPoint(new Point(0, from.ActualHeight / 2)).Y - to.ActualHeight / 2;
        var velocity = _movingMarker == from ? _markerOffset.Velocity : 0;
        StopSelectionMarker();
        _markedItem = next;
        // 向上移动时，下面那一行的悬停底色还在淡出；把标记所在行临时画在它前面。
        Canvas.SetZIndex(next, 1);
        _movingMarker = to;
        _markerOffset = new DampedAxis(y, velocity);
        to.RenderTransformOrigin = new Point(.5, .5);
        to.RenderTransform = new CompositeTransform { TranslateY = y };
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
        _markerOffset = _markerOffset.Advance(elapsed, 0, .045);
        var speed = Math.Abs(_markerOffset.Velocity);
        if (Math.Abs(_markerOffset.Value) < .25 && speed < .015)
        {
            StopSelectionMarker();
            return;
        }
        transform.TranslateY = _markerOffset.Value;
        if (_theme.CurrentAppearance.VisualStyle == DesktopVisualStyle.Fluent11)
            transform.ScaleY = 1 + Math.Min(.9, speed * .35);
    }

    private void StopSelectionMarker()
    {
        if (_movingMarker == null) return;
        CompositionTarget.Rendering -= OnSelectionMarkerRendering;
        _markedItem?.ClearValue(Canvas.ZIndexProperty);
        _movingMarker.ClearValue(UIElement.RenderTransformProperty);
        _movingMarker = null;
    }
}
