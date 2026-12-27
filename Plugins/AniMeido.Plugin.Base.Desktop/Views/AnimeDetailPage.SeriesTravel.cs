using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class AnimeDetailPage
{
    // 布局槽在过渡中保留原尺寸；飞行层借用真正显示的卡片，不截屏，也不另取封面。
    private readonly record struct PosterKey(int Id, int Owner, string Role);
    private Dictionary<PosterKey, StackPanel>? _reuseForLayout;
    private sealed partial class PosterSlot : Border { }
    private sealed record PosterPose(StackPanel Body, Rect Bounds, PosterSlot? Slot)
    {
        public double Alpha { get; } = Body.Opacity;
        public AnimeCard Card => (AnimeCard)Body.Children[1];
        public PosterKey Key => (PosterKey)Body.Tag;
        public int Id => Key.Id;
    }

    private sealed record MovingPoster(StackPanel Body, PosterSlot Target, bool Stays, TranslateTransform Position)
    {
        public double StartAlpha { get; } = Body.Opacity;
    }
    private long _lastSeriesFrame;
    private bool SeriesMoving => _lastSeriesFrame != 0;
    private double _seriesPhase;
    private double _shownSeriesHeight;
    private TranslateTransform? _musicOffset;
    private readonly Dictionary<PosterSlot, Point> _frameGoals = [];
    private readonly List<MovingPoster> _travellers = [];

    private void MoveSeriesToLayout()
    {
        if (!IsLoaded) { DrawRelations(); return; }
        var animate = Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled) && enabled is true;

        var viewport = PaperCardPose.Bounds(ContentScrollViewer, SeriesTravelLayer);
        bool Visible(Rect r) => r.Width > 0 && r.Height > 0 && r.Right > 0 && r.Left < SeriesStage.ActualWidth
            && r.Bottom > viewport.Top && r.Top < viewport.Bottom;
        var before = SlotPoses(RelationTree).Concat(_travellers.Select(t =>
            new PosterPose(t.Body, PaperCardPose.Bounds(t.Body, SeriesTravelLayer), null))).ToList();
        var oldHeight = SeriesMoving ? _shownSeriesHeight : SeriesStage.ActualHeight;
        if (oldHeight <= 0 || !before.Any(p => Visible(p.Bounds))) { DrawRelations(); return; }

        // 关动效也要让虚拟列带着原卡排好再交接，否则旧树卸下后会空出一帧。
        _reuseForLayout = before.GroupBy(p => p.Key).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Body);
        try
        {
            DrawRelations();
            if (animate) SeriesStage.Height = oldHeight;
            SeriesStage.UpdateLayout();
        }
        finally { _reuseForLayout = null; }
        if (!animate) return;
        var after = SlotPoses(RelationTree).ToList();
        if (after.Count == 0 || RelationTree.ActualHeight <= 0) { SeriesStage.ClearValue(HeightProperty); return; }
        var unused = before.ToList();
        var uniqueOld = before.GroupBy(p => p.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        var uniqueNew = after.GroupBy(p => p.Id).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();
        foreach (var dest in after)
        {
            // 先按作品匹配，再判断是否可见，避免把即将移出视口的作品错当成消失的分支。
            var source = unused.FirstOrDefault(p => ReferenceEquals(p.Body, dest.Body)) ??
                unused.Where(p => p.Key == dest.Key).MinBy(p => Distance(p.Bounds, dest.Bounds));
            // 从番外详情切换时，“当前作品”可能由分支变成中心卡。仅在两端均唯一时跨角色匹配。
            if (source == null && uniqueNew.Contains(dest.Id)) source = uniqueOld.GetValueOrDefault(dest.Id);
            if (source != null) unused.Remove(source);
            // 已在终点的原卡留在树里，横向扩展无需把静止的分支再借到移动层。
            if (ReferenceEquals(source?.Body, dest.Body) && source.Alpha == 1 && Distance(source.Bounds, dest.Bounds) < .5) continue;
            if (!Visible(dest.Bounds) && (source == null || !Visible(source.Bounds))) continue;
            var start = source ?? NearestKin(dest, before);
            if (start == null) continue;
            var slot = dest.Slot!;
            slot.Height = slot.ActualHeight;
            slot.Child = null;
            if (source != null && !ReferenceEquals(source.Body, dest.Body))
            {
                source.Body.Tag = dest.Key;
                ((TextBlock)source.Body.Children[0]).Text = ((TextBlock)dest.Body.Children[0]).Text;
                AutomationProperties.SetName(source.Card, AutomationProperties.GetName(dest.Card));
            }
            Travel(source?.Body ?? dest.Body, start.Bounds, slot, source?.Alpha ?? 0, stays: true, source == null ? 1 : 2);
        }
        foreach (var source in unused.Where(p => Visible(p.Bounds)))
        {
            // 收起的分支退回真实存在的关联卡位。没有可测卡位时，不向假定的坐标飞行。
            if (NearestKin(source, after)?.Slot is { } anchor)
                Travel(source.Body, source.Bounds, anchor, source.Alpha, stays: false, 0);
        }

        _shownSeriesHeight = oldHeight;
        SeriesStage.Height = Math.Max(oldHeight, RelationTree.ActualHeight);
        if (MusicSection.Visibility == Visibility.Visible)
            MusicSection.RenderTransform = _musicOffset = new TranslateTransform { Y = oldHeight - SeriesStage.Height };
        SeriesStage.Clip = new RectangleGeometry();
        SeriesStage.SizeChanged += OnTravelSizeChanged;
        ClipSeriesStage();
        _seriesPhase = 0;
        _lastSeriesFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += FollowSeriesSlots;

        void Travel(StackPanel body, Rect from, PosterSlot target, double alpha, bool stays, int z)
        {
            if (VisualTreeHelper.GetParent(body) is PosterSlot prior) prior.Child = null;
            SeriesTravelLayer.Children.Add(body);
            Canvas.SetZIndex(body, z);
            var position = new TranslateTransform { X = from.X, Y = from.Y };
            body.RenderTransform = position;
            // 飞行中的题注也要挡住背后经过的分支和连线。
            body.Background = DetailBackdrop.Background;
            body.Opacity = alpha;
            _travellers.Add(new(body, target, stays, position));
        }
    }

    private void FollowSeriesSlots(object? sender, object args)
    {
        if (!SeriesMoving) return;
        var now = Stopwatch.GetTimestamp();
        // 用缓入缓出曲线算「剩余路程中本帧走多少」。这样起步不会跳过一截，
        // 而窗口变宽、卡位移动时，仍然从眼前的位置追向实际终点。
        static double Remaining(double t) => (1 - t) * (1 - t) * (1 + 2 * t);
        var elapsed = Math.Min(32, Stopwatch.GetElapsedTime(_lastSeriesFrame, now).TotalMilliseconds);
        _lastSeriesFrame = now;
        var previous = Remaining(_seriesPhase);
        _seriesPhase = Math.Min(1, _seriesPhase + elapsed / 300);
        var remaining = Remaining(_seriesPhase);
        var step = 1 - remaining / previous;
        bool settled = true;
        double Follow(double value, double target)
        {
            if (_seriesPhase == 1 || Math.Abs(target - value) < .5) return target;
            settled = false;
            return value + (target - value) * step;
        }
        _frameGoals.Clear();
        foreach (var t in _travellers)
        {
            if (!t.Target.IsLoaded) continue;
            if (!_frameGoals.TryGetValue(t.Target, out var goal))
                _frameGoals[t.Target] = goal = t.Target.TransformToVisual(SeriesTravelLayer).TransformPoint(default);
            if (t.Position.X != goal.X) t.Position.X = Follow(t.Position.X, goal.X);
            if (t.Position.Y != goal.Y) t.Position.Y = Follow(t.Position.Y, goal.Y);
            // 分支在彼此靠拢前退下，分开后再显出；中途反向沿用眼前的透明度。
            if (!t.Stays || t.StartAlpha != 1)
            {
                var a = t.Stays ? 1 - remaining : remaining;
                var visible = a * a * a;
                t.Body.Opacity = t.Stays ? t.StartAlpha + (1 - t.StartAlpha) * visible : t.StartAlpha * visible;
                if (_seriesPhase < 1) settled = false;
            }
        }
        // 变的是可见高度，不是布局高度。避免每帧重排 ScrollViewer 和横向虚拟列表。
        var targetHeight = RelationTree.ActualHeight;
        if (targetHeight > SeriesStage.Height) SeriesStage.Height = targetHeight;
        if (_shownSeriesHeight != targetHeight)
        {
            _shownSeriesHeight = Follow(_shownSeriesHeight, targetHeight);
            ClipSeriesStage();
        }
        if (_musicOffset != null) _musicOffset.Y = _shownSeriesHeight - SeriesStage.Height;
        if (targetHeight < SeriesStage.Height)
        {
            // 收起时布局仍占满旧高度。只修正已经越过可见页底的部分，
            // 避免最后解除占位时整页跳动，也不把已向上滚动的用户拉回页底。
            var bottom = Math.Max(0, ContentScrollViewer.ScrollableHeight - (SeriesStage.ActualHeight - _shownSeriesHeight));
            if (ContentScrollViewer.VerticalOffset > bottom + .1)
                ContentScrollViewer.ChangeView(null, bottom, null, disableAnimation: true);
        }
        if (settled) StopSeriesTravel();
    }

    private IEnumerable<PosterPose> SlotPoses(DependencyObject parent)
    {
        if (parent is PosterSlot slot)
        {
            if (slot.Child is StackPanel body && body.ActualWidth > 0)
                yield return new(body, PaperCardPose.Bounds(body, SeriesTravelLayer), slot);
            yield break;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var pose in SlotPoses(VisualTreeHelper.GetChild(parent, i))) yield return pose;
    }

    private static double Distance(Rect a, Rect b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
    private PosterPose? NearestKin(PosterPose poster, List<PosterPose> candidates)
    {
        var seen = new HashSet<int> { poster.Id };
        var frontier = new HashSet<int> { poster.Id };
        while (frontier.Count > 0)
        {
            var match = candidates.Where(p => frontier.Contains(p.Id) && (p.Id != poster.Id || p.Key == poster.Key)).MinBy(p => Distance(p.Bounds, poster.Bounds));
            if (match != null) return match;
            var next = new HashSet<int>();
            foreach (var e in _series)
            {
                if (frontier.Contains(e.FromId) && seen.Add(e.ToId)) next.Add(e.ToId);
                if (frontier.Contains(e.ToId) && seen.Add(e.FromId)) next.Add(e.FromId);
            }
            frontier = next;
        }
        return null;
    }

    private void OnTravelSizeChanged(object sender, SizeChangedEventArgs args) => ClipSeriesStage();
    private void ClipSeriesStage() => SeriesStage.Clip.Rect = new Rect(0, 0, SeriesStage.ActualWidth, _shownSeriesHeight);

    private void StopSeriesTravel()
    {
        if (!SeriesMoving) return;
        _lastSeriesFrame = 0;
        SeriesStage.SizeChanged -= OnTravelSizeChanged;
        CompositionTarget.Rendering -= FollowSeriesSlots;
        SeriesTravelLayer.Children.Clear();
        foreach (var (body, slot, stays, _) in _travellers)
        {
            body.RenderTransform = null;
            body.ClearValue(Panel.BackgroundProperty);
            body.ClearValue(OpacityProperty);
            if (!stays) continue;
            slot.Child = body;
            slot.ClearValue(HeightProperty);
        }
        _travellers.Clear();
        _frameGoals.Clear();
        if (_musicOffset != null) { MusicSection.RenderTransform = null; _musicOffset = null; }
        SeriesStage.Clip = null;
        SeriesStage.ClearValue(HeightProperty);
    }
}
