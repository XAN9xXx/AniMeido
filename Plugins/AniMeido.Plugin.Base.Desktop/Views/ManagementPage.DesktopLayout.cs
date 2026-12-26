using AniMeido.Plugin.Base.Views.Controls;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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

    private void OnPosterGridSizeChanged(object sender, SizeChangedEventArgs args)
        => _posters.FitGrid(args.NewSize.Width, XamlRoot?.RasterizationScale ?? 1);

    private void OnPosterLoading(FrameworkElement sender, object args) => _posters.Track((AnimeCard)sender);
}
