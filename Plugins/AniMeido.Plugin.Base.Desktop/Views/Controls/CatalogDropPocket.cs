using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;
using Windows.UI;

namespace AniMeido.Plugin.Base.Views.Controls;

internal enum PocketState { Idle, Ready, Saving, Saved }

/// <summary>松手前外沿与真实落区重合。靠近指针的一小段向内隆起，不扩大命中范围。</summary>
internal sealed class CatalogDropPocket : SKCanvasElement
{
    private readonly Canvas _layer;
    private readonly Border _badge;
    private readonly TextBlock _text;
    private readonly FontIcon _icon;
    private readonly SolidColorBrush _hintFill = new();
    private readonly TranslateTransform _position = new();
    private readonly string _label, _prompt, _confirmation, _glyph;
    private readonly float _corner, _depth;
    private SKColor _page, _wash, _ink;
    private SKRect _stamp;
    private float _seal;
    private Point _point;
    private double _active, _near, _alpha;
    private PocketState? _state;

    internal DragTarget Target { get; }
    internal Point Anchor { get; private set; }

    internal CatalogDropPocket(Canvas layer, DragTarget target, string? style)
    {
        Target = target;
        _layer = layer;
        Width = target.Bounds.Width;
        Height = target.Bounds.Height;
        Canvas.SetLeft(this, target.Bounds.Left);
        Canvas.SetTop(this, target.Bounds.Top);
        var resources = Application.Current.Resources;
        var classic = style == "Fluent10";
        var paper = style == "Paper";
        _corner = classic ? 0 : paper ? 20 : 12;
        _depth = classic ? 4 : paper ? 14 : 8;
        Anchor = new(target.Bounds.Left + Width / 2, target.Bounds.Top + Height / 2);
        _label = DragDropService.GetActionLabel(target.Action);
        (_glyph, _prompt, _confirmation) = target.Action switch
        {
            DragAction.Watching => ("\uE768", "松开追番", "已追番"),
            DragAction.Following => ("\uE1CE", "松开关注", "已关注"),
            DragAction.Blocked => ("\uE25B", "松开屏蔽", "已屏蔽"),
            DragAction.PlanToWatch => ("\uE823", "松开补番", "已加入补番"),
            DragAction.Completed => ("\uE930", "松开标记看完", "已标记看完"),
            DragAction.Dropped => ("\uE71A", "松开弃番", "已弃番"),
            DragAction.NotInterested => ("\uE711", "松开设为不感兴趣", "已设为不感兴趣"),
            _ => ("", _label, _label),
        };
        _icon = new FontIcon { FontFamily = (FontFamily)resources["DesktopSymbolFontFamily"], FontSize = 16 };
        _text = new TextBlock
        {
            FontFamily = (FontFamily)resources["DesktopUiFontFamily"],
            FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        };
        _badge = new Border
        {
            CornerRadius = new CornerRadius(classic ? 0 : paper ? 20 : 8),
            BorderThickness = new Thickness(1), Height = 34,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _icon, _text } },
            RenderTransform = _position,
        };
        layer.Children.Add(this);
        layer.Children.Add(_badge);
        RefreshPalette();
    }

    internal void RefreshPalette()
    {
        var (fill, edge) = DragZonePalette.For(Target.Action, _layer.ActualTheme == ElementTheme.Dark);
        _wash = new SKColor(0xff000000 | fill);
        _ink = new SKColor(0xff000000 | edge);
        var page = ((SolidColorBrush)Application.Current.Resources["DesktopPageBrush"]).Color;
        _page = new SKColor(page.R, page.G, page.B);
        _hintFill.Color = Color.FromArgb(255, _wash.Red, _wash.Green, _wash.Blue);
        _icon.Foreground = Brush(_ink);
        Invalidate();
        _text.Foreground = (Brush)Application.Current.Resources["DesktopTextBrush"];

        static SolidColorBrush Brush(SKColor color)
            => new(Color.FromArgb(255, color.Red, color.Green, color.Blue));
    }

    internal bool Update(Point point, Rect poster, PocketState state, double opacity, double seal, bool motion, double ms)
    {
        var area = Target.Bounds;
        var active = state != PocketState.Idle;
        var stamping = state is PocketState.Saving or PocketState.Saved;
        var dx = point.X - Math.Clamp(point.X, area.Left, area.Right);
        var dy = point.Y - Math.Clamp(point.Y, area.Top, area.Bottom);
        var near = motion ? Math.Max(0, 1 - Math.Sqrt(dx * dx + dy * dy) / 96) : 0;
        var weight = active ? 1d : 0;
        if (active || _alpha != opacity || _active != 0 || _near != 0 || near != 0) Invalidate();
        _active = motion ? Approach(_active, weight, ms / 95) : weight;
        _near = motion ? Approach(_near, near, ms / 75) : 0;
        _point = new Point(point.X - area.Left, point.Y - area.Top);

        ShowCaption(state);
        var w = _badge.DesiredSize.Width / 2;
        var h = _badge.Height / 2;
        var (desired, detached) = PlaceCaption(point, poster, state, w, h);

        // 设置允许 8% 的小落区。文字放不下时单独给它底色，不能扩张实际可松手的位置。
        _badge.Background = detached ? _hintFill : null;
        _badge.BorderBrush = detached ? _icon.Foreground : null;
        _seal = stamping && !detached ? (float)seal : 0;
        _alpha = stamping && detached ? opacity * (1 - seal) : opacity;
        var blend = motion && !stamping ? 1 - Math.Exp(-ms / 28) : 1;
        Anchor = new(Slide(Anchor.X, desired.X), Slide(Anchor.Y, desired.Y));
        _position.X = Anchor.X - w;
        _position.Y = Anchor.Y - h;
        if (stamping)
        {
            _stamp = SKRect.Create((float)(_position.X - area.Left - 4), (float)(_position.Y - area.Top),
                (float)(2 * w + 8), (float)(2 * h));
        }
        var ink = Math.Clamp(opacity * 1.8 - .8, 0, 1);
        if (active && !stamping)
        {
            // 快速横穿时，文字让位的途中不要从海报下露出半个字。
            var gap = Math.Max(Math.Abs(Anchor.X - (poster.X + poster.Width / 2)) - w - poster.Width / 2,
                Math.Abs(Anchor.Y - (poster.Y + poster.Height / 2)) - h - poster.Height / 2);
            ink *= Math.Clamp((gap + 6) / 12, 0, 1);
        }
        // 快速写入不闪过“正在保存”，成功前也不提前打勾。
        _badge.Opacity = state switch
        {
            PocketState.Saving => ink * Math.Max(0, 5 * seal - 4),
            PocketState.Saved => ink * seal,
            _ => ink,
        };
        return _near != near || _active != weight || Anchor != desired;

        double Slide(double from, double to) => Math.Abs(to - from) < .5 || blend == 1 ? to : from + (to - from) * blend;
    }

    private void ShowCaption(PocketState state)
    {
        if (state == _state) return;
        _state = state;
        // 区域可以重叠。实际命中的动作要盖住其它区域，但始终在海报下面。
        var active = state != PocketState.Idle;
        Canvas.SetZIndex(this, active ? 1 : 0);
        Canvas.SetZIndex(_badge, active ? 2 : 0);
        var caption = state switch
        {
            PocketState.Idle => _label,
            PocketState.Saving => "正在保存…",
            PocketState.Saved => _confirmation,
            _ => _prompt,
        };
        var compact = !active && Width < 110;
        _icon.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _badge.Padding = compact ? default : new Thickness(7, 0, 7, 0);
        _text.FontSize = compact ? Math.Clamp((Width - 6) / caption.Length, 11, 15) : 15;
        _text.Text = caption;
        _icon.Glyph = state == PocketState.Saved ? "\uE73E" : _glyph;
        _badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    }

    private (Point Location, bool Detached) PlaceCaption(Point point, Rect poster, PocketState state, double w, double h)
    {
        var area = Target.Bounds;
        var x = area.Left + area.Width / 2;
        var y = area.Top + area.Height / 2;
        var detached = false;
        if (state is PocketState.Saving or PocketState.Saved)
        {
            x = Fit(point.X, area.Left, area.Right, w + 7);
            // 系统箭头停在松手处。通常把确认收在它上方，到顶时改放在箭头下方。
            y = point.Y - h - 7;
            if (y < h + 4) y = point.Y + h + 23;
            detached = area.Width < 2 * w + 14 || y - h < area.Top || y + h > area.Bottom;
        }
        else if (state == PocketState.Ready)
        {
            var left = poster.Left - area.Left;
            var right = area.Right - poster.Right;
            var above = poster.Top - area.Top;
            var below = area.Bottom - poster.Bottom;
            if (Math.Max(above, below) >= 2 * h + 10)
            {
                x = Fit(x + (point.X - x) * .3, area.Left, area.Right, w + 4);
                y = above > below ? poster.Top - h - 6 : poster.Bottom + h + 6;
                detached = area.Width < 2 * w + 8;
            }
            else
            {
                detached = Math.Max(left, right) < 2 * w + 12 || area.Height < 2 * h + 8;
                var onLeft = detached ? x > _layer.ActualWidth / 2 : left > right;
                x = onLeft ? poster.Left - w - 8 : poster.Right + w + 8;
                y += (point.Y - y) * .3;
            }
        }

        x = Fit(x, 0, _layer.ActualWidth, w + 4);
        y = Fit(y, 0, _layer.ActualHeight, h + 4);
        return (new Point(x, y), detached);

        static double Fit(double value, double min, double max, double inset)
            => max - min > 2 * inset ? Math.Clamp(value, min + inset, max - inset) : (min + max) / 2;
    }

    private static double Approach(double value, double target, double step)
        => Math.Abs(target - value) <= step ? target : value + Math.CopySign(step, target - value);

    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (_alpha <= 0) return;
        using var saved = new SKAutoCanvasRestore(canvas);
        var width = (float)area.Width;
        var height = (float)area.Height;
        // 只在落库成功后将整个落区收束到松手处，失败时仍保留原来的返回路径。
        var bounds = new SKRect(Seal(1, _stamp.Left), Seal(1, _stamp.Top),
            Seal(width - 1, _stamp.Right), Seal(height - 1, _stamp.Bottom));
        var radius = Math.Min(_corner, Math.Min(bounds.Width, bounds.Height) / 2);
        var tint = .54 + .16 * _near + .30 * _active;
        var fill = new SKColor(Mix(_page.Red, _wash.Red), Mix(_page.Green, _wash.Green), Mix(_page.Blue, _wash.Blue), Alpha(255));
        using var paint = new SKPaint { IsAntialias = true, Color = fill };
        canvas.DrawRoundRect(bounds, radius, radius, paint);
        if (_near > 0 && _seal == 0)
        {
            // 只在指针附近加深动作色。即使抓点落在区域中央，也能看出回馈来自哪里。
            using var focus = SKShader.CreateRadialGradient(new SKPoint((float)_point.X, (float)_point.Y),
                Math.Clamp(Math.Min(width, height) * .8f, 74, 148),
                [_ink.WithAlpha(Alpha(45 * _near)), _ink.WithAlpha(0)], SKShaderTileMode.Clamp);
            paint.Shader = focus;
            canvas.DrawRoundRect(bounds, radius, radius, paint);
            paint.Shader = null;
        }
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = (float)(1 + .6 * _active);
        paint.Color = _ink.WithAlpha(Alpha(52 + 60 * _near + 104 * _active));
        canvas.DrawRoundRect(bounds, radius, radius, paint);
        if (_near == 0 || _seal > 0) return;

        paint.Style = SKPaintStyle.Fill;
        paint.Color = _ink.WithAlpha(Alpha(110 + 72 * _active));
        var px = (float)_point.X;
        var py = (float)_point.Y;
        Edge(width, px, py);
        canvas.Translate(width, 0);
        canvas.RotateDegrees(90);
        Edge(height, py, width - px);
        canvas.Translate(height, 0);
        canvas.RotateDegrees(90);
        Edge(width, width - px, height - py);
        canvas.Translate(width, 0);
        canvas.RotateDegrees(90);
        Edge(height, height - py, px);

        float Seal(float from, float to) => from + (to - from) * _seal;
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * tint);
        byte Alpha(double value) => (byte)Math.Round(value * _alpha);

        void Edge(float length, float along, float distance)
        {
            var depth = _depth * (float)_near * Math.Max(0, 1 - Math.Abs(distance) / 88);
            if (depth < .2f || length <= 2 * radius + 4) return;
            var center = Math.Clamp(along, radius + 2, length - radius - 2);
            var left = Math.Max(radius, center - 66);
            var right = Math.Min(length - radius, center + 66);
            if (_corner == 0)
            {
                canvas.DrawRect(left, 0, right - left, depth, paint);
                return;
            }
            using var curve = new SKPathBuilder();
            curve.MoveTo(left, 1);
            curve.CubicTo((left + center) / 2, 1, (left + 2 * center) / 3, 1 + depth, center, 1 + depth);
            curve.CubicTo((right + 2 * center) / 3, 1 + depth, (right + center) / 2, 1, right, 1);
            curve.Close();
            using var path = curve.Detach();
            canvas.DrawPath(path, paint);
        }
    }
}
