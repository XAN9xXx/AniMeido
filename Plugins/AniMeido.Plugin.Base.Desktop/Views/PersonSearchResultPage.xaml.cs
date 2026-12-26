using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class PersonSearchResultPage : Page, INavigationAware, IDesktopLoadingPage
{
    private readonly DragDropService _dragDrop;
    private readonly IPluginNavigator _navigator;
    private readonly ILogger<PersonSearchResultPage> _logger;
    private readonly ObservableCollection<DesktopPersonRow> _rows = [];
    private IDisposable? _dropHost;
    private int? _personId;
    private bool _allCredits;
    private int _visit;
    private int _columns = 1;
    private double _scrollOffset;
    private DesktopRowAnchor? _rowAnchor;
    private double _alignedHeight;
    private bool _active;
    private bool _rowsQueued;
    private bool _readCompleted;
    private bool _restoreScroll;

    public PersonSearchResultsViewModel ViewModel { get; }
    public DesktopPageLoadSurface LoadSurface { get; }
    internal Task PendingActivation { get; private set; } = Task.CompletedTask;

    public PersonSearchResultPage(IAnimeDataSource dataSource, TrackingService tracking,
        DragDropService dragDropService, IPluginNavigator pluginNavigator, ILogger<PersonSearchResultPage> logger)
    {
        _dragDrop = dragDropService;
        _navigator = pluginNavigator;
        _logger = logger;
        ViewModel = new(dataSource, tracking, logger);
        InitializeComponent();
        // 页面自行恢复阅读位置；重挂时虚拟列表会修正预估行高，Uno 再锚定会把作品推离原位。
        ResultScroller.VerticalAnchorRatio = double.NaN;
        LoadSurface = new(ResultScroller, LoadingOverlay, LoadingRing);
        ResultRows.ItemsSource = _rows;
    }

    public Task OnNavigatedToAsync(object? parameter)
    {
        var allCredits = parameter is ParticipantNameResult;
        var target = parameter switch
        {
            ParticipantNameResult row => (row.Id, row.Name),
            ValueTuple<int, string> actor => actor,
            _ => default,
        };
        var (personId, personName) = target;
        if (personId <= 0 || personName is null) return Task.CompletedTask;
        if (_personId == personId && _allCredits == allCredits) return PendingActivation;
        _allCredits = allCredits;
        ++_visit;
        ViewModel.CancelLoad();
        LoadSurface.Reset();
        _readCompleted = false;
        _personId = personId;
        _rowAnchor = null;
        _scrollOffset = 0;
        _restoreScroll = true;
        _rows.Clear();
        PendingActivation = ObserveAsync(() => ViewModel.LoadAsync(personId, personName, allCredits));
        return PendingActivation;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs args)
    {
        if (_active) return;
        _active = true;
        _restoreScroll = true;
        var feedback = new CatalogDragFeedback(DragFeedback, ResultScroller,
            action => action == DragAction.Blocked ? ViewModel.RefreshBlockedAsync() : Task.CompletedTask);
        _dropHost = _dragDrop.AttachStandardDragHost(RootGrid, DragOverlay, feedback, DragAction.PlanToWatch);
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Results.CollectionChanged += OnResultsChanged;
        UpdatePresentation();
        QueueRows();
        if (_personId is not null && PendingActivation.IsCompleted)
            PendingActivation = ObserveAsync(ViewModel.ResumeAsync);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs args)
    {
        _active = false;
        ++_visit;
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.Results.CollectionChanged -= OnResultsChanged;
        ViewModel.CancelLoad();
        PendingActivation = Task.CompletedTask;
        LoadSurface.Unload();
        _dropHost?.Dispose();
        _dropHost = null;
    }

    private async Task ObserveAsync(Func<Task> operation)
    {
        var visit = _visit;
        try { await operation(); }
        catch (OperationCanceledException) { }
#pragma warning disable CA1031 // 页面负责观察意外失败，业务查询已经处理的失败保持原文。
        catch (Exception error)
        {
            if (visit != _visit) return;
            _logger.LogError(error, "Person works page could not complete its load");
            ViewModel.ResultText = "人物作品加载失败，请重试。";
        }
#pragma warning restore CA1031
        finally
        {
            if (visit == _visit)
            {
                _readCompleted = true;
                UpdatePresentation();
                QueueRows();
            }
        }
    }

    private async void OnRetryAlbums(object sender, RoutedEventArgs args) => await ViewModel.LoadAlbumsAsync();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args) => UpdatePresentation();
    private void UpdatePresentation()
    {
        TitleBlock.Text = ViewModel.Title;
        ResultCount.Text = ViewModel.ResultText;
        if (_active) LoadSurface.SetPlaceholder(_personId is not null && LoadSurface.ReadyTarget is null);
    }
    private void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs args) => QueueRows();
    private void OnResultSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var columns = Math.Max(1, (int)Math.Floor((args.NewSize.Width + 16) / 186));
        if (_columns == columns) return;
        _columns = columns;
        _rowAnchor = null;
        _restoreScroll = true;
        QueueRows();
    }
    private void QueueRows()
    {
        if (!_active || _rowsQueued) return;
        _rowsQueued = true;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _rowsQueued = false;
            if (_active) UpdateRows();
        })) _rowsQueued = false;
    }
    private void UpdateRows()
    {
        var rows = DesktopPersonRow.Create(ViewModel.Results, ViewModel.DesktopWorkSnapshots, _columns);
        for (var index = 0; index < rows.Count; ++index)
        {
            if (index == _rows.Count) _rows.Add(rows[index]);
            else if (_rows[index].YearLabel != rows[index].YearLabel
                || !_rows[index].Works.SequenceEqual(rows[index].Works)) _rows[index] = rows[index];
        }
        while (_rows.Count > rows.Count) _rows.RemoveAt(_rows.Count - 1);
        // 人物作品分批读取。有第一批可读就揭开结果，不等后面几批。
        if (_personId is not null && (_rows.Count > 0 || _readCompleted))
        {
            LoadSurface.SetPlaceholder(false);
            LoadSurface.Present(_rows.Count > 0 || ViewModel.HasAlbums || ViewModel.AlbumLoadFailed ? ResultScroller : ResultCount);
        }
    }
    private void OnResultViewChanged(object sender, ScrollViewerViewChangedEventArgs args)
    {
        if (!_active || !IsLoaded || _restoreScroll) return;
        if (Math.Abs(_scrollOffset - ResultScroller.VerticalOffset) > .5) _rowAnchor = null;
        _scrollOffset = ResultScroller.VerticalOffset;
    }
    private void OnResultLayoutUpdated(object? sender, object args)
    {
        if (!_active || ViewModel.IsLoading || _rowsQueued) return;
        if (_restoreScroll)
        {
            _restoreScroll = false;
            _alignedHeight = 0;
            ResultScroller.ChangeView(null, _scrollOffset, null, disableAnimation: true);
        }
        // 屏外缓存会分几次补齐，年份标题可能最后才参与测量。只在行高变化时重新对齐；
        // 读者一旦自己滚动，就不再跟随原作品。
        if (_rowAnchor is null || ResultRows.ActualHeight == _alignedHeight) return;
        _alignedHeight = ResultRows.ActualHeight;
        if (_rowAnchor.CorrectedOffset(ResultRows, ResultScroller) is not { } target) return;
        _scrollOffset = target;
        ResultScroller.ChangeView(null, target, null, disableAnimation: true);
    }
    private void OnAnimeCardClicked(object? sender, AnimeCardClickedEventArgs args)
    {
        _alignedHeight = ResultRows.ActualHeight;
        _rowAnchor = sender is AnimeCard card ? DesktopRowAnchor.Capture(ResultRows, ResultScroller, card) : null;
        _navigator.Navigate(typeof(AnimeDetailPage), args.Anime.ID);
    }
}

public sealed record DesktopPersonWork(Anime Anime, string Role);

public sealed record DesktopPersonRow(string? YearLabel, IReadOnlyList<DesktopPersonWork> Works)
{
    public bool HasYearLabel => YearLabel is not null;

    internal static IReadOnlyList<DesktopPersonRow> Create(IReadOnlyList<Anime> anime,
        IReadOnlyList<PersonWork> snapshots, int columns)
    {
        var roles = snapshots.ToDictionary(work => work.ID);
        var rows = new List<DesktopPersonRow>();
        foreach (var year in anime.GroupBy(item => item.AirDate?.Year ?? roles.GetValueOrDefault(item.ID)?.AirDate?.Year)
                     .OrderByDescending(group => group.Key ?? int.MinValue))
        {
            var first = true;
            foreach (var chunk in year.Chunk(Math.Max(1, columns)))
            {
                rows.Add(new(first ? year.Key?.ToString(CultureInfo.InvariantCulture) ?? "日期未知" : null,
                    chunk.Select(item => new DesktopPersonWork(item, roles.GetValueOrDefault(item.ID)?.Staff ?? string.Empty)).ToArray()));
                first = false;
            }
        }
        return rows;
    }
}
