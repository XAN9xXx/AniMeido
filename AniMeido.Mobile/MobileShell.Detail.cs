using AniMeido.Contracts.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private static readonly (AnimeTrackingStatus Value, string Name)[] Choices =
    [
        (AnimeTrackingStatus.Following, "关注"), (AnimeTrackingStatus.Watching, "追番"),
        (AnimeTrackingStatus.PlanToWatch, "补番"), (AnimeTrackingStatus.Completed, "完结"),
        (AnimeTrackingStatus.Dropped, "弃坑"), (AnimeTrackingStatus.NotInterested, "不感兴趣"),
        (AnimeTrackingStatus.Blocked, "屏蔽"), (AnimeTrackingStatus.None, "取消标记")
    ];

    private string MarkName(int id) => _marks.TryGetValue(id, out var mark)
        ? Choices.First(x => x.Value == mark).Name : "＋ 标记";

    private FrameworkElement? _origin;
    private Storyboard? _coverMotion;
    private bool _closing;

    private Android.Views.View? _nativeArt;
    private (double X, double Y, double Width, double Height) _openingCard;
    private bool _openingThumb, _detailEntering;
    private Storyboard? _resolutionFade;
    private bool _fullReady;
    private TranslateTransform _panel = new();

    private async Task OpenNativeDetailAsync(Anime work, Android.Views.View image, byte[]? bytes)
    {
        if (_work != null || _openingThumb || _tabExiting) return;
        _openingThumb = true;
        var page = _page;
        var query = _keyword;
        Microsoft.UI.Xaml.Media.Imaging.BitmapImage? preview = null;
        try
        {
            if (bytes != null)
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = Math.Max(image.Width, 1) };
                await source.SetSourceAsync(stream.AsRandomAccessStream());
                preview = source;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        { Android.Util.Log.Debug("AniMeido", "封面预览不可用"); }
        finally { _openingThumb = false; }
        if (_work != null || page != _page || query != _keyword || !_posters.IsShowing(work.ID, image)) return;
        _nativeArt = image;
        await OpenDetailAsync(work, null, preview);
    }

    private Rect? OriginBounds()
    {
        if (_origin is { IsLoaded: true } origin)
            return new Rect(origin.TransformToVisual(Home).TransformPoint(new Point()), new Size(origin.ActualWidth, origin.ActualHeight));
        if (_nativeArt is not { IsAttachedToWindow: true } image || _work == null || !_posters.IsShowing(_work.ID, image)) return null;
        int[] art = new int[2], list = new int[2];
        image.GetLocationOnScreen(art); _posterView.GetLocationOnScreen(list);
        var host = PosterHost.TransformToVisual(Home).TransformPoint(new Point());
        var scale = XamlRoot?.RasterizationScale ?? Activity.Resources!.DisplayMetrics!.Density;
        return new Rect(host.X + (art[0] - list[0]) / scale, host.Y + (art[1] - list[1]) / scale, image.Width / scale, image.Height / scale);
    }

    private async Task OpenDetailAsync(Anime w, FrameworkElement? origin, Microsoft.UI.Xaml.Media.ImageSource? preview = null)
    {
        if (_work != null || _tabExiting) return;
        _origin = origin;
        _work = w;
        if (Activity is MainActivity host) host.DetailSheet = this;
        var entry = OriginBounds();
        _openingCard = entry is { Width: > 0, Height: > 0 } r ? (r.X, r.Y, r.Width, r.Height)
            : (Home.ActualWidth * .3, Home.ActualHeight * .3, Math.Max(1, Home.ActualWidth * .4), Math.Max(1, Home.ActualHeight * .4));
        Home.IsHitTestVisible = false;
        MovingCover.Source = preview ?? (origin as Image)?.Source ?? ImageSource(w);
        ResetResolution();
        Sheet.RenderTransform = _panel = new();
        Detail.Visibility = Visibility.Visible;
        _expanded = false;
        SetSheet(false);
        CopyScroll.ChangeView(null, 0, null, true);
        _detailEntering = true;
        ShowWork(w, requestArtwork: MovingCover.Source == null);
        MoveCover(false, () =>
        {
            _detailEntering = false;
            RevealResolution();
            if (_detailLoad != null) SetBusy(DetailBusy, true);
            DetailBack.Focus(FocusState.Programmatic);
        });
        HideNativeBars(true);
        DetailRating.Content = "我的评分";
        await Task.WhenAll(LoadDetailAsync(w), ReadRatingAsync(w));
    }

    private void MoveCover(bool returning, Action finished)
    {
        double w = Home.ActualWidth, h = Home.ActualHeight;
        var live = returning ? OriginBounds() : null;
        var rect = PosterLayout.ReturnTarget(live is {} r ? (r.X, r.Y, r.Width, r.Height) : null, _openingCard);
        if (!returning)
        {
            HeroFrame.Width = rect.Width; HeroFrame.Height = rect.Height;
            HeroTransform.ScaleX = HeroTransform.ScaleY = 1;
            HeroTransform.TranslateX = rect.X; HeroTransform.TranslateY = rect.Y;
            _panel.Y = SheetHeight(false) * .55;
            Sheet.Opacity = DetailBack.Opacity = DetailBackplate.Opacity = 0;
        }
        CoverWindow.Clip = new RectangleGeometry { Rect = new Rect(0, 0, w, h) };
        var (scale, x, y) = PosterLayout.FitDetail(HeroFrame.Width, HeroFrame.Height, w, Math.Max(1, h - SheetHeight(false)));
        var board = new Storyboard();
        int time = returning ? 320 : 310;
        Add(HeroTransform, "ScaleX", HeroTransform.ScaleX, returning ? rect.Width / HeroFrame.Width : scale);
        Add(HeroTransform, "ScaleY", HeroTransform.ScaleY, returning ? rect.Width / HeroFrame.Width : scale);
        Add(HeroTransform, "TranslateX", HeroTransform.TranslateX, returning ? rect.X : x);
        Add(HeroTransform, "TranslateY", HeroTransform.TranslateY, returning ? rect.Y : y);
        Add(_panel, "Y", _panel.Y, returning ? SheetHeight(_expanded) * .55 : 0);
        Add(Sheet, "Opacity", Sheet.Opacity, returning ? 0 : 1);
        Add(DetailBack, "Opacity", DetailBack.Opacity, returning ? 0 : 1);
        Add(DetailBackplate, "Opacity", DetailBackplate.Opacity, returning ? 0 : 1);
        if (returning)
        {
            foreach (var host in new[] { PosterHost, NavigationBar, SearchBar, ShelfSearchBar })
            {
                var reveal = new DoubleAnimation { From = 0, To = 1, BeginTime = TimeSpan.FromMilliseconds(150),
                    Duration = TimeSpan.FromMilliseconds(time - 150) };
                Storyboard.SetTarget(reveal, host); Storyboard.SetTargetProperty(reveal, "Opacity"); board.Children.Add(reveal);
            }
        }
        var previous = _coverMotion;
        _coverMotion = board;
        previous?.Stop();
        void Complete()
        {
            if (_coverMotion != board) return;
            _coverMotion = null;
            if (!returning)
            {
                HeroTransform.ScaleX = HeroTransform.ScaleY = scale; HeroTransform.TranslateX = x; HeroTransform.TranslateY = y;
                _panel.Y = 0;
                Sheet.Opacity = DetailBack.Opacity = DetailBackplate.Opacity = 1;
            }
            // 先写回静止位置，再释放动画，避免露出卡片起点的一帧。
            if (!returning) { board.Stop(); FitPreview(); }
            finished();
            if (returning) board.Stop();
        }
        if (!MotionEnabled || w < 1 || h < 1) { Complete(); return; }
        board.Completed += (_, _) => Complete();
        board.Begin();
        void Add(DependencyObject target, string prop, double from, double to)
        {
            var a = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(time),
                EasingFunction = new CubicEase { EasingMode = returning ? EasingMode.EaseInOut : EasingMode.EaseOut } };
            Storyboard.SetTarget(a, target); Storyboard.SetTargetProperty(a, prop); board.Children.Add(a);
        }
    }

    private void FitPreview()
    {
        double w = Home.ActualWidth, h = Home.ActualHeight;
        if (_coverMotion != null || _work == null || w <= 0 || h <= 0 || !(HeroFrame.Width > 0 && HeroFrame.Height > 0)) return;
        CoverWindow.Clip = new RectangleGeometry { Rect = new Rect(0, 0, w, h) };
        var (scale, x, y) = PosterLayout.FitDetail(HeroFrame.Width, HeroFrame.Height, w, Math.Max(1, h - SheetHeight(false)));
        HeroTransform.ScaleX = HeroTransform.ScaleY = scale; HeroTransform.TranslateX = x; HeroTransform.TranslateY = y;
    }

    private async Task LoadDetailAsync(Anime work)
    {
        _detailLoad?.Cancel();
        var load = _detailLoad = new();
        var ct = load.Token;
        if (!_detailEntering) SetBusy(DetailBusy, true);
        RetryDetail.Visibility = Visibility.Collapsed;
        try
        {
            var detail = await _catalog!.GetAnimeDetailAsync(work.ID, ct);
            if (ct.IsCancellationRequested) return;
            if (detail != null) ShowWork(_work = detail with { ID = work.ID });
            else Blurb.Text = "这部作品暂时没有详情。";
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            if (ct.IsCancellationRequested) return;
            Android.Util.Log.Warn("AniMeido", ex.GetType().Name);
            if (string.IsNullOrEmpty(work.Description)) Blurb.Text = "暂时没能读取详情。";
            RetryDetail.Visibility = Visibility.Visible;
        }
        finally { if (_detailLoad == load) { _detailLoad = null; SetBusy(DetailBusy, false); } load.Dispose(); }
    }

    private void ShowWork(Anime w, bool requestArtwork = true)
    {
        TitleText.Text = w.Title;
        if (requestArtwork && Uri.TryCreate(w.CoverURL, UriKind.Absolute, out var uri)
            && (Artwork.Source as Microsoft.UI.Xaml.Media.Imaging.BitmapImage)?.UriSource != uri)
        {
            ResetResolution();
            var source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            source.ImageOpened += (_, _) =>
            {
                if (!ReferenceEquals(Artwork.Source, source) || _work?.ID != w.ID) return;
                _fullReady = true;
                RevealResolution();
            };
            Artwork.Source = source;
            source.UriSource = uri;
        }
        DetailMark.Content = MarkName(w.ID);
        ShowPlanButton(w.ID);
        Byline.Text = string.Join("　", new[] { w.AirDate?.ToString("yyyy-MM-dd"), w.Studio }.Where(x => !string.IsNullOrWhiteSpace(x)));
        Blurb.Text = string.IsNullOrWhiteSpace(w.Description) ? "暂无简介" : w.Description;
    }

    private void ResetResolution()
    {
        _resolutionFade?.Stop();
        _resolutionFade = null; _fullReady = false;
        Artwork.Opacity = 0;
    }

    private void RevealResolution()
    {
        if (!_fullReady || _detailEntering || _closing || Artwork.Opacity >= 1 || _resolutionFade != null) return;
        Artwork.Opacity = 1;
        if (!MotionEnabled) return;
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(140) };
        Storyboard.SetTarget(fade, Artwork); Storyboard.SetTargetProperty(fade, "Opacity");
        var board = _resolutionFade = new Storyboard(); board.Children.Add(fade);
        board.Completed += (_, _) => { if (_resolutionFade == board) { _resolutionFade = null; board.Stop(); } };
        board.Begin();
    }

    private async void RetryClick(object sender, RoutedEventArgs e) { if (_work is { } w) await LoadDetailAsync(w); }
    private void BackClick(object sender, RoutedEventArgs e) => CloseDetail();
    private void CloseDetail()
    {
        if (_closing || _work == null) return;
        _closing = true;
        ResetSheetTouch();
        if (Activity is MainActivity host) host.DetailSheet = null;
        Detail.IsHitTestVisible = false;
        _detailLoad?.Cancel();
        SetBusy(DetailBusy, false);
        _detailEntering = false;
        MoveCover(true, FinishClose);
    }
    private async void FinishClose()
    {
        _closing = false;
        var restore = _origin;
        var native = _nativeArt;
        _origin = null; _nativeArt = null;
        _work = null;
        Detail.Visibility = Visibility.Collapsed;
        Detail.IsHitTestVisible = true;
        Home.IsHitTestVisible = true;
        HideNativeBars(false);
        ResetResolution();
        Artwork.Source = MovingCover.Source = null;
        if (native?.Parent is Android.Views.View target) target.RequestFocus();
        else if (restore != null)
        {
            DependencyObject? ancestor = restore;
            while (ancestor != null && ancestor is not Button) ancestor = VisualTreeHelper.GetParent(ancestor);
            (ancestor as Button)?.Focus(FocusState.Programmatic);
        }
        if (_dirty)
        {
            _dirty = false;
            var index = _grid.FindFirstVisibleItemPosition();
            var offset = _grid.FindViewByPosition(index)?.Top - _posterView.PaddingTop ?? 0;
            var listOffset = ListScroll.VerticalOffset;
            await RenderAsync();
            if (PosterHost.Visibility == Visibility.Visible && index >= 0)
                _grid.ScrollToPositionWithOffset(index, offset);
            else ListScroll.ChangeView(null, listOffset, null, true);
        }
    }

    private double SheetHeight(bool expanded) => Math.Max(1, Home.ActualHeight * (expanded ? .82 : .34));
    private Storyboard? _sheetMotion;
    private void SetSheet(bool expand, bool animate = false)
    {
        var before = Sheet.ActualHeight;
        _sheetMotion?.Stop(); _sheetMotion = null;
        _expanded = expand;
        Sheet.Height = SheetHeight(expand);
        if (!animate || !MotionEnabled || before <= 0 || Math.Abs(before - Sheet.Height) < 1) return;
        var move = new DoubleAnimation { From = before, To = Sheet.Height,
            Duration = new Duration(TimeSpan.FromMilliseconds(210)), EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(move, Sheet); Storyboard.SetTargetProperty(move, "Height");
        _sheetMotion = new Storyboard(); _sheetMotion.Children.Add(move); _sheetMotion.Begin();
    }
    private void GripClick(object sender, RoutedEventArgs e) => SetSheet(!_expanded, true);
    private void GripDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        var before = Sheet.ActualHeight;
        _sheetMotion?.Stop(); _sheetMotion = null;
        Sheet.Height = Math.Clamp(before - e.Delta.Translation.Y, SheetHeight(false), SheetHeight(true));
        e.Handled = true;
    }
    private void GripEnd(object sender, ManipulationCompletedRoutedEventArgs e)
    {
        var dy = e.Cumulative.Translation.Y;
        if (Math.Abs(dy) >= 3) SetSheet(dy < 0, true);
    }

    private async Task ReadRatingAsync(Anime work)
    {
        DetailRating.IsEnabled = false;
        try
        {
            var archive = await _library!.Archive.GetArchiveAsync(work.ID);
            if (_work?.ID == work.ID) DetailRating.Content = RatingName(archive?.PersonalRating);
        }
        catch (Exception ex) when (CanRetry(ex)) { Android.Util.Log.Warn("AniMeido", ex.GetType().Name); }
        finally { if (_work?.ID == work.ID) DetailRating.IsEnabled = true; }
    }

    private static string RatingName(double? rating) => rating is {} value ? $"我的评分  {value:0.#}" : "我的评分";

    private async void OpenPreferenceHabits(object sender, RoutedEventArgs e)
        => await EditPreferencesAsync(null);

    private async void OpenWorkPreference(object sender, RoutedEventArgs e)
    {
        if (_work is { } work) await EditPreferencesAsync(work);
    }

    private async Task EditPreferencesAsync(Anime? work)
    {
        if (_markOpen || _closing || _library is null || XamlRoot is not { } root) return;
        _markOpen = true;
        var preferences = _library.Archive.Preferences;
        bool IsCurrent() => IsLoaded && !_closing && XamlRoot == root && _work?.ID == work?.ID
            && (work is not null || _page == "我的番剧");
        try
        {
            if (work is null)
            {
                var habits = await preferences.GetHabitsAsync();
                if (!IsCurrent()) return;
                var dialog = new AniMeido.Shared.PreferenceHabitsDialog(root, habits);
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && IsCurrent())
                    await preferences.SetHabitsAsync(dialog.Value);
            }
            else
            {
                var current = await preferences.GetWorkAsync(work.ID);
                if (!IsCurrent()) return;
                var dialog = new AniMeido.Shared.WorkPreferenceDialog(root, work.Title, current);
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && IsCurrent())
                    await preferences.SetWorkAsync(work.ID, dialog.Value);
            }
        }
        catch (Exception ex) when (CanRetry(ex) || ex is ArgumentException or InvalidDataException)
        {
            Android.Util.Log.Warn("AniMeido", ex.GetType().Name);
            if (IsCurrent()) await DataMessageAsync("偏好设置未完成", "没能读取或保存偏好，请重试。");
        }
        finally { _markOpen = false; }
    }

    private async void RatingClick(object sender, RoutedEventArgs e)
    {
        if (_work is not {} work || _markOpen) return;
        _markOpen = true;
        try
        {
            var archive = await _library!.Archive.GetArchiveAsync(work.ID);
            var current = archive?.PersonalRating;
            using var picker = new Android.Widget.NumberPicker(Activity) { MinValue = 1, MaxValue = 20,
                WrapSelectorWheel = false, Value = (int)((current ?? 5) * 2),
                DescendantFocusability = Android.Views.DescendantFocusability.BlockDescendants };
            picker.SetDisplayedValues(Enumerable.Range(1, 20).Select(i => $"{i / 2d:0.#}").ToArray());
            var result = new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var builder = new Android.App.AlertDialog.Builder(Activity);
            builder.SetTitle("我的评分");
            builder.SetView(picker);
            builder.SetPositiveButton("保存", (_, _) => result.TrySetResult(picker.Value / 2d));
            builder.SetNegativeButton("取消", (_, _) => result.TrySetResult(current));
            if (current.HasValue) builder.SetNeutralButton("清除评分", (_, _) => result.TrySetResult(null));
            using var dialog = builder.Create()!;
            dialog.DismissEvent += (_, _) => result.TrySetResult(current);
            dialog.Show();
            var selected = await result.Task;
            if (selected == current) return;
            await _library.Archive.SetPersonalRatingAsync(work.ID, work.Title, selected);
            if (_work?.ID == work.ID) DetailRating.Content = RatingName(selected);
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            await new ContentDialog { Title = "没能读取或保存评分，请重试。", CloseButtonText = "关闭", XamlRoot = XamlRoot }.ShowAsync();
        }
        finally { _markOpen = false; }
    }
    private async void MarkClick(object sender, RoutedEventArgs e) { if (_work is { } w) await PickAsync(w); }

    private async Task PickAsync(Anime work)
    {
        if (_markOpen) return;
        _markOpen = true;
        try
        {
            var current = _marks.GetValueOrDefault(work.ID);
            var selected = await PickNativeAsync(work.Title, current);
            if (selected is not { } mark || current == mark) return;
            // 书架可能正在离线显示编号；改标记不能把临时标题写回展示缓存。
            if (_page == "我的番剧" && current != AnimeTrackingStatus.None && mark != AnimeTrackingStatus.None)
                await _library!.Tracking.SetStatusAsync(work.ID, mark);
            else await _library!.MarkAsync(work, mark);
            if (mark == AnimeTrackingStatus.None) _marks.Remove(work.ID); else _marks[work.ID] = mark;
            bool refreshMarkOnly = _page == "搜索" && current != AnimeTrackingStatus.Blocked && mark != AnimeTrackingStatus.Blocked;
            if (_work != null)
            {
                DetailMark.Content = MarkName(work.ID);
                ShowPlanButton(work.ID);
                _dirty |= !refreshMarkOnly;
            }
            if (refreshMarkOnly) _posters.RefreshMark(work.ID);
            else if (_work == null) await RenderAsync();
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            Android.Util.Log.Warn("AniMeido", ex.GetType().Name);
            await new ContentDialog { Title = "没有保存标记，请重试。", CloseButtonText = "关闭", XamlRoot = XamlRoot }.ShowAsync();
        }
        finally { _markOpen = false; }
    }
}
