using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.Specialized;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views;

// 每个分类从新行开始。先按宽度确定所有行的位置，滚动只改变需要创建哪些行。
internal sealed class SeasonGuideGridLayout(bool paper) : VirtualizingLayout
{
    private Rect[] _slots = [];
    private readonly List<(UIElement Element, Rect Slot)> _visible = [];
    private double _width = -1;
    private double _height;

    internal double? TopAt(int index) => (uint)index < (uint)_slots.Length ? _slots[index].Y : null;
    internal void RefreshMetrics()
    {
        _width = -1;
        InvalidateMeasure();
    }

    protected override void OnItemsChangedCore(VirtualizingLayoutContext context, object source, NotifyCollectionChangedEventArgs args)
        => RefreshMetrics();

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize)
    {
        _visible.Clear();
        if (context.ItemCount < 2 || !double.IsFinite(availableSize.Width) || availableSize.Width <= 0)
            return default;
        var width = availableSize.Width;
        if (width != _width || _slots.Length != context.ItemCount)
        {
            _width = width;
            var gap = paper ? 14 : 4;
            var columns = Math.Clamp((int)((width + gap) / (148 + gap)), 1, paper ? 5 : 4);
            var cell = (width - (columns - 1) * gap) / columns;
            // 标题和卡片各有统一模板；用当前字体、按钮和封面比例实测，不写死文字高度。
            double HeightAt(int index, double w)
            {
                var element = context.GetOrCreateElementAt(index);
                element.Measure(new Size(w, double.PositiveInfinity));
                return Math.Ceiling(element.DesiredSize.Height);
            }
            var headerHeight = HeightAt(0, width);
            var cardHeight = HeightAt(1, cell);
            _slots = new Rect[context.ItemCount];
            double y = 0;
            for (var i = 0; i < _slots.Length;)
            {
                var section = (SeasonGuideSection)context.GetItemAt(i);
                if (i > 0) y += 16;
                _slots[i++] = new Rect(0, y, width, headerHeight);
                y += headerHeight + (paper ? 12 : 8);
                for (var start = 0; start < section.Works.Count; start += columns)
                {
                    if (start > 0) y += paper ? 16 : 4;
                    for (var col = 0; col < columns && start + col < section.Works.Count; col++)
                        _slots[i++] = new Rect(col * (cell + gap), y, cell, cardHeight);
                    y += cardHeight;
                }
            }
            _height = y;
        }
        var viewport = context.RealizationRect;
        var first = 0;
        var end = _slots.Length;
        while (first < end)
        {
            var middle = first + (end - first) / 2;
            if (_slots[middle].Bottom < viewport.Top) first = middle + 1;
            else end = middle;
        }
        void MeasureSlot(int index)
        {
            var slot = _slots[index];
            var element = context.GetOrCreateElementAt(index);
            element.Measure(new Size(slot.Width, slot.Height));
            _visible.Add((element, slot));
        }
        var next = first;
        while (next < _slots.Length && _slots[next].Top <= viewport.Bottom) MeasureSlot(next++);
        var anchor = context.RecommendedAnchorIndex;
        if ((uint)anchor < (uint)_slots.Length && (anchor < first || anchor >= next)) MeasureSlot(anchor);
        return new Size(width, _height);
    }

    protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize)
    {
        foreach (var (element, slot) in _visible) element.Arrange(slot);
        return finalSize;
    }
}

internal sealed class GuideTemplateSelector(DataTemplate header, DataTemplate card) : DataTemplateSelector
{
    protected override DataTemplate SelectTemplateCore(object item) => item is SeasonGuideSection ? header : card;
    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
