using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class AnimeDetailPage
{
    private readonly MetadataDataSource _seriesSource;
    private IReadOnlyList<MetadataSeriesEdge> _series = [];
    private CancellationTokenSource? _seriesLoad;
    private bool _seriesExpanded = true;
    private bool _seriesFailed;
    private bool HasIndirectWorks => ViewModel.AnimeDetail is { } anime
        && _series.Any(e => e.FromId != anime.ID && e.ToId != anime.ID);
    private bool ShowingWholeSeries => _seriesExpanded && HasIndirectWorks;
    internal Task PendingSeries { get; private set; } = Task.CompletedTask;

    private void ResetSeries()
    {
        StopSeriesTravel();
        _seriesLoad?.Cancel();
        _seriesLoad = null;
        _series = [];
        _seriesFailed = false;
    }

    private void StartSeries(int id)
    {
        if (_visit == null) return;
        var load = CancellationTokenSource.CreateLinkedTokenSource(_visit.Token);
        _seriesLoad = load;
        PendingSeries = ReadSeriesAsync(id, load);
    }

    private async Task ReadSeriesAsync(int id, CancellationTokenSource load)
    {
        try
        {
            var rows = await _seriesSource.GetSeriesAsync(id, load.Token);
            if (!load.IsCancellationRequested && ReferenceEquals(_seriesLoad, load)) _series = rows;
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
#pragma warning disable CA1031 // 系列是独立读取；失败保留当前作品直接关系。
        catch (Exception ex)
        {
            if (load.IsCancellationRequested) return;
            _seriesFailed = true;
            _logger.LogWarning(ex, "系列关系读取失败 {WorkId}", id);
        }
#pragma warning restore CA1031
        finally
        {
            if (ReferenceEquals(_seriesLoad, load))
            {
                _seriesLoad = null;
                // 独立请求可能晚于用户滚到这里。相同的直接关系保留原卡和焦点，只有布局改变才交接。
                if (_series.Count == 0 || (!ShowingWholeSeries && DirectRelations(id).SequenceEqual(ViewModel.RelatedWorks)))
                    UpdateSeriesToggle();
                else
                    MoveSeriesToLayout();
            }
            load.Dispose();
        }
    }

    private void OnSeriesToggle(object sender, RoutedEventArgs args)
    {
        if (_seriesFailed && ViewModel.AnimeDetail is { } anime)
        {
            _seriesFailed = false;
            UpdateSeriesToggle();
            StartSeries(anime.ID);
            return;
        }

        _seriesExpanded = !_seriesExpanded;
        MoveSeriesToLayout();
    }

    private IReadOnlyList<RelatedWorkRow> DirectRelations(int id)
    {
        // 两种布局沿用同一组关系的顺序。详情接口只补充系列接口没有的直接关系。
        var direct = new List<RelatedWorkRow>();
        foreach (var e in _series)
        {
            if (e.FromId == id)
                direct.Add(new(e.ToId, e.Relation switch { "sequel" => "续作", "spin-off" => "衍生作", _ => "番外" }, e.ToTitle));
            else if (e.ToId == id) direct.Add(new(e.FromId, e.Relation == "sequel" ? "前作" : "本篇", e.FromTitle));
        }
        direct.AddRange(ViewModel.RelatedWorks);
        return direct.DistinctBy(w => (w.Id, w.Role)).ToList();
    }

    private void DrawSeries(Anime current)
    {
        var columns = SeriesColumns(current, out var children, out var joins);
        var connectors = new Canvas { IsHitTestVisible = false };
        var shelf = new DesktopWheelShelf { HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var layout = new SeriesStripLayout(columns, shelf, RelationTree.ActualWidth, joins, connectors);
        var strip = new ItemsRepeater { Layout = layout,
            ItemTemplate = (DataTemplate)Resources["SeriesColumnTemplate"], ItemsSource = columns };
        strip.ElementPrepared += (_, args) =>
        {
            var host = (Grid)args.Element;
            host.Children.Clear();
            host.Children.Add(SeriesColumnContent(columns[args.Index], children));
        };
        strip.ElementClearing += (_, args) => ((Grid)args.Element).Children.Clear();
        var surface = new Grid();
        surface.Children.Add(connectors);
        surface.Children.Add(strip);
        shelf.Content = surface;
        Place(RelationTree, shelf, 0, 0);
    }

    private sealed record SeriesColumn(Anime Anime, bool Current, bool HasPrevious, int Depth);

    private const double SeriesArrowWidth = 24;
    private sealed class SeriesStripLayout : VirtualizingLayout
    {
        private readonly double[] _edges;
        private readonly DesktopWheelShelf _shelf;
        private readonly double _initialWidth;
        private readonly List<(int Column, UIElement Element, Rect Bounds)> _visible = [];
        private double _height;
        private readonly (MetadataSeriesEdge Edge, Polyline Line)[] _joins;
        private readonly HashSet<int> _junctionIds;
        private readonly Dictionary<int, (int Column, Rect Rect)> _ports = [];

        public SeriesStripLayout(SeriesColumn[] columns, DesktopWheelShelf shelf, double initialWidth, MetadataSeriesEdge[] joins, Canvas connectors)
        {
            _joins = joins.Select(edge =>
            {
                var line = new Polyline { Stroke = RelationBrush("DesktopMutedBrush"), StrokeThickness = RelationLineWidth, Opacity = RelationLineOpacity };
                connectors.Children.Add(line);
                return (edge, line);
            }).ToArray();
            _junctionIds = joins.SelectMany(e => new[] { e.FromId, e.ToId }).ToHashSet();
            _shelf = shelf;
            _initialWidth = initialWidth;
            _edges = new double[columns.Length + 1];
            for (var i = 0; i < columns.Length; i++)
                _edges[i + 1] = _edges[i] + RelationPosterWidth + (columns[i].HasPrevious ? SeriesArrowWidth : 0)
                    + columns[i].Depth * BranchGutterWidth + (joins.Length > 0 ? 8 : 0);
            shelf.ViewChanged += (_, _) => InvalidateMeasure();
            shelf.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) InvalidateMeasure(); };
        }

        protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize)
        {
            _visible.Clear();
            // 外页的纵向裁剪不参与选列，否则离屏行会因卡片反复回收、重建而改变整页高度。
            var left = _shelf.HorizontalOffset;
            var right = left + (_shelf.ViewportWidth > 0 ? _shelf.ViewportWidth : _initialWidth);
            var first = Array.BinarySearch(_edges, left);
            first = Math.Max(0, (first < 0 ? ~first - 1 : first) - 1);
            for (var i = first; i < context.ItemCount; i++)
            {
                var width = _edges[i + 1] - _edges[i];
                var element = context.GetOrCreateElementAt(i);
                element.Measure(new Size(width, double.PositiveInfinity));
                var height = element.DesiredSize.Height;
                _visible.Add((i, element, new Rect(_edges[i], 0, width, height)));
                // 高分支离开横向视口后仍为它留位，不让下方音乐跟着上下跳。
                _height = Math.Max(_height, height);
                if (_edges[i] > right) break;
            }
            return new Size(_edges[^1], _height + (_joins.Length == 0 ? 0 : 10));
        }

        protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize)
        {
            foreach (var (column, element, bounds) in _visible)
            {
                element.Arrange(bounds);
                if (_joins.Length > 0) CollectPorts(element, element, bounds.X, column);
            }
            foreach (var (edge, line) in _joins)
            {
                if (!_ports.TryGetValue(edge.FromId, out var a) || !_ports.TryGetValue(edge.ToId, out var b)) continue;
                var adjacent = b.Column == a.Column + 1;
                var x = adjacent ? b.Rect.Left : b.Rect.Right;
                var y = b.Rect.Y + b.Rect.Height * .65;
                var sourceY = a.Rect.Y + a.Rect.Height * .65;
                var lane = _edges[a.Column + 1] - 4;
                var targetLane = _edges[b.Column + 1] - 4;
                var points = new PointCollection { new(a.Rect.Right, sourceY), new(lane, sourceY) };
                if (!adjacent && a.Column != b.Column)
                {
                    points.Add(new(lane, _height + 4));
                    points.Add(new(targetLane, _height + 4));
                    lane = targetLane;
                }
                points.Add(new(lane, y));
                points.Add(new(x, y));
                var back = x + (adjacent ? -5 : 5);
                points.Add(new(back, y - 3));
                points.Add(new(x, y));
                points.Add(new(back, y + 3));
                if (line.Points == null || !line.Points.SequenceEqual(points)) line.Points = points;
            }
            return finalSize;
        }

        private void CollectPorts(DependencyObject node, UIElement columnRoot, double x, int column)
        {
            if (node is PosterSlot slot)
            {
                if (slot.Tag is int id && _junctionIds.Contains(id))
                {
                    var origin = slot.TransformToVisual(columnRoot).TransformPoint(default);
                    _ports[id] = (column, new Rect(x + origin.X, origin.Y, slot.ActualWidth, slot.ActualHeight));
                }
                return;
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); ++i)
                CollectPorts(VisualTreeHelper.GetChild(node, i), columnRoot, x, column);
        }
    }

    private StackPanel SeriesColumnContent(SeriesColumn column, ILookup<int, RelatedWorkRow> children)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        if (column.HasPrevious)
            strip.Children.Add(new TextBlock { Text = "→", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Width = SeriesArrowWidth, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 96, 0, 0),
                Foreground = RelationBrush("DesktopMutedBrush") });
        var group = new StackPanel();
        var node = RelationNode(column.Anime, column.Current ? "当前作品" : column.HasPrevious ? "续作" : "系列作品", column.Current);
        node.HorizontalAlignment = HorizontalAlignment.Left;
        group.Children.Add(node);
        if (children.Contains(column.Anime.ID))
            group.Children.Add(Branch(children[column.Anime.ID], downward: true, owner: column.Anime.ID, descendants: children));
        strip.Children.Add(group);
        return strip;
    }

    private SeriesColumn[] SeriesColumns(Anime current, out ILookup<int, RelatedWorkRow> children, out MetadataSeriesEdge[] joins)
    {
        var sequels = _series.Where(e => e.Relation == "sequel").ToArray();
        var next = sequels.ToLookup(e => e.FromId, e => e.ToId);
        var previous = sequels.ToLookup(e => e.ToId, e => e.FromId);
        var branches = _series.Where(e => e.Relation != "sequel").ToLookup(e => e.FromId);
        var anchor = current.ID;
        if (!next.Contains(anchor) && !previous.Contains(anchor))
            anchor = _series.FirstOrDefault(e => e.ToId == current.ID && e.Relation != "sequel")?.FromId ?? anchor;

        // 从当前作品向两端沿明确的前后作边取一条线。其余路径仍可查看，但不再重复绘制汇合点。
        var path = new LinkedList<int>();
        path.AddLast(anchor);
        var shown = new HashSet<int> { anchor };
        while (previous[path.First!.Value].Where(id => !shown.Contains(id))
            .OrderByDescending(id => previous.Contains(id)).ThenByDescending(id => branches.Contains(id)).Cast<int?>().FirstOrDefault() is int before)
        {
            path.AddFirst(before);
            shown.Add(before);
        }
        while (next[path.Last!.Value].Where(id => !shown.Contains(id))
            .OrderByDescending(id => next.Contains(id)).Cast<int?>().FirstOrDefault() is int after)
        {
            path.AddLast(after);
            shown.Add(after);
        }

        var names = _series.SelectMany(e => new[] { (e.FromId, e.FromTitle), (e.ToId, e.ToTitle) })
            .DistinctBy(x => x.Item1).ToDictionary(x => x.Item1, x => x.Item2);
        Anime Work(int id) => id == current.ID ? current : new Anime(id, names[id], null, [], null, MetadataDataSource.SmallCoverUrl(id), "", 0, 0);
        var roots = path.ToArray();
        var depth = new int[roots.Length];
        var tree = new List<(int Parent, RelatedWorkRow Child)>();
        var used = new HashSet<(int, int, string)>();
        for (var i = 1; i < roots.Length; i++) used.Add((roots[i - 1], roots[i], "sequel"));
        var incident = _series.SelectMany(e => new[] { (e.FromId, e), (e.ToId, e) }).ToLookup(x => x.Item1, x => x.e);
        var queue = new Queue<(int Id, int Column, int Depth)>();
        void Attach(int parent, int column, int level, MetadataSeriesEdge edge)
        {
            var forward = edge.FromId == parent;
            var id = forward ? edge.ToId : edge.FromId;
            if (!shown.Add(id)) return;
            var role = edge.Relation == "sequel" ? (forward ? "续作" : "前作")
                : !forward ? "本篇" : edge.Relation == "spin-off" ? "衍生作" : "番外";
            tree.Add((parent, new(id, role, names[id])));
            used.Add((edge.FromId, edge.ToId, edge.Relation));
            depth[column] = Math.Max(depth[column], level);
            queue.Enqueue((id, column, level));
        }
        for (var i = 0; i < roots.Length; i++) queue.Enqueue((roots[i], i, 0));
        // 先保留原作的番外和衍生作，再按资料里的相邻关系逐层接枝。每部作品只建一张卡。
        foreach (var i in Enumerable.Range(0, roots.Length).OrderByDescending(i => roots[i] == anchor))
            foreach (var edge in branches[roots[i]]) Attach(roots[i], i, 1, edge);
        while (queue.TryDequeue(out var parent))
            foreach (var edge in incident[parent.Id]) Attach(parent.Id, parent.Column, parent.Depth + 1, edge);
        children = tree.ToLookup(t => t.Parent, t => t.Child);
        // 遇到汇合或回边时，两张卡都已入树，只补回它们之间的线。
        joins = _series.Where(e => shown.Contains(e.FromId) && shown.Contains(e.ToId) &&
            used.Add((e.FromId, e.ToId, e.Relation))).ToArray();
        return roots.Select((id, i) => new SeriesColumn(Work(id), id == current.ID, i > 0, depth[i])).ToArray();
    }
}
