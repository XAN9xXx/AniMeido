using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.ComponentModel;
using System.Diagnostics;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class ManagementPage : Page, INavigationAware, IDesktopLoadingPage
{
    private readonly IPluginNavigator _navigator;
    private readonly ILogger<ManagementPage> _logger;
    private readonly DesktopPageOperations _operations = new();
    private CancellationTokenSource? _visit;
    private ContentDialog? _dialog;
    private bool _batch;
    private bool _grid = true;
    private bool GridSelected => _grid && !_batch;
    private LayoutChange? _layoutChange;

    public ManagementViewModel ViewModel { get; }
    public DesktopPageLoadSurface LoadSurface { get; }
    internal Task PendingActivation { get; private set; } = Task.CompletedTask;
    internal Task PendingRead { get; private set; } = Task.CompletedTask;
    internal Task PendingOperation => _operations.Pending;

    public ManagementPage(TrackingService trackingService, IAnimeDataSource dataSource, SavedTagService savedTagService,
        LocalSearchService searchService, ArchiveService archiveService, IPluginNavigator pluginNavigator, ILogger<ManagementPage> logger)
    {
        _navigator = pluginNavigator;
        _logger = logger;
        ViewModel = new(trackingService, dataSource, savedTagService, searchService, archiveService, logger);
        InitializeComponent();
        MineGrid.ItemTemplateSelector = new MineCardSelector(
            (DataTemplate)Resources["MineCardTemplate"], (DataTemplate)Resources["PendingCardTemplate"]);
        LoadSurface = new(SectionBody);
        foreach (var (key, label) in new[] { (MineSortKey.RecentlyMarked, "最近标记"), (MineSortKey.Title, "标题"), (MineSortKey.Score, "评分") })
            SortComboBox.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        SortComboBox.SelectedIndex = 0;
        SortComboBox.SelectionChanged += (_, _) =>
        {
            if (SortComboBox.SelectedItem is not ComboBoxItem { Tag: MineSortKey sort } || sort == ViewModel.SortKey) return;
            if (ViewModel.HasPendingCards)
            {
                // 等标题、评分齐了再一次交接到正确顺序。改回最近标记则只填空位。
                _beforeRead ??= (ViewModel.View, ViewModel.SelectedSection, Filter, ViewModel.SortKey);
                _showOnLoad = _holdOnChange = sort != _beforeRead.Value.Sort;
                ViewModel.SetSortKey(sort);
                return;
            }
            var selected = _batch ? MineList.SelectedItems.Cast<MineEntry>().Select(item => item.Anime.ID).ToHashSet() : null;
            _holdOnChange = true;
            ViewModel.SetSortKey(sort);
            // 读取期间也可以先排序；稍后到达的新结果仍需要自己的交接。
            _holdOnChange = _showOnLoad;
            // 重排会清掉 ListView 的选择；按作品恢复，不能把旧行号套到新次序上。
            if (selected is { Count: > 0 } && MineList.SelectedItems.Count == 0)
            {
                foreach (var entry in ViewModel.Entries)
                    if (selected.Contains(entry.Anime.ID)) MineList.SelectedItems.Add(entry);
            }
            if (_visit != null && ViewModel.IsStatusOrSearchView && !ViewModel.IsLoading && ViewModel.Entries.Count > 0)
                ShowFirstResult();
        };
        Unloaded += OnPageUnloaded;
        UpdateLayoutState();
    }

    public Task OnNavigatedToAsync(object? parameter)
    {
        if (parameter is not string { Length: > 0 } query) return Task.CompletedTask;
        SearchBox.Text = query.Trim();
        ViewModel.PrepareSearch(query);
        return _visit is null ? Task.CompletedTask : PendingActivation = ActivateAsync(_visit.Token);
    }

    private void OnPageLoaded(object sender, RoutedEventArgs args)
    {
        if (_visit is not null) return;
        _visit = new();
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Entries.CollectionChanged += OnCardsChanged;
        ((INotifyPropertyChanged)ViewModel.Entries).PropertyChanged += OnEntriesPropertyChanged;
        PendingActivation = ActivateAsync(_visit.Token);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs args)
    {
        if (_visit is not { } visit) return;
        _visit = null;
        UpdateInitialPosters();
        _beforeRead = null;
        _showOnLoad = false;
        _holdOnChange = false;
        ViewModel.Entries.CollectionChanged -= OnCardsChanged;
        CompositionTarget.Rendering -= PrepareNextPoster;
        _nearbyPosters.Clear();
        StopCardArrivals();
        ((INotifyPropertyChanged)ViewModel.Entries).PropertyChanged -= OnEntriesPropertyChanged;
        _resultsFrame.Stop();
        FinishLayoutChange();
        _dialog?.Hide();
        visit.Cancel();
        visit.Dispose();
        ViewModel.CancelPendingLoads();
        ViewModel.PropertyChanged -= OnViewModelChanged;
        LoadSurface.Unload();
    }

    private async Task ActivateAsync(CancellationToken token)
    {
        await _operations.DrainAsync();
        if (token.IsCancellationRequested) return;
        await RunSafelyAsync(() => ViewModel.LoadAsync(token), token);
        if (token.IsCancellationRequested) return;
        UpdateLayoutState();
        LoadSurface.PresentAfterLayout();
    }

    private readonly DesktopSectionMotion _sectionMotion = new();
    private readonly DesktopImageHandoff _resultsFrame = new();
    private bool _holdOnChange;
    private (MineView View, TrackingStatusSection Section, string? Filter, MineSortKey Sort)? _beforeRead;
    private bool _showOnLoad;
    private string? Filter => ViewModel.IsTagsView ? ViewModel.SelectedTag : ViewModel.Query;

    private void Read(Func<Task> read)
    {
        if (_visit is not { } visit) return;
        // 选中项比列表先变。连点或失败重试时，从上一次实际呈现的结果判断是否需要换页。
        _beforeRead ??= (ViewModel.View, ViewModel.SelectedSection, Filter, ViewModel.SortKey);
        _showOnLoad = true;
        _holdOnChange = true;
        PendingRead = RunSafelyAsync(read, visit.Token);
    }

    private void OnEntriesPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        // ObservableCollection 先通知索引器，再发 CollectionChanged；此时旧行还没有被列表回收。
        if (!_holdOnChange || args.PropertyName != "Item[]") return;
        _holdOnChange = false;
        if (_layoutChange == null && ViewModel.IsStatusOrSearchView)
            _resultsFrame.Hold(GridSelected ? MineGrid : MineList);
    }

    private void OnResultsLoaded()
    {
        // 只有最新一轮读取会结束 IsLoading。旧请求可能晚于刷新或批量写入返回，不能再抢回滚动位置。
        var requested = _showOnLoad;
        _showOnLoad = false;
        _holdOnChange = false;
        if (ViewModel.Entries.Count == 0)
        {
            _resultsFrame.Stop();
            FinishLayoutChange();
        }
        if (_beforeRead is not { } previous || ViewModel.IsError) return;
        _beforeRead = null;
        if (!requested || (previous.View == ViewModel.View && previous.Section == ViewModel.SelectedSection
            && previous.Sort == ViewModel.SortKey && string.Equals(previous.Filter, Filter, StringComparison.OrdinalIgnoreCase))) return;
        var backward = ViewModel.View == MineView.Status && (previous.View != MineView.Status
            || ViewModel.StatusSections.IndexOf(ViewModel.SelectedSection) < ViewModel.StatusSections.IndexOf(previous.Section));
        ShowFirstResult(backward);
    }

    private void ShowFirstResult(bool backward = false)
    {
        if (ViewModel.IsTagsView)
            DesktopListViewport.ScrollToStart(TagPreviewGrid);
        else
        {
            // 网格和列表共享数据，但各自保留滚动位置。只在更换结果时同步起点。
            DesktopListViewport.ScrollToStart(MineGrid);
            DesktopListViewport.ScrollToStart(MineList);
            // 整组替换时，旧行可能已回收，新行和交接层都还没有尺寸。入场前只补排当前视图。
            ListViewBase visible = GridSelected ? MineGrid : MineList;
            if (visible.Items.Count > 0 && visible.ContainerFromIndex(0) is not FrameworkElement { IsLoaded: true, ActualHeight: > 0 })
                visible.UpdateLayout();
        }
        if (_layoutChange == null) _sectionMotion.Play(SectionBody, backward);
    }

    private Task Write(Func<Task> write)
    {
        if (_visit is not { } visit) return Task.CompletedTask;
        var operation = RunSafelyAsync(write, visit.Token);
        _operations.Track(operation);
        return operation;
    }

    private async Task RunSafelyAsync(Func<Task> action, CancellationToken token)
    {
        try { await action(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
#pragma warning disable CA1031 // 页面操作的最终提示与日志边界。
        catch (Exception error)
        {
            _logger.LogError(error, "我的番剧操作失败。");
            if (!token.IsCancellationRequested && !DesktopFeedback.TryShow("操作未完成，请重试。", error: true))
            { ViewModel.ErrorMessage = "操作未完成，请重试。"; ViewModel.IsError = true; }
        }
#pragma warning restore CA1031
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ManagementViewModel.SummaryText) or nameof(ManagementViewModel.SelectedSection)
            or nameof(ManagementViewModel.IsLoading))
            UpdateInitialPosters();
        if (args.PropertyName == nameof(ManagementViewModel.PendingSection))
        {
            BatchButton.IsEnabled = _batch || !ViewModel.HasPendingCards;
            if (!ViewModel.HasPendingCards) return;
            OnResultsLoaded();
            LoadSurface.PresentAfterLayout();
        }
        else if (args.PropertyName == nameof(ManagementViewModel.IsLoading) && !ViewModel.IsLoading)
            OnResultsLoaded();
        else if (args.PropertyName == nameof(ManagementViewModel.View))
        {
            if (ViewModel.IsTagsView) SetBatchMode(false);
            UpdateLayoutState();
        }
    }

    private void OnStatusNavClick(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: TrackingStatusSection section }) return;
        SearchBox.Text = "";
        Read(() => ViewModel.SelectSectionAsync(section));
    }
    private void OnTagsNavClick(object sender, RoutedEventArgs args) { SearchBox.Text = ""; Read(ViewModel.ShowTagsAsync); }
    private void OnHiddenToggleClick(object sender, RoutedEventArgs args) => ViewModel.IsHiddenExpanded = !ViewModel.IsHiddenExpanded;
    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(sender.Text)) ClearSearch();
        else Read(() => ViewModel.SearchAsync(sender.Text.Trim()));
    }
    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && string.IsNullOrWhiteSpace(sender.Text)) ClearSearch();
    }
    private void ClearSearch()
    {
        if (ViewModel.View == MineView.Search) Read(ViewModel.ClearSearchAsync);
    }
    private void OnErrorInfoBarClosed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.IsError = false;
    public static Visibility EmptyVisibility(bool empty, bool loading, bool list) => empty && !loading && list ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility NoTagsVisibility(bool hasTags) => hasTags ? Visibility.Collapsed : Visibility.Visible;

    private void OnLayoutClick(object sender, RoutedEventArgs args)
    {
        _grid = ReferenceEquals(sender, GridLayoutButton);
        UpdateLayoutState();
    }

    private void OnBatchClick(object sender, RoutedEventArgs args)
        => SetBatchMode(BatchButton.IsChecked == true);

    internal void SetBatchMode(bool enabled)
    {
        _batch = enabled;
        if (!enabled) MineList.SelectedItems.Clear();
        BatchButton.IsChecked = enabled;
        BatchButtonText.Text = enabled ? "完成选择" : "批量选择";
        UpdateLayoutState();
    }

    private void UpdateLayoutState()
    {
        var list = ViewModel.IsStatusOrSearchView;
        ListViewBase incoming = GridSelected ? MineGrid : MineList;
        if (!list || incoming.Visibility == Visibility.Collapsed || _batch != BatchBar.IsOpen)
            _resultsFrame.Stop();
        var canSwitch = IsLoaded && list && incoming.Items.Count > 0;
        var switching = canSwitch && incoming.Visibility == Visibility.Collapsed
            && (GridSelected ? MineList.Visibility : MineGrid.Visibility) == Visibility.Visible;

        if (switching) BeginLayoutChange();
        if (_layoutChange != null && (!canSwitch || _layoutChange.Position == (GridSelected ? 0 : 1)))
            FinishLayoutChange();
        else
            ShowLayouts();
        GridLayoutButton.IsChecked = _grid;
        ListLayoutButton.IsChecked = !_grid;
        GridLayoutButton.IsEnabled = !_batch;
        MineList.IsItemClickEnabled = !_batch;
        MineList.SelectionMode = _batch ? ListViewSelectionMode.Multiple : ListViewSelectionMode.None;
        UpdateInitialPosters();
        UpdateBatchCount();
        // 已经生成过的行仍须在折叠后重新排版，保留各自原有的滚动位置。
        if (switching && _layoutChange?.Wait == null) incoming.UpdateLayout();
    }

    private void ShowLayouts()
    {
        var list = ViewModel.IsStatusOrSearchView;
        MineGrid.Visibility = list && (GridSelected || _layoutChange != null) ? Visibility.Visible : Visibility.Collapsed;
        MineList.Visibility = list && (!GridSelected || _layoutChange != null) ? Visibility.Visible : Visibility.Collapsed;
        BatchBar.IsOpen = list && _batch && _layoutChange?.Wait == null;
        if (!list) BatchBar.Finish();
    }

    private sealed class LayoutChange(bool toGrid, bool wait, double duration)
    {
        // 0 是网格，1 是列表。中途反向只改变推进方向，不重设已画出的比例。
        public double Position = toGrid ? 1 : 0;
        public double Duration = duration;
        public long Sample = Stopwatch.GetTimestamp();
        public Stopwatch? Wait = wait ? new() : null;
    }

    private void BeginLayoutChange()
    {
        var resources = Application.Current.Resources;
        var wait = !GridSelected && !ListReady();
        var duration = resources["DesktopMotionEnabled"] is true
            ? resources["DesktopSectionMotionStyle"] switch { "Fluent10" => 130, "Paper" => 160, _ => 145 }
            : 0;
        if (!wait && duration == 0) return;
        _layoutChange = new(GridSelected, wait, duration);
        ApplyLayoutBlend(_layoutChange.Position);
        SectionBody.IsHitTestVisible = false;
        SectionBody.GettingFocus += OnLayoutChangingFocus;
        CompositionTarget.Rendering += OnLayoutFrame;
        DesktopPresentationPreferences.AppearanceChanged += OnLayoutAppearanceChanged;
    }

    private static void OnLayoutChangingFocus(UIElement sender, GettingFocusEventArgs args) => args.TryCancel();

    private bool ListReady()
    {
        if (MineList.Items.Count == 0) return true;
        if (MineList.ItemsPanelRoot is not { } panel) return false;
        var hasRow = false;
        foreach (var child in panel.Children)
        {
            if (child is not ListViewItem { ActualHeight: > 0, ContentTemplateRoot: FrameworkElement row } item) continue;
            var y = item.TransformToVisual(MineList).TransformPoint(default).Y;
            if (y >= MineList.ActualHeight || y + item.ActualHeight <= 0) continue;
            if (!item.IsLoaded || row.FindName("RowCover") is not Image { IsLoaded: true } cover) return false;
            if (cover.Source is BitmapImage { UriSource: { IsFile: true } uri } bitmap
                && uri != ImageCacheHelper.PlaceholderUri && (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)) return false;
            hasRow = true;
        }
        return hasRow;
    }

    private void OnLayoutFrame(object? sender, object args)
    {
        if (_layoutChange is not { } change) return;
        var now = Stopwatch.GetTimestamp();
        if (change.Wait is { } wait)
        {
            // 从首个渲染帧起算，不让首次排版耗尽封面解码的预算。
            wait.Start();
            if (wait.ElapsedMilliseconds < 150 && !ListReady()) return;
            change.Wait = null;
            change.Sample = now;
            BatchBar.IsOpen = _batch;
        }
        if (change.Duration == 0)
        {
            FinishLayoutChange();
            return;
        }
        var step = Math.Min(32, Stopwatch.GetElapsedTime(change.Sample, now).TotalMilliseconds) / change.Duration;
        change.Sample = now;
        change.Position += GridSelected ? -step : step;
        if (GridSelected ? change.Position <= 0 : change.Position >= 1) FinishLayoutChange();
        else ApplyLayoutBlend(change.Position);
    }

    private void ApplyLayoutBlend(double position)
    {
        var fraction = position * position * (3 - 2 * position);
        MineGrid.Opacity = 1 - fraction;
        MineList.Opacity = BatchBar.Opacity = fraction;
    }

    private void OnLayoutAppearanceChanged(object? sender, EventArgs args)
    {
        if (_layoutChange is { Wait: not null } change) change.Duration = 0;
        else FinishLayoutChange();
    }

    private void FinishLayoutChange()
    {
        if (_layoutChange == null) return;
        _layoutChange = null;
        CompositionTarget.Rendering -= OnLayoutFrame;
        DesktopPresentationPreferences.AppearanceChanged -= OnLayoutAppearanceChanged;
        ShowLayouts();
        MineGrid.ClearValue(OpacityProperty);
        MineList.ClearValue(OpacityProperty);
        BatchBar.ClearValue(OpacityProperty);
        SectionBody.IsHitTestVisible = true;
        SectionBody.GettingFocus -= OnLayoutChangingFocus;
    }

    private void OnMineSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        foreach (var entry in args.AddedItems.OfType<MineEntry>().Where(item => item.IsPending).ToArray())
            MineList.SelectedItems.Remove(entry);
        UpdateBatchCount();
    }
    private void UpdateBatchCount()
    {
        var count = _batch ? MineList.SelectedItems.Count : 0;
        BatchCountText.Text = count == 0 ? "选择要处理的作品" : $"已选 {count} 部";
        BatchMoveButton.IsEnabled = BatchRemoveButton.IsEnabled = count > 0;
    }
    private void OnSelectAllClick(object sender, RoutedEventArgs args)
    {
        foreach (var item in MineList.Items.OfType<MineEntry>().Where(item => item.CanOpen))
            if (!MineList.SelectedItems.Contains(item)) MineList.SelectedItems.Add(item);
    }
    private void OnBatchMenuOpening(object sender, object args)
    {
        if (sender is MenuFlyout menu) FillStatusMenu(menu, null, target => ChangeEntriesAsync(MineList.SelectedItems.OfType<MineEntry>().ToArray(), target));
    }
    private void OnRowStatusMenuOpening(object sender, object args)
    {
        if (sender is MenuFlyout { Target: FrameworkElement { Tag: MineEntry entry } } menu)
            FillStatusMenu(menu, entry.Status, target => ChangeEntriesAsync([entry], target));
    }
    private void FillStatusMenu(MenuFlyout menu, AnimeTrackingStatus? current, Func<AnimeTrackingStatus?, Task> apply)
    {
        menu.Items.Clear();
        foreach (var section in ViewModel.StatusSections)
        {
            var item = new ToggleMenuFlyoutItem { Text = section.Label, IsChecked = current == section.Status };
            item.Click += (_, _) => _ = apply(section.Status);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var remove = new MenuFlyoutItem { Text = "取消标记" };
        remove.Click += (_, _) => _ = apply(null);
        menu.Items.Add(remove);
    }
    internal Task ChangeEntriesAsync(IReadOnlyList<MineEntry> entries, AnimeTrackingStatus? target)
    {
        var requested = entries.ToArray();
        if (_visit is not { } visit || requested.Length == 0) return Task.CompletedTask;
        var token = visit.Token;
        return Write(async () =>
        {
            var result = await ViewModel.ChangeStatusAsync(requested, target);
            if (result.Failed == 0) return;
            _logger.LogWarning("我的番剧标记保存失败 {Failed}/{Total}。", result.Failed, requested.Length);
            if (token.IsCancellationRequested) return;
            var message = result.Succeeded > 0 ? $"已修改 {result.Succeeded} 部，另有 {result.Failed} 部保存失败。" : "保存失败，请重试。";
            if (DesktopFeedback.TryShow(message, error: true)) return;
            ViewModel.ErrorMessage = message; ViewModel.IsError = true;
        });
    }
    private void OnBatchRemoveClick(object sender, RoutedEventArgs args)
    {
        if (_visit is not { } visit || _dialog is not null) return;
        var entries = MineList.SelectedItems.OfType<MineEntry>().ToArray();
        if (entries.Length == 0) return;
        var token = visit.Token;
        _ = Write(async () =>
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "取消标记", Content = $"确定取消这 {entries.Length} 部作品的标记吗？", PrimaryButtonText = "取消标记", CloseButtonText = "保留", DefaultButton = ContentDialogButton.Close };
            _dialog = dialog;
            try
            {
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && !token.IsCancellationRequested)
                    await ChangeEntriesAsync(entries, null);
            }
            finally { if (ReferenceEquals(_dialog, dialog)) _dialog = null; }
        });
    }
    private void OnSelectTagClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string tag } && tag != ViewModel.SelectedTag) Read(() => ViewModel.SelectTagAsync(tag));
    }
    private void OnRemoveTagClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string tag }) _ = Write(() => ViewModel.RemoveTagAsync(tag));
    }
    private void OnOpenTagPageClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel.SelectedTag is { } tag) _navigator.Navigate(typeof(TagSearchResultPage), tag);
    }
    private void OnMineItemClick(object sender, ItemClickEventArgs args)
    {
        if (!_batch && args.ClickedItem is MineEntry { CanOpen: true } entry) _navigator.Navigate(typeof(AnimeDetailPage), entry.Anime.ID);
    }
    private void OnAnimeCardClicked(object? sender, AnimeCardClickedEventArgs args) => _navigator.Navigate(typeof(AnimeDetailPage), args.Anime.ID);
    private void OnManagedCoverLoaded(object sender, RoutedEventArgs args) => ConfigureCover(sender);
    private void OnManagedCoverDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) => ConfigureCover(sender);
    private void OnManagedCoverUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is Image image) ManagedImageLoader.Cancel(image);
    }
    private static void ConfigureCover(object sender)
    {
        if (sender is not Image { IsLoaded: true } image) return;
        if (image.Tag is Anime anime) ManagedImageLoader.ConfigureCover(image, anime.ID, anime.CoverURL, 44, cardPresentation: true);
        else ManagedImageLoader.Cancel(image);
    }
}
