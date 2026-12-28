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
    private readonly PosterItems _hits = new();
    private readonly PosterItems _shelf = new();
    private int _next, _total;
    private Dictionary<int, AnimeTrackingStatus> _marks = [];
    private Anime? _work;
    private DateOnly? _todayShown;
    private bool _expanded, _markOpen, _dirty;

    public MobileShell()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => { if (_work != null) { SetSheet(_expanded); FitPreview(); } };
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        InstallAndroidControls();
        CopyScroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(BodyPressed), true);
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
        SetBusy(PageBusy, true);
        try
        {
            var root = Android.App.Application.Context.FilesDir!.AbsolutePath;
            _library = await Task.Run(() => MobileLibrary.OpenAsync(new MobilePaths(root)));
            _catalog = MetadataDataSource.Create(_http, _library.Cache, NullLogger<MetadataDataSource>.Instance);
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            Android.Util.Log.Warn("AniMeido", ex.GetType().Name);
            SetBusy(PageBusy, false);
            Message("无法打开本机番剧库", "重试", StartAsync);
            return;
        }
        await RenderAsync();
        try { await PlanAlarms.RestoreAsync(Android.App.Application.Context, _library!); }
        catch (Exception ex) when (CanRetry(ex) || ex is Java.Lang.SecurityException)
        { Android.Util.Log.Warn("AniMeido", $"PlanAlarm: {ex.GetType().Name}"); }
    }

    internal async void OnForeground()
    {
        var shown = _page switch { "今天" => _todayShown, "放送日历" => _calendarStart, _ => null };
        if (shown is not {} day || day == DateOnly.FromDateTime(DateTime.Now)) return;
        if (_work != null) _dirty = true; // 先保留用户正在看的详情，返回再更新首页。
        else await RenderAsync();
    }

    private async Task GoAsync(string page)
    {
        if (_library == null || _catalog == null || _work != null) return;
        if (_page == page) return;
        int version = ++_tabVersion;
        _page = page;
        _listLoad?.Cancel();
        _tabExiting = true;
        await FadeContentAsync(_contentAlpha, 0, 110);
        if (version != _tabVersion) return;
        _tabExiting = false;
        _grid.ScrollToPositionWithOffset(0, 0);
        ListScroll.ChangeView(null, 0, null, true);
        await RenderAsync();
    }

    private async Task SearchAsync(string query)
    {
        _grid.ScrollToPositionWithOffset(0, 0);
        _keyword = query.Trim();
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
        bool retryMore = false, shelfVisible = false;
        try
        {
            ShelfTools.Visibility = DeviceSyncButton.Visibility = _page == "我的番剧" ? Visibility.Visible : Visibility.Collapsed;
            Heading.Text = _page;
            PageTopBar.Visibility = _page == "搜索" ? Visibility.Collapsed : Visibility.Visible;
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (_page == "今天") _todayShown = today;
            EmptySearch.Visibility = Visibility.Collapsed;
            SearchBar.Visibility = _page == "搜索" ? Visibility.Visible : Visibility.Collapsed;
            SetNavigationSelection();
            if (!more)
            {
                TodayPlans.Visibility = Visibility.Collapsed;
                CalendarTools.Visibility = ShelfSearchBar.Visibility = ShelfFilters.Visibility = Visibility.Collapsed;
                ShowCatalog(false);
                Results.Children.Clear();
                SetBusy(PageBusy, true);
            }
            else _posters.SetFooter(true);
            if (_page == "我的番剧")
            {
                List<int> missing = [];
                var shelf = await _library!.ReadAsync(ct, missing);
                ct.ThrowIfCancellationRequested();
                _marks = shelf.ToDictionary(x => x.Work.ID, x => x.Status);
                Results.Children.Clear();
                _shelf.Clear();
                _shelf.Append(shelf.Select(x => x.Work));
                DrawShelf();
                SetBusy(PageBusy, false);
                EnterBody();
                shelfVisible = true;
                if (missing.Count != 0)
                {
                    var works = await _library.LoadMissingAsync(missing, _catalog!, ct);
                    ct.ThrowIfCancellationRequested();
                    var byId = works.ToDictionary(w => w.ID);
                    for (int i = 0; i < _shelf.Count; i++)
                        if (byId.TryGetValue(_shelf[i].ID, out var work)) _shelf[i] = work;
                    if (string.IsNullOrWhiteSpace(_shelfQuery)) _posters.UpdateShelfRows(byId);
                    else if (byId.Count != 0) ApplyShelfFilter();
                }
                return;
            }
            var statuses = await _library!.Tracking.GetAllTrackingAsync();
            ct.ThrowIfCancellationRequested();
            _marks = statuses.ToDictionary(x => x.AnimeId, x => x.Status);
            if (_page == "放送日历")
            {
                var season = await _catalog!.GetCurrentBroadcastScheduleAsync(ct);
                ct.ThrowIfCancellationRequested();
                ShowCalendar(today, season);
                return;
            }
            if (_page == "搜索")
            {
                if (_keyword.Length == 0) { Message("输入作品名称来搜索。"); return; }
                if (more || _next == 0)
                {
                    var batch = await _catalog!.SearchByKeywordAsync(_keyword, _next, ct);
                    ct.ThrowIfCancellationRequested();
                    _hits.Append(batch.Results);
                    _next = batch.NextOffset;
                    _total = batch.Total;
                }
                Results.Children.Clear();
                // 保留未过滤的服务端分页，整页都被屏蔽时仍可加载下一页。
                var visible = PosterItems.ForDiscovery(_hits, _marks);
                if (visible.Count == 0 && _next >= _total) Message("没有找到作品。");
                else BindPosters(visible, _next < _total, more);
            }
            else
            {
                await ShowTodayPlansAsync(ct);
                ct.ThrowIfCancellationRequested();
                var tracking = statuses.Where(x => x.Status == AnimeTrackingStatus.Watching).Select(x => x.AnimeId).ToHashSet();
                if (tracking.Count == 0)
                {
                    Results.Children.Clear();
                    DateSection(today, "还没有追番");
                    EmptySearch.Visibility = Visibility.Visible;
                    return;
                }
                var season = await _catalog!.GetCurrentBroadcastScheduleAsync(ct);
                ct.ThrowIfCancellationRequested();
                var days = MobileLibrary.Schedule(season, tracking, today);
                Results.Children.Clear();
                var now = days.Where(x => x.Date == today).Select(x => x.Work).ToArray();
                if (now.Length > 0) BroadcastStrip(today, "今日放送", now);
                else
                {
                    DateSection(today, "今天没有放送");
                }
                var next = days.Where(x => x.Date > today).GroupBy(x => x.Date).FirstOrDefault();
                if (next != null) BroadcastStrip(next.Key, "下次放送", next.Select(x => x.Work).ToArray());
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (CanRetry(ex) && !ct.IsCancellationRequested)
        {
            Android.Util.Log.Warn("AniMeido", ex.GetType().Name);
            if (more) retryMore = true;
            else if (!shelfVisible) Message("没能读取，请稍后重试。", "重试", () => RenderAsync());
        }
        catch (Exception ex) when (CanRetry(ex) && ct.IsCancellationRequested) { }
        finally
        {
            if (_listLoad == load)
            {
                _listLoad = null;
                SetBusy(PageBusy, false);
                if (more) _posters.SetFooter(false, retryMore);
                if (!more && !shelfVisible && !ct.IsCancellationRequested) EnterBody();
            }
            load.Dispose();
        }
    }

    private async void OpenDeviceSync(object sender, RoutedEventArgs e)
    {
        if (_library == null || _markOpen || XamlRoot is not {} xamlRoot) return;
        _markOpen = true;
        try
        {
            var root = Path.Combine(Activity.NoBackupFilesDir!.AbsolutePath, "device-sync");
#if ANIMEIDO_SYNC_LOOPBACK
            var destination = AniMeido.Shared.SyncDestination.Usb;
#else
            var destination = AniMeido.Shared.SyncDestination.Cloud;
#endif
            using var dialog = new AniMeido.Shared.PersonalSyncDialog(xamlRoot, _library.Database, _catalog, root, "Android",
                destination, AndroidSyncKey.Protect, AndroidSyncKey.Unprotect);
            await dialog.ShowAsync();
            if (dialog.Applied) await RenderAsync();
        }
        finally { _markOpen = false; }
    }
    private async void EmptySearchClick(object sender, RoutedEventArgs e) => await GoAsync("搜索");

    private static bool CanRetry(Exception ex) => ex is IOException or SqliteException or UnauthorizedAccessException
        or InvalidOperationException or HttpRequestException or MetadataServiceException or JsonException or OperationCanceledException;

    private static TextBlock Label(string text, double size = 15) =>
        new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
    private static Button ActionButton(string text, Func<Task> action)
    {
        var button = new Button { Content = text, MinHeight = 48, CornerRadius = new CornerRadius(24) };
        button.Click += async (_, _) => await action();
        return button;
    }
    private void Message(string text, string? action = null, Func<Task>? go = null)
    {
        Results.Children.Clear();
        ShowCatalog(false);
        Results.Children.Add(Label(text, 18));
        if (go != null) Results.Children.Add(ActionButton(action!, go));
    }
    private static Image Cover(Anime w) => new()
    {
        Source = ImageSource(w), Stretch = Stretch.UniformToFill
    };
    private static BitmapImage? ImageSource(Anime w) =>
        Uri.TryCreate(w.CoverURL, UriKind.Absolute, out var uri) ? new BitmapImage(uri) : null;

    private Button WorkButton(Anime w, UIElement content, FrameworkElement art)
    {
        var b = ActionButton(w.Title, () => OpenDetailAsync(w, art)); b.Content = content;
        b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); b.VerticalAlignment = VerticalAlignment.Top; b.Padding = new Thickness(0); b.BorderThickness = new Thickness(0);
        AutomationProperties.SetName(b, w.Title);
        return b;
    }

    private void BindPosters(PosterItems items, bool more, bool append = false)
    {
        _posters.Display(items, more, append);
        ShowCatalog(true);
    }

    private void ShowCatalog(bool show)
    {
        ListScroll.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        PosterHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
}
