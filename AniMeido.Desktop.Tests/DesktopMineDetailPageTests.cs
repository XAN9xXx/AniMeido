using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Data.Sqlite;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopMineDetailPageTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(720)]
    [InlineData(1140)]
    public Task MusicIsLastBelowTheCastAndDisappearsWhenTheNextWorkHasNone(int width)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var local = Environment.GetEnvironmentVariable("ANIMEIDO_TEST_MUSIC_API");
            var client = local == null ? new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") }
                : new HttpClient { BaseAddress = new Uri(local) };
            Assert.True(client.BaseAddress!.IsLoopback);
            var page = fixture.Details(new Source(), client);
            page.Width = width;
            await page.OnNavigatedToAsync(15634);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                root.UpdateLayout();
                var music = Assert.IsType<StackPanel>(page.FindName("MusicSection"));
                Assert.Equal(Visibility.Visible, music.Visibility);
                var cast = (StackPanel)page.FindName("CharacterSection");
                var parent = Assert.IsType<StackPanel>(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(music));
                Assert.Same(cast, parent.Children.First());
                Assert.Same(music, parent.Children.Last());
                var labels = UnoVisualEvidence.Descendants(music).OfType<TextBlock>().Select(x => x.Text).ToList();
                Assert.Contains("勇者", labels);
                Assert.Contains("OP", labels);
                Assert.Contains("ED", labels);
                Assert.Contains("OST", labels);
                Assert.True(labels.IndexOf("片头曲") >= 0 && labels.IndexOf("片头曲") < labels.IndexOf("片尾曲")
                    && labels.IndexOf("片尾曲") < labels.IndexOf("原声带"));
                if (local is null)
                {
                    var controls = UnoVisualEvidence.Descendants(music).ToArray();
                    var expanders = controls.OfType<Expander>().Where(e => e.Visibility == Visibility.Visible).ToArray();
                    Assert.Equal(3, expanders.Length);
                    var singers = Assert.Single(expanders, e => Equals(e.Header, "专辑署名"));
                    var expander = Assert.Single(expanders, e => Equals(e.Header, "专辑署名 · 曲目（1 首）"));
                    Assert.Single(expanders, e => Equals(e.Header, "曲目（1 首）"));
                    Assert.False(expander.IsExpanded);
                    var body = (ScrollViewer)page.FindName("ContentScrollViewer");
                    body.ChangeView(null, body.ScrollableHeight, null, true);
                    root.UpdateLayout();
                    var mouse = new DesktopTestMouse(root);
                    foreach (var text in new[] { "勇者", "2023-12", "原声专辑" })
                    {
                        var field = controls.OfType<TextBlock>().First(t => t.Text == text && t.ActualWidth > 0);
                        Assert.True(field.IsTextSelectionEnabled, text);
                        mouse.DragAcross(field, 1, 20);
                        Assert.False(string.IsNullOrEmpty(field.SelectedText), text);
                        Assert.False(expander.IsExpanded);
                    }
                    singers.StartBringIntoView();
                    singers.IsExpanded = true;
                    await UnoVisualEvidence.WaitForAsync(() =>
                    {
                        root.UpdateLayout();
                        return UnoVisualEvidence.Descendants(singers).OfType<TextBlock>().Any(t => t.Text == "演唱：甲、乙" && t.IsTextSelectionEnabled);
                    });
                    var credit = UnoVisualEvidence.Descendants(singers).OfType<TextBlock>().Single(t => t.Text == "演唱：甲、乙");
                    var clip = Find<Border>(singers, border => border.Name == "ExpanderContentClip");
                    await UnoVisualEvidence.WaitForAsync(() => clip.IsHitTestVisible && credit.ActualHeight > 0
                        && credit.TransformToVisual(clip).TransformPoint(default).Y + credit.ActualHeight <= clip.ActualHeight + 1);
                    mouse.DragAcross(credit, 1, 32);
                    Assert.False(string.IsNullOrEmpty(credit.SelectedText));
                    singers.IsExpanded = false;
                    expander.StartBringIntoView();
                    expander.IsExpanded = true;
                    await UnoVisualEvidence.WaitForAsync(() =>
                    {
                        root.UpdateLayout();
                        return UnoVisualEvidence.Descendants(expander).OfType<TextBlock>().Any(t => t.Text.Contains("Blue whistle"));
                    });
                    Assert.Contains(UnoVisualEvidence.Descendants(expander).OfType<TextBlock>(), t => t.Text == "作曲：丙" && t.IsTextSelectionEnabled);
                    expander.IsExpanded = false;
                    Assert.False(expander.IsExpanded);
                    var link = Assert.Single(controls.OfType<HyperlinkButton>());
                    Assert.Equal("在 Spotify 收听", link.Content);
                    Assert.Equal("https://open.spotify.com/album/4jNxD5LWmUuwF72qG8Ekfx", link.NavigateUri.AbsoluteUri);
                }
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                await UnoVisualEvidence.CaptureAsync(page, "detail-music", $"music-{width}");
                await page.OnNavigatedToAsync(1);
                Assert.Equal(Visibility.Collapsed, music.Visibility);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task RelatedWorksSitAboveMusicOpenTheSelectedDetailAndHideOnOldData()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Details(new Source(), new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") });
            await page.OnNavigatedToAsync(15634);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var section = Assert.IsType<StackPanel>(page.FindName("RelatedSection"));
                var extras = (StackPanel)page.FindName("DetailExtras");
                Assert.Same(section, extras.Children[extras.Children.IndexOf((StackPanel)page.FindName("MusicSection")) - 1]);
                Assert.Equal(Visibility.Visible, section.Visibility);
                root.UpdateLayout();
                page.Width = 1020;
                root.UpdateLayout();
                AnimeCard[] Cards() => UnoVisualEvidence.Descendants(section).OfType<AnimeCard>().ToArray();
                var wide = Cards();
                Assert.Equal(5, wide.Length);
                var anchor = Assert.Single(wide, c => c.Anime?.ID == 15634);
                Assert.False(anchor.IsTabStop);
                var before = Assert.Single(wide, c => c.Anime?.ID == 3);
                var after = Assert.Single(wide, c => c.Anime?.ID == 2);
                var side = Assert.Single(wide, c => c.Anime?.ID == 4);
                Assert.True(before.TransformToVisual(anchor).TransformPoint(default).X < 0);
                Assert.True(after.TransformToVisual(anchor).TransformPoint(default).X > 0);
                Assert.True(side.TransformToVisual(anchor).TransformPoint(default).Y > 0);
                page.Width = 360;
                root.UpdateLayout();
                var narrow = Cards();
                Assert.Equal(wide.Length, narrow.Length);
                anchor = narrow.Single(c => c.Anime?.ID == 15634);
                foreach (var card in narrow)
                {
                    Assert.Equal(AnimeCardDisplayMode.Compact, card.DisplayMode);
                    var cover = Assert.IsType<Image>(card.FindName("CoverImage"));
                    var title = Assert.IsType<TextBlock>(card.FindName("TitleText"));
                    Assert.InRange(card.ActualWidth, 90, 130);
                    Assert.True(cover.ActualHeight > cover.ActualWidth);
                    Assert.True(title.TransformToVisual(cover).TransformPoint(default).Y >= cover.ActualHeight);
                    Assert.True(card.TransformToVisual(section).TransformPoint(default).X + card.ActualWidth <= section.ActualWidth + 1);
                    if (card != anchor) Assert.True(card.TransformToVisual(anchor).TransformPoint(default).Y > 0);
                }
                var sequel = narrow.Single(c => c.Anime?.ID == 2);
                Assert.Equal("续作：第二季", Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(sequel));
                Assert.Contains(UnoVisualEvidence.Descendants(section).OfType<TextBlock>(), t => t.Text == "续作");
                Assert.True(sequel.Focus(FocusState.Keyboard));
                new DesktopTestMouse(root).Key(Windows.System.VirtualKey.Enter);
                Assert.Equal(typeof(AnimeDetailPage), fixture.Navigation.Page);
                Assert.Equal(2, fixture.Navigation.Parameter);
                await page.OnNavigatedToAsync(2);
                Assert.Equal(Visibility.Collapsed, section.Visibility);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, 900)]
    [InlineData(DesktopVisualStyle.Fluent10, 560)]
    [InlineData(DesktopVisualStyle.Paper, 1200)]
    [InlineData(DesktopVisualStyle.Paper, 340)]
    public Task DetailCreditsKeepRelationTreeAndAlbumHeadingsInsideTheReadingWidth(DesktopVisualStyle visual, int width)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = visual == DesktopVisualStyle.Paper ? "Light" : "Dark" });
            await using var theme = new ThemeService(settings, null, () => true);
            await theme.InitializeThemeAsync(root);
            var url = Environment.GetEnvironmentVariable("ANIMEIDO_TEST_RELATED_API");
            using var client = url == null ? new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") }
                : new HttpClient { BaseAddress = new Uri(url) };
            Assert.True(client.BaseAddress!.IsLoopback);
            var source = new Source();
            if (url != null) source.Detail = (id, _) => Task.FromResult<Anime?>(Item(id) with { Title = "少女与战车", CoverURL = $"https://img.animeido.com:38443/v1/images/work/{id}/cover?size=small" });
            var page = fixture.Details(source, client);
            page.Width = width;
            await page.OnNavigatedToAsync(url == null ? 15634 : 15738);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                await page.PendingSeries;
                var extras = (StackPanel)page.FindName("DetailExtras");
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                root.UpdateLayout();
                scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants((StackPanel)page.FindName("RelatedSection")).OfType<AnimeCard>().Any());
                if (url != null && Environment.GetEnvironmentVariable("ANIMEIDO_FINAL_VISUAL_DIR") != null)
                {
                    // 滚到系列开头；长系列的离屏卡片无需为截图下载封面。
                    var tree = (StackPanel)page.FindName("RelatedSection");
                    scroll.ChangeView(null, tree.TransformToVisual(scroll.Content as UIElement).TransformPoint(default).Y, null, true);
                    var shelf = UnoVisualEvidence.Descendants(tree).OfType<DesktopWheelShelf>().First();
                    await UnoVisualEvidence.WaitForAsync(() => shelf.ScrollableWidth > 0);
                    shelf.ChangeView(shelf.ScrollableWidth, null, null, true);
                    await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(shelf).OfType<AnimeCard>()
                        .Any(card => card.Anime?.ID == 6132 && card.TransformToVisual(shelf).TransformPoint(default).X < shelf.ActualWidth));
                    shelf.ChangeView(0, null, null, true);
                    await UnoVisualEvidence.WaitForAsync(() => new[] { 15738, 28999 }.All(id =>
                        UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().Any(card => card.Anime?.ID == id &&
                            ((Image)card.FindName("CoverImage")).Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { UriSource: { } uri }
                            && uri != ImageCacheHelper.PlaceholderUri)));
                }
                var labels = UnoVisualEvidence.Descendants(extras).OfType<TextBlock>().ToArray();
                foreach (var text in labels.Where(t => t.ActualWidth > 0 && t.Text is "OP" or "ED" or "OST"))
                {
                    var x = text.TransformToVisual(extras).TransformPoint(default).X;
                    Assert.InRange(x + text.ActualWidth, 1, extras.ActualWidth + 1);
                }
                Assert.Contains(labels, t => t.Text == "OST");
                // 单独渲染这两节时补上父页面底色，否则导出的是透明背景。
                extras.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DesktopPageBrush"];
                var relations = (StackPanel)page.FindName("RelatedSection");
                relations.Background = extras.Background;
                await UnoVisualEvidence.CaptureAsync(relations, "relation-tree", $"{visual}-{width}");
                await UnoVisualEvidence.CaptureAsync(extras, "detail-design", $"{visual}-{width}");
                if (url != null && width >= 900)
                {
                    scroll.ChangeView(null, relations.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y, null, true);
                    root.UpdateLayout();
                    var tree = (Grid)page.FindName("RelationTree");
                    var layer = (Canvas)page.FindName("SeriesTravelLayer");
                    AnimeCard Direct(int id, string role) => UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().Single(c =>
                        c.Anime?.ID == id && Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(c).StartsWith(role + "：", StringComparison.Ordinal));
                    foreach (var (ownerId, extraId) in new[] { (28999, 10444), (5306, 2927) })
                    {
                        var owner = Direct(ownerId, "续作");
                        var extra = Direct(extraId, "前作");
                        var offset = extra.TransformToVisual(owner).TransformPoint(default);
                        Assert.InRange(offset.X, 1, owner.ActualWidth);
                        Assert.True(offset.Y > owner.ActualHeight);
                    }
                    var spin = Direct(22161, "衍生作");
                    var side = Direct(30746, "番外");
                    for (var i = 0; i < 2; i++)
                    {
                        scroll.ChangeView(null, relations.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y, null, true);
                        root.UpdateLayout();
                        var origin = spin.TransformToVisual(layer).TransformPoint(default).Y;
                        var sideOrigin = side.TransformToVisual(layer).TransformPoint(default).Y;
                        var peak = 0d;
                        Invoke((Button)page.FindName("SeriesToggle"));
                        root.UpdateLayout();
                        await UnoVisualEvidence.WaitForAsync(() =>
                        {
                            var top = spin.TransformToVisual(layer).TransformPoint(default).Y;
                            var bottom = side.TransformToVisual(layer).TransformPoint(default).Y;
                            peak = Math.Max(peak, Math.Max(Math.Abs(top - origin), Math.Abs(bottom - sideOrigin)));
                            Assert.True(top < bottom, $"toggle={i}, layer={layer.Children.Count}, spin={top}/{spin.IsLoaded}, side={bottom}/{side.IsLoaded}");
                            return layer.Children.Count == 0;
                        });
                        output.WriteLine($"toggle={i}: 衍生作和番外的最大纵向位移 {peak}");
                        if (i == 1) Assert.InRange(peak, 0, 1);
                        Assert.Same(spin, Direct(22161, "衍生作"));
                        Assert.Same(side, Direct(30746, "番外"));
                    }
                }
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ReturningFromASequelPreservesTheSeriesLayoutOnlyForTheSameWork(DesktopVisualStyle visual)
        => DesktopTestTheme.RunAsync(visual, false, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            using var client = new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") };
            var source = new Source();
            var page = fixture.Details(source, client);
            page.Width = 920;
            await page.OnNavigatedToAsync(900);
            try
            {
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                var tree = (Grid)page.FindName("RelationTree");
                var layer = (Canvas)page.FindName("SeriesTravelLayer");
                var toggle = (Button)page.FindName("SeriesToggle");
                await AttachAsync(root, page);
                await ReadyAsync();
                Assert.Equal(7, Cards().Length);
                scroll.ChangeView(null, tree.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y - 80, null, true);
                root.UpdateLayout();
                await ToggleAsync();
                var collapsed = Positions();
                Assert.Equal([900, 901, 904, 905], collapsed.Select(p => p.Id).ToArray());
                Assert.True(Cards().Single(c => c.Anime?.ID == 901).Focus(FocusState.Keyboard));
                new DesktopTestMouse(root).Key(Windows.System.VirtualKey.Enter);
                Assert.Equal(typeof(AnimeDetailPage), fixture.Navigation.Page);
                Assert.Equal(901, fixture.Navigation.Parameter);

                await ReturnAsync();
                Assert.Equal("展开系列关系", toggle.Content);
                Assert.Equal(collapsed, Positions());
                await page.OnNavigatedToAsync(900);
                await ReadyAsync();
                Assert.Equal(collapsed, Positions());

                await ToggleAsync();
                await ReturnAsync();
                Assert.Equal("收起系列关系", toggle.Content);
                Assert.Equal(7, Cards().Length);
                await ToggleAsync();
                await page.OnNavigatedToAsync(800);
                await ReadyAsync();
                Assert.Equal("收起系列关系", toggle.Content);
                Assert.Contains(Cards(), card => card.Anime?.ID == 803);

                AnimeCard[] Cards() => UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().ToArray();
                (int Id, double X)[] Positions() => Cards().OrderBy(c => c.Anime!.ID)
                    .Select(c => (c.Anime!.ID, c.TransformToVisual(tree).TransformPoint(default).X)).ToArray();

                async Task ToggleAsync()
                {
                    Invoke(toggle);
                    await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
                    root.UpdateLayout();
                }

                async Task ReturnAsync()
                {
                    var reads = source.DetailCalls;
                    await DetachAsync(root, page);
                    await AttachAsync(root, page);
                    await ReadyAsync();
                    Assert.Equal(reads + 1, source.DetailCalls);
                }

                async Task ReadyAsync()
                {
                    await page.PendingActivation;
                    await page.PendingSeries;
                    root.UpdateLayout();
                    Assert.Empty(layer.Children);
                    Assert.Equal(Visibility.Visible, toggle.Visibility);
                }
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task SeriesShowsDistantSequelByDefaultAndRestoresOneHopWhenCollapsed()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            using var client = new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            await page.OnNavigatedToAsync(800);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var section = (StackPanel)page.FindName("RelatedSection");
                bool Has(int id) => UnoVisualEvidence.Descendants((Grid)page.FindName("RelationTree")).OfType<AnimeCard>().Any(c => c.Anime?.ID == id);
                await UnoVisualEvidence.WaitForAsync(() => Has(803));
                Assert.True(Has(804));
                var toggle = (Button)page.FindName("SeriesToggle");
                Invoke(toggle);
                Assert.False(Has(803));
                Assert.False(Has(804));
                await UnoVisualEvidence.WaitForAsync(() => Has(801));
                Invoke(toggle);
                await UnoVisualEvidence.WaitForAsync(() => Has(803));
                await page.OnNavigatedToAsync(2);
                Assert.False(Has(803));
                await page.OnNavigatedToAsync(800);
                await UnoVisualEvidence.WaitForAsync(() => Has(803));
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData("Paper", true)]
    [InlineData("Fluent10", true)]
    [InlineData("Fluent11", true)]
    [InlineData("Paper", false)]
    public Task SeriesPostersTravelFromTheirPaintedPositionsAndReverseWithoutReplacingTheCard(string style, bool enabled)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            using var client = new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            await page.OnNavigatedToAsync(800);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingSeries;
                var tree = (Grid)page.FindName("RelationTree");
                var toggle = (Button)page.FindName("SeriesToggle");
                Assert.Equal(Visibility.Visible, toggle.Visibility);
                Assert.Null(tree.RenderTransform);
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                page.Width = 410;
                root.UpdateLayout();
                scroll.ChangeView(null, tree.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y - 80, null, true);
                root.UpdateLayout();
                var layer = Assert.IsType<Canvas>(page.FindName("SeriesTravelLayer"));
                var card = UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().First(c => c.Anime?.ID == 801);
                var old = card.TransformToVisual(layer).TransformPoint(default);
                Invoke(toggle);
                Assert.Equal("展开系列关系", toggle.Content);
                Assert.Equal(1, tree.Opacity);
                Assert.Null(tree.RenderTransform);
                if (enabled)
                {
                    root.UpdateLayout();
                    Assert.Contains(card, UnoVisualEvidence.Descendants(layer).OfType<AnimeCard>());
                    var first = card.TransformToVisual(layer).TransformPoint(default);
                    Assert.InRange(Math.Abs(first.X - old.X) + Math.Abs(first.Y - old.Y), 0, 12);
                    double Moved(Windows.Foundation.Point a, Windows.Foundation.Point b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
                    await UnoVisualEvidence.WaitForAsync(() => Moved(card.TransformToVisual(layer).TransformPoint(default), old) > 14);
                    var atTurn = card.TransformToVisual(layer).TransformPoint(default);
                    Invoke(toggle);
                    root.UpdateLayout();
                    Assert.Contains(card, UnoVisualEvidence.Descendants(layer).OfType<AnimeCard>());
                    Assert.InRange(Moved(card.TransformToVisual(layer).TransformPoint(default), atTurn), 0, 14);
                    await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
                    Assert.Contains(card, UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>());
                }
                else { Assert.Empty(layer.Children); Invoke(toggle); }
                Assert.Equal("收起系列关系", toggle.Content);
                Invoke(toggle);
                var next = page.OnNavigatedToAsync(2);
                Assert.Empty(layer.Children);
                await next; await page.PendingSeries;
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData("Paper")]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    public Task FoldingSeriesAtTheBottomMovesTheViewportWithTheCardsInsteadOfJumpingAtTheEnd(string style)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, () => true);
            await theme.InitializeThemeAsync(root);
            using var client = new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            page.Width = 920;
            await page.OnNavigatedToAsync(800);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingSeries;
                var layer = (Canvas)page.FindName("SeriesTravelLayer");
                var toggle = (Button)page.FindName("SeriesToggle");
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                root.UpdateLayout();
                scroll.ChangeView(null, scroll.ScrollableHeight - 24, null, true);
                root.UpdateLayout();
                double Top() => toggle.TransformToVisual(scroll).TransformPoint(default).Y;
                var before = Top();
                Invoke(toggle);
                root.UpdateLayout();
                // 在裁剪区域每次变化时取样，不依赖测试轮询恰好赶上动画的最后一帧。
                var clip = ((Grid)page.FindName("SeriesStage")).Clip;
                var branch = layer.Children.OfType<StackPanel>().Single(row => row.Children[1] is AnimeCard { Anime.ID: 803 });
                var frames = new List<(double Height, double Alpha, double Top)> { (clip.Rect.Height, branch.Opacity, Top()) };
                var property = Microsoft.UI.Xaml.Media.RectangleGeometry.RectProperty;
                var token = clip.RegisterPropertyChangedCallback(property, (_, _) => frames.Add((clip.Rect.Height, branch.Opacity, Top())));
                try { await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0); }
                finally { clip.UnregisterPropertyChangedCallback(property, token); }
                root.UpdateLayout();
                var after = Top();
                Assert.True(after - before > 80, $"未触发页底收缩：{before}→{after}");
                Assert.True(frames.Any(f => f.Top > before + 10 && f.Top < after - 10)
                    && Math.Abs(frames[^1].Top - after) < 10,
                    $"页底在收尾时跳动：{before} → {string.Join(", ", frames.Select(f => Math.Round(f.Top, 1)))} → {after}");

                var distance = frames[0].Height - frames[^1].Height;
                var steps = frames.Zip(frames.Skip(1), (a, b) => (a.Height - b.Height) / distance).ToArray();
                Assert.True(steps[0] < .10 && steps.Max() < .20,
                    $"收起时起步过急：首帧 {steps[0]:P0}，最大一步 {steps.Max():P0}");
                // 分支靠拢到一半时题注已经相遇，不能等卡片完全堆叠才消失。
                var halfway = frames.First(f => frames[0].Height - f.Height >= distance / 2);
                Assert.InRange(halfway.Alpha, 0, .15);

                // 再展开不能恢复到上一次被页底截掉的滚动目标，更不能抢走用户的新滚动。
                Invoke(toggle);
                root.UpdateLayout();
                Assert.InRange(Math.Abs(Top() - after), 0, 2);
                await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
                Assert.InRange(Math.Abs(Top() - after), 0, 2);
                Invoke(toggle);
                scroll.ChangeView(null, 0, null, true);
                await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
                Assert.Equal(0, scroll.VerticalOffset);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task DepartingSeriesLabelsFadeBeforeStackingAndReverseFromTheirPaintedOpacity()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(settings, null, () => true);
            await theme.InitializeThemeAsync(root);
            using var client = new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            page.Width = 920;
            await page.OnNavigatedToAsync(800);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingSeries;
                var layer = (Canvas)page.FindName("SeriesTravelLayer");
                var tree = (Grid)page.FindName("RelationTree");
                var toggle = (Button)page.FindName("SeriesToggle");
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                root.UpdateLayout();
                scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                root.UpdateLayout();
                var card = UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().Single(c => c.Anime?.ID == 803);
                var body = Assert.IsType<StackPanel>(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(card));
                Invoke(toggle);
                root.UpdateLayout();
                Assert.Contains(body, layer.Children);
                var backdrop = (Border)page.FindName("DetailBackdrop");
                Assert.All(layer.Children.OfType<StackPanel>(), row => Assert.Same(backdrop.Background, row.Background));
                await UnoVisualEvidence.WaitForAsync(() => body.Opacity < .6 || layer.Children.Count == 0);
                var alpha = body.Opacity;
                Assert.InRange(alpha, .001, .6);
                Invoke(toggle);
                root.UpdateLayout();
                Assert.InRange(Math.Abs(body.Opacity - alpha), 0, .01);
                await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
                Assert.Contains(card, UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>());
                Assert.Equal(1, body.Opacity);
                Assert.Null(body.Background);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task TravellingSequelFollowsTheActualSlotWhenTheWindowChangesColumns()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(settings, null, () => true);
            await theme.InitializeThemeAsync(root);
            using var client = new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            page.Width = 410;
            await page.OnNavigatedToAsync(800);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingSeries;
                var tree = (Grid)page.FindName("RelationTree");
                var layer = (Canvas)page.FindName("SeriesTravelLayer");
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                root.UpdateLayout();
                scroll.ChangeView(null, tree.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y - 80, null, true);
                root.UpdateLayout();
                var card = UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().First(c => c.Anime?.ID == 801);
                Windows.Foundation.Point Position() => card.TransformToVisual(layer).TransformPoint(default);
                var start = Position();
                Invoke((Button)page.FindName("SeriesToggle"));
                await UnoVisualEvidence.WaitForAsync(() => Position().Y > start.Y + 15);
                var turn = Position();
                page.Width = 920;
                root.UpdateLayout();
                await UnoVisualEvidence.WaitForAsync(() => Position().Y < turn.Y - 5
                    && UnoVisualEvidence.Descendants(layer).Contains(card));
                // 仍在宽布局中挪动终点，不重建树；卡片应在归位之前就追向改变后的 X。
                tree.Padding = new Thickness(64, 0, 0, 0);
                root.UpdateLayout();
                await UnoVisualEvidence.WaitForAsync(() => Position().X > start.X + 35
                    && UnoVisualEvidence.Descendants(layer).Contains(card));
                await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
                Assert.Contains(card, UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>());
                Assert.True(Math.Abs(Position().Y - start.Y) < 12);
                Assert.Equal(1, card.Opacity);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SeriesBranchesKeepTheirPlacesWithoutResizingThePageEveryFrame(bool checkBranches)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await using var theme = new ThemeService(settings, null, () => true);
            await theme.InitializeThemeAsync(root);
            using var client = new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            page.Width = 920;
            await page.OnNavigatedToAsync(900);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingSeries;
                var tree = (Grid)page.FindName("RelationTree");
                var layer = (Canvas)page.FindName("SeriesTravelLayer");
                var stage = (Grid)page.FindName("SeriesStage");
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                root.UpdateLayout();
                scroll.ChangeView(null, tree.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y - 30, null, true);
                root.UpdateLayout();
                AnimeCard BranchCard(string name) => UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().Single(c =>
                    Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(c) == name);
                var spin = BranchCard("衍生作：外传");
                var side = BranchCard("番外：安齐奥");
                foreach (var collapse in new[] { true, false })
                {
                    var sizes = 0;
                    void Count(object sender, SizeChangedEventArgs args) => sizes++;
                    var start = spin.TransformToVisual(layer).TransformPoint(default);
                    var peak = 0d;
                    stage.SizeChanged += Count;
                    Invoke((Button)page.FindName("SeriesToggle"));
                    root.UpdateLayout();
                    await UnoVisualEvidence.WaitForAsync(() =>
                    {
                        peak = Math.Max(peak, Math.Abs(spin.TransformToVisual(layer).TransformPoint(default).Y - start.Y));
                        return layer.Children.Count == 0;
                    });
                    root.UpdateLayout();
                    stage.SizeChanged -= Count;
                    if (checkBranches)
                    {
                        if (!collapse) Assert.InRange(peak, 0, 1);
                        Assert.Same(spin, BranchCard("衍生作：外传"));
                        Assert.Same(side, BranchCard("番外：安齐奥"));
                        Assert.True(spin.TransformToVisual(side).TransformPoint(default).Y < 0, "衍生作和番外交叉换位");
                    }
                    else
                    {
                        output.WriteLine($"{(collapse ? "收起" : "展开")}：系列区域高度变化 {sizes} 次");
                        Assert.True(sizes <= 3, $"一次切换触发了 {sizes} 次系列区域高度变化");
                    }
                }
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task IndirectSeriesWorksBranchFromTheirActualParentWithoutRepeatingTheMergeTarget()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            using var client = new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            page.Width = 920;
            await page.OnNavigatedToAsync(900);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingSeries;
                var tree = (Grid)page.FindName("RelationTree");
                root.UpdateLayout();
                var cards = UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().ToArray();
                Assert.Equal(new[] { 900, 901, 903, 904, 905, 906, 907 }, cards.Select(c => c.Anime!.ID).Order());
                var owner = cards.Single(c => c.Anime?.ID == 903);
                var extra = cards.Single(c => c.Anime?.ID == 906);
                var nested = cards.Single(c => c.Anime?.ID == 907);
                foreach (var (child, parent) in new[] { (extra, owner), (nested, extra) })
                {
                    var offset = child.TransformToVisual(parent).TransformPoint(default);
                    Assert.InRange(offset.X, 1, parent.ActualWidth);
                    Assert.True(offset.Y >= parent.ActualHeight);
                }
                var merge = Assert.Single(UnoVisualEvidence.Descendants(tree).OfType<Microsoft.UI.Xaml.Shapes.Polyline>());
                Assert.InRange(merge.StrokeThickness, 1.5, 2);
                Assert.InRange(merge.Opacity, .75, .9);
                var branchLines = UnoVisualEvidence.Descendants(tree).OfType<Border>().Where(b =>
                    b.Background == Application.Current.Resources["DesktopMutedBrush"] && b.Child is null).ToArray();
                Assert.Contains(branchLines, b => b.Width == merge.StrokeThickness && b.Opacity == merge.Opacity);
                Assert.Contains(branchLines, b => b.Height == merge.StrokeThickness && b.Opacity == merge.Opacity);
                var from = cards.Single(c => c.Anime?.ID == 904);
                var to = cards.Single(c => c.Anime?.ID == 901);
                var canvas = (Canvas)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(merge);
                var fromPoint = from.TransformToVisual(canvas).TransformPoint(default);
                var toPoint = to.TransformToVisual(canvas).TransformPoint(default);
                Assert.InRange(merge.Points[0].X, fromPoint.X + from.ActualWidth - 1, fromPoint.X + from.ActualWidth + 1);
                Assert.InRange(merge.Points[0].Y, fromPoint.Y, fromPoint.Y + from.ActualHeight);
                Assert.Contains(merge.Points, point => Math.Abs(point.X - toPoint.X) <= 1 &&
                    point.Y > toPoint.Y && point.Y < toPoint.Y + to.ActualHeight);
                Assert.DoesNotContain(UnoVisualEvidence.Descendants(tree).OfType<Button>(), b => b.Flyout != null);
                Assert.True(extra.Focus(FocusState.Keyboard));
                new DesktopTestMouse(root).Key(Windows.System.VirtualKey.Enter);
                Assert.Equal(typeof(AnimeDetailPage), fixture.Navigation.Page);
                Assert.Equal(906, fixture.Navigation.Parameter);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task SeriesRowsSettleAfterResizingAtTheMusicSection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            using var client = new HttpClient(new MusicResponses(longSeries: true)) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            page.Width = 860;
            await page.OnNavigatedToAsync(900);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingSeries;
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                var tree = (Grid)page.FindName("RelationTree");
                var music = (StackPanel)page.FindName("MusicSection");
                root.UpdateLayout();
                var shelves = UnoVisualEvidence.Descendants(tree).OfType<DesktopWheelShelf>().ToArray();
                var first = shelves[0];
                var height = first.ActualHeight;
                var endOffset = first.ScrollableWidth;
                Assert.True(endOffset > 2 * first.ViewportWidth);
                first.ChangeView(endOffset, null, null, true);
                await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(first).OfType<AnimeCard>().Any(c => c.Anime?.ID == 939));
                var last = UnoVisualEvidence.Descendants(first).OfType<AnimeCard>().Single(c => c.Anime?.ID == 939);
                var nearMusic = music.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y;
                foreach (var width in new[] { 800, 760, 830, 860 })
                {
                    page.Width = width;
                    root.UpdateLayout();
                    scroll.ChangeView(null, nearMusic - 380, null, true);
                    await Task.Delay(32);
                    Assert.InRange(first.ActualHeight, height - 1, height + 1);
                    Assert.True(last.IsLoaded);
                }
                var churn = 0;
                foreach (var row in UnoVisualEvidence.Descendants(tree).OfType<ItemsRepeater>())
                {
                    row.ElementPrepared += (_, _) => churn++;
                    row.ElementClearing += (_, _) => churn++;
                }
                await Task.Delay(180);
                Assert.Equal(0, churn);
                Assert.DoesNotContain(UnoVisualEvidence.Descendants(first).OfType<AnimeCard>(), c => c.Anime?.ID == 900);
                first.ChangeView(0, null, null, true);
                await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(first).OfType<AnimeCard>().Any(c => c.Anime?.ID == 900));
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData("Fluent11", true, 800)]
    [InlineData("Fluent10", true, 800)]
    [InlineData("Paper", true, 800)]
    [InlineData("Paper", false, 800)]
    [InlineData("Fluent11", true, 15634)]
    public Task LateSeriesPreservesVisiblePostersAndLeavesUnchangedRelationsAlone(string style, bool motion, int id)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, () => motion);
            await theme.InitializeThemeAsync(root);
            var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var client = new HttpClient(new MusicResponses(holdSeries: reply.Task)) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            page.Width = 410;
            await page.OnNavigatedToAsync(id);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.False(page.PendingSeries.IsCompleted);
                if (id == 800) page.ViewModel.RelatedWorks = [new(801, "续作", "暂定名")];
                var tree = (Grid)page.FindName("RelationTree");
                var layer = (Canvas)page.FindName("SeriesTravelLayer");
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                root.UpdateLayout();
                scroll.ChangeView(null, tree.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y - 80, null, true);
                root.UpdateLayout();
                var card = UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().First(c => c.Anime?.ID != id);
                var first = card.TransformToVisual(scroll).TransformPoint(default);
                Assert.InRange(first.Y, 0, scroll.ViewportHeight);
                if (id == 15634) Assert.True(card.Focus(FocusState.Keyboard));

                reply.SetResult();
                await page.PendingSeries;
                root.UpdateLayout();
                if (id == 15634)
                {
                    Assert.Empty(layer.Children);
                    Assert.Contains(card, UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>());
                    Assert.Equal(FocusState.Keyboard, card.FocusState);
                    return;
                }

                Assert.Equal(Visibility.Visible, ((Button)page.FindName("SeriesToggle")).Visibility);
                if (motion)
                {
                    Assert.Contains(card, UnoVisualEvidence.Descendants(layer).OfType<AnimeCard>());
                    var next = card.TransformToVisual(scroll).TransformPoint(default);
                    Assert.InRange(Math.Abs(next.X - first.X) + Math.Abs(next.Y - first.Y), 0, 12);
                    await UnoVisualEvidence.WaitForAsync(() => layer.Children.Count == 0);
                    Assert.Contains(card, UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>());
                }
                else Assert.Empty(layer.Children);
                var final = UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>().Single(c => c.Anime?.ID == 801);
                Assert.Same(card, final);
                Assert.True(final.TransformToVisual(tree).TransformPoint(default).X > 100);
                Assert.Equal("剧场版", final.Anime!.Title);
                // 两路读取的顺序也可能相反。完整系列已显示时，直接关系不改变当前布局。
                page.ViewModel.RelatedWorks = [new(801, "续作", "剧场版")];
                root.UpdateLayout();
                Assert.Contains(final, UnoVisualEvidence.Descendants(tree).OfType<AnimeCard>());
            }
            finally
            {
                reply.TrySetResult();
                await DetachAsync(root, page);
                await Task.WhenAll(page.PendingOperation, page.PendingSeries);
            }
        });

    private sealed class MusicResponses(bool longSeries = false, Task? holdSeries = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (holdSeries != null && request.RequestUri!.AbsolutePath.EndsWith("/series", StringComparison.Ordinal))
                await holdSeries.WaitAsync(ct);
            var body = request.RequestUri!.AbsolutePath.EndsWith("/15634", StringComparison.Ordinal)
                ? """{"data":{"id":15634,"relatedWorks":[{"id":2,"relation":"sequel","title":"第二季"},{"id":3,"relation":"prequel","title":"前篇"},{"id":4,"relation":"side-story","title":"番外一"},{"id":5,"relation":"side-story","title":"番外二"}],"musicReleases":[{"relation":"opening","title":"勇者","releaseDate":"2023-12"},{"relation":"ending","title":"Anytime Anywhere","credits":[{"role":"artist","label":"演唱","names":["甲","乙"]}]},{"relation":"soundtrack","title":"器乐集","tracks":[{"title":"Instrumental"}]},{"relation":"soundtrack","title":"原声专辑","credits":[{"role":"composer","label":"作曲","names":["丙"]}],"tracks":[{"title":"Blue whistle","disc":1,"position":2}],"listenLinks":[{"platform":"spotify","url":"https://open.spotify.com/album/4jNxD5LWmUuwF72qG8Ekfx"},{"platform":"spotify","url":"https://example.org/not-music"}]}]}}"""
                : """{"data":{"id":1}}""";
            if (request.RequestUri.AbsolutePath == "/v1/works/800")
                body = """{"data":{"id":800,"relatedWorks":[{"id":801,"relation":"sequel","title":"剧场版"}]}}""";
            if (request.RequestUri.AbsolutePath.EndsWith("/series", StringComparison.Ordinal))
                body = request.RequestUri.AbsolutePath == "/v1/works/800/series"
                    ? """{"data":[{"fromId":800,"fromTitle":"本篇","toId":801,"toTitle":"剧场版","relation":"sequel"},{"fromId":801,"fromTitle":"剧场版","toId":803,"toTitle":"最终章","relation":"sequel"},{"fromId":801,"fromTitle":"剧场版","toId":804,"toTitle":"外传","relation":"spin-off"}]}"""
                    : """{"data":[]}""";
            if (request.RequestUri.AbsolutePath == "/v1/works/900")
                body = """{"data":{"id":900,"relatedWorks":[{"id":901,"relation":"sequel","title":"剧场版"},{"id":904,"relation":"side-story","title":"安齐奥"}]}}""";
            if (request.RequestUri.AbsolutePath == "/v1/works/900/series")
                body = """{"data":[{"fromId":900,"fromTitle":"本篇","toId":905,"toTitle":"外传","relation":"spin-off"},{"fromId":900,"fromTitle":"本篇","toId":901,"toTitle":"剧场版","relation":"sequel"},{"fromId":900,"fromTitle":"本篇","toId":904,"toTitle":"安齐奥","relation":"side-story"},{"fromId":901,"fromTitle":"剧场版","toId":903,"toTitle":"最终章","relation":"sequel"},{"fromId":904,"fromTitle":"安齐奥","toId":901,"toTitle":"剧场版","relation":"sequel"},{"fromId":906,"fromTitle":"战车讲座","toId":903,"toTitle":"最终章","relation":"sequel"},{"fromId":906,"fromTitle":"战车讲座","toId":907,"toTitle":"讲座番外","relation":"side-story"}]}""";
            if (longSeries && request.RequestUri.AbsolutePath == "/v1/works/900/series")
            {
                var tail = Enumerable.Range(909, 31).Select(id => System.Text.Json.JsonSerializer.Serialize(new
                {
                    fromId = id == 909 ? 903 : id - 1, fromTitle = "续作", toId = id, toTitle = $"作品{id}", relation = "sequel"
                }));
                body = body[..^2] + "," + string.Join(",", tail) + "]}";
            }
            if (longSeries && request.RequestUri.AbsolutePath == "/v1/works/900")
                body = """{"data":{"id":900,"musicReleases":[{"relation":"opening","title":"主题曲","credits":[{"label":"演唱","names":["甲"]}]}]}}""";
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };
            response.Headers.Add("X-Data-Version", "fixture-v1");
            return response;
        }
    }

    [Fact]
    public Task MineMovesTheSelectedStatusOrTagsAfterItsRead()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            Application.Current.Resources["DesktopSectionMotionStyle"] = "Paper";
            var page = fixture.Mine(new Source());
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var host = (Grid)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent((Grid)page.FindName("TagsPanel"));
                Invoke((Button)page.FindName("TagsNavButton")); await page.PendingRead;
                var t = Assert.IsType<Microsoft.UI.Xaml.Media.CompositeTransform>(host.RenderTransform);
                Assert.True(t.TranslateX > 0);
                Invoke((Button)page.FindName("TagsNavButton")); await page.PendingRead;
                Assert.Same(t, host.RenderTransform);
                var status = Find<Button>(page, b => b.Tag is TrackingStatusSection);
                await UnoVisualEvidence.WaitForAsync(() => host.RenderTransform is null);
                Invoke(status); await page.PendingRead;
                Assert.False(page.ViewModel.IsTagsView);
                Assert.True(((Microsoft.UI.Xaml.Media.CompositeTransform)host.RenderTransform).TranslateX < 0);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(AniMeido.App.Services.DesktopVisualStyle.Fluent10)]
    [InlineData(AniMeido.App.Services.DesktopVisualStyle.Fluent11)]
    [InlineData(AniMeido.App.Services.DesktopVisualStyle.Paper)]
    public Task TagFavoritesUseStateFeedbackWithoutAContextPopupAndKeepKeyboardAccess(AniMeido.App.Services.DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new AniMeido.App.Services.DesktopSettingsStore(fixture);
            await store.SaveAsync(new AniMeido.App.Services.DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Dark" });
            await using var theme = new AniMeido.App.Services.ThemeService(store);
            await theme.InitializeThemeAsync(root);
            var page = fixture.Details(new Source { Tags = (_, _) => Task.FromResult(new List<Tag> { new("旅行") }) });
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var tags = (Panel)page.FindName("TagContainer");
                var button = Find<Button>(tags, item => item.Tag as string == "旅行");
                Assert.Null(button.ContextFlyout);
                Assert.True(button.IsTabStop);
                Assert.Equal(Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden, button.KeyboardAcceleratorPlacementMode);
                Assert.Equal(2, button.KeyboardAccelerators.Count);
                Assert.All(button.KeyboardAccelerators, shortcut => Assert.Same(button, shortcut.ScopeOwner));
                root.UpdateLayout(); await Task.Delay(20);
                Assert.True(button.Focus(FocusState.Keyboard));
                await page.ToggleSavedTagAsync("旅行");
                root.UpdateLayout(); await Task.Delay(20);
                Assert.Same(button, Find<Button>(tags, item => item.Tag as string == "旅行"));
                Assert.Equal(FocusState.Keyboard, button.FocusState);
                Assert.Equal("已收藏", Microsoft.UI.Xaml.Automation.AutomationProperties.GetItemStatus(button));
                Assert.Same(Application.Current.Resources["DesktopButtonStyle"], button.Style);
                Assert.Same(Application.Current.Resources["DesktopSelectedBrush"], button.Background);
                Assert.Same(Application.Current.Resources["DesktopAccentBrush"], button.BorderBrush);
                Invoke(button);
                Assert.Equal(typeof(TagSearchResultPage), fixture.Navigation.Page);
                Assert.Equal("旅行", fixture.Navigation.Parameter);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData(760, 210)]
    [InlineData(1024, 330)]
    public Task DetailHasItsFinalCoverSlotBeforeTheBodyAppears(int width, int expectedHeight)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Details(new Source());
            page.Width = width;
            await page.OnNavigatedToAsync(1);
            var slot = (Border)page.FindName("CoverSection");
            var image = (Image)page.FindName("DetailCoverImage");
            var title = (TextBlock)page.FindName("DetailTitle");
            var archive = (Border)page.FindName("ArchiveSection");
            double? readyHeight = null;
            page.LoadSurface.Ready += (_, _) => readyHeight = slot.ActualHeight;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await UnoVisualEvidence.WaitForAsync(() => readyHeight.HasValue);
                Assert.InRange(readyHeight!.Value, expectedHeight - 1, expectedHeight + 1);
                var before = Positions();
                // 图片迟到或比例不同都不能挤走标题和下面已经可以点的按钮。
                image.Source = new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(160, 240);
                root.UpdateLayout();
                Assert.Equal(before, Positions());
                image.Source = new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(200, 120);
                root.UpdateLayout();
                Assert.Equal(before, Positions());
            }
            finally { await DetachAsync(root, page); await page.PendingActivation; }

            (double Title, double Archive) Positions() => (title.TransformToVisual(page).TransformPoint(default).Y,
                archive.TransformToVisual(page).TransformPoint(default).Y);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task LateDetailTagsDoNotPushTheFollowingSectionsDown(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString() });
            await using var theme = new ThemeService(settings);
            await theme.InitializeThemeAsync(root);
            var tags = new TaskCompletionSource<List<Tag>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Details(new Source { Tags = (_, _) => tags.Task });
            await page.OnNavigatedToAsync(1);
            var section = (StackPanel)page.FindName("TagsSection");
            try
            {
                await AttachAsync(root, page);
                await UnoVisualEvidence.WaitForAsync(() => page.LoadSurface.ReadyTarget != null && section.ActualHeight > 0);
                var before = section.ActualHeight;
                tags.SetResult([new("旅行"), new("青春")]);
                await page.PendingActivation;
                root.UpdateLayout();
                Assert.Equal(2, ((Panel)page.FindName("TagContainer")).Children.Count);
                Assert.InRange(Math.Abs(section.ActualHeight - before), 0, 1);
            }
            finally { tags.TrySetResult([]); await DetachAsync(root, page); await page.PendingActivation; }
        });

    [Fact]
    public Task DetailReleasesItsReadingSurfaceBeforeSupplementaryDataFinishes()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var main = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cast = new TaskCompletionSource<List<CharacterRole>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Details(new Source { Detail = (_, _) => main.Task, Characters = (_, _) => cast.Task });
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page);
                var overlay = (Grid)page.FindName("LoadingOverlay");
                var body = (ScrollViewer)page.FindName("ContentScrollViewer");
                var tracking = (Button)page.FindName("DesktopTrackingButton");
                await UnoVisualEvidence.WaitForAsync(() => overlay.Visibility == Visibility.Visible);
                main.SetResult(Item(1));
                await UnoVisualEvidence.WaitForAsync(() => body.Visibility == Visibility.Visible);
                Assert.False(overlay.Visibility == Visibility.Visible && overlay.IsHitTestVisible);
                Assert.False(tracking.IsEnabled);
                Assert.False(page.PendingActivation.IsCompleted);
                cast.SetResult([]);
                await page.PendingActivation;
                Assert.True(tracking.IsEnabled);
            }
            finally
            {
                main.TrySetResult(null); cast.TrySetResult([]);
                await DetachAsync(root, page); await page.PendingActivation; await page.PendingOperation;
            }
        });

    [Theory]
    [InlineData(49, 640, "—", false)]
    [InlineData(50, 640, "8.2", true)]
    [InlineData(300, 1140, "8.2", false)]
    public Task RatingHelpIsAvailableEvenWhenOnlyPlatformScoresAreShown(
        int votes, int width, string score, bool hasNotice)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var client = new HttpClient(new RatingHandler(votes, votes - 1)) { BaseAddress = new Uri("http://localhost") };
            var page = fixture.Details(new Source(), client);
            page.Width = width;
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var ratings = Find<StackPanel>(page, "RatingsSection");
                Assert.Equal(Visibility.Visible, ratings.Visibility);
                var labels = UnoVisualEvidence.Descendants(ratings).OfType<TextBlock>()
                    .Where(block => block.Visibility == Visibility.Visible).Select(block => block.Text).ToArray();
                Assert.Contains("8.40", labels);
                Assert.Contains(score, labels);
                Assert.Equal(hasNotice, labels.Contains("评分人数较少"));

                var button = Find<Button>(ratings, b => b.Content as string == "评分说明");
                button.StartBringIntoView();
                await UnoVisualEvidence.WaitForAsync(() => button.IsLoaded && button.ActualWidth > 0);
                Assert.True(button.TransformToVisual(ratings).TransformPoint(default).X + button.ActualWidth <= ratings.ActualWidth + 1);
                var help = Assert.IsType<Flyout>(button.Flyout);
                Assert.False(help.IsOpen);
                try
                {
                    Invoke(button);
                    var content = Assert.IsAssignableFrom<FrameworkElement>(help.Content);
                    await UnoVisualEvidence.WaitForAsync(() => help.IsOpen && content.IsLoaded && content.ActualHeight > 0);
                    var text = UnoVisualEvidence.Descendants(content).OfType<TextBlock>()
                        .Where(block => block.ActualHeight > 0).ToArray();
                    Assert.Contains(text, b => b.IsTextSelectionEnabled && b.Text.Contains(CompositeRating.ParameterVersion));
                    var explanation = string.Join(" ", text.Select(block => block.Text));
                    Assert.Contains($"{CompositeRating.LowVoteMinimum} 人", explanation);
                    Assert.Contains($"{CompositeRating.DefaultMinimum} 人", explanation);
                    Assert.Contains("Bangumi", explanation);
                    Assert.Contains("查看日期", explanation);
                }
                finally { help.Hide(); }
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task DetailsDeferNavigationUntilAttached()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source();
            var page = fixture.Details(source);
            await page.OnNavigatedToAsync(1);
            Assert.Equal(0, source.DetailCalls);
            Assert.Null(page.ViewModel.AnimeDetail);
        });

    [Fact]
    public Task DetailsDiscardOldWorkAndTagsWhenNavigationChangesDuringARead()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var delayed = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new Source { Detail = (id, _) => id == 1 ? delayed.Task : Task.FromResult<Anime?>(Item(id)) };
            var page = fixture.Details(source);
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page);
                var previous = page.PendingActivation;
                await page.OnNavigatedToAsync(2);
                delayed.SetResult(Item(1));
                await previous;
                Assert.Equal(2, page.ViewModel.AnimeDetail?.ID);
                Assert.Equal(Visibility.Collapsed, ((Button)page.FindName("OnlinePlayButton")).Visibility);
                Assert.False(page.ViewModel.IsLoading);
                Assert.True(page.ViewModel.HasRatingData);
                var ratings = Assert.IsType<StackPanel>(page.FindName("RatingsSection"));
                Assert.Equal(Visibility.Visible, ratings.Visibility);
                IEnumerable<string> Text() => UnoVisualEvidence.Descendants(ratings).OfType<TextBlock>()
                    .Where(block => block.Visibility == Visibility.Visible).Select(block => block.Text);
                await UnoVisualEvidence.WaitForAsync(() => Text().Contains("MyAnimeList"));
                var labels = Text().ToArray();
                Assert.Contains(page.ViewModel.CompositeRatingText, labels);
                Assert.Contains("Bangumi", labels);
                Assert.Contains("8.1", labels);
                Assert.Contains("12,000", labels);
                Assert.Contains("8.40", labels);
                Assert.Contains("18,000", labels);
                Assert.Equal(2, page.ViewModel.RatingRows.Count);
            }
            finally { delayed.TrySetResult(null); await DetachAsync(root, page); await page.PendingActivation; await page.PendingOperation; }
        });

    [Fact]
    public Task DetachedDetailReloadsCurrentWorkAfterTheOldRequestFinishes()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var delayed = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var source = new Source { Detail = (id, _) => ++calls == 1 ? delayed.Task : Task.FromResult<Anime?>(Item(id) with { Title = "返回后的资料" }) };
            var page = fixture.Details(source);
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page);
                var previous = page.PendingActivation;
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await page.PendingActivation;
                delayed.SetResult(Item(1) with { Title = "离页前的旧资料" });
                await previous;
                Assert.Equal("返回后的资料", page.ViewModel.AnimeDetail?.Title);
                Assert.False(page.ViewModel.IsLoading);
            }
            finally { delayed.TrySetResult(null); await DetachAsync(root, page); await page.PendingActivation; await page.PendingOperation; }
        });

    [Fact]
    public Task MineKeepsSingleAndBatchChangesInOneQueueAndReturnsAfterBothCommit()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var tracking = new TrackingService(fixture.Factory);
            await tracking.SetStatusAsync(1, AnimeTrackingStatus.Watching);
            await tracking.SetStatusAsync(2, AnimeTrackingStatus.Watching);
            var page = fixture.Mine(new Source());
            await AttachAsync(root, page);
            await page.PendingActivation;
            var entries = page.ViewModel.Entries.ToArray();
            Assert.Equal(2, entries.Length);
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                _ = page.ChangeEntriesAsync([entries[0]], AnimeTrackingStatus.PlanToWatch);
                _ = page.ChangeEntriesAsync(entries, AnimeTrackingStatus.Completed);
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingOperation;
                await page.PendingActivation;
                Assert.Equal(AnimeTrackingStatus.Completed, await tracking.GetStatusAsync(1));
                Assert.Equal(AnimeTrackingStatus.Completed, await tracking.GetStatusAsync(2));
                Assert.Empty(page.ViewModel.Entries);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task SavedTagSelectionAndRemovalHaveIndependentKeyboardTargets()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var saved = new SavedTagService(fixture.Factory);
            await saved.SaveTagAsync("科幻");
            await saved.SaveTagAsync("旅行");
            var page = fixture.Mine(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Invoke((Button)page.FindName("TagsNavButton"));
                await page.PendingRead;
                root.UpdateLayout();
                var target = page.ViewModel.TagList.First(tag => !tag.IsSelected).TagName;
                bool CanSelect(Button button) => Equals(button.Tag, target) && button.Content is string;
                await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(page).OfType<Button>().Any(CanSelect));
                var select = Find<Button>(page, CanSelect);
                Assert.True(select.Focus(FocusState.Keyboard));
                var keyboard = new DesktopTestMouse(root);
                keyboard.Key(Windows.System.VirtualKey.Space);
                await page.PendingRead;
                Assert.Equal(target, page.ViewModel.SelectedTag);
                Assert.True(await saved.IsTagSavedAsync(target));
                var other = page.ViewModel.TagList.Single(tag => tag.TagName != target).TagName;
                root.UpdateLayout();
                var remove = Find<Button>(page, button => Equals(button.Tag, other) && button.Content is FontIcon);
                Assert.True(remove.Focus(FocusState.Keyboard));
                keyboard.Key(Windows.System.VirtualKey.Enter);
                await page.PendingOperation;
                Assert.False(await saved.IsTagSavedAsync(other));
                Assert.Equal(target, page.ViewModel.SelectedTag);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task MineFitsPostersAndToolsWhenTheSidebarAndTheWindowChangeWidth()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var tracking = new TrackingService(fixture.Factory);
            for (int id = 1; id <= 16; id++) await tracking.SetStatusAsync(id, AnimeTrackingStatus.Watching);
            var source = new Source { Detail = (id, _) => Task.FromResult<Anime?>(
                Item(id) with { Title = $"一部跨两行显示的作品第{id}季" }) };
            var page = fixture.Mine(source);
            page.Width = 900;
            page.Height = 850;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var grid = (GridView)page.FindName("MineGrid");
                var tools = (Grid)page.FindName("DesktopMineToolbar");
                var search = (AutoSuggestBox)page.FindName("SearchBox");
                var actions = (FrameworkElement)page.FindName("ViewTools");
                var reads = source.DetailCalls;
                foreach (var (width, columns) in new[] { (900, 5), (1140, 6), (640, 3), (804, 4) })
                {
                    page.Width = width;
                    root.UpdateLayout();
                    await UnoVisualEvidence.WaitForAsync(() => grid.ContainerFromIndex(columns) is GridViewItem);
                    root.UpdateLayout();
                    var boxes = Enumerable.Range(0, columns + 1).Select(index =>
                    {
                        var item = (GridViewItem)grid.ContainerFromIndex(index);
                        var card = Assert.Single(UnoVisualEvidence.Descendants(item).OfType<AnimeCard>());
                        var cover = (FrameworkElement)card.FindName("CoverHost");
                        var date = (TextBlock)card.FindName("AirDateText");
                        var p = cover.TransformToVisual(tools).TransformPoint(default);
                        return (p.X, p.Y, Right: p.X + cover.ActualWidth,
                            Bottom: date.TransformToVisual(tools).TransformPoint(default).Y + date.ActualHeight);
                    }).ToArray();
                    Assert.InRange(boxes[0].X, -1, 1);
                    Assert.InRange(boxes[0].Y - tools.ActualHeight, 8, 20);
                    var tail = tools.ActualWidth - boxes[columns - 1].Right;
                    Assert.True(tail is >= -1 and <= 6, $"page {width}, toolbar {tools.ActualWidth}, grid {grid.ActualWidth}, gap {tail}, {grid.ItemsPanelRoot.GetType().Name}: {string.Join(" ", boxes)}");
                    Assert.All(boxes.Take(columns), b =>
                    {
                        Assert.InRange(Math.Abs(b.Y - boxes[0].Y), 0, 1);
                        Assert.True(boxes[columns].Y - b.Bottom >= 10);
                    });
                    var p = actions.TransformToVisual(tools).TransformPoint(default);
                    if (width >= 804) Assert.True(p.X - search.ActualWidth >= 10);
                    else Assert.True(p.Y >= search.ActualHeight);
                    Assert.True(p.X + actions.ActualWidth <= tools.ActualWidth + 1);
                }
                Assert.Equal(reads, source.DetailCalls);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task MineBatchSelectionAndSavedTagNavigationUseTheirActualSurfaces()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new TrackingService(fixture.Factory).SetStatusAsync(1, AnimeTrackingStatus.Watching);
            await new SavedTagService(fixture.Factory).SaveTagAsync("科幻");
            var page = fixture.Mine(new Source());
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                Assert.Equal(Visibility.Visible, ((GridView)page.FindName("MineGrid")).Visibility);
                page.SetBatchMode(true);
                var list = (ListView)page.FindName("MineList");
                list.SelectedItems.Add(Assert.Single(page.ViewModel.Entries));
                Assert.Equal(ListViewSelectionMode.Multiple, list.SelectionMode);
                Assert.True(((Button)page.FindName("BatchRemoveButton")).IsEnabled);
                Invoke((Button)page.FindName("TagsNavButton"));
                await page.PendingRead;
                Assert.Equal(MineView.Tags, page.ViewModel.View);
                Assert.Equal(Visibility.Collapsed, ((Border)page.FindName("BatchBar")).Visibility);
                Assert.Empty(list.SelectedItems);
                Assert.Equal("科幻", Assert.Single(page.ViewModel.TagList).TagName);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OpeningTheArchiveFromAnEmptyEditorOnlyCreatesMissingRecords(bool savedWhileOpen)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archives = new ArchiveService(fixture.Factory);
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1);
            await AttachAsync(root, page);
            try
            {
                await page.PendingActivation;
                Invoke((Button)page.FindName("PersonalArchiveButton"));
                var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
                Assert.Null(await archives.GetArchiveAsync(1));

                if (savedWhileOpen)
                    await archives.SaveArchiveWithTagsAsync(1, "另一端保存的标题", 8.5, "不要覆盖这篇笔记", ["日常"]);
                var before = await archives.GetArchiveAsync(1);
                Invoke(Find<Button>(dialog, button => button.Name == "SecondaryButton"));
                await page.PendingOperation;

                Assert.Equal(typeof(ArchivePage), fixture.Navigation.Page);
                Assert.Equal(1, fixture.Navigation.Parameter);
                var saved = await archives.GetArchiveAsync(1);
                Assert.NotNull(saved);
                if (savedWhileOpen)
                {
                    Assert.Equal(before, saved);
                    Assert.Equal("日常", Assert.Single(await archives.GetAnimeTagsAsync(1)));
                }
                else
                {
                    Assert.Equal(page.ViewModel.AnimeDetail!.Title, saved.TitleSnapshot);
                    Assert.Null(saved.PersonalRating);
                    Assert.Empty(saved.SummaryNote);
                }
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task PersonalArchiveCommitsRatingNoteAndTagsAfterConfirmedSaveAndLeave()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1); await AttachAsync(root, page); await page.PendingActivation;
            var edit = (Button)page.FindName("PersonalArchiveButton");
            Invoke(edit);
            var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
            var fields = Assert.IsType<StackPanel>(dialog.Content);
            fields.Children.OfType<NumberBox>().Single().Value = 8.5;
            fields.Children.OfType<TextBox>().First().Text = "科幻，旅行";
            fields.Children.OfType<TextBox>().Last().Text = "一起走过的故事";
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await Task.Delay(20);
                Assert.False(page.PendingOperation.IsCompleted);
                Assert.False(edit.IsEnabled);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingOperation; await page.PendingActivation;
                var archive = new ArchiveService(fixture.Factory);
                var saved = await archive.GetArchiveAsync(1);
                Assert.Equal(8.5, saved!.PersonalRating);
                Assert.Equal("一起走过的故事", saved.SummaryNote);
                Assert.Equal(new[] { "旅行", "科幻" }.Order(), (await archive.GetAnimeTagsAsync(1)).Order());
                Assert.True(((Button)page.FindName("PersonalArchiveButton")).IsEnabled);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task InvalidRatingPreservesTheDraftForCorrectionAndRetry()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1);
            await AttachAsync(root, page);
            try
            {
                await page.PendingActivation;
                Invoke((Button)page.FindName("PersonalArchiveButton"));
                var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
                var fields = Assert.IsType<StackPanel>(dialog.Content).Children;
                var rating = fields.OfType<NumberBox>().Single();
                rating.Value = 8.3;
                fields.OfType<TextBox>().First().Text = "草稿标签";
                fields.OfType<TextBox>().Last().Text = "不要丢掉这段笔记";
                var save = Find<Button>(dialog, button => button.Name == "PrimaryButton");
                Invoke(save);

                await UnoVisualEvidence.WaitForAsync(() => !dialog.IsLoaded
                    || fields.OfType<TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text.Contains("半分")));
                Assert.True(dialog.IsLoaded);
                Assert.Null(await archive.GetArchiveAsync(1));
                Assert.True(save.IsEnabled);
                rating.Value = 8.5;
                Invoke(save);
                await page.PendingOperation;

                var saved = await archive.GetArchiveAsync(1);
                Assert.Equal(8.5, saved!.PersonalRating);
                Assert.Equal("不要丢掉这段笔记", saved.SummaryNote);
                Assert.Equal("草稿标签", Assert.Single(await archive.GetAnimeTagsAsync(1)));
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task ATagFailureRollsBackTheWholePersonalArchiveEdit()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.SaveArchiveWithTagsAsync(1, "作品1", 6, "原笔记", ["原标签"]);
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1); await AttachAsync(root, page); await page.PendingActivation;
            using (var connection = await fixture.Factory.OpenAsync())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "CREATE TRIGGER reject_tag BEFORE INSERT ON anime_personal_tags BEGIN SELECT RAISE(ABORT, 'fixture tag failure'); END";
                await command.ExecuteNonQueryAsync();
            }
            try
            {
                Invoke((Button)page.FindName("PersonalArchiveButton"));
                var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
                var fields = Assert.IsType<StackPanel>(dialog.Content);
                fields.Children.OfType<NumberBox>().Single().Value = 9;
                fields.Children.OfType<TextBox>().First().Text = "新标签";
                fields.Children.OfType<TextBox>().Last().Text = "新笔记";
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await UnoVisualEvidence.WaitForAsync(() => !dialog.IsLoaded
                    || fields.Children.OfType<TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text.Contains("重试")));
                Assert.True(dialog.IsLoaded);
                Assert.Equal("新笔记", fields.Children.OfType<TextBox>().Last().Text);
                Assert.Equal("新标签", fields.Children.OfType<TextBox>().First().Text);
                Assert.Equal(9, fields.Children.OfType<NumberBox>().Single().Value);
                Assert.True(dialog.IsPrimaryButtonEnabled);
                var saved = await archive.GetArchiveAsync(1);
                Assert.Equal(6, saved!.PersonalRating);
                Assert.Equal("原笔记", saved.SummaryNote);
                Assert.Equal("原标签", Assert.Single(await archive.GetAnimeTagsAsync(1)));
                dialog.Hide();
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task CharacterCardsRemainHorizontalAndUseTheSelectedActorsNavigation()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source { Characters = (_, _) => Task.FromResult(Enumerable.Range(1, 20)
                .Select(id => new CharacterRole(id, $"角色{id}", null, null, [new VoiceActor(100 + id, $"配音{id}", null)])).ToList()) };
            var page = fixture.Details(source);
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; root.UpdateLayout();
                var cards = (ItemsRepeater)page.FindName("CharacterPanel");
                Assert.Equal(Orientation.Horizontal, Assert.IsType<StackLayout>(cards.Layout).Orientation);
                Invoke(Assert.IsType<Button>(cards.TryGetElement(0)));
                Assert.Equal(typeof(PersonSearchResultPage), fixture.Navigation.Page);
                Assert.Equal((101, "配音1"), fixture.Navigation.Parameter);
                Assert.Equal(Visibility.Visible, ((StackPanel)page.FindName("CharacterSection")).Visibility);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task SavingASavedTagSurvivesLeaveAndRepeatedInputKeepsOneMutation()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Details(new Source { Tags = (_, _) => Task.FromResult(new List<Tag> { new("旅行") }) });
            await page.OnNavigatedToAsync(1); await AttachAsync(root, page); await page.PendingActivation;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                _ = page.ToggleSavedTagAsync("旅行");
                await page.ToggleSavedTagAsync("旅行");
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page); await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation;
                Assert.True(await new SavedTagService(fixture.Factory).IsTagSavedAsync("旅行"));
                Assert.Single(((StackPanel)page.FindName("TagContainer")).Children);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task ATrackingSaveCannotChangeTheNextWorksStatus()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1); await AttachAsync(root, page); await page.PendingActivation;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                _ = page.ChangeTrackingAsync(AnimeTrackingStatus.Completed);
                _ = page.OnNavigatedToAsync(2);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation;
                Assert.Equal(AnimeTrackingStatus.Completed, await new TrackingService(fixture.Factory).GetStatusAsync(1));
                Assert.Equal(2, page.ViewModel.AnimeDetail?.ID);
                Assert.Equal(AnimeTrackingStatus.None, page.ViewModel.CurrentStatus);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task MineRejectsLateDetailsFromItsPreviousVisit()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new TrackingService(fixture.Factory).SetStatusAsync(1, AnimeTrackingStatus.Watching);
            var delayed = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var source = new Source { Detail = (id, _) => ++calls == 1 ? delayed.Task : Task.FromResult<Anime?>(Item(id) with { Title = "当前作品" }) };
            var page = fixture.Mine(source);
            try
            {
                await AttachAsync(root, page);
                while (source.DetailCalls == 0) await Task.Delay(10);
                var previous = page.PendingActivation;
                await DetachAsync(root, page); await AttachAsync(root, page); await page.PendingActivation;
                delayed.SetResult(Item(1) with { Title = "旧作品" });
                await previous;
                Assert.Equal("当前作品", Assert.Single(page.ViewModel.Entries).Anime.Title);
                Assert.False(page.ViewModel.IsLoading);
            }
            finally { delayed.TrySetResult(null); await DetachAsync(root, page); await page.PendingActivation; }
        });
}
