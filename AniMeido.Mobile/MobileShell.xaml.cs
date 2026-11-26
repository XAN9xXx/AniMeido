using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using AniMeido.Plugin.Base.Exceptions;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI.Core;
using Windows.System;

namespace AniMeido.Mobile;

public sealed partial class MobileShell : UserControl
{
    private MobileLibrary? _library;
    private MetadataDataSource? _catalog;
    private readonly HttpClient _http = new();
    private CancellationTokenSource? _listLoad, _detailLoad;
    private string _page = "今天", _keyword = "";
    private readonly List<Anime> _hits = [];
    private int _next, _total;
    private Dictionary<int, AnimeTrackingStatus> _marks = [];
    private Anime? _work;
    private bool _expanded, _markOpen, _dirty;

    public MobileShell()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => { if (_work != null) SetSheet(_expanded); };
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        SystemNavigationManager.GetForCurrentView().BackRequested += (_, e) =>
        {
            if (_work == null || _markOpen) return;
            e.Handled = true;
            CloseDetail();
        };
        await StartAsync();
    }

    private async Task StartAsync()
    {
        Results.Children.Clear();
        Results.Children.Add(Label("正在打开番剧库…"));
        try
        {
            var root = Android.App.Application.Context.FilesDir!.AbsolutePath;
            _library = await Task.Run(() => MobileLibrary.OpenAsync(new MobilePaths(root)));
            _catalog = MetadataDataSource.Create(_http, _library.Cache, NullLogger<MetadataDataSource>.Instance);
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            Android.Util.Log.Warn("AniMeido", ex.GetType().Name);
            Message("无法打开本机番剧库", "重试", StartAsync);
            return;
        }
        await RenderAsync();
    }

    private async void TabClick(object sender, RoutedEventArgs e) => await GoAsync((string)((Button)sender).Tag);
    private async Task GoAsync(string page)
    {
        if (_library == null || _catalog == null) return;
        _page = page;
        ListScroll.ChangeView(null, 0, null, true);
        await RenderAsync();
    }

    private async void SearchClick(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void QueryKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { e.Handled = true; await SearchAsync(); }
    }

    private async Task SearchAsync()
    {
        _keyword = Query.Text.Trim();
        _next = _total = 0;
        _hits.Clear();
        ListScroll.ChangeView(null, 0, null, true);
        await RenderAsync();
    }

    private async Task RenderAsync(bool more = false)
    {
        _listLoad?.Cancel();
        var load = _listLoad = new();
        var ct = load.Token;
        try
        {
            Heading.Text = _page;
            var today = DateOnly.FromDateTime(DateTime.Now);
            DateLine.Visibility = _page == "今天" ? Visibility.Visible : Visibility.Collapsed;
            DateLine.Text = today.ToString("M 月 d 日　dddd", System.Globalization.CultureInfo.GetCultureInfo("zh-CN"));
            SearchBar.Visibility = _page == "搜索" ? Visibility.Visible : Visibility.Collapsed;
            foreach (var tab in new[] { TodayTab, ShelfTab, SearchTab })
                tab.Opacity = (string)tab.Tag == _page ? 1 : .65;
            Results.Children.Clear();
            Results.Children.Add(Label("读取中…"));
            if (_page == "我的番剧")
            {
                var shelf = await _library!.ReadAsync(ct);
                ct.ThrowIfCancellationRequested();
                _marks = shelf.ToDictionary(x => x.Work.ID, x => x.Status);
                Results.Children.Clear();
                if (shelf.Count == 0) Message("还没有标记的作品", "去搜番", () => GoAsync("搜索"));
                else Cards(shelf.Select(x => x.Work));
                return;
            }
            var statuses = await _library!.Tracking.GetAllTrackingAsync();
            ct.ThrowIfCancellationRequested();
            _marks = statuses.ToDictionary(x => x.AnimeId, x => x.Status);
            if (_page == "搜索")
            {
                if (_keyword.Length == 0) { Message("输入作品名称来搜索。"); return; }
                if (more || _next == 0)
                {
                    var batch = await _catalog!.SearchByKeywordAsync(_keyword, _next, ct);
                    ct.ThrowIfCancellationRequested();
                    _hits.AddRange(batch.Results);
                    _next = batch.NextOffset;
                    _total = batch.Total;
                }
                Results.Children.Clear();
                if (_hits.Count == 0) Results.Children.Add(Label("没有找到作品。"));
                else Cards(_hits.DistinctBy(x => x.ID));
                if (_next < _total) Results.Children.Add(ActionButton("加载更多", () => RenderAsync(true)));
            }
            else
            {
                var tracking = statuses.Where(x => x.Status == AnimeTrackingStatus.Watching).Select(x => x.AnimeId).ToHashSet();
                if (tracking.Count == 0) { Message("还没有追番", "去搜番", () => GoAsync("搜索")); return; }
                var season = await _catalog!.GetCurrentBroadcastScheduleAsync(ct);
                ct.ThrowIfCancellationRequested();
                var days = MobileLibrary.Schedule(season, tracking, today);
                Results.Children.Clear();
                Results.Children.Add(Label("今日放送", 19));
                var now = days.Where(x => x.Date == today).ToArray();
                if (now.Length == 0)
                {
                    Results.Children.Add(Label("今天没有放送安排"));
                    Results.Children.Add(ActionButton("看我的番剧", () => GoAsync("我的番剧")));
                }
                foreach (var item in now) ScheduleRow(item.Work);
                var next = days.Where(x => x.Date > today).GroupBy(x => x.Date).FirstOrDefault();
                if (next != null)
                {
                    Results.Children.Add(Label($"下次放送　{next.Key:M 月 d 日}", 19));
                    foreach (var item in next) ScheduleRow(item.Work);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (CanRetry(ex) && !ct.IsCancellationRequested)
        {
            Android.Util.Log.Warn("AniMeido", ex.GetType().Name);
            Message("没能读取，请稍后重试。", "重试", () => RenderAsync(more));
        }
        catch (Exception ex) when (CanRetry(ex) && ct.IsCancellationRequested) { }
        finally { if (_listLoad == load) _listLoad = null; load.Dispose(); }
    }

    private static bool CanRetry(Exception ex) => ex is IOException or SqliteException or UnauthorizedAccessException
        or InvalidOperationException or HttpRequestException or MetadataServiceException or JsonException or OperationCanceledException;

    private static TextBlock Label(string text, double size = 15) =>
        new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
    private static Button ActionButton(string text, Func<Task> action)
    {
        var button = new Button { Content = text, MinHeight = 44 };
        button.Click += async (_, _) => await action();
        return button;
    }
    private void Message(string text, string? action = null, Func<Task>? go = null)
    {
        Results.Children.Clear();
        Results.Children.Add(Label(text, 18));
        if (go != null) Results.Children.Add(ActionButton(action!, go));
    }
    private static Image Cover(Anime w) => new()
    {
        Source = ImageSource(w), Stretch = Stretch.UniformToFill
    };
    private static BitmapImage? ImageSource(Anime w) =>
        Uri.TryCreate(w.CoverURL, UriKind.Absolute, out var uri) ? new BitmapImage(uri) : null;

    private void ScheduleRow(Anime w)
    {
        var row = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() } };
        var image = Cover(w); image.Width = 54; image.Height = 78; row.Children.Add(image);
        var title = Label(w.Title, 18); title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 1); row.Children.Add(title);
        Results.Children.Add(WorkButton(w, row, image));
    }

    private Button WorkButton(Anime w, UIElement content, FrameworkElement art)
    {
        var b = ActionButton(w.Title, () => OpenDetailAsync(w, art)); b.Content = content;
        b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Padding = new Thickness(0); b.BorderThickness = new Thickness(0);
        AutomationProperties.SetName(b, w.Title);
        return b;
    }

    private void Cards(IEnumerable<Anime> works)
    {
        foreach (var pair in works.Chunk(2))
        {
            var row = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new(), new() } };
            for (int i = 0; i < pair.Length; i++)
            {
                var w = pair[i];
                var tile = new StackPanel { Spacing = 5 };
                var art = Cover(w); art.Height = 205;
                art.SizeChanged += (_, e) =>
                {
                    var h = Math.Round(e.NewSize.Width * 1.5);
                    if (h > 0 && h != art.Height) art.Height = h;
                };
                tile.Children.Add(art); tile.Children.Add(Label(w.Title, 17));
                var block = new StackPanel { Spacing = 6 };
                block.Children.Add(WorkButton(w, tile, art));
                block.Children.Add(ActionButton(MarkName(w.ID), () => PickAsync(w)));
                Grid.SetColumn(block, i); row.Children.Add(block);
            }
            Results.Children.Add(row);
        }
    }
}
