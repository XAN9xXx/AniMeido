using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;
using Windows.UI;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>一轮卡片拖动的视觉。只借用原卡的封面，不参与命中，也不延长拖放输入的生命周期。</summary>
internal sealed class CatalogDragPreview
{
    private enum Phase { Held, Saving, Saved, Returning }

    private readonly Canvas _layer;
    private readonly AnimeCard _source;
    private readonly int? _animeId;
    private readonly Border? _header;
    private TextBlock? _cancelHint;
    private readonly Action _closed;
    private readonly CatalogDropPocket[] _pockets;
    private readonly List<(FrameworkElement Element, double Opacity, AnimeCard? Card)> _clipped = [];
    private readonly Grid _poster;
    private readonly Border? _shadow;
    private readonly Border _rim;
    private readonly CompositeTransform _pose = new();
    private readonly Rect _origin;
    private readonly Point _grip;
    private readonly Point _start;
    private readonly double _sourceOpacity;
    private readonly double _liftMs;
    private readonly double _maxTilt;
    private Phase _phase;
    private Point _point;
    private DragTarget? _target;
    private long _sample;
    private double _age, _saveMs, _exitMs;
    private double _lastX, _velocity, _tilt;
    private double _scale, _initialScale;
    private bool _placed, _closedOut;

    internal CatalogDragPreview(CatalogDragFeedback feedback, AnimeCard source, DragTarget[] targets, Action closed)
    {
        _layer = feedback.Layer;
        _source = source;
        _animeId = source.Anime?.ID;
        _sourceOpacity = source.Opacity;
        _closed = closed;
        var (cover, press, pressScale) = source.DragOrigin(_layer);
        _origin = cover;
        _start = press;
        var resources = Application.Current.Resources;
        var style = resources["DesktopSectionMotionStyle"] as string;
        (_liftMs, _maxTilt) = style switch
        {
            "Fluent10" => (96, 0),
            "Fluent11" => (128, 2.5),
            _ => (158, 5),
        };

        // 落区可能只遮住筛选栏或角标的半行字。拿起时测一次，整组淡出，不移动列表。
        foreach (var group in feedback.FilterGroups ?? []) Clip(group, null);
        foreach (var card in feedback.Cards ?? RealizedCards(feedback.Body))
            foreach (var badge in card.CoverBadges()) Clip(badge, card);

        void Clip(FrameworkElement item, AnimeCard? card)
        {
            if (!item.IsLoaded || item.Visibility != Visibility.Visible || item.ActualWidth <= 0) return;
            var box = PaperCardPose.Bounds(item, _layer);
            if (targets.Any(t => t.Bounds.Left < box.Right && t.Bounds.Right > box.Left
                && t.Bounds.Top < box.Bottom && t.Bounds.Bottom > box.Top))
                _clipped.Add((item, item.Opacity, card?.ShowQuickActions == true ? card : null));
        }
        _header = MakeHeader(feedback.Body, targets);
        _pockets = targets.Select(target => new CatalogDropPocket(_layer, target, style)).ToArray();
        var width = style == "Fluent10" ? 48 : 56;
        var height = width * 1.5;
        _initialScale = cover.Width * pressScale / width;
        // 海报内保留原抓点。按在标题或详细信息上时，抓住离它最近的一侧。
        _grip = new Point(width * Math.Clamp((press.X - cover.X) / Math.Max(1, cover.Width), 0, 1),
            height * Math.Clamp((press.Y - cover.Y) / Math.Max(1, cover.Height), 0, 1));
        _pose.CenterX = _grip.X;
        _pose.CenterY = _grip.Y;
        var radius = (CornerRadius)resources["DesktopCoverRadius"];
        // Uno 会分别混合底色与图像。归位时两张相同的封面之间不能再透出一层占位色。
        var image = source.DisplayedCover;
        var frame = new Border
        {
            CornerRadius = radius,
            Background = image == null ? (Brush)resources["DesktopPlaceholderBrush"] : null,
            Child = image != null
                ? new Image { Source = image, Stretch = Stretch.UniformToFill }
                : new TextBlock { Text = source.Anime?.Title, TextWrapping = TextWrapping.Wrap, MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Margin = new Thickness(4),
                    Foreground = (Brush)resources["DesktopTextBrush"], VerticalAlignment = VerticalAlignment.Center },
        };
        _poster = new Grid { Width = width, Height = height, RenderTransform = _pose };
        if (style != "Fluent10")
        {
            _shadow = new Border
            {
                CornerRadius = radius,
                Background = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0)),
                RenderTransform = new TranslateTransform { X = 1, Y = 3 },
            };
            _poster.Children.Add(_shadow);
        }
        _poster.Children.Add(frame);
        // 描边叠在海报上，不挤占图像尺寸，否则落回时封面上的字会缩一下。
        _rim = new Border
        {
            CornerRadius = radius,
            BorderThickness = new Thickness(style == "Paper" ? 2 : 1),
            BorderBrush = (Brush)resources["DesktopSurfaceBrush"],
        };
        _poster.Children.Add(_rim);
        Canvas.SetZIndex(_poster, 3);
        _layer.Children.Add(_poster);
        DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
    }

    // 人物与标签页没有常驻的海报集合。只查看已实现的容器，遇到卡片就不再深入模板。
    private static IEnumerable<AnimeCard> RealizedCards(DependencyObject element)
    {
        if (element is UIElement { Visibility: Visibility.Collapsed }) yield break;
        if (element is AnimeCard card)
        {
            yield return card;
            yield break;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (var child in RealizedCards(VisualTreeHelper.GetChild(element, i)))
                yield return child;
    }

    // 顶部落区正好叠在筛选栏上。拖动时借用这块空间，不挪动列表，也不遮住自定义落区。
    private Border? MakeHeader(FrameworkElement body, DragTarget[] targets)
    {
        var height = body.TransformToVisual(_layer).TransformPoint(default).Y;
        var width = _layer.ActualWidth;
        if (height <= 0 || !targets.Any(t => t.Bounds.Top < height)) return null;
        var resources = Application.Current.Resources;
        var header = new Border { Width = width, Height = height, Background = (Brush)resources["DesktopPageBrush"] };
        var free = targets.Where(t => t.Bounds.Top < height)
            .Min(t => Math.Max(width / 2 - t.Bounds.Right, t.Bounds.Left - width / 2));
        if (free > 84)
        {
            var font = (FontFamily)resources["DesktopUiFontFamily"];
            _cancelHint = new TextBlock { Text = "按 Esc 取消拖动", FontFamily = font, FontSize = 13,
                TextAlignment = TextAlignment.Center, Foreground = (Brush)resources["DesktopMutedBrush"] };
            header.Child = new StackPanel
            {
                MaxWidth = 2 * free - 48, Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = _source.Anime?.Title, FontFamily = font, FontSize = 18, FontWeight = FontWeights.SemiBold,
                        TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = (Brush)resources["DesktopTextBrush"] },
                    _cancelHint,
                },
            };
        }
        _layer.Children.Add(header);
        return header;
    }

    private static bool Motion => Application.Current.Resources["DesktopMotionEnabled"] is true;

    internal void Move(Point point, DragTarget? target)
    {
        if (_closedOut || _phase != Phase.Held || _placed && point == _point && target == _target) return;
        if (!_placed)
        {
            // 首次移动可能直接跨到另一角，不能在那里闪出一张原尺寸的海报。
            var distance = Math.Max(Math.Abs(point.X - _start.X), Math.Abs(point.Y - _start.Y));
            _initialScale = 1 + Math.Max(0, _initialScale - 1) * Math.Clamp((144 - distance) / 126, 0, 1);
            _lastX = point.X;
            _placed = true;
        }

        _point = point;
        _target = target;
        // 指针位置不做缓动。只有大小、侧倾和边缘在后续帧里收束。
        Paint(0);
    }

    internal void Release(Point point, DragTarget target)
    {
        Move(point, target);
        _phase = Phase.Saving;
        if (_cancelHint != null) _cancelHint.Text = "";
        Paint(0);
    }

    internal void Finish(bool saved)
    {
        if (_closedOut) return;
        // 写入失败时由拖放入口显示错误对话框，不再从已经收起的落区重新弹出海报。
        if (!Motion || !_placed || !saved && _phase == Phase.Saving && _saveMs > 0) { Stop(); return; }
        _phase = saved ? Phase.Saved : Phase.Returning;
        _exitMs = 0;
        Paint(0);
    }

    private bool AdvanceTilt(double ms, bool motion)
    {
        if (!motion || _maxTilt == 0)
        {
            _lastX = _point.X;
            _velocity = _tilt = 0;
            return false;
        }
        // 按渲染帧的净位移估算速度，同一帧的多次移动不会叠加倾角。转向先减速，再向另一侧倾。
        if (ms > 0)
        {
            var speed = _phase == Phase.Held ? (_point.X - _lastX) / ms : 0;
            _lastX = _point.X;
            _velocity = Math.Clamp(_velocity + (speed - _velocity) * (1 - Math.Exp(-ms / 66)), -1.25, 1.25);
            _tilt += (Math.Clamp(_velocity, -1, 1) * _maxTilt - _tilt) * (1 - Math.Exp(-ms / 32));
            if (Math.Abs(_tilt) < .04 && Math.Abs(_velocity) * _maxTilt < .04) _velocity = _tilt = 0;
        }
        return _lastX != _point.X || _velocity != 0 || _tilt != 0;
    }

    private void Paint(double ms)
    {
        if (_closedOut) return;
        var motion = Motion;
        var returning = _phase == Phase.Returning;
        var saved = _phase == Phase.Saved;
        var exiting = returning || saved;
        if (exiting && !motion) { Stop(); return; }
        if (exiting) _exitMs += ms;
        else _age = motion ? Math.Min(_liftMs, _age + ms) : _liftMs;
        var saving = _phase == Phase.Saving;
        var stamping = saving || saved;
        // 松手就收束；存储慢也不会一直盖住工具栏。只有成功提示的停留时间从写入完成算起。
        if (saving) _saveMs = motion ? Math.Min(_liftMs, _saveMs + ms) : _liftMs;
        var lift = Ease(_age / _liftMs);
        // 回程先对齐原图，再交还显示。错位时混合两张半透明海报会让封面文字出现重影。
        var travelMs = returning ? _liftMs * 1.15 : _liftMs;
        var progress = Math.Min(1, (_saveMs + _exitMs) / travelMs);
        var exit = progress * progress * (3 - 2 * progress);
        var fade = saved ? Ease((_saveMs + _exitMs - _liftMs - 215) / 115) : returning ? Ease((_exitMs - travelMs) / 36) : 0;
        if (fade >= 1) { Stop(); return; }

        var tilting = AdvanceTilt(ms, motion);
        if (!exiting)
            _scale = _initialScale + (1 - _initialScale) * lift;
        var x = _point.X;
        var y = _point.Y;
        var scale = _scale;
        if (returning)
        {
            x += (_origin.X + _origin.Width * _grip.X / _poster.Width - x) * exit;
            y += (_origin.Y + _origin.Height * _grip.Y / _poster.Height - y) * exit;
            scale += (_origin.Width / _poster.Width - scale) * exit;
        }

        var more = motion && (exiting || lift < 1 || tilting || saving && progress < 1);
        var opacity = lift * (1 - exit);
        var poster = new Rect(x - _grip.X * scale, y - _grip.Y * scale, _poster.Width * scale, _poster.Height * scale);
        UpdateHeader(poster, opacity);
        foreach (var pocket in _pockets)
        {
            var active = pocket.Target == _target;
            var alpha = stamping && active ? (lift + (1 - lift) * exit) * (1 - fade) : opacity;
            var state = !active ? PocketState.Idle : saved ? PocketState.Saved :
                saving ? PocketState.Saving : PocketState.Ready;
            more |= pocket.Update(_point, poster, state, alpha, exit, motion, ms);
            if (stamping && active)
            {
                x += (pocket.Anchor.X - x) * exit;
                y += (pocket.Anchor.Y - y) * exit;
                scale *= 1 - exit;
            }
        }

        _pose.Rotation = _tilt * (1 - exit);
        _pose.ScaleX = _pose.ScaleY = scale;
        _pose.TranslateX = x - _grip.X;
        _pose.TranslateY = y - _grip.Y;
        _rim.Opacity = opacity;
        if (_shadow != null) _shadow.Opacity = opacity;
        _poster.Opacity = returning ? 1 - fade : 1 - exit;
        SetLift(opacity, exit);
        if (more && _sample == 0)
        {
            _sample = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnFrame;
        }
        else if (!more) Pause();
    }

    private void SetLift(double progress, double exit)
    {
        _source.Opacity = _sourceOpacity * (_source.Anime?.ID == _animeId ? 1 - .62 * progress : 1);
        foreach (var (item, opacity, card) in _clipped)
        {
            // 拾取从当前亮度继续淡出，不让正要复现的评分闪一下。归还时逐步解除上限。
            var dimmed = opacity * (1 - progress);
            if (card?.TrySetDropExposure(item, dimmed + (1 - opacity) * exit) != true)
                item.Opacity = dimmed;
        }
    }

    private void UpdateHeader(Rect poster, double opacity)
    {
        if (_header == null) return;
        _header.Opacity = Math.Min(1, opacity * 1.5);
        if (_header.Child is not FrameworkElement title) return;

        // 经过两侧之间的空当时，让标题退到海报后面。切回筛选栏前先收走文字。
        var gap = Math.Max(Math.Abs(poster.X + (poster.Width - _header.Width) / 2) - (title.ActualWidth + poster.Width) / 2,
            poster.Top - (_header.Height + title.ActualHeight) / 2);
        title.Opacity = Math.Clamp(2 * opacity - 1, 0, 1) * Math.Clamp(gap / 40, 0, 1);
    }

    private static double Ease(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    private void OnFrame(object? sender, object args)
    {
        if (_sample == 0) return;
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds;
        _sample = now;
        Paint(Math.Min(40, elapsed));
    }

    private void OnAppearanceChanged(object? sender, EventArgs args)
    {
        foreach (var pocket in _pockets) pocket.RefreshPalette();
        Paint(0);
    }

    private void Pause()
    {
        if (_sample == 0) return;
        CompositionTarget.Rendering -= OnFrame;
        _sample = 0;
    }

    internal void Stop()
    {
        if (_closedOut) return;
        _closedOut = true;
        Pause();
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        SetLift(0, 1);
        _layer.Children.Clear();
        _closed();
    }
}
