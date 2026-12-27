using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Diagnostics;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>换一整批结果时，用上一帧接住本地图片解码的空档。只保留可见区域，不保留卡片或单张封面。</summary>
internal sealed class DesktopImageHandoff(Func<bool>? awaitingResults = null)
{
    private Border? _layer;
    private FrameworkElement? _results;
    private UIElement[] _paused = [];
    private bool _awaitingLayout;
    private long _start;
    private long _fadeSample;
    private double _fadeMs;

    public bool IsHolding => _layer is not null;

    public void Hold(FrameworkElement results, Brush? background = null, Thickness inset = default,
        params UIElement[] scrollContents)
    {
        if (results is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 }
            || inset.Left + inset.Right >= results.ActualWidth || inset.Top + inset.Bottom >= results.ActualHeight
            || VisualTreeHelper.GetParent(results) is not Grid host || !IsShown(results))
        {
            Stop();
            return;
        }
        if (_layer != null && _fadeSample == 0 && _results == results)
        {
            // 连续翻页可沿用最后真正显示过的一帧，但不能重置这一帧的等待上限。
            _awaitingLayout = true;
            return;
        }
        Stop();
        // 推荐区只有一张大图：即使显示的是缺图插画，也要接上下一张封面。
        // 整个列表只有占位图时则不拦截交互，也不做快照。
        var singlePoster = results is Border { Child: Image { Source: BitmapImage { PixelWidth: > 0 } } };
        if ((!singlePoster && !HasLocalImage(results, pending: false))
            || DesktopStillFrame.Capture(results, background, inset) is not { } previous) return;

        _results = results;
        // 只覆盖换图的部分，工具栏、筛选器及滚动条仍可再次操作。
        var margin = results.Margin;
        _layer = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Margin = new Thickness(margin.Left + inset.Left, margin.Top + inset.Top,
                margin.Right + inset.Right, margin.Bottom + inset.Bottom),
            Width = results.Width - inset.Left - inset.Right,
            Height = results.Height - inset.Top - inset.Bottom,
            HorizontalAlignment = results.HorizontalAlignment,
            VerticalAlignment = results.VerticalAlignment,
            Child = previous,
        };
        Grid.SetRow(_layer, Grid.GetRow(results));
        Grid.SetColumn(_layer, Grid.GetColumn(results));
        Grid.SetRowSpan(_layer, Grid.GetRowSpan(results));
        Grid.SetColumnSpan(_layer, Grid.GetColumnSpan(results));
        host.Children.Add(_layer);
        // 旧画面下的卡片和页脚不能点穿，但滚轮和滚动条仍由真正的 ScrollViewer 接管。
        // Uno 在 Loaded 前还无法命中覆盖层，因此要从挂载开始拦住新条目。
        UIElement[] items = results switch
        {
            ListViewBase { ItemsPanelRoot: { } panel, Footer: UIElement footer } => [panel, footer],
            ListViewBase { ItemsPanelRoot: { } panel } => [panel],
            ScrollViewer { Content: UIElement content } => [content],
            Border { Child: ScrollViewer { Content: UIElement content } } => [content],
            _ => scrollContents,
        };
        if (items.Length > 0 && items.All(CanPause))
        {
            _layer.IsHitTestVisible = false;
            _paused = items;
            foreach (var item in items) item.IsHitTestVisible = false;
            results.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnWheel), handledEventsToo: true);
        }
        else if (!_layer.IsLoaded && inset == default && CanPause(results))
        {
            _paused = [results];
            results.IsHitTestVisible = false;
            _layer.Loaded += OnLayerLoaded;
        }
        _awaitingLayout = true;
        // 异步换批从请求开始计时；同步重排要到第一个渲染帧才有机会交付本地封面。
        _start = awaitingResults is null ? 0 : Stopwatch.GetTimestamp();
        _fadeSample = 0;
        results.GettingFocus += OnGettingFocus;
        results.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);
        results.Unloaded += OnUnloaded;
        DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
        CompositionTarget.Rendering += OnRendering;
    }

    private static bool IsShown(FrameworkElement element)
    {
        for (DependencyObject? node = element; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: Visibility.Collapsed } or UIElement { Opacity: 0 }) return false;
        return true;
    }

    private static bool HasLocalImage(DependencyObject root, bool pending)
    {
        if (root is UIElement { Visibility: Visibility.Collapsed }) return false;
        if (root is Image { Source: BitmapImage { UriSource.IsFile: true } picture })
            return picture.UriSource != ImageCacheHelper.PlaceholderUri
                && (pending ? picture.PixelWidth == 0 : picture.PixelWidth > 0);

        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; ++i)
            if (HasLocalImage(VisualTreeHelper.GetChild(root, i), pending)) return true;
        return false;
    }

    private void OnRendering(object? sender, object args)
    {
        if (_results == null || _layer == null) return;
        // 响应式布局换列后，旧画面及其命中区域不能继续留在原来的位置。
        if (Grid.GetColumn(_layer) != Grid.GetColumn(_results) || Grid.GetRow(_layer) != Grid.GetRow(_results)
            || Grid.GetColumnSpan(_layer) != Grid.GetColumnSpan(_results) || Grid.GetRowSpan(_layer) != Grid.GetRowSpan(_results)
            || _results.Visibility == Visibility.Collapsed)
        {
            Stop();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        if (_fadeSample == 0)
        {
            if (_start == 0) _start = now;
            // 如时光机切年份：旧列表先清空，异步读取完才有新行。读取与解码共用上限。
            var waiting = awaitingResults?.Invoke() == true;
            // 重复器在下一轮布局才挂入新的 Image，不能拿旧控件的已解码状态判断。
            if (Stopwatch.GetElapsedTime(_start, now).TotalMilliseconds < 150
                && (waiting || _awaitingLayout || HasLocalImage(_results, pending: true)))
            {
                _awaitingLayout = waiting;
                return;
            }
            if (Application.Current.Resources["DesktopMotionEnabled"] is not true)
            {
                Stop();
                return;
            }
            _fadeSample = now;
            _fadeMs = 0;
            return;
        }
        // BitmapImage 报出尺寸和封面真正合成可能相差一帧。即使本轮布局耗时很长，
        // 也不能一次耗掉全部淡出时间，把尚未画齐的新结果露出来。
        _fadeMs += Math.Min(32, Stopwatch.GetElapsedTime(_fadeSample, now).TotalMilliseconds);
        _fadeSample = now;
        var t = _fadeMs / 100;
        if (t >= 1) Stop();
        else ((DesktopStillFrame)_layer.Child).SetOpacity(1 - t * t * (3 - 2 * t));
    }

    // 旧图层接住指针；键盘用户转入新正文时，应立即显示真正将要操作的项。
    private void OnGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (args.FocusState == FocusState.Keyboard && !InExposedHeader(args.NewFocusedElement)) Stop();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!InExposedHeader(args.OriginalSource as DependencyObject)) Stop();
    }

    private bool InExposedHeader(DependencyObject? node)
    {
        // 搜索排序键先引发重排，随后才冒泡到 GridView。页头不在旧结果的覆盖范围内。
        if (_results is not ListViewBase { Header: FrameworkElement header } || _layer == null
            || _layer.Margin.Top <= _results.Margin.Top) return false;
        for (; node != null && node != _results; node = VisualTreeHelper.GetParent(node))
            if (node == header) return true;
        return false;
    }

    // 仅接管无本地值的输入开关，保留模板和页面自己的绑定。
    private static bool CanPause(UIElement element) => element.IsHitTestVisible
        && element.ReadLocalValue(UIElement.IsHitTestVisibleProperty) == DependencyProperty.UnsetValue;

    private void OnWheel(object sender, PointerRoutedEventArgs args) => Stop();
    private void OnLayerLoaded(object sender, RoutedEventArgs args) => ReleaseInput();

    private void ReleaseInput()
    {
        if (_paused.Length == 0) return;
        _layer!.Loaded -= OnLayerLoaded;
        foreach (var item in _paused) item.ClearValue(UIElement.IsHitTestVisibleProperty);
        _paused = [];
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => Stop();
    private void OnAppearanceChanged(object? sender, EventArgs args) => Stop();

    public void Stop()
    {
        if (_layer == null) return;
        ReleaseInput();
        CompositionTarget.Rendering -= OnRendering;
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        _results!.Unloaded -= OnUnloaded;
        _results.GettingFocus -= OnGettingFocus;
        _results.RemoveHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnWheel));
        _results.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown));
        if (_layer.Parent is Grid host) host.Children.Remove(_layer);
        ((DesktopStillFrame)_layer.Child).Release();
        _results = null;
        _layer = null;
    }
}
