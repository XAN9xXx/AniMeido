using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using System.Diagnostics;

namespace AniMeido.Plugin.Base.Views.Controls;

// 两端都在页面坐标系中测量。行被回收后，只保留作品标识、矩形和一张已显示的封面。
internal sealed record PaperCardPose(Rect Sheet, Rect Cover, Rect Title, double FontSize, bool CoverVisible = true, bool TitleVisible = true)
{
    internal double PressScale { get; init; } = 1;
    internal Point PressOrigin { get; init; } = new(.5, .5);

    internal static Rect ScaleFrom(Rect rect, Rect sheet, Point origin, double scale)
    {
        var x = sheet.X + sheet.Width * origin.X;
        var y = sheet.Y + sheet.Height * origin.Y;
        return new(x + (rect.X - x) * scale, y + (rect.Y - y) * scale, rect.Width * scale, rect.Height * scale);
    }

    // Uno 换算正在缩放的坐标时会产生亚像素误差。把它再次写回 Canvas 会触发下一轮布局。
    internal bool MatchesLayout(PaperCardPose other) =>
        CoverVisible == other.CoverVisible && TitleVisible == other.TitleVisible && FontSize == other.FontSize
        && Close(Sheet, other.Sheet) && Close(Cover, other.Cover) && Close(Title, other.Title);

    private static bool Close(Rect a, Rect b) =>
        Math.Abs(a.X - b.X) < .1 && Math.Abs(a.Y - b.Y) < .1
        && Math.Abs(a.Width - b.Width) < .1 && Math.Abs(a.Height - b.Height) < .1;

    internal static Rect Bounds(FrameworkElement element, UIElement relativeTo)
        => element.TransformToVisual(relativeTo).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
}

internal sealed class PaperCardTrip(int id, string title, ImageSource? image, PaperCardPose origin)
{
    internal int Id { get; } = id;
    internal string Title { get; } = title;
    internal ImageSource? Image { get; } = image;
    internal PaperCardPose Origin { get; } = origin;
    internal PaperCardPose? Detail { get; set; }
    internal static bool Enabled => Application.Current.Resources.TryGetValue("DesktopPaperCardMotionEnabled", out var enabled) && enabled is true;
}

internal sealed class PaperCardMotion(Canvas layer, FrameworkElement body)
{
    private Storyboard? _reveal;
    private PaperCardPose? _card;
    private PaperCardPose? _page;
    private PaperCardPose? _basis;
    private Action? _completed;
    private long _sample;
    private PaperTravel _travel;
    private double _release;
    private Rect _coverTarget;
    private Point _titleTarget;
    private double _anchorEdge;
    private double _reflowMs;
    private bool _closing;
    private bool _bodyAcceptedInput;
    private Border? _backdrop;
    private UIElement? _heading;
    private UIElement? _poster;
    private double _preview;
    internal bool Active => layer.Children.Count != 0;
    internal bool Waiting => Active && _page is null;

    internal void Hold(PaperCardTrip trip, PaperCardPose from, bool suspendInput = false)
    {
        Stop();
        var resources = Application.Current.Resources;
        var sheet = new Border { Background = (Brush)resources["DesktopPageBrush"], BorderBrush = (Brush)resources["DesktopLineBrush"],
            BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)resources["DesktopControlRadius"] };
        var cover = new Border { Opacity = from.CoverVisible ? 1 : 0, Background = (Brush)resources["DesktopPlaceholderBrush"], CornerRadius = (CornerRadius)resources["DesktopCoverRadius"],
            Child = new Image { Source = trip.Image, Stretch = Stretch.UniformToFill } };
        var title = new TextBlock { Text = trip.Title, Opacity = from.TitleVisible && !suspendInput ? 1 : 0,
            Style = (Style)resources["AniMeidoPageTitleStyle"], FontSize = from.FontSize, TextWrapping = TextWrapping.Wrap };
        layer.Children.Add(sheet);
        layer.Children.Add(cover);
        layer.Children.Add(title);
        Place(sheet, from.Sheet);
        Place(cover, from.Cover);
        Place(title, from.Title);
        _bodyAcceptedInput = body.IsHitTestVisible;
        if (suspendInput)
        {
            body.IsHitTestVisible = false;
            body.Opacity = 0;
        }
    }

    internal void Play(PaperCardPose from, PaperCardPose to, Action? expanded = null)
    {
        if (!Waiting) return;
        _closing = expanded is null;
        _completed = expanded;
        _card = _closing ? to : from;
        _page = _closing ? from : to;
        _travel = PaperTravel.Card(_closing);
        _release = 0;
        _reflowMs = 0;
        foreach (var child in layer.Children) child.RenderTransform = new CompositeTransform();
        ArrangeTravel();
        _sample = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    internal bool Reverse(Action returned)
    {
        if (_sample == 0 || _closing) return false;
        _closing = true;
        _completed = returned;
        _sample = Stopwatch.GetTimestamp();
        return true;
    }

    internal void FollowDetail(PaperCardPose to)
    {
        if (_page == null || _closing || _page.MatchesLayout(to)) return;
        if (_travel.Coverage < 1 && _reflowMs == 0 && (_page.Cover != to.Cover || _page.Title != to.Title))
            _reflowMs = 120;
        _page = to;
        // 图片解码或换行只改变排版终点，不重启计时，也不读回已经缩放的标题。
        if (_sample != 0) ArrangeTravel();
        else PlacePage(to);
    }

    private void ArrangeTravel()
    {
        // 反向时仍以同一套排版尺寸为基准，不重新测量或交换两层。
        _basis = _closing ? _card! : _page!;
        Place((FrameworkElement)layer.Children[0], _basis.Sheet);
        Place((FrameworkElement)layer.Children[1], _basis.Cover);
        PlaceTitle(_page!);
        Draw(0);
    }

    private void OnRendering(object? sender, object args)
    {
        if (_sample == 0) return;
        var now = Stopwatch.GetTimestamp();
        // 新建详情页可能占用数帧。首帧从原卡起步，不用这段耗时追赶动画。
        var ms = Math.Min(24, Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds);
        _sample = now;
        _travel = _travel.AdvanceCard(ms, _closing);
        Draw(ms);
        if (_closing ? _travel.Coverage > 0 : _travel.Coverage < 1 || _reflowMs > 0) return;
        CompositionTarget.Rendering -= OnRendering;
        _sample = 0;
        var completed = _completed;
        _completed = null;
        if (_closing) Stop();
        else
        {
            RestoreBody();
            foreach (var child in layer.Children) child.ClearValue(UIElement.RenderTransformProperty);
            PlacePage(_page!);
        }
        completed?.Invoke();
    }

    // 封面晚到时，窄版标题会被向下推。把排版差值逐步消掉，不能让一次布局替动画走完这段路。
    private void FollowLayout(PaperCardPose page, double ms)
    {
        var remaining = _reflowMs > ms ? 1 - ms / _reflowMs : 0;
        _reflowMs = Math.Max(0, _reflowMs - ms);
        double Approach(double current, double target) => target + (current - target) * remaining * remaining;
        var cover = page.Cover;
        _coverTarget = new Rect(Approach(_coverTarget.X, cover.X), Approach(_coverTarget.Y, cover.Y),
            Approach(_coverTarget.Width, cover.Width), Approach(_coverTarget.Height, cover.Height));
        _titleTarget = new Point(Approach(_titleTarget.X, page.Title.X), Approach(_titleTarget.Y, page.Title.Y));
        _anchorEdge = Approach(_anchorEdge, page.Title.Top >= cover.Bottom ? 1 : 0);
    }

    private void Draw(double ms)
    {
        var card = _card!;
        var page = _page!;
        var p = _travel.Coverage;
        FollowLayout(page, ms);
        var origin = card.Sheet;
        var image = card.Cover;
        if (card.PressScale < 1)
        {
            // 鼠标松开后底下的真卡已经回弹。展开途中的折返只反转行程，不能再把封面按小一次。
            _release = Math.Min(1, _release + ms / AnimeCard.ReleaseMilliseconds);
            var scale = 1 + (1 / card.PressScale - 1) * Smooth(_release);
            origin = PaperCardPose.ScaleFrom(origin, card.Sheet, card.PressOrigin, scale);
            image = PaperCardPose.ScaleFrom(image, card.Sheet, card.PressOrigin, scale);
        }
        var sheet = (FrameworkElement)layer.Children[0];
        var poster = (FrameworkElement)layer.Children[1];
        var title = (FrameworkElement)layer.Children[2];
        Interpolate(sheet, origin, page.Sheet, _basis!.Sheet);
        Interpolate(poster, image, _coverTarget, _basis.Cover);
        sheet.Opacity = Math.Min(1, p * 15);
        // 封面本身始终不透明。两层图片的长宽比可能不同，交叉淡入会短暂叠出两个轮廓。
        poster.Opacity = page.CoverVisible ? 1 : 0;

        // 从封面的左上角（窄屏为左下角）展开详情排版。标题和封面相邻边沿同一比例分开，
        // 不将海报下方两行小字拉成一行，再斜穿整张海报。
        var anchor = new Point(image.Left, image.Top + image.Height * _anchorEdge);
        Align((CompositeTransform)title.RenderTransform, page.Title);
        title.Opacity = page.TitleVisible ? Ramp(.52, .94) : 0;
        if (_backdrop != null && (_backdrop.RenderTransform != null || p > .64))
        {
            if (_backdrop.RenderTransform == null)
            {
                // 真实正文随底纸运动。代理标题和封面继续在最上层，直至排版完全重合。
                _backdrop.RenderTransform = new CompositeTransform();
                ((Border)sheet).Background = null;
                body.RenderTransform = new CompositeTransform();
                _poster!.Opacity = _heading!.Opacity = 0;
            }
            _backdrop.Opacity = sheet.Opacity;
            Interpolate(_backdrop, origin, page.Sheet, page.Sheet);
            Align((CompositeTransform)body.RenderTransform, LayoutInformation.GetLayoutSlot(body));
            _preview = Math.Min(_preview + ms / 125, .84 * Ramp(.64, 1));
            body.Opacity = _preview;
        }

        static double Smooth(double x) => x * x * (3 - 2 * x);
        double Ramp(double start, double end) => Smooth(Math.Clamp((p - start) / (end - start), 0, 1));

        void Align(CompositeTransform transform, Rect bounds)
        {
            transform.TranslateX = (anchor.X - bounds.X) * (1 - p) + (_titleTarget.X - page.Title.X) * p;
            transform.TranslateY = (anchor.Y - bounds.Y) * (1 - p) + (_titleTarget.Y - page.Title.Y) * p;
            transform.ScaleX = transform.ScaleY = p;
        }

        void Interpolate(FrameworkElement element, Rect start, Rect end, Rect basis)
        {
            var transform = (CompositeTransform)element.RenderTransform;
            transform.TranslateX = start.X + (end.X - start.X) * p - basis.X;
            transform.TranslateY = start.Y + (end.Y - start.Y) * p - basis.Y;
            transform.ScaleX = (start.Width + (end.Width - start.Width) * p) / basis.Width;
            transform.ScaleY = (start.Height + (end.Height - start.Height) * p) / basis.Height;
        }
    }

    private void PlacePage(PaperCardPose page)
    {
        Place((FrameworkElement)layer.Children[0], page.Sheet);
        Place((FrameworkElement)layer.Children[1], page.Cover);
        PlaceTitle(page);
    }

    private void PlaceTitle(PaperCardPose page)
    {
        var title = (TextBlock)layer.Children[2];
        title.FontSize = page.FontSize;
        Place(title, page.Title);
    }

    internal void PreviewBody(Border backdrop, UIElement heading, UIElement poster)
    {
        if (!Active || _closing) return;
        _backdrop = backdrop;
        _heading = heading;
        _poster = poster;
    }

    private void RestoreBody()
    {
        if (_backdrop == null) return;
        _heading!.Opacity = _poster!.Opacity = 1;
        _heading = _poster = null;
        _backdrop.ClearValue(UIElement.RenderTransformProperty);
        _backdrop = null;
        body.ClearValue(UIElement.RenderTransformProperty);
    }

    internal void RevealBody(IEnumerable<UIElement>? newContent = null)
    {
        if (!Active || _reveal is not null) return;
        var fade = new Storyboard();
        _reveal = fade;
        // 底色已由详情页接手。半透明的纸面或占位底叠在两张相同封面之间，会让封面先变灰再恢复。
        ((Border)layer.Children[0]).Background = null;
        var cover = (Border)layer.Children[1];
        if (cover.Child is Image { Source: not null }) cover.Background = null;
        body.Opacity = 1;
        Fade(layer, 1, 0);
        if (newContent is not null)
            foreach (var element in newContent) Fade(element, _preview * element.Opacity, element.Opacity);
        fade.Completed += (_, _) => { if (ReferenceEquals(_reveal, fade)) Stop(); };
        fade.Begin();

        void Fade(UIElement element, double from, double to)
        {
            var track = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(_preview > 0 ? 110 : 190),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            Storyboard.SetTarget(track, element);
            Storyboard.SetTargetProperty(track, nameof(UIElement.Opacity));
            fade.Children.Add(track);
        }
    }

    private static void Place(FrameworkElement element, Rect bounds)
    {
        Canvas.SetLeft(element, bounds.X);
        Canvas.SetTop(element, bounds.Y);
        element.Width = bounds.Width;
        element.Height = bounds.Height;
    }

    internal void Stop()
    {
        if (layer.Children.Count == 0) return;
        if (_sample != 0) CompositionTarget.Rendering -= OnRendering;
        _sample = 0;
        _completed = null;
        _card = _page = _basis = null;
        _preview = 0;
        _closing = false;
        RestoreBody();
        var reveal = _reveal;
        _reveal = null;
        body.Opacity = 1;
        layer.Children.Clear();
        reveal?.Stop();
        body.IsHitTestVisible = _bodyAcceptedInput;
        layer.Opacity = 1;
    }
}
