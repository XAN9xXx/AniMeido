using AniMeido.Contracts;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class GlobalSearchPage : Page
{
    private readonly DragDropService _dragDrop;
    private readonly IPluginNavigator _navigator;
    private readonly ILogger<GlobalSearchPage> _logger;
    private IDisposable? _dropHost;
    private int _visit;
    private int _action;
    private bool _active;
    private readonly DesktopSectionMotion _sectionMotion = new();
    private readonly DesktopPosterCells _posters = new();
    private readonly DesktopImageHandoff _posterFrame = new();
    private int? _pendingReorder;
    private bool _syncing = true;

    public GlobalSearchViewModel ViewModel { get; }
    public ParticipantSearchViewModel Participants { get; }
    private readonly System.Collections.ObjectModel.ObservableCollection<DesktopCatalogPosterRow> _participantRows = [];
    private string _participantQuery = "";
    private int _participantColumns = 1;
    private bool _participantLayoutQueued;
    private bool InParticipantMode => SearchKind.SelectedIndex == 1;
    internal Task PendingActivation { get; private set; } = Task.CompletedTask;

    public GlobalSearchPage(DragDropService dragDropService, IAnimeDataSource dataSource,
        TrackingService trackingService, PersonalFeatureStateStore featureState, LocalSearchService localSearchService,
        SavedTagService savedTagService, IPluginNavigator pluginNavigator, ILogger<GlobalSearchPage> logger)
    {
        _dragDrop = dragDropService;
        _navigator = pluginNavigator;
        _logger = logger;
        ViewModel = new(dataSource, trackingService, featureState, localSearchService, savedTagService, logger);
        Participants = new(dataSource, logger);
        // 排序可能要异步取回完整结果。在 GridView 接收第一条变更前才取旧帧，不在等待请求时冻结画面。
        ViewModel.Results.CollectionChanged += (_, _) => HoldPostersBeforeReorder();
        InitializeComponent();
        ParticipantResults.ItemsSource = _participantRows;
        Participants.Items.CollectionChanged += (_, _) => QueueParticipantRows();
        foreach (var (key, text) in new[]
        {
            (SearchSortKey.Match, "相关性"), (SearchSortKey.Score, "评分"), (SearchSortKey.AirDate, "开播日期"),
        }) SortComboBox.Items.Add(new ComboBoxItem { Content = text, Tag = key });
        SyncControls();
        SearchKind.SelectionChanged += OnSearchKindChanged;
        SortComboBox.SelectionChanged += OnSortChanged;
    }

    public static Visibility NoLandingVisibility(bool hasContent) => hasContent ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility MatchedNameVisibility(string? name) => string.IsNullOrWhiteSpace(name) ? Visibility.Collapsed : Visibility.Visible;
    public static bool NotLoadingMore(bool loading) => !loading;
    public static bool LoadingResults(bool searching, int count, bool error) => searching && count == 0 && !error;
    public static bool UpdatingResults(bool searching, int count) => searching && count > 0;

    // 只有窄屏把本地匹配放在首行。限制这一行的高度，让小窗里的作品列表仍能独立滚动。
    private void OnResultsSizeChanged(object sender, SizeChangedEventArgs args)
        => PersonalMatchesPanel.MaxHeight = Grid.GetRow(PersonalMatchesPanel) == 0
            ? args.NewSize.Height * 0.55 : double.PositiveInfinity;

    private void OnPosterGridSizeChanged(object sender, SizeChangedEventArgs args)
        => _posters.FitGrid(args.NewSize.Width, XamlRoot?.RasterizationScale ?? 1);

    private void OnPosterLoading(FrameworkElement sender, object args) => _posters.Track((AnimeCard)sender);

    private void OnPageLoaded(object sender, RoutedEventArgs args)
    {
        if (_active) return;
        _active = true;
        var visit = ++_visit;
        var activation = _action + 1;
        var feedback = new CatalogDragFeedback(DragFeedback, WorkHost,
            _ => ViewModel.RefreshStatusesAsync(), _posters.Cards, FilterGroups: [PersonalHeading, ResultsHeading, ResultFilters]);
        _dropHost = _dragDrop.AttachStandardDragHost(RootGrid, DragOverlay, feedback, DragAction.PlanToWatch);
        PendingActivation = ObserveAsync(async () =>
        {
            if (InParticipantMode) { await Participants.ResumeAsync(); return; }
            await ViewModel.LoadLandingAsync();
            if (!Current(visit) || activation != _action) return;
            await ViewModel.RefreshStatusesAsync();
            if (Current(visit) && activation == _action) await ViewModel.ResumePendingSearchAsync();
        }, "恢复搜索");
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs args)
    {
        _active = false;
        ++_visit;
        ++_action;
        ViewModel.CancelPendingSearch();
        Participants.Cancel();
        _dropHost?.Dispose();
        _dropHost = null;
    }

    private bool Current(int visit) => _active && visit == _visit;

    private void HoldPostersBeforeReorder()
    {
        if (_pendingReorder != _action) return;
        _pendingReorder = null;
        // 页头也在 GridView 内，排序、筛选和预留的滚动条区域都要保持可用。
        var header = (FrameworkElement)ResultGrid.Header;
        _posterFrame.Hold(ResultGrid, inset: new Thickness(0, header.ActualHeight + header.Margin.Bottom,
            -ResultGrid.Margin.Right, 0));
    }

    private async Task ObserveAsync(Func<Task> action, string name, bool reorder = false)
    {
        var visit = _visit;
        var request = ++_action;
        _pendingReorder = reorder && ViewModel.Results.Count != 0 ? request : null;
        try
        {
            await action();
            if (Current(visit) && request == _action)
            {
                SyncControls();
                if (reorder && _pendingReorder == null) ResultGrid.UpdateLayout();
            }
        }
        catch (OperationCanceledException) { }
#pragma warning disable CA1031 // 页面接纳的操作统一报告；旧访问的结果由各自的代次作废。
        catch (Exception error)
        {
            if (!Current(visit) || request != _action) return;
            _logger.LogError(error, "Search page failed to {Operation}", name);
            ViewModel.ErrorMessage = "搜索操作失败，请重试。";
            ViewModel.IsError = true;
        }
#pragma warning restore CA1031
        finally
        {
            if (request == _action)
            {
                _pendingReorder = null;
                if (ViewModel.IsError || ViewModel.Results.Count == 0) _posterFrame.Stop();
            }
        }
    }

    internal Task SearchAsync(string? text)
    {
        var query = text?.Trim() ?? string.Empty;
        if (!_active || query.Length == 0) return Task.CompletedTask;
        if (InParticipantMode) return SearchParticipantsAsync(query);
        _posterFrame.Stop();
        var wasLanding = ViewModel.IsLanding;
        if (wasLanding || query != ViewModel.Query)
        {
            DesktopListViewport.ScrollToStart(LocalMatchesList);
            DesktopListViewport.ScrollToStart(ResultGrid);
        }
        var search = ObserveAsync(() => ViewModel.SearchAsync(query), "搜索作品");
        // 清空结果会立即移走两栏卡片，先让空列表的加载提示也进入这一帧。
        if (ViewModel.IsSearching && ViewModel.Results.Count == 0) ResultGrid.UpdateLayout();
        if (wasLanding && !ViewModel.IsLanding) _sectionMotion.Play(SearchResultsLayout);
        return search;
    }

    private Task SearchParticipantsAsync(string query)
    {
        if (query != _participantQuery) ParticipantScroll.ChangeView(null, 0, null, disableAnimation: true);
        _participantQuery = query;
        return ObserveAsync(() => Participants.SearchAsync(query), "搜索人物和制作方");
    }

    private async void OnSearchKindChanged(object sender, SelectionChangedEventArgs args)
    {
        _posterFrame.Stop();
        var people = InParticipantMode;
        WorkHost.Visibility = people ? Visibility.Collapsed : Visibility.Visible;
        ParticipantHost.Visibility = people ? Visibility.Visible : Visibility.Collapsed;
        SearchBox.PlaceholderText = people ? "人名、制作方名称或别名" : "作品名或别名";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SearchBox, people ? "搜索人物或制作方" : "搜索作品");
        if (!_active) return;
        ++_action;
        _sectionMotion.Play(people ? ParticipantHost : WorkHost, backward: !people);
        var query = SearchBox.Text.Trim();
        if (people)
        {
            ViewModel.CancelPendingSearch();
            await SearchParticipantsAsync(query);
        }
        else
        {
            Participants.Cancel();
            if (query.Length == 0)
            {
                ViewModel.ShowLanding();
                await ObserveAsync(ViewModel.LoadLandingAsync, "恢复搜索首页");
            }
            else if (ViewModel.HasSearched && query == ViewModel.Query)
                await ObserveAsync(ViewModel.ResumePendingSearchAsync, "恢复作品搜索");
            else await SearchAsync(query);
        }
    }

    private async void OnMoreParticipants(object sender, RoutedEventArgs args)
        => await ObserveAsync(Participants.LoadMoreAsync, "加载更多人物和制作方");

    private void OnParticipantGridSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var columns = Math.Max(1, (int)(args.NewSize.Width / (double)Resources["ParticipantColumnWidth"]));
        if (columns == _participantColumns) return;
        _participantColumns = columns;
        QueueParticipantRows();
    }

    private void QueueParticipantRows()
    {
        if (_participantLayoutQueued) return;
        _participantLayoutQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _participantLayoutQueued = false;
            DesktopCatalogPosterRow.SyncRows(_participantRows, Participants.Items, _participantColumns, 0);
        });
    }

    private void OnParticipantClick(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: ParticipantNameResult row }) _navigator.Navigate(typeof(PersonSearchResultPage), row);
    }

    private async void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        => await SearchAsync(sender.Text);
    private async void OnSearchClick(object sender, RoutedEventArgs args) => await SearchAsync(SearchBox.Text);
    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_syncing || !string.IsNullOrWhiteSpace(sender.Text)) return;
        ++_action;
        if (InParticipantMode) { _participantQuery = ""; Participants.Clear(); return; }
        _posterFrame.Stop();
        var wasLanding = ViewModel.IsLanding;
        ViewModel.ShowLanding();
        if (!wasLanding) _sectionMotion.Play(LandingScroll, backward: true);
    }
    private async void OnRecentSearchClick(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: string query }) return;
        SearchBox.Text = query;
        await SearchAsync(query);
    }
    private async void OnClearRecentClick(object sender, RoutedEventArgs args)
        => await ObserveAsync(ViewModel.ClearRecentSearchesAsync, "清除最近搜索");
    private async void OnRetryClick(object sender, RoutedEventArgs args) => await SearchAsync(ViewModel.Query);
    private async void OnLoadMoreClick(object sender, RoutedEventArgs args)
        => await ObserveAsync(ViewModel.LoadMoreAsync, "加载更多作品");
    private async void OnSortChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncing && SortComboBox.SelectedItem is ComboBoxItem { Tag: SearchSortKey key })
            await ObserveAsync(() => ViewModel.SetSortAsync(key), "更改排序", reorder: true);
    }
    private async void OnFormatChipClick(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton { Tag: PastSeasonFormatChip chip } button) return;
        button.IsChecked = true;
        if (!chip.IsSelected) await ObserveAsync(() => ViewModel.SelectFormatAsync(chip.Format), "筛选作品", reorder: true);
    }
    private async void OnIncludeLowVotesChanged(object sender, RoutedEventArgs args)
    {
        if (!_syncing)
            await ObserveAsync(() => ViewModel.SetIncludeLowVotesAsync(IncludeLowVotes.IsChecked == true), "更改评分范围", reorder: true);
    }
    private void SyncControls()
    {
        _syncing = true;
        SortComboBox.SelectedItem = SortComboBox.Items.OfType<ComboBoxItem>()
            .First(item => (SearchSortKey)item.Tag == ViewModel.SortKey);
        IncludeLowVotes.IsChecked = ViewModel.IncludeLowVotes;
        IncludeLowVotes.Visibility = ViewModel.SortKey == SearchSortKey.Score ? Visibility.Visible : Visibility.Collapsed;
        _syncing = false;
    }
    private void OnOpenMineClick(object sender, RoutedEventArgs args)
        => _navigator.Navigate(typeof(ManagementPage), ViewModel.Query);
    private void OnSavedTagClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string tag }) _navigator.Navigate(typeof(TagSearchResultPage), tag);
    }
    private void OnLocalMatchClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: PastSeasonEntry entry }) _navigator.Navigate(typeof(AnimeDetailPage), entry.Anime.ID);
    }
    private void OnAnimeCardClicked(object? sender, AnimeCardClickedEventArgs args)
        => _navigator.Navigate(typeof(AnimeDetailPage), args.Anime.ID);

    private void OnParticipantAvatarLoaded(object sender, RoutedEventArgs args)
    {
        var image = (Image)sender;
        BindParticipantAvatar(image, image.DataContext as ParticipantNameResult);
    }

    private void OnParticipantAvatarChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        => BindParticipantAvatar((Image)sender, args.NewValue as ParticipantNameResult);

    private static void BindParticipantAvatar(Image image, ParticipantNameResult? row)
    {
        var url = row?.AvatarUrl;
        if (Equals(image.Tag, url)) return;
        image.Tag = url;
        SetSize(false);
        if (string.IsNullOrEmpty(url)) ManagedImageLoader.Cancel(image);
        else ManagedImageLoader.ConfigureAvatar(image, url, 120, state => SetSize(state == ManagedImageLoadState.Loaded));

        void SetSize(bool visible)
        {
            image.Width = visible ? 120 : 0;
            image.Height = visible ? 142 : 0;
            image.Margin = visible ? new Thickness(0, 0, 0, 6) : default;
        }
    }

    private void OnLocalCoverLoaded(object sender, RoutedEventArgs args) => UpdateLocalCover((Image)sender);
    private void OnLocalCoverChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        // Uno 在复用模板时先变更上下文；下一次调度读取已经更新的作品。
        sender.DispatcherQueue.TryEnqueue(() => { if (sender.IsLoaded) UpdateLocalCover((Image)sender); });
    }
    private static void UpdateLocalCover(Image image)
    {
        if (image.DataContext is PastSeasonEntry { Anime: var anime })
            ManagedImageLoader.ConfigureCover(image, anime.ID, anime.CoverURL, 40);
        else ManagedImageLoader.Cancel(image);
    }
}
