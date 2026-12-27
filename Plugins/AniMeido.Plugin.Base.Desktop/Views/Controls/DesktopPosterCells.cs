using AniMeido.Plugin.Base.ViewModels;
using Microsoft.UI.Xaml;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>同一片海报区域只重排已挂载的卡片。新卡在首次测量前就拿到当前尺寸。</summary>
internal sealed class DesktopPosterCells
{
    private readonly HashSet<FrameworkElement> _cells = [];
    private double _width = AnimeCard.PosterWidth;
    public IEnumerable<AnimeCard> Cards => _cells.OfType<AnimeCard>();

    // 两行标题和一行日期。虚拟化补进长标题时，不能撑高横排、打断外层滚动。
    public static double HeightFor(double width) => DesktopAnimeCardPresentation.CompactCoverHeightFor(width) + 72;

    public void FitGrid(double gridWidth, double scale)
    {
        // GridView 最后一列的右间距落在页面边距内，封面与上方工具对齐。
        const double gap = 16;
        if (gridWidth > gap) Resize(AnimeCard.PosterColumns(gridWidth - gap, gap, scale).Width);
    }

    public void Resize(double width)
    {
        if (_width == width) return;
        _width = width;
        foreach (var cell in _cells) Apply(cell);
    }

    public void Track(FrameworkElement cell)
    {
        if (_cells.Add(cell)) cell.Unloaded += OnUnloaded;
        Apply(cell);
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        var cell = (FrameworkElement)sender;
        cell.Unloaded -= OnUnloaded;
        _cells.Remove(cell);
    }

    private void Apply(FrameworkElement cell)
    {
        cell.Width = _width;
        if (cell is AnimeCard card)
        {
            card.MinHeight = HeightFor(_width);
            card.FitPosterToColumn(_width);
        }
        else cell.Height = HeightFor(_width);
    }
}
