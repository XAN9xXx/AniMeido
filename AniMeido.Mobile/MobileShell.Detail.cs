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

    private async Task OpenDetailAsync(Anime w, FrameworkElement origin)
    {
        if (_work != null) return;
        _origin = origin;
        _work = w;
        Home.IsHitTestVisible = false;
        Detail.Visibility = Visibility.Visible;
        _expanded = false;
        SetSheet(false);
        CopyScroll.ChangeView(null, 0, null, true);
        ShowWork(w);
        MoveCover(false);
        await LoadDetailAsync(w);
    }

    private void MoveCover(bool returning, Action? finished = null)
    {
        _coverMotion?.Stop();
        var transform = new CompositeTransform();
        Detail.RenderTransform = transform;
        if (_origin is not { IsLoaded: true } origin || origin.ActualWidth < 1 || Home.ActualHeight < 1
            || Home.ActualWidth < 1 || !new UISettings().AnimationsEnabled)
        {
            finished?.Invoke();
            return;
        }
        var p = origin.TransformToVisual(Home).TransformPoint(new Point());
        var board = _coverMotion = new Storyboard();
        Add(nameof(CompositeTransform.TranslateX), p.X, 0);
        Add(nameof(CompositeTransform.TranslateY), p.Y, 0);
        Add(nameof(CompositeTransform.ScaleX), origin.ActualWidth / Home.ActualWidth, 1);
        Add(nameof(CompositeTransform.ScaleY), origin.ActualHeight / Home.ActualHeight, 1);
        board.Completed += (_, _) => { if (_coverMotion == board) finished?.Invoke(); };
        board.Begin();
        void Add(string property, double small, double full)
        {
            var a = new DoubleAnimation { From = returning ? full : small, To = returning ? small : full,
                Duration = TimeSpan.FromMilliseconds(returning ? 210 : 280),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(a, transform); Storyboard.SetTargetProperty(a, property); board.Children.Add(a);
        }
    }

    private async Task LoadDetailAsync(Anime work)
    {
        _detailLoad?.Cancel();
        var load = _detailLoad = new();
        var ct = load.Token;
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
        finally { if (_detailLoad == load) _detailLoad = null; load.Dispose(); }
    }

    private void ShowWork(Anime w)
    {
        TitleText.Text = w.Title;
        Artwork.Source = ImageSource(w);
        DetailMark.Content = MarkName(w.ID);
        Byline.Text = string.Join("　", new[] { w.AirDate?.ToString("yyyy-MM-dd"), w.Studio }.Where(x => !string.IsNullOrWhiteSpace(x)));
        Blurb.Text = string.IsNullOrWhiteSpace(w.Description) ? "暂无简介" : w.Description;
    }

    private async void RetryClick(object sender, RoutedEventArgs e) { if (_work is { } w) await LoadDetailAsync(w); }
    private void BackClick(object sender, RoutedEventArgs e) => CloseDetail();
    private void CloseDetail()
    {
        if (_closing || _work == null) return;
        _closing = true;
        Detail.IsHitTestVisible = false;
        _detailLoad?.Cancel();
        MoveCover(true, FinishClose);
    }
    private async void FinishClose()
    {
        _closing = false;
        _origin = null;
        _work = null;
        Detail.Visibility = Visibility.Collapsed;
        Detail.IsHitTestVisible = true;
        Home.IsHitTestVisible = true;
        Artwork.Source = null;
        if (_dirty)
        {
            _dirty = false;
            var offset = ListScroll.VerticalOffset;
            await RenderAsync();
            ListScroll.ChangeView(null, offset, null, true);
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
        if (!animate || before <= 0 || Math.Abs(before - Sheet.Height) < 1) return;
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

    private async void MarkClick(object sender, RoutedEventArgs e) { if (_work is { } w) await PickAsync(w); }

    private async Task PickAsync(Anime work)
    {
        if (_markOpen) return;
        _markOpen = true;
        try
        {
            var grid = new Grid { ColumnDefinitions = { new(), new() }, RowSpacing = 6, ColumnSpacing = 6 };
            var dialog = new ContentDialog { Title = work.Title, Content = grid, CloseButtonText = "取消", XamlRoot = XamlRoot };
            AnimeTrackingStatus? selected = null;
            var current = _marks.GetValueOrDefault(work.ID);
            var index = 0;
            foreach (var (value, name) in Choices)
            {
                if (current == AnimeTrackingStatus.None && value == current) continue;
                var button = new Button { Content = value == current ? "✓ " + name : name,
                    MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
                if (index % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(button, index % 2); Grid.SetRow(button, index++ / 2); grid.Children.Add(button);
                button.Click += (_, _) => { selected = value; dialog.Hide(); };
            }
            await dialog.ShowAsync();
            if (selected is not { } mark || current == mark) return;
            await _library!.MarkAsync(work, mark);
            if (mark == AnimeTrackingStatus.None) _marks.Remove(work.ID); else _marks[work.ID] = mark;
            if (_work != null) { DetailMark.Content = MarkName(work.ID); _dirty = true; }
            else await RenderAsync();
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            Android.Util.Log.Warn("AniMeido", ex.GetType().Name);
            await new ContentDialog { Title = "没有保存标记，请重试。", CloseButtonText = "关闭", XamlRoot = XamlRoot }.ShowAsync();
        }
        finally { _markOpen = false; }
    }
}
