using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class AnimeDetailPage
{
    private const double WideRelationWidth = 620;
    private const double RelationLineWidth = 1.5;
    private const double RelationLineOpacity = .8;
    private const double BranchGutterWidth = 20;
    private const double RelationPosterWidth = 112;
    private bool _compactRelations;
    private bool _seriesReflowQueued;

    private void OnRelationTreeSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if ((args.NewSize.Width < WideRelationWidth) == _compactRelations) return;
        if (!SeriesMoving) { DrawRelations(); return; }
        // 在本轮布局结束后改列，此时能采到卡片在移动层上的真实位置。
        if (_seriesReflowQueued) return;
        _seriesReflowQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _seriesReflowQueued = false;
            if (!IsLoaded || (RelationTree.ActualWidth < WideRelationWidth) == _compactRelations) return;
            if (SeriesMoving) MoveSeriesToLayout();
            else DrawRelations();
        });
    }

    private void UpdateSeriesToggle()
    {
        SeriesToggle.Visibility = BooleanToVisibility(HasIndirectWorks || _seriesFailed);
        SeriesToggle.Content = _seriesFailed ? "重试系列关系" : _seriesExpanded ? "收起系列关系" : "展开系列关系";
    }

    private void DrawRelations()
    {
        StopSeriesTravel();
        _compactRelations = RelationTree.ActualWidth < WideRelationWidth;
        RelationTree.Children.Clear();
        RelationTree.RowDefinitions.Clear();
        RelationTree.ColumnDefinitions.Clear();
        var anime = ViewModel.AnimeDetail;
        var direct = anime is null ? [] : DirectRelations(anime.ID);
        RelatedSection.Visibility = BooleanToVisibility(direct.Count != 0 || _series.Count != 0);
        UpdateSeriesToggle();
        if (anime == null) return;
        if (ShowingWholeSeries)
        {
            DrawSeries(anime);
            return;
        }
        if (direct.Count == 0) return;
        var before = direct.Where(w => w.Role is "前作" or "本篇").ToArray();
        var after = direct.Where(w => w.Role == "续作").ToArray();
        var side = direct.Where(w => w.Role is "番外" or "衍生作").ToArray();
        var anchor = RelationNode(anime, "当前作品", current: true);
        RelationTree.RowDefinitions.Add(new() { Height = GridLength.Auto });
        RelationTree.RowDefinitions.Add(new() { Height = GridLength.Auto });

        if (_compactRelations)
        {
            anchor.HorizontalAlignment = HorizontalAlignment.Left;
            Place(RelationTree, anchor, 0, 0);
            Place(RelationTree, Branch([.. before, .. after, .. side], downward: true), 1, 0);
            return;
        }

        if (before.Length > 0)
        {
            RelationTree.ColumnDefinitions.Add(new());
            Place(RelationTree, Branch(before, left: true), 0, 0);
        }
        var center = RelationTree.ColumnDefinitions.Count;
        RelationTree.ColumnDefinitions.Add(new() { Width = new GridLength(RelationPosterWidth) });
        // 主线两端有多部作品时，当前作品仍在主线中点，番外线从它的下方接出。
        var joint = new Grid();
        joint.RowDefinitions.Add(new());
        joint.RowDefinitions.Add(new() { Height = GridLength.Auto });
        joint.RowDefinitions.Add(new());
        Place(joint, anchor, 1, 0);
        if (side.Length > 0) Place(joint, Wire(vertical: true), 2, 0);
        Place(RelationTree, joint, 0, center);
        if (after.Length > 0)
        {
            RelationTree.ColumnDefinitions.Add(new());
            Place(RelationTree, Branch(after), 0, center + 1);
        }
        if (side.Length > 0)
        {
            // 只有番外时，给长标题留出当前作品右侧的可用宽度。
            if (after.Length == 0) RelationTree.ColumnDefinitions.Add(new());
            var branch = Branch(side, downward: true);
            Grid.SetColumnSpan(branch, 2);
            Place(RelationTree, branch, 1, center);
        }
    }

    // 每行的上下半段共用同一条支线。标题可以自然换行，连线始终落在行的中点。
    private Grid Branch(IEnumerable<RelatedWorkRow> works, bool left = false, bool downward = false, int? owner = null,
        ILookup<int, RelatedWorkRow>? descendants = null)
    {
        var rows = works.ToArray();
        var group = new Grid { VerticalAlignment = downward ? VerticalAlignment.Top : VerticalAlignment.Center };
        var gutter = left ? 1 : 0;
        group.ColumnDefinitions.Add(new() { Width = left ? new GridLength(1, GridUnitType.Star) : new GridLength(BranchGutterWidth) });
        group.ColumnDefinitions.Add(new() { Width = left ? new GridLength(BranchGutterWidth) : new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < rows.Length; i++)
        {
            var row = group.RowDefinitions.Count;
            group.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var elbow = new Grid();
            elbow.RowDefinitions.Add(new());
            elbow.RowDefinitions.Add(new());
            if (downward || i > 0) Place(elbow, Wire(true, left), 0, 0);
            if (i + 1 < rows.Length) Place(elbow, Wire(true, left), 1, 0);
            var horizontal = Wire(false);
            Grid.SetRowSpan(horizontal, 2);
            Place(elbow, horizontal, 0, 0);
            Place(group, elbow, row, gutter);
            var work = rows[i];
            var anime = new Anime(work.Id, work.Title, null, [], null, MetadataDataSource.SmallCoverUrl(work.Id), "", 0, 0);
            var isCurrent = work.Id == ViewModel.AnimeDetail?.ID;
            var node = RelationNode(isCurrent ? ViewModel.AnimeDetail! : anime, isCurrent ? "当前作品 · " + work.Role : work.Role, current: isCurrent,
                branchOwner: work.Role is "番外" or "衍生作" ? owner ?? ViewModel.AnimeDetail!.ID : 0);
            node.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Place(group, node, row, 1 - gutter);
            if (descendants?.Contains(work.Id) == true)
            {
                group.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Place(group, Branch(descendants[work.Id], downward: true, owner: work.Id, descendants: descendants), row + 1, 1 - gutter);
                if (i + 1 < rows.Length) Place(group, Wire(true, left), row + 1, gutter);
            }
        }
        return group;
    }

    private PosterSlot RelationNode(Anime anime, string role, bool current = false, int branchOwner = 0)
    {
        var key = new PosterKey(anime.ID, branchOwner, branchOwner == 0 ? "" : role);
        if (_reuseForLayout?.Remove(key, out var body) == true)
        {
            if (VisualTreeHelper.GetParent(body) is PosterSlot prior) prior.Child = null;
            ((TextBlock)body.Children[0]).Text = role;
            var reused = (AnimeCard)body.Children[1];
            if (reused.Anime?.Title != anime.Title) reused.Anime = anime;
            AutomationProperties.SetName(reused, $"{role}：{anime.Title}");
            return Slot(body);
        }
        var node = new StackPanel { Width = RelationPosterWidth, Spacing = 4 };
        node.Children.Add(new TextBlock
        {
            Text = role, Style = (Style)Application.Current.Resources["DesktopDataTextStyle"],
            Foreground = RelationBrush(current ? "DesktopAccentBrush" : "DesktopMutedBrush")
        });
        var card = new AnimeCard
        {
            DisplayMode = AnimeCardDisplayMode.Compact, CardWidth = RelationPosterWidth,
            CanDrag = false, AllowDrop = false, IsSelected = current, IsTabStop = !current, Anime = anime
        };
        // 虚拟列在 Loaded 前就会测量终点。此时必须使用小卡的封面高度、标题和间距。
        card.ApplyAppearance();
        AutomationProperties.SetName(card, $"{role}：{anime.Title}");
        if (!current) card.CardClicked += OnRelatedWorkClick;
        node.Children.Add(card);
        node.Tag = key;
        return Slot(node);

        PosterSlot Slot(StackPanel content) => new() { Tag = anime.ID, Width = RelationPosterWidth, Margin = new Thickness(0, 4, 0, 4), Child = content };
    }

    private static Brush RelationBrush(string key) => (Brush)Application.Current.Resources[key];

    private static Border Wire(bool vertical, bool right = false)
    {
        var line = new Border { Background = RelationBrush("DesktopMutedBrush"), Opacity = RelationLineOpacity, IsHitTestVisible = false };
        if (vertical)
        {
            line.Width = RelationLineWidth;
            line.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        else { line.Height = RelationLineWidth; line.VerticalAlignment = VerticalAlignment.Center; }
        return line;
    }

    private static void Place(Grid grid, FrameworkElement child, int row, int column)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }
}
