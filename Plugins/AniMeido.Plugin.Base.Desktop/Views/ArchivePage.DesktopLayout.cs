using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class ArchivePage
{
    private static readonly GridLength Star = new(1, GridUnitType.Star);
    private bool? _desktopArchiveStacked;
    private int? _desktopScreenshotDetailWidth;
    private bool? _desktopScreenshotToolsStacked;
    private double _desktopArchiveContentWidth;

    public static Visibility DesktopSidebarRatingVisibility(double? rating) => rating.HasValue ? Visibility.Visible : Visibility.Collapsed;

    private void OnDesktopArchiveSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Width <= 0) return;
        _desktopArchiveContentWidth = Math.Max(0,
            args.NewSize.Width - DesktopArchiveRoot.Padding.Left - DesktopArchiveRoot.Padding.Right);
        ApplyDesktopStatisticsLayout();
        ApplyDesktopReviewLayout();
        ApplyDesktopScreenshotLayout();
        // 留出列表、栏间距和能并排摆下两张截图及时间线操作的正文。
        var stacked = _desktopArchiveContentWidth < 268 + 22 + 440;
        if (_desktopArchiveStacked == stacked) return;
        _desktopArchiveStacked = stacked;
        ArchivesPanel.RowSpacing = stacked ? 16 : 0;

        ArchivesPanel.ColumnDefinitions[0].Width = stacked ? Star : new GridLength(268);
        ArchivesPanel.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : Star;
        UpdateArchiveListPaneHeight();
        ArchivesPanel.RowDefinitions[1].Height = stacked ? Star : new GridLength(0);
        Grid.SetRow(DesktopArchiveDetailPane, stacked ? 1 : 0);
        Grid.SetColumn(DesktopArchiveDetailPane, stacked ? 0 : 1);
    }

    private void UpdateArchiveListPaneHeight()
    {
        ArchivesPanel.RowDefinitions[0].Height = _desktopArchiveStacked != true
            ? Star
            : ArchiveListEmptyState.Visibility == Visibility.Visible ? GridLength.Auto : new GridLength(220);
    }

    private void ApplyDesktopScreenshotLayout()
    {
        if (ScreenshotsPanel is null || _desktopArchiveContentWidth <= 0) return;
        var (detailWidth, previewHeight) = _desktopArchiveContentWidth switch
        {
            >= 1000 => (360, 220),
            >= 680 => (260, 156),
            _ => (0, 88),
        };
        if (_desktopScreenshotDetailWidth == detailWidth) return;
        _desktopScreenshotDetailWidth = detailWidth;
        var stacked = detailWidth == 0;
        ScreenshotsPanel.RowSpacing = stacked ? 16 : 0;
        ScreenshotsPanel.ColumnDefinitions[0].Width = Star;
        ScreenshotsPanel.ColumnDefinitions[1].Width = new GridLength(detailWidth);
        ScreenshotsPanel.RowDefinitions[0].Height = Star;
        ScreenshotsPanel.RowDefinitions[1].Height = new GridLength(stacked ? 188 : 0);
        Grid.SetRow(DesktopScreenshotDetailPane, stacked ? 1 : 0);
        Grid.SetColumn(DesktopScreenshotDetailPane, stacked ? 0 : 1);
        DesktopScreenshotDetailPane.Padding = new Thickness(stacked ? 12 : 16);
        ScreenshotDetailsPanel.RowSpacing = stacked ? 8 : 12;
        // 详情移到底部时，预览与信息反而能并排，四个操作也可放在同一行。
        DesktopScreenshotDetailContent.ColumnDefinitions[0].Width = stacked ? new GridLength(156) : Star;
        ArrangePair(DesktopScreenshotDetailContent, DesktopScreenshotPreview, DesktopScreenshotMetadata,
            sideBySide: stacked, rowGap: 14);
        DesktopScreenshotPreview.Height = previewHeight;
        ArrangeFour(DesktopScreenshotDetailActions, ScreenshotExportButton, ScreenshotDetailMoreButton,
            singleRow: stacked, rowGap: 8);
    }

    private void OnDesktopScreenshotToolbarSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Width <= 0) return;
        var stacked = args.NewSize.Width < 680;
        if (_desktopScreenshotToolsStacked == stacked) return;
        _desktopScreenshotToolsStacked = stacked;
        DesktopScreenshotToolbar.RowSpacing = stacked ? 8 : 0;
        Grid.SetColumnSpan(ScreenshotFilter, stacked ? 4 : 1);
        Grid.SetRow(ScreenshotYearFilter, stacked ? 1 : 0);
        Grid.SetColumn(ScreenshotYearFilter, stacked ? 0 : 1);
        ScreenshotYearFilter.Width = stacked ? 130 : double.NaN;
        ScreenshotYearFilter.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        Grid.SetRow(ScreenshotBatchButton, stacked ? 1 : 0);
        Grid.SetRow(DesktopScreenshotMoreButton, stacked ? 1 : 0);
        Grid.SetRow(ScreenshotBatchActions, stacked ? 1 : 0);
        Grid.SetColumn(ScreenshotBatchActions, stacked ? 0 : 2);
        Grid.SetColumnSpan(ScreenshotBatchActions, stacked ? 3 : 1);
    }

    private void ApplyDesktopStatisticsLayout()
    {
        var width = _desktopArchiveContentWidth;
        if (StatisticsPanel is null || width <= 0) return;
        var split = width >= 760;
        ArrangeMetrics(DesktopStatisticsMetrics, DesktopStatisticsEntryMetric, DesktopStatisticsScreenshotMetric,
            singleRow: width >= 720, rowGap: 24);
        ArrangePair(DesktopStatisticsDetails, StatisticsTagsCard, StatisticsWatchCard,
            sideBySide: split, rowGap: 20);

        DesktopStatisticsCoverage.ColumnDefinitions[1].Width = new GridLength(split ? 220 : 0);
        DesktopStatisticsCoverage.RowSpacing = split ? 0 : 20;
        Grid.SetRow(DesktopStatisticsStatus, split ? 0 : 1);
        Grid.SetColumn(DesktopStatisticsStatus, split ? 1 : 0);
        Grid.SetColumnSpan(DesktopStatisticsStatus, split ? 1 : 2);
    }

    private void ApplyDesktopReviewLayout()
    {
        if (ReviewPanel is null || _desktopArchiveContentWidth <= 0) return;
        var reviewWidth = Math.Min(850, _desktopArchiveContentWidth);
        DesktopReviewContent.Width = reviewWidth;
        var reviewToolbarStacked = reviewWidth < 520;
        DesktopReviewToolbar.RowSpacing = reviewToolbarStacked ? 12 : 0;
        Grid.SetRow(DesktopReviewExportButton, reviewToolbarStacked ? 1 : 0);
        Grid.SetColumn(DesktopReviewExportButton, reviewToolbarStacked ? 0 : 1);
        DesktopReviewExportButton.HorizontalAlignment = reviewToolbarStacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;

        ArrangeMetrics(ReviewStatsGrid, ReviewScreenshotStat, ReviewWatchStat,
            singleRow: reviewWidth >= 680, rowGap: 20);
        ArrangePair(DesktopReviewDetails, ReviewMomentsCard, ReviewScreenshotsCard,
            sideBySide: reviewWidth >= 720, rowGap: 24);
    }

    private static void ArrangePair(Grid panel, FrameworkElement first, FrameworkElement second,
        bool sideBySide, double rowGap)
    {
        panel.ColumnDefinitions[1].Width = sideBySide ? Star : new GridLength(0);
        panel.RowSpacing = sideBySide ? 0 : rowGap;
        Grid.SetColumnSpan(first, sideBySide ? 1 : 2);
        Grid.SetRow(second, sideBySide ? 0 : 1);
        Grid.SetColumn(second, sideBySide ? 1 : 0);
        Grid.SetColumnSpan(second, sideBySide ? 1 : 2);
    }

    private static void ArrangeMetrics(Grid panel, FrameworkElement third, FrameworkElement fourth,
        bool singleRow, double rowGap)
    {
        panel.RowDefinitions[1].Height = singleRow ? new GridLength(0) : GridLength.Auto;
        ArrangeFour(panel, third, fourth, singleRow, rowGap);
    }

    // 前两项固定在首行。窄时只把后两项移到第二行。
    private static void ArrangeFour(Grid panel, FrameworkElement third, FrameworkElement fourth,
        bool singleRow, double rowGap)
    {
        var width = singleRow ? Star : new GridLength(0);
        panel.ColumnDefinitions[2].Width = width;
        panel.ColumnDefinitions[3].Width = width;
        panel.RowSpacing = singleRow ? 0 : rowGap;
        Grid.SetRow(third, singleRow ? 0 : 1);
        Grid.SetColumn(third, singleRow ? 2 : 0);
        Grid.SetRow(fourth, singleRow ? 0 : 1);
        Grid.SetColumn(fourth, singleRow ? 3 : 1);
    }
}
