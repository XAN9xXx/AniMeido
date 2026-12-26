using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AniMeido.Plugin.Base.Views.Controls;

internal static class DesktopListViewport
{
    public static void ScrollToStart(ListViewBase list)
    {
        // 只找列表自己的视口。ScrollIntoView 会略过网格标题，重排后还可能保留原来的锚点。
        for (DependencyObject? node = list.ItemsPanelRoot; node is not null && node != list; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not ScrollViewer viewer) continue;
            viewer.ChangeView(null, 0, null, disableAnimation: true);
            return;
        }
    }
}

// 快速滚过未测量的行后，重复器重挂时会重新估算上方内容的高度。只保存行数据，不保留视觉元素。
internal sealed record DesktopRowAnchor(int Index, object Item, double Width, double Top)
{
    public static DesktopRowAnchor? Capture(ItemsRepeater rows, ScrollViewer viewer, AnimeCard card)
    {
        if (viewer.VerticalOffset <= 0) return null;
        for (DependencyObject? row = card; row is UIElement element; row = VisualTreeHelper.GetParent(row))
        {
            if (VisualTreeHelper.GetParent(row) != rows) continue;
            var index = rows.GetElementIndex(element);
            return index < 0 ? null : new(index, rows.ItemsSourceView.GetAt(index), viewer.ViewportWidth,
                element.TransformToVisual(viewer).TransformPoint(default).Y);
        }
        return null;
    }
    public double? CorrectedOffset(ItemsRepeater rows, ScrollViewer viewer)
    {
        if (Width != viewer.ViewportWidth || Index >= rows.ItemsSourceView.Count
            || !ReferenceEquals(Item, rows.ItemsSourceView.GetAt(Index))
            || rows.TryGetElement(Index) is not FrameworkElement { ActualHeight: > 0 } row) return null;

        var shift = row.TransformToVisual(viewer).TransformPoint(default).Y - Top;
        return Math.Abs(shift) < .5 ? null : Math.Clamp(viewer.VerticalOffset + shift, 0, viewer.ScrollableHeight);
    }
}
