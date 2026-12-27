using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class ManagementPage
{
    private bool? _desktopMineToolsStacked;

    private void OnDesktopManagementSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Width <= 0) return;
        var stacked = args.NewSize.Width < 748;
        if (_desktopMineToolsStacked == stacked) return;
        _desktopMineToolsStacked = stacked;
        Grid.SetRow(ViewTools, stacked ? 1 : 0);
        Grid.SetColumn(ViewTools, stacked ? 0 : 1);
        Grid.SetColumnSpan(ViewTools, stacked ? 2 : 1);
        Grid.SetColumnSpan(SearchBox, stacked ? 2 : 1);
        DesktopMineToolbar.RowSpacing = stacked ? 8 : 0;
        SearchBox.Width = stacked ? double.NaN : 360;
        SearchBox.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
    }

    public static Visibility HeaderVisibility(MineView view, TrackingStatusSection section)
        => view == MineView.Status && !MineBrowse.IsHidden(section.Status) ? Visibility.Collapsed : Visibility.Visible;

    private readonly DesktopPosterCells _posters = new();
    private readonly HashSet<FrameworkElement> _nearbyPosters = [];

    private void OnPosterGridSizeChanged(object sender, SizeChangedEventArgs args)
    {
        _posters.FitGrid(args.NewSize.Width, XamlRoot?.RasterizationScale ?? 1);
        if (sender == MineGrid) UpdateInitialPosters();
    }

    private void UpdateInitialPosters()
    {
        // 关动效时旧页在第一次布局后就撤下。已知条数但尚未拿到内容时，只铺满当前视口，不创建可选的假条目。
        if (_visit is null || LoadSurface.ReadyTarget != null || !ViewModel.IsLoading || !GridSelected
            || ViewModel.View != MineView.Status || ViewModel.SelectedSection.Count == 0 || ViewModel.Entries.Count != 0
            || MineGrid.ActualWidth <= 16 || MineGrid.ActualHeight <= 0 || Application.Current.Resources["DesktopMotionEnabled"] is true)
        {
            if (InitialPosters.Visibility == Visibility.Visible)
            {
                InitialPosters.Visibility = Visibility.Collapsed;
                InitialPosters.ItemsSource = null;
            }
            return;
        }

        var gap = InitialLayout.MinColumnSpacing;
        var (columns, width) = AnimeCard.PosterColumns(MineGrid.ActualWidth - gap, gap, XamlRoot?.RasterizationScale ?? 1);
        InitialLayout.MaximumRowsOrColumns = columns;
        InitialLayout.MinItemWidth = width;
        InitialLayout.MinItemHeight = DesktopPosterCells.HeightFor(width);
        var rows = (int)Math.Ceiling(MineGrid.ActualHeight / (InitialLayout.MinItemHeight + InitialLayout.MinRowSpacing));
        var count = Math.Min(columns * rows, ViewModel.SelectedSection.Count);
        if (InitialPosters.ItemsSource is not int[] items || items.Length != count)
            InitialPosters.ItemsSource = Enumerable.Range(0, count).ToArray();
        InitialPosters.Visibility = Visibility.Visible;
    }

    private void OnPosterLoading(FrameworkElement sender, object args) => _posters.Track(sender);

    private void OnPosterSlotLoading(FrameworkElement slot, object args)
    {
        // Skia 的 GridView 用 WrapPanel 一次排完整组。保留等大的位置，只提前一行创建真实卡片。
        _posters.Track(slot);
        if (slot is Grid grid && grid.Children.OfType<AnimeCard>().Any()) return;
        slot.EffectiveViewportChanged -= OnPosterViewportChanged;
        slot.EffectiveViewportChanged += OnPosterViewportChanged;
    }

    private void OnPosterViewportChanged(FrameworkElement slot, EffectiveViewportChangedEventArgs args)
    {
        var view = args.EffectiveViewport;
        var distance = Math.Max(-view.Bottom, view.Top - slot.Height);
        if (view.Height > 0 && distance > slot.Height && distance <= 3 * view.Height)
        {
            if (_nearbyPosters.Add(slot) && _nearbyPosters.Count == 1)
                CompositionTarget.Rendering += PrepareNextPoster;
            return;
        }
        DequeuePoster(slot);
        if (view.Height > 0 && distance <= slot.Height) ShowPoster(slot);
    }

    private void ShowPoster(FrameworkElement slot)
    {
        slot.EffectiveViewportChanged -= OnPosterViewportChanged;
        slot.FindName("PosterContent");
    }

    private void PrepareNextPoster(object? sender, object args)
    {
        // 首屏交接后再逐帧准备邻近几屏的本地图片。快翻时不要闪出整屏灰块，也不提前发下载请求。
        if (_arriving.Count > 0 || _fadingCards.Count > 0 || _nearbyPosters.FirstOrDefault() is not { } slot) return;
        DequeuePoster(slot);
        if (slot.IsLoaded && MineGrid.Visibility == Visibility.Visible && slot.DataContext is MineEntry entry
            && ImageCacheHelper.HasLocalCache(entry.Anime.ID)) ShowPoster(slot);
    }

    private void DequeuePoster(FrameworkElement slot)
    {
        if (_nearbyPosters.Remove(slot) && _nearbyPosters.Count == 0)
            CompositionTarget.Rendering -= PrepareNextPoster;
    }

    private sealed class MineCardSelector(DataTemplate card, DataTemplate pending) : DataTemplateSelector
    {
        protected override DataTemplate SelectTemplateCore(object item) => item is MineEntry { IsPending: true } ? pending : card;
        protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
    }
}
