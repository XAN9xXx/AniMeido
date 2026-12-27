using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>只借用触发控件已经显示的封面。进度和释放都由双层页面转场负责。</summary>
public sealed class DesktopPosterTravel
{
    private readonly Canvas _layer;
    private readonly Border _target;
    private readonly Border _poster;
    private readonly CompositeTransform _transform = new();
    private readonly RectangleGeometry _crop = new();
    private readonly Visual _sourceVisual;
    private readonly Visual _targetVisual;
    private readonly float _sourceOpacity;
    private readonly float _targetOpacity;
    private readonly Rect _start;
    private readonly Rect _visible;

    public Point Pivot { get; }

    public static DesktopPosterTravel? TryStart(Canvas layer, Page outgoing, FrameworkElement owner,
        Point contact, AnimeDetailPage detail)
    {
        if (layer.XamlRoot?.Content is not { } root || !owner.IsLoaded || layer.ActualWidth <= 0 || layer.ActualHeight <= 0
            || detail.ViewModel.IsError || detail.ViewModel.AnimeDetail is not { } anime
            || detail.FindName("CoverSection") is not Border target) return null;
        if (FindCover(owner, anime.ID) is not { Source: BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } bitmap } image)
            return null;

        var point = root.TransformToVisual(layer).TransformPoint(contact);
        var rect = PaperCardPose.Bounds(image, layer);
        var visible = new Rect(0, 0, layer.ActualWidth, layer.ActualHeight);
        visible.Intersect(rect);
        // 先按滚动窗口裁出真实露出的部分，否则向上滚过一半的海报会闪到筛选栏上。
        for (DependencyObject? node = image; node != outgoing; node = VisualTreeHelper.GetParent(node))
        {
            if (node is null or UIElement { Visibility: Visibility.Collapsed } or UIElement { Opacity: <= 0 }) return null;
            if (node is ScrollViewer viewport) visible.Intersect(PaperCardPose.Bounds(viewport, layer));
        }
        if (visible.Width <= 0 || visible.Height <= 0) return null;
        var start = Fit(rect, (double)bitmap.PixelHeight / bitmap.PixelWidth, image.Stretch == Stretch.UniformToFill);
        visible.Intersect(start);
        if (visible.Width <= 0 || visible.Height <= 0) return null;
        var pivot = new Point(Math.Clamp(point.X / layer.ActualWidth, 0, 1), Math.Clamp(point.Y / layer.ActualHeight, 0, 1));
        var source = owner is AnimeCard card ? (FrameworkElement)card.FindName("CoverHost") : image;
        return new DesktopPosterTravel(layer, source, target, bitmap, start, visible, pivot);
    }

    private static Image? FindCover(DependencyObject node, int id)
    {
        if (node is UIElement { Visibility: Visibility.Collapsed } or UIElement { Opacity: <= 0 }) return null;
        if (node is Image image) return ManagedImageLoader.DisplayedCoverId(image) == id ? image : null;
        for (int i = 0, count = VisualTreeHelper.GetChildrenCount(node); i < count; i++)
            if (FindCover(VisualTreeHelper.GetChild(node, i), id) is { } match) return match;
        return null;
    }

    private DesktopPosterTravel(Canvas layer, FrameworkElement source, Border target, BitmapSource bitmap,
        Rect start, Rect visible, Point pivot)
    {
        _layer = layer;
        _target = target;
        Pivot = pivot;
        _poster = new Border
        {
            Width = target.Width, Height = target.Width * bitmap.PixelHeight / bitmap.PixelWidth,
            RenderTransform = _transform, Clip = _crop, CornerRadius = target.CornerRadius,
            Child = new Image { Source = bitmap, Stretch = Stretch.Uniform },
        };
        _start = start;
        var scale = _poster.Width / _start.Width;
        _visible = new Rect((visible.X - _start.X) * scale, (visible.Y - _start.Y) * scale,
            visible.Width * scale, visible.Height * scale);
        _sourceVisual = ElementCompositionPreview.GetElementVisual(source);
        _targetVisual = ElementCompositionPreview.GetElementVisual(target);
        _sourceOpacity = _sourceVisual.Opacity;
        _targetOpacity = _targetVisual.Opacity;
        _sourceVisual.Opacity = _targetVisual.Opacity = 0;
        layer.Children.Add(_poster);
    }

    // 原卡可能裁切过，详情完整展示。只缩放同一张图，途中逐渐松开裁切，不拉伸人物。
    private static Rect Fit(Rect slot, double aspect, bool fill)
    {
        var width = fill ? Math.Max(slot.Width, slot.Height / aspect) : Math.Min(slot.Width, slot.Height / aspect);
        var height = width * aspect;
        return new Rect(slot.X + (slot.Width - width) / 2, slot.Y + (slot.Height - height) / 2, width, height);
    }

    public void Draw(double t, double lift)
    {
        var slot = PaperCardPose.Bounds(_target, _layer);
        var aspect = _poster.Height / _poster.Width;
        if (slot.Height <= 0) slot.Height = Math.Min(_target.MaxHeight, slot.Width * aspect);
        var end = slot.Width > 0 ? Fit(slot, aspect, false) : _start;
        _transform.TranslateX = _start.X + (end.X - _start.X) * t;
        _transform.TranslateY = _start.Y + (end.Y - _start.Y) * t - lift * 4 * t * (1 - t);
        _transform.ScaleX = _transform.ScaleY = (_start.Width + (end.Width - _start.Width) * t) / _poster.Width;
        _crop.Rect = new Rect(_visible.X * (1 - t), _visible.Y * (1 - t),
            _visible.Width + (_poster.Width - _visible.Width) * t, _visible.Height + (_poster.Height - _visible.Height) * t);
    }

    public void Stop()
    {
        _sourceVisual.Opacity = _sourceOpacity;
        _targetVisual.Opacity = _targetOpacity;
        _layer.Children.Remove(_poster);
    }
}
