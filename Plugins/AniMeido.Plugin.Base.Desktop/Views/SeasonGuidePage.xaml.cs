using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Text.Json;
using Windows.System;

namespace AniMeido.Plugin.Base.Views;

public sealed class SeasonGuideRow : ObservableObject
{
    private static readonly IReadOnlyDictionary<AnimeTrackingStatus, string> Labels =
        TrackingActionDescriptor.CreateDefaults().ToDictionary(item => item.Status, item => item.ActiveLabel);
    private AnimeTrackingStatus? _status;
    private bool _busy;
    internal SeasonGuideRow(SeasonGuideEntry entry)
    {
        Anime = entry.Anime;
        DateLabel = entry.DateLabel;
        Metadata = $"{entry.Category}　{entry.Format}　{entry.DateLabel}";
        Category = entry.Category;
        WishCount = entry.WishCount;
    }

    public Anime Anime { get; }
    public string Metadata { get; }
    public string DateLabel { get; }
    public string Category { get; }
    internal long? WishCount { get; }
    public bool HasWishes => WishCount.HasValue;
    public string Popularity => WishCount is long count ? $"想看合计 {count:N0}" : "";
    public string TileCount => WishCount is long count ? $"{count:N0} 人" : "";
    private bool _selected;
    public bool IsSelected { get => _selected; internal set => SetProperty(ref _selected, value); }
    internal bool IsFeatured { get; set; }
    public string PreviewHeading => IsFeatured ? "本季热门" : "作品预览";
    public bool ShowSummary => !string.IsNullOrWhiteSpace(Anime.Description);
    public bool CanFollow => !_busy && _status is null or AnimeTrackingStatus.None or AnimeTrackingStatus.Following;
    public string FollowLabel => _status switch
    {
        null or AnimeTrackingStatus.None => "关注",
        AnimeTrackingStatus.Following => "取消关注",
        { } status => Labels.GetValueOrDefault(status, "已标记"),
    };

    internal void SetBusy(bool busy) { _busy = busy; OnPropertyChanged(nameof(CanFollow)); }
    internal void SetStatus(AnimeTrackingStatus? value)
    {
        _status = value;
        OnPropertyChanged(nameof(FollowLabel));
        OnPropertyChanged(nameof(CanFollow));
    }
}

public sealed record SeasonGuideSection(string Category, IReadOnlyList<SeasonGuideRow> Works)
{
    public string Caption => $"{Works.Count} 部  ·  按想看合计排序";
    public string CountLabel => $"共 {Works.Count} 部";
}

public sealed partial class SeasonGuidePage : Page, IDesktopLoadingPage
{
    private readonly MetadataDataSource _source;
    private readonly TrackingService _tracking;
    private readonly IPluginNavigator _navigator;
    private readonly ILogger<SeasonGuidePage> _logger;
    private CancellationTokenSource? _visit;
    private List<SeasonGuideRow>? _rows;
    private SeasonGuideSection[] _sections = [];
    private SeasonGuideRow? _featured;
    private SeasonGuideRow? _selected;
    private readonly DesktopSectionMotion _previewMotion = new();
    private readonly DesktopImageHandoff _previewFrame = new();
    private long _jumpSample;
    private double _jumpStart;
    private double _jumpTarget;
    private double _jumpElapsed;
    private string _layout = "";
    private (int Year, Season Season) _target;
    private double _offset;
    public DesktopPageLoadSurface LoadSurface { get; }
    internal Task PendingLoad { get; private set; } = Task.CompletedTask;
    internal Task PendingSave { get; private set; } = Task.CompletedTask;

    public SeasonGuidePage(MetadataDataSource source, TrackingService tracking, IPluginNavigator navigator, ILogger<SeasonGuidePage> logger)
    {
        _source = source;
        _tracking = tracking;
        _navigator = navigator;
        _logger = logger;
        InitializeComponent();
        LoadSurface = new(GuideBody, WaitLayer, Ring);
        Scroller.AddHandler(PointerPressedEvent, new PointerEventHandler(OnScrollInput), true);
        Scroller.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnScrollInput), true);
        Scroller.AddHandler(KeyDownEvent, new KeyEventHandler(OnScrollKey), true);
        Scroller.SizeChanged += (_, _) => StopJump();
        Loaded += (_, _) =>
        {
            DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
            OnAppearanceChanged(null, EventArgs.Empty);
            StartLoad();
        };
        SizeChanged += (_, _) => ArrangeInspector();
        Unloaded += (_, _) =>
        {
            DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
            StopJump();
            _visit?.Cancel();
            _visit = null;
            LoadSurface.Unload();
        };
    }

    private void OnAppearanceChanged(object? sender, EventArgs args)
    {
        if (_jumpSample != 0 && Application.Current.Resources["DesktopMotionEnabled"] is not true)
            Scroller.ChangeView(null, _jumpTarget, null, disableAnimation: true);
        StopJump();
        var style = Application.Current.Resources.TryGetValue("DesktopSectionMotionStyle", out var value)
            ? value as string : null;
        style = style is "Paper" or "Fluent10" ? style : "Fluent11";
        if (style == _layout)
        {
            (Entries.Layout as SeasonGuideGridLayout)?.RefreshMetrics();
            return;
        }
        _layout = style;
        Entries.ItemsSource = null;
        if (style == "Fluent11")
        {
            Entries.Layout = new StackLayout { Spacing = 16 };
            Entries.ItemTemplate = (DataTemplate)Resources["PreviewSections"];
        }
        else
        {
            var paper = style == "Paper";
            Entries.Layout = new SeasonGuideGridLayout(paper);
            Entries.ItemTemplate = new GuideTemplateSelector((DataTemplate)Resources[paper ? "PaperHeader" : "TileHeader"],
                (DataTemplate)Resources[paper ? "Poster" : "Tile"]);
        }
        BindEntries();
        Spotlight.ContentTemplate = style == "Fluent11" ? null
            : (DataTemplate)Resources[style == "Paper" ? "PaperHero" : "TileHero"];
        HeaderRule.Visibility = style == "Paper" ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(Edition, style == "Paper" ? 2 : 1);
        Edition.HorizontalAlignment = style == "Paper" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        BindFeature();
    }

    private void BindEntries()
    {
        Entries.ItemsSource = _layout == "Fluent11" ? _sections
            : _sections.SelectMany(section => section.Works.Cast<object>().Prepend(section)).ToArray();
    }

    private void BindFeature()
    {
        var split = _layout == "Fluent11";
        Spotlight.Content = split ? null : _featured;
        Spotlight.Visibility = Spotlight.Content is null ? Visibility.Collapsed : Visibility.Visible;
        CategoryLinks.ItemsSource = _layout == "Fluent10" ? _sections : null;
        CategoryLinks.Visibility = _layout == "Fluent10" && _sections.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FeatureBand.Visibility = !split && (Spotlight.Content is not null || CategoryLinks.ItemsSource is not null)
            ? Visibility.Visible : Visibility.Collapsed;
        Inspector.Content = split ? _selected : null;
        InspectorPane.Visibility = Inspector.Content is null ? Visibility.Collapsed : Visibility.Visible;
        ArrangeInspector();
    }

    private void ArrangeInspector()
    {
        if (InspectorPane.Visibility != Visibility.Visible) return;
        var wide = ActualWidth >= 710;
        Grid.SetColumn(InspectorPane, wide ? 1 : 0);
        Grid.SetRow(InspectorPane, wide ? 0 : 1);
        InspectorPane.Width = wide ? Math.Clamp(ActualWidth * .36, 240, 420) : double.NaN;
        InspectorPane.MaxHeight = wide ? double.PositiveInfinity : Math.Max(80, ActualHeight * .42);
        InspectorPane.Margin = wide ? new Thickness(8, 0, 0, 0) : new Thickness(0, 8, 0, 0);
        Inspector.ContentTemplate = (DataTemplate)Resources[wide ? "InspectorWork" : "CompactInspector"];
    }

    private void OnPreviewWork(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SeasonGuideRow row } || ReferenceEquals(row, _selected)) return;
        if (_selected is not null) _selected.IsSelected = false;
        _selected = row;
        row.IsSelected = true;
        if (ImageCacheHelper.HasLocalCache(row.Anime.ID)) _previewFrame.Hold(InspectorPane);
        else _previewFrame.Stop();
        Inspector.Content = row;
        // 旧预览在原位淡出时，栏目名和操作按钮必须对齐；没接住旧画面才播放入场位移。
        if (_previewFrame.IsHolding) _previewMotion.Stop();
        else _previewMotion.Play(Inspector);
    }

    private void OnJump(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SeasonGuideSection section }) return;
        if (Entries.Layout is not SeasonGuideGridLayout grid || Entries.ItemsSource is not object[] items) return;
        var index = Array.IndexOf(items, section);
        if (index < 0) return;
        Entries.UpdateLayout();
        if (grid.TopAt(index) is not double rowTop) return;
        var top = Entries.TransformToVisual((UIElement)Scroller.Content).TransformPoint(default).Y + rowTop;
        StopJump();
        _jumpStart = Scroller.VerticalOffset;
        _jumpTarget = Math.Clamp(top, 0, Scroller.ScrollableHeight);
        if (Math.Abs(_jumpStart - _jumpTarget) < 1
            || !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled) || enabled is not true)
        {
            Scroller.ChangeView(null, _jumpTarget, null, disableAnimation: true);
            return;
        }
        // Uno 内建的平滑滚动收到新的按下事件后仍会跑到终点。按帧推进，使滚轮和拖动随时能接手。
        _jumpElapsed = 0;
        _jumpSample = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnJumpRendering;
    }

    private void OnJumpRendering(object? sender, object args)
    {
        if (_jumpSample == 0) return;
        var now = Stopwatch.GetTimestamp();
        _jumpElapsed += Math.Min(32, Stopwatch.GetElapsedTime(_jumpSample, now).TotalMilliseconds);
        _jumpSample = now;
        var t = Math.Min(1, _jumpElapsed / 285);
        var y = _jumpStart + (_jumpTarget - _jumpStart) * t * t * (3 - 2 * t);
        Scroller.ChangeView(null, y, null, disableAnimation: true);
        if (t >= 1) StopJump();
    }

    private void OnScrollInput(object sender, PointerRoutedEventArgs args) => StopJump();

    private void OnScrollKey(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End)
            StopJump();
    }

    private void StopJump()
    {
        if (_jumpSample == 0) return;
        CompositionTarget.Rendering -= OnJumpRendering;
        _jumpSample = 0;
    }

    internal static (int Year, Season Season) NextSeason(DateOnly today)
    {
        var next = today.AddMonths(3);
        return (next.Year, SeasonHelper.FromMonth(next.Month));
    }

    private void StartLoad()
    {
        _visit?.Cancel();
        var visit = new CancellationTokenSource();
        _visit = visit;
        PendingLoad = LoadAsync(visit);
    }

    private async Task LoadAsync(CancellationTokenSource visit)
    {
        var token = visit.Token;
        var target = NextSeason(DateOnly.FromDateTime(DateTime.Today));
        if (_target != target)
        {
            _rows = null;
            Entries.ItemsSource = null;
            _sections = [];
            _selected = _featured = null;
            BindFeature();
            WorkCount.Text = "";
            _offset = 0;
            _target = target;
        }
        var seasonName = target.Season switch { Season.Winter => "冬", Season.Spring => "春", Season.Summer => "夏", _ => "秋" };
        var caption = $"{target.Year} 年{seasonName}季";
        if (_rows is null) SeasonCaption.Text = caption;
        Notice.IsOpen = false;
        MessagePanel.Visibility = Visibility.Collapsed;
        if (_rows is null) LoadSurface.Reset();
        using var hint = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            if (_rows is null) _ = ShowHintAsync(hint.Token);
            await PendingSave;
            token.ThrowIfCancellationRequested();
            var groups = await _tracking.GetAnimeIdsGroupedByStatusAsync();
            token.ThrowIfCancellationRequested();
            var statuses = groups.SelectMany(g => g.Value.Select(id => (id, g.Key))).ToDictionary(pair => pair.id, pair => pair.Key);
            if (_rows is null)
            {
                var works = await _source.GetSeasonGuideAsync(target.Year, target.Season, token);
                token.ThrowIfCancellationRequested();
                string[] order = ["原创", "漫画改编", "小说改编", "游戏改编", "动画改编", "真人作品改编", "同人作品改编", "类型待补"];
                _rows = works.Select(w => new SeasonGuideRow(w)).OrderByDescending(w => w.WishCount)
                    .ThenBy(w => w.Anime.ID).ToList();
                var candidates = _rows.TakeWhile(row => row.HasWishes).Take(10).ToArray();
                if (candidates.Length > 0)
                {
                    _featured = candidates[Random.Shared.Next(candidates.Length)];
                    _featured.IsFeatured = true;
                }
                _sections = _rows.GroupBy(row => row.Category).OrderBy(g => Array.IndexOf(order, g.Key))
                    .Select(g => new SeasonGuideSection(g.Key, g.ToArray())).ToArray();
                BindEntries();
                _selected = _featured ?? _sections.FirstOrDefault()?.Works[0];
                if (_selected is not null) _selected.IsSelected = true;
                BindFeature();
            }
            foreach (var row in _rows) row.SetStatus(statuses.GetValueOrDefault(row.Anime.ID));
            WorkCount.Text = $"共 {_rows.Count} 部";
            if (_rows.Count == 0) ShowMessage("这一季还没有已收录的作品。", false);
            else
            {
                GuideBody.Visibility = Visibility.Visible;
                LoadSurface.Present(GuideBody);
                if (_offset > 0)
                {
                    Scroller.UpdateLayout();
                    Scroller.ChangeView(null, _offset, null, true);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is MetadataServiceException or HttpRequestException or IOException
            or JsonException or OperationCanceledException or SqliteException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested)
            {
                _logger.LogError(error, "新番导视读取失败。");
                ShowMessage("暂时无法读取新番导视，请稍后重试。", true);
            }
        }
        finally
        {
            hint.Cancel();
            if (_visit == visit)
            {
                LoadSurface.SetPlaceholder(false);
                _visit = null;
            }
            visit.Dispose();
        }
    }

    private async Task ShowHintAsync(CancellationToken token)
    {
        try { await Task.Delay(180, token); if (!token.IsCancellationRequested) LoadSurface.SetPlaceholder(true); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void ShowMessage(string text, bool retry)
    {
        MessageText.Text = text;
        GuideBody.Visibility = Visibility.Collapsed;
        Retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        MessagePanel.Visibility = Visibility.Visible;
        LoadSurface.Present(MessagePanel);
    }

    private void OnRetry(object sender, RoutedEventArgs args) => StartLoad();

    private void OnDetail(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: int id })
        {
            _offset = Scroller.VerticalOffset;
            _navigator.Navigate(typeof(AnimeDetailPage), id);
        }
    }

    private void OnFollow(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: SeasonGuideRow { CanFollow: true } row } && PendingLoad.IsCompleted)
        {
            var save = SaveAsync(row);
            PendingSave = PendingSave.IsCompleted ? save : Task.WhenAll(PendingSave, save);
        }
    }

    private async Task SaveAsync(SeasonGuideRow row)
    {
        row.SetBusy(true);
        try
        {
            var result = await _tracking.ToggleFollowingAsync(row.Anime.ID, CancellationToken.None);
            row.SetStatus(result.Status);
        }
        catch (Exception error) when (error is SqliteException or InvalidOperationException or IOException)
        {
            _logger.LogError(error, "新番导视关注保存失败，作品 {AnimeId}。", row.Anime.ID);
            if (IsLoaded) { Notice.Message = "关注状态未能保存，请重试。"; Notice.IsOpen = true; }
        }
        finally { row.SetBusy(false); }
    }

    private void OnCoverLoaded(object sender, RoutedEventArgs args) => ConfigureCover((Image)sender);
    private void OnCoverChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender.IsLoaded) ConfigureCover((Image)sender);
    }
    private static void ConfigureCover(Image image)
    {
        if (image.DataContext is SeasonGuideRow row)
            ManagedImageLoader.ConfigureCover(image, row.Anime.ID, row.Anime.CoverURL, image.Tag is "feature" ? 480 : 240);
        else ManagedImageLoader.Cancel(image);
    }
    private void OnCoverUnloaded(object sender, RoutedEventArgs args) => ManagedImageLoader.Cancel((Image)sender);
}
