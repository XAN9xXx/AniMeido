using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using System.Diagnostics;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views.Controls;

public sealed partial class AnimeCard
{
    private PosterLight? _light;
    private bool _lightEnabled;

    private void FollowPointer(PointerRoutedEventArgs args)
    {
        if (!_lightEnabled || !_pointerOver || _dragging || Anime == null
            || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        Light.Aim(args.GetCurrentPoint(CoverHost).Position, 1);
    }

    private PosterLight Light
    {
        get
        {
            if (_light != null) return _light;
            // 只为指针碰到的海报建立绘制层。让角标、选中描边、重试按钮和操作条始终在光照上面。
            _light = new PosterLight(this) { IsHitTestVisible = false };
            CoverHost.Children.Insert(CoverHost.Children.IndexOf(CompletedDim) + 1, _light);
            return _light;
        }
    }

    private sealed class PosterLight(AnimeCard card) : SKCanvasElement
    {
        private const double Reach = 48;
        private Point _point;
        private double _level, _goal;
        private long _sample;
        private int _side;
        private AnimeCard? _neighbor;

        internal void Aim(Point point, double goal)
        {
            if (point == _point && goal == _goal) return;
            _point = point;
            _goal = goal;
            Wake();
        }

        internal void Hide(bool immediately = false)
        {
            if (_sample == 0 && _level == 0) return;
            LeaveEdge(immediately);
            _goal = 0;
            if (!immediately && _level > 0) Wake();
            else
            {
                Pause();
                _level = 0;
                Invalidate();
            }
        }

        private void Wake()
        {
            if (_sample != 0) return;
            _sample = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnFrame;
        }

        private void Pause()
        {
            if (_sample != 0) CompositionTarget.Rendering -= OnFrame;
            _sample = 0;
        }

        private void OnFrame(object? sender, object args)
        {
            if (_sample == 0) return;
            var now = Stopwatch.GetTimestamp();
            var ms = Math.Min(32, Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds);
            _sample = now;
            var duration = card._motionStyle switch { "Fluent10" => 68, "Fluent11" => 98, _ => 122 };
            var step = ms / duration;
            _level = _goal > _level ? Math.Min(_goal, _level + step) : Math.Max(_goal, _level - step);
            if (_goal == 1) Reflect();
            Invalidate();
            if (_level == _goal) Pause();
        }

        private void Reflect()
        {
            var host = card.CoverHost;
            var width = host.ActualWidth;
            var edge = Math.Min(Reach, width * .4);
            var side = _point.Y < 0 || _point.Y > host.ActualHeight || _point.X < 0 || _point.X > width ? 0
                : _point.X < edge ? -1 : _point.X > width - edge ? 1 : 0;
            if (side != _side)
            {
                LeaveEdge(false);
                _side = side;
                if (side != 0) _neighbor = NeighborAt(side < 0 ? -Reach : width + Reach);
            }
            if (_neighbor is not { IsLoaded: true, _pointerOver: false, _dragging: false } next
                || next.XamlRoot != card.XamlRoot) return;
            var other = next.CoverHost;
            var p = host.TransformToVisual(other).TransformPoint(_point);
            var gap = Math.Abs(p.X - Math.Clamp(p.X, 0, other.ActualWidth));
            if (gap >= Reach) next._light?.Hide();
            else next.Light.Aim(p, .48 * (1 - gap / Reach));
        }

        private AnimeCard? NeighborAt(double x)
        {
            if (card.XamlRoot?.Content is not { } root) return null;
            // 只在进入左、右边缘时各探一次当前列表，不监听窗口指针，也不遍历整页。
            for (var parent = VisualTreeHelper.GetParent(card); parent != null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is Page) break;
                if (parent is not (ItemsRepeater or ItemsControl or StackPanel { Orientation: Orientation.Horizontal })) continue;
                var host = card.CoverHost;
                var hit = host.TransformToVisual(root).TransformPoint(new Point(x, host.ActualHeight / 2));
                return VisualTreeHelper.FindElementsInHostCoordinates(hit, (UIElement)parent, true).OfType<AnimeCard>()
                    .FirstOrDefault(c => c != card && c.IsLoaded && c.IsHitTestVisible && c.Visibility == Visibility.Visible && c.Anime != null);
            }
            return null;
        }

        private void LeaveEdge(bool immediately)
        {
            var previous = _neighbor;
            _neighbor = null;
            _side = 0;
            if (previous is { _pointerOver: false }) previous._light?.Hide(immediately);
        }

        protected override void RenderOverride(SKCanvas canvas, Size area)
        {
            if (_level == 0 || area.Width <= 4 || area.Height <= 4) return;
            var paper = card._motionStyle == "Paper";
            var classic = card._motionStyle == "Fluent10";
            var point = new SKPoint((float)_point.X, (float)_point.Y);
            var w = (float)area.Width;
            var h = (float)area.Height;
            var radius = (float)card.CoverHost.CornerRadius.TopLeft;
            var reach = Math.Clamp(w * .68f, 65, 124);
            var pressure = card._pressProgress;
            using var paint = new SKPaint { IsAntialias = true };
            if (!classic)
                Draw(paper ? new(255, 224, 164) : new(222, 243, 255), (paper ? 40 : 31) * (1 - pressure), reach);
            if (pressure > 0)
                Draw(paper ? new(45, 22, 10) : new(6, 20, 34), 52 * pressure, reach * .86f);
            Draw(paper ? new(255, 230, 182) : classic ? new(63, 179, 255) : new(230, 249, 255),
                (classic ? 235 : 178) * (1 - .5 * pressure), reach, classic ? 2 : 1.6f);

            void Draw(SKColor color, double strength, float distance, float line = 0)
            {
                using var shader = SKShader.CreateRadialGradient(point, distance,
                    [color.WithAlpha((byte)Math.Round(strength * _level)), color.WithAlpha(0)], SKShaderTileMode.Clamp);
                paint.Shader = shader;
                paint.Style = line > 0 ? SKPaintStyle.Stroke : SKPaintStyle.Fill;
                paint.StrokeWidth = line;
                var inset = line > 0 ? 1 + line / 2 : 0;
                var bounds = new SKRect(inset, inset, w - inset, h - inset);
                var corner = Math.Max(0, radius - inset);
                canvas.DrawRoundRect(bounds, corner, corner, paint);
            }
        }
    }
}
