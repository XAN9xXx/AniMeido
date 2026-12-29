using System.Collections.Specialized;
using System.Runtime.InteropServices.WindowsRuntime;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.App.Services;
using AniMeido.Plugin.Base;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using AniMeido.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Xunit;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopSearchPageTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ParticipantCardsWrapWithCaptionsBelowArtAndCompactMissingArt(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var settings = new DesktopSettingsStore(fixture.Paths);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Dark" });
            await using var theme = new ThemeService(settings);
            await theme.InitializeThemeAsync(root);
            using var art = new CachedImage(true, 96, 64);
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                ((ComboBox)page.FindName("SearchKind")).SelectedIndex = 1;
                page.Participants.Items.Add(new(1, "有图", "", art.Url));
                page.Participants.Items.Add(new(2, "无图", "", null));
                var host = (Grid)page.FindName("ParticipantHost");
                Button? Card(int id) => DescendantsAndSelf<Button>(host).FirstOrDefault(b => b.Tag is ParticipantNameResult p && p.Id == id);
                Image Avatar(Button card) => DescendantsAndSelf<Image>(card).Single(i => i.Name == "ParticipantAvatar");
                double Top(FrameworkElement e) => e.TransformToVisual(host).TransformPoint(default).Y;
                double Left(FrameworkElement e) => e.TransformToVisual(host).TransformPoint(default).X;
                await UnoVisualEvidence.WaitForAsync(() => Card(2) is not null && Card(1) is { } card && Avatar(card).ActualWidth > 0);
                var portrait = Card(1)!;
                var plain = Card(2)!;
                foreach (var button in new[] { portrait, plain })
                {
                    Assert.Contains(DescendantsAndSelf<FontIcon>(button), icon => icon.Glyph == "\uE76C" && icon.ActualWidth > 0);
                    Assert.True(button.UseSystemFocusVisuals);
                }
                var image = Avatar(portrait);
                var bitmap = Assert.IsType<Microsoft.UI.Xaml.Media.Imaging.BitmapImage>(image.Source);
                Assert.Equal(new Uri(art.Path), bitmap.UriSource);
                Assert.True(Top(DescendantsAndSelf<TextBlock>(portrait).Single(b => b.Text == "有图")) >= Top(image) + image.ActualHeight);
                Assert.True(portrait.ActualHeight > portrait.ActualWidth);
                Assert.True(Left(plain) >= Left(portrait) + portrait.ActualWidth);
                Assert.True(plain.ActualHeight < portrait.ActualHeight / 2);
                Assert.Equal(0, Avatar(plain).ActualWidth);
                host.Width = portrait.ActualWidth + 25;
                await UnoVisualEvidence.WaitForAsync(() => Card(1) is { } first && Card(2) is { } second && Top(second) >= Top(first) + first.ActualHeight);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, 993, 720, 12)]
    [InlineData(DesktopVisualStyle.Fluent11, 993, 720, 0)]
    [InlineData(DesktopVisualStyle.Fluent10, 993, 591, 12)]
    [InlineData(DesktopVisualStyle.Fluent10, 703, 591, 12)]
    [InlineData(DesktopVisualStyle.Paper, 703, 470, 12)]
    [InlineData(DesktopVisualStyle.Paper, 703, 591, 0)]
    public Task SearchLoadMoreIsFullyReachableAtTheEndOfEachBatch(DesktopVisualStyle visual, int width, int height, int local)
        => DesktopTestTheme.RunAsync(visual, visual != DesktopVisualStyle.Paper, async root =>
        {
            var offsets = new List<int>();
            var next = NewCompletion();
            var titles = Enumerable.Range(1, 65).Select(id => Item(id, $"灯塔 第{id}部")).ToList();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Detail = (id, _) => Task.FromResult<Anime?>(Item(id, $"灯塔 本地{id}")),
                Search = async (_, offset, token) =>
                {
                    offsets.Add(offset);
                    if (offset > 0) await next.Task.WaitAsync(token);
                    var batch = titles.Skip(offset).Take(20).ToList();
                    return (batch, titles.Count, offset + batch.Count);
                },
            });
            var tracking = new TrackingService(fixture.Factory);
            for (var id = 1; id <= local; ++id) await tracking.SetStatusAsync(id, AnimeTrackingStatus.Watching);
            var page = fixture.SearchPage();
            page.Width = width;
            page.Height = height;
            page.HorizontalAlignment = HorizontalAlignment.Left;
            page.VerticalAlignment = VerticalAlignment.Top;
            var layout = (Grid)page.FindName("SearchResultsLayout");
            var grid = (GridView)page.FindName("ResultGrid");
            var wide = width > 900;
            if (wide)
            {
                // 离屏宿主固定 960 宽；用实际宽屏状态布局 1190 宽的窗口去掉侧栏后的工作区。
                var state = VisualStateManager.GetVisualStateGroups(layout).Single().States.Single(s => s.Name == "SearchWide");
                Assert.IsType<AdaptiveTrigger>(state.StateTriggers.Single()).MinWindowWidth = 900;
            }
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                ((AutoSuggestBox)page.FindName("SearchBox")).Text = "灯塔";
                await page.SearchAsync("灯塔");
                await UnoVisualEvidence.WaitForAsync(() => layout.RenderTransform == null && grid.ActualHeight > 0);
                Assert.Equal(wide ? 1 : 0, Grid.GetColumn(grid));
                Assert.Equal(local, page.ViewModel.LocalMatches.Count);
                var viewer = DescendantsAndSelf<ScrollViewer>(grid).First();
                var button = DescendantsAndSelf<Button>(grid).Single(b => b.Content as string == "加载更多");
                var top = viewer.TransformToVisual(page).TransformPoint(default).Y;
                Assert.InRange(viewer.ViewportHeight, 120, page.ActualHeight - top + 1);
                if (local > 0)
                {
                    var list = (ListView)page.FindName("LocalMatchesList");
                    Assert.True(list.ActualHeight >= 80);
                    Assert.True(list.TransformToVisual(page).TransformPoint(default).Y + list.ActualHeight <= (wide ? page.ActualHeight : top));
                    Assert.True(DescendantsAndSelf<ScrollViewer>(list).First().ScrollableHeight > 0);
                    Assert.Contains(DescendantsAndSelf<TextBlock>(list), label => label.Text == "追番中" && label.ActualHeight > 0);
                }
                var mouse = new DesktopTestMouse(root);
                foreach (var count in new[] { 20, 40, 60 })
                {
                    await UnoVisualEvidence.WaitForAsync(() =>
                    {
                        if (viewer.ScrollableHeight <= 0) return false;
                        if (Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight) > 1)
                        {
                            viewer.ChangeView(null, viewer.ScrollableHeight, null, true);
                            return false;
                        }
                        return grid.ContainerFromIndex(count - 1) is GridViewItem { IsLoaded: true } && button.ActualHeight > 0;
                    });
                    var y = button.TransformToVisual(page).TransformPoint(default).Y;
                    var edge = top + viewer.ViewportHeight;
                    Assert.True(y >= top && y + button.ActualHeight + 12 <= Math.Min(page.ActualHeight, edge),
                        $"Footer: n={count}, y={y}, button={button.ActualHeight}, page={page.ActualHeight}, grid={grid.ActualHeight}, " +
                        $"viewer edge={edge}, viewport={viewer.ViewportHeight}, scroll={viewer.VerticalOffset}/{viewer.ScrollableHeight}.");
                    mouse.Click(button);
                    if (count == 20)
                    {
                        Assert.True(page.ViewModel.IsLoadingMore);
                        Assert.False(button.IsEnabled);
                        next.SetResult();
                    }
                    await UnoVisualEvidence.WaitForAsync(() => page.ViewModel.Results.Count == Math.Min(count + 20, titles.Count));
                    root.UpdateLayout();
                    if (count == 20)
                    {
                        var readingPosition = viewer.VerticalOffset;
                        Assert.True(readingPosition > 0);
                        await DetachAsync(root, page);
                        await AttachAsync(root, page);
                        await page.PendingActivation;
                        root.UpdateLayout();
                        Assert.InRange(Math.Abs(viewer.VerticalOffset - readingPosition), 0, 1);
                    }
                }
                Assert.Equal(new[] { 0, 20, 40, 60 }, offsets);
                Assert.Equal(titles.Select(a => a.ID), page.ViewModel.Results.Select(e => e.Anime.ID));
                Assert.Equal(Visibility.Collapsed, button.Visibility);
            }
            finally { next.TrySetResult(); await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    public Task SearchResultsFillTheirRowAndKeepTheSelectedCountReadable(DesktopVisualStyle visual, bool dark)
        => DesktopTestTheme.RunAsync(visual, dark, async root =>
        {
            var reads = 0;
            var titles = Enumerable.Range(1, 20)
                .Select(id => Item(id, id % 2 == 0 ? "夏日观测站" : "我在银河边缘开的最后一家旧书店")
                    with { MediaFormat = id % 3 == 0 ? AnimeMediaFormat.Movie : AnimeMediaFormat.Television }).ToList();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Search = (_, _, _) => { reads++; return Task.FromResult((titles, titles.Count, titles.Count)); },
            });
            var page = fixture.SearchPage();
            page.Width = 900;
            page.Height = 820;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                ((AutoSuggestBox)page.FindName("SearchBox")).Text = "夏日";
                await page.SearchAsync("夏日");
                var grid = (GridView)page.FindName("ResultGrid");
                var form = (Border)page.FindName("SearchFormHost");
                await UnoVisualEvidence.WaitForAsync(() => ((Grid)page.FindName("SearchResultsLayout")).RenderTransform is null);
                await UnoVisualEvidence.WaitForAsync(() => DescendantsAndSelf<ToggleButton>(grid)
                    .Any(b => b.IsLoaded && b.Tag is PastSeasonFormatChip && b.IsChecked == true));
                foreach (var (width, columns) in new[] { (900, 5), (680, 3), (1110, 6) })
                {
                    page.Width = width;
                    root.UpdateLayout();
                    await UnoVisualEvidence.WaitForAsync(() => grid.ContainerFromIndex(columns) is GridViewItem { IsLoaded: true });
                    root.UpdateLayout();
                    await UnoVisualEvidence.CaptureAsync(page, "catalog", $"search-{visual}-{width}");
                    var covers = Enumerable.Range(0, columns + 1).Select(i =>
                    {
                        var card = Assert.Single(DescendantsAndSelf<AnimeCard>((GridViewItem)grid.ContainerFromIndex(i)));
                        var cover = (FrameworkElement)card.FindName("CoverHost");
                        var p = cover.TransformToVisual(form).TransformPoint(default);
                        return (p.X, p.Y, Right: p.X + cover.ActualWidth, Height: card.ActualHeight);
                    }).ToArray();
                    Assert.InRange(Math.Abs(covers[0].X), 0, 1);
                    Assert.InRange(form.ActualWidth - covers[columns - 1].Right, -1, 6);
                    Assert.All(covers.Take(columns), cover => Assert.InRange(Math.Abs(cover.Y - covers[0].Y), 0, 1));
                    Assert.True(covers[columns].Y - covers[0].Y >= covers[0].Height + 10);
                }
                var active = DescendantsAndSelf<ToggleButton>(grid)
                    .Single(b => b.Tag is PastSeasonFormatChip && b.IsChecked == true);
                Assert.Equal(DesktopElementRole.UnderlinedSection, DesktopElementAppearance.GetRole(active));
                var template = visual == DesktopVisualStyle.Paper ? "DesktopToggleButtonTemplate" : "DesktopWindowsSectionTabTemplate";
                Assert.Same(Application.Current.Resources[template], active.Template);
                var count = DescendantsAndSelf<TextBlock>(active).Single(b => b.Text == "20");
                Assert.Equal(1, count.Opacity);
                Assert.Equal(((SolidColorBrush)active.Foreground).Color, ((SolidColorBrush)count.Foreground).Color);
                Assert.Equal(1, reads);
                var votes = (CheckBox)page.FindName("IncludeLowVotes");
                var sort = (ComboBox)page.FindName("SortComboBox");
                var top = sort.TransformToVisual(form).TransformPoint(default).Y;
                Assert.Equal(Visibility.Collapsed, votes.Visibility);
                sort.SelectedIndex = 1;
                await UnoVisualEvidence.WaitForAsync(() => votes.Visibility == Visibility.Visible);
                root.UpdateLayout();
                Assert.InRange(Math.Abs(sort.TransformToVisual(form).TransformPoint(default).Y - top), 0, 1);
                sort.SelectedIndex = 0;
                await UnoVisualEvidence.WaitForAsync(() => votes.Visibility == Visibility.Collapsed);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task SearchFormAndLandingHaveVisibleWidthAndTheButtonSubmits(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var queries = new List<string>();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Search = (query, _, _) => { queries.Add(query); return Task.FromResult((new List<Anime> { Item(1, "合成作品") }, 1, 1)); },
            });
            var settings = new DesktopSettingsStore(fixture.Paths);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Dark", FontStyle = "Serif" });
            await using var theme = new ThemeService(settings);
            await theme.InitializeThemeAsync(root);
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                await NextFrameAsync();
                var box = (AutoSuggestBox)page.FindName("SearchBox");
                Assert.True(box.ActualWidth > 200, $"搜索框宽度为 {box.ActualWidth}");
                Assert.True(Assert.Single(DescendantsAndSelf<TextBox>(box)).ActualWidth > 200);
                Assert.True(((FrameworkElement)((ScrollViewer)page.FindName("LandingScroll")).Content).ActualWidth > 200);
                var scope = (ComboBox)page.FindName("SearchKind");
                Assert.Equal("人物与制作方", ((ComboBoxItem)scope.Items[1]).Content);
                Assert.Equal(0, scope.SelectedIndex);
                scope.SelectedIndex = 1;
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ParticipantHost")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((Grid)page.FindName("WorkHost")).Visibility);
                await page.SearchAsync("人物");
                Assert.Empty(queries);
                scope.SelectedIndex = 0;
                box.Text = "合成作品";
                DesktopTestPages.Invoke(DescendantsAndSelf<Button>(page).Single(button => button.Content as string == "搜索"));
                await WaitForLoadAsync(() => page.ViewModel.Results.Count > 0);
                Assert.Equal("合成作品", Assert.Single(queries));
                Assert.Equal(1, Assert.Single(page.ViewModel.Results).Anime.ID);
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("SearchResultsLayout")).Visibility);
                var grid = (GridView)page.FindName("ResultGrid");
                await UnoVisualEvidence.WaitForAsync(() => grid.ContainerFromIndex(0) is GridViewItem item
                    && DescendantsAndSelf<AnimeCard>(item).Any());
                var container = (GridViewItem)grid.ContainerFromIndex(0);
                var card = Assert.Single(DescendantsAndSelf<AnimeCard>(container));
                Assert.True(card.IsTabStop);
                foreach (var state in new[] { "PointerOver", "Pressed" })
                {
                    VisualStateManager.GoToState(container, state, false);
                    root.UpdateLayout();
                    for (var parent = VisualTreeHelper.GetParent(card); parent != null; parent = VisualTreeHelper.GetParent(parent))
                    {
                        var background = parent switch
                        {
                            Border border => border.Background,
                            Panel panel => panel.Background,
                            ContentPresenter presenter => presenter.Background,
                            Control control => control.Background,
                            _ => null,
                        };
                        Assert.True(background is null or SolidColorBrush { Color.A: 0 },
                            $"{state}: {parent.GetType().Name} 不应在卡片外绘制背景");
                        if (parent == container) break;
                    }
                }
            }
            finally { await DetachAsync(root, page); await page.PendingActivation; }
        });

    [Fact]
    public Task SubmittingADifferentTitleStartsBothResultListsAtTheTop()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var titles = Enumerable.Range(1, 20).Select(id => Item(id, $"灯塔 第{id}部")).ToList();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Detail = (id, _) => Task.FromResult<Anime?>(Item(id, $"灯塔 本地{id}")),
                Search = (_, _, _) => Task.FromResult((titles, titles.Count, titles.Count)),
            });
            var tracking = new TrackingService(fixture.Factory);
            for (var id = 1; id <= 12; ++id) await tracking.SetStatusAsync(id, AnimeTrackingStatus.Watching);
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var box = (AutoSuggestBox)page.FindName("SearchBox");
                var results = (Grid)page.FindName("SearchResultsLayout");
                box.Text = "灯塔";
                await page.SearchAsync(box.Text);
                await UnoVisualEvidence.WaitForAsync(() => results.RenderTransform is null);
                root.UpdateLayout();
                var local = (ListView)page.FindName("LocalMatchesList");
                var remote = (GridView)page.FindName("ResultGrid");
                var left = DescendantsAndSelf<ScrollViewer>(local).First();
                var right = DescendantsAndSelf<ScrollViewer>(remote).First();
                await UnoVisualEvidence.WaitForAsync(() => left.ScrollableHeight > 100 && right.ScrollableHeight > 100);
                left.ChangeView(null, left.ScrollableHeight, null, true);
                right.ChangeView(null, right.ScrollableHeight, null, true);
                await UnoVisualEvidence.WaitForAsync(() => left.VerticalOffset > 100 && right.VerticalOffset > 100);
                var offsets = (left.VerticalOffset, right.VerticalOffset);

                await page.SearchAsync(" 灯塔 ");
                root.UpdateLayout();
                Assert.Equal(offsets, (left.VerticalOffset, right.VerticalOffset));
                Assert.Null(results.RenderTransform);
                box.Text = "灯";
                new DesktopTestMouse(root).Click(DescendantsAndSelf<Button>(page).Single(b => b.Content as string == "搜索"));
                await UnoVisualEvidence.WaitForAsync(() => page.ViewModel.Query == "灯" && !page.ViewModel.IsSearching);
                root.UpdateLayout();
                Assert.Equal(12, local.Items.Count);
                Assert.Equal(20, remote.Items.Count);
                Assert.Equal((0d, 0d), (left.VerticalOffset, right.VerticalOffset));
                Assert.Null(results.RenderTransform);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task SubmittingADifferentParticipantStartsAtTheTopEvenWhenBothBatchesFitTheSameRows()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var page = fixture.SearchPage();
            page.Width = 620;
            page.Height = 470;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                ((ComboBox)page.FindName("SearchKind")).SelectedIndex = 1;
                var host = (Grid)page.FindName("ParticipantHost");
                var viewer = DescendantsAndSelf<ScrollViewer>(host).First();
                await SubmitAsync("灯塔");
                await UnoVisualEvidence.WaitForAsync(() => host.RenderTransform is null && viewer.ScrollableHeight > 100);
                viewer.ChangeView(null, viewer.ScrollableHeight, null, true);
                root.UpdateLayout();
                var offset = viewer.VerticalOffset;
                Assert.True(offset > 100);

                await SubmitAsync(" 灯塔 ");
                Assert.Equal(offset, viewer.VerticalOffset);
                await SubmitAsync("灯");
                Assert.Equal(0, viewer.VerticalOffset);
                Assert.Null(host.RenderTransform);

                async Task SubmitAsync(string name)
                {
                    ((AutoSuggestBox)page.FindName("SearchBox")).Text = name;
                    await page.SearchAsync(name);
                    // 同一帧发布等量的纯文字结果，避免头像请求和等待期间列表短暂清空。
                    for (var id = 1; id <= 45; ++id)
                        page.Participants.Items.Add(new(id, $"{name} 人物{id}", "", null));
                    await Task.Yield();
                    root.UpdateLayout();
                }
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task SearchMovesBetweenLandingAndResultsWithoutReplayingForAnotherQuery()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            { Search = (_, _, _) => Task.FromResult((new List<Anime> { Item(1, "作品") }, 1, 1)) });
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            Application.Current.Resources["DesktopSectionMotionStyle"] = "Paper";
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var box = (AutoSuggestBox)page.FindName("SearchBox");
                var results = (Grid)page.FindName("SearchResultsLayout");
                box.Text = "第一部";
                var query = page.SearchAsync(box.Text);
                Assert.IsType<CompositeTransform>(results.RenderTransform);
                await query;
                await UnoVisualEvidence.WaitForAsync(() => results.RenderTransform is null);
                await page.SearchAsync("第二部");
                Assert.Null(results.RenderTransform);
                box.Text = "";
                await UnoVisualEvidence.WaitForAsync(() => ((ScrollViewer)page.FindName("LandingScroll")).RenderTransform is CompositeTransform { TranslateX: < 0 });
                Assert.Null(box.RenderTransform);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData("Paper")]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    public Task SwitchingSearchKindsMidFlightDoesNotRestartTheBodyAcrossTheForm(string style)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            Application.Current.Resources["DesktopSectionMotionStyle"] = style;
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var scope = (ComboBox)page.FindName("SearchKind");
                var people = (Grid)page.FindName("ParticipantHost");
                var works = (Grid)page.FindName("WorkHost");
                scope.SelectedIndex = 1;
                var start = Read(people);
                await UnoVisualEvidence.WaitForAsync(() => people.RenderTransform != null && Read(people) != start);
                var before = Read(people);
                scope.SelectedIndex = 0;
                Assert.Equal(before, Read(works));
                Assert.Null(people.RenderTransform);
                Assert.Null(scope.RenderTransform);
                Assert.Equal(1, people.Opacity);
                await UnoVisualEvidence.WaitForAsync(() => works.RenderTransform == null);
                Assert.Equal(1, works.Opacity);
                Assert.True(page.ViewModel.IsLanding);
            }
            finally { await DetachAsync(root, page); }

            static (double, double, double, double) Read(Grid host)
            {
                var t = Assert.IsType<CompositeTransform>(host.RenderTransform);
                return (t.TranslateX, t.TranslateY, t.ScaleX, host.Opacity);
            }
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task SearchReturnResumesOnlyLocalDetailsAndKeepsTheRemoteOutcome(bool switchKind, bool offline)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var budget = TimeSpan.FromSeconds(5);
            var started = NewCompletion();
            var oldDetail = NewCompletion<Anime?>();
            var detailCalls = 0;
            var remoteCalls = 0;
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Detail = (id, _) =>
                {
                    if (Interlocked.Increment(ref detailCalls) != 1)
                        return Task.FromResult<Anime?>(Item(id, "灯塔 本地"));
                    started.TrySetResult();
                    return oldDetail.Task;
                },
                Search = (_, _, _) =>
                {
                    ++remoteCalls;
                    return offline
                        ? Task.FromException<(List<Anime>, int, int)>(new HttpRequestException("offline"))
                        : Task.FromResult((new List<Anime> { Item(2, "灯塔 远程") }, 1, 1));
                },
            });
            var tracking = new TrackingService(fixture.Factory);
            await tracking.SetStatusAsync(1, AnimeTrackingStatus.Following);
            var page = fixture.SearchPage();
            var model = page.ViewModel;
            Task search = Task.CompletedTask;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var box = (AutoSuggestBox)page.FindName("SearchBox");
                box.Text = "灯塔";
                search = page.SearchAsync(box.Text);
                await started.Task.WaitAsync(budget);
                await WaitForLoadAsync(() => offline ? model.IsError : model.Results.Count == 1);
                Assert.True(model.IsSearching);
                Assert.False(search.IsCompleted);

                if (switchKind)
                {
                    var kind = (ComboBox)page.FindName("SearchKind");
                    kind.SelectedIndex = 1;
                    Assert.False(model.IsSearching);
                    kind.SelectedIndex = 0;
                    await WaitForLoadAsync(() => !model.IsSearching && model.LocalMatches.Count == 1);
                }
                else
                {
                    await DetachAsync(root, page);
                    Assert.False(model.IsSearching);
                    await tracking.SetStatusAsync(1, AnimeTrackingStatus.Completed);
                    await AttachAsync(root, page);
                    await page.PendingActivation.WaitAsync(budget);
                }

                Assert.Equal("灯塔 本地", Assert.Single(model.LocalMatches).Anime.Title);
                oldDetail.SetResult(Item(1, "灯塔 旧答复"));
                await search.WaitAsync(budget);

                Assert.False(model.IsSearching);
                Assert.Equal(2, detailCalls);
                Assert.Equal(1, remoteCalls);
                var match = Assert.Single(model.LocalMatches);
                Assert.Equal("灯塔 本地", match.Anime.Title);
                Assert.Equal(switchKind ? AnimeTrackingStatus.Following : AnimeTrackingStatus.Completed, match.Status);
                Assert.Same(match, Assert.Single(((ListView)page.FindName("LocalMatchesList")).Items));
                var results = (GridView)page.FindName("ResultGrid");
                Assert.Equal(offline, model.IsError);
                if (offline)
                {
                    Assert.Empty(results.Items);
                    Assert.Contains("offline", model.ErrorMessage);
                    Assert.Contains(DescendantsAndSelf<TextBlock>(results), text => text.Text == model.ErrorMessage);
                }
                else
                {
                    var result = Assert.Single(model.Results);
                    Assert.Equal(2, result.Anime.ID);
                    Assert.Same(result, Assert.Single(results.Items));
                }
            }
            finally
            {
                oldDetail.TrySetResult(null);
                await DetachAsync(root, page);
                await Task.WhenAll(search, page.PendingActivation).WaitAsync(budget);
            }
        });

    [Fact]
    public Task ClearingTheActualSearchBoxRejectsTheLateReplyAndKeepsTheRecentQuery()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var reply = NewCompletion<(List<Anime>, int, int)>();
            var entered = NewCompletion();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Search = (_, _, _) => { entered.TrySetResult(); return reply.Task; },
            });
            var page = fixture.SearchPage();
            Task search = Task.CompletedTask;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var box = (AutoSuggestBox)page.FindName("SearchBox");
                box.Text = "合成作品";
                search = page.SearchAsync(box.Text);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                box.Text = string.Empty;
                await WaitForAsync(() => page.ViewModel.IsLanding);
                reply.TrySetResult(([Item(1, "迟到作品")], 1, 1));
                await search;
                Assert.True(page.ViewModel.IsLanding);
                Assert.Empty(page.ViewModel.Results);
                Assert.Contains("合成作品", page.ViewModel.RecentSearches);
                Assert.False(page.ViewModel.IsError);
            }
            finally
            {
                reply.TrySetResult(([], 0, 0));
                await search;
                await DetachAsync(root, page);
                await page.PendingActivation;
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, 60)]
    [InlineData(DesktopVisualStyle.Fluent10, 20)]
    [InlineData(DesktopVisualStyle.Paper, 60)]
    public Task KeyboardSortPublishesOnlyTheFinalSearchOrderAndPaintsItAtOnce(DesktopVisualStyle visual, int count)
        => DesktopTestTheme.RunAsync(visual, false, async root =>
        {
            var reads = new List<int>();
            var titles = Enumerable.Range(1, 65).Select(id => Item(id, $"灯塔 第{id}部") with
            {
                Score = 3 + id * .1,
                AirDate = new DateOnly(2021, 1, 1).AddDays(count == 20 ? id : -id)
            }).ToList();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Search = (_, offset, _) =>
                {
                    reads.Add(offset);
                    var batch = titles.Skip(offset).Take(20).ToList();
                    return Task.FromResult((batch, titles.Count, offset + batch.Count));
                }
            });
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                ((AutoSuggestBox)page.FindName("SearchBox")).Text = "灯塔";
                await page.SearchAsync("灯塔");
                var grid = (GridView)page.FindName("ResultGrid");
                var sort = (ComboBox)page.FindName("SortComboBox");
                var entries = page.ViewModel.Results;
                var changes = new List<NotifyCollectionChangedAction>();
                entries.CollectionChanged += (_, args) => changes.Add(args.Action);
                for (var loaded = 20; loaded < count; loaded += 20)
                    await page.ViewModel.LoadMoreAsync();
                Assert.Equal(count - 20, changes.Count);
                Assert.All(changes, action => Assert.Equal(NotifyCollectionChangedAction.Add, action));
                await UnoVisualEvidence.WaitForAsync(() => ((Grid)page.FindName("SearchResultsLayout")).RenderTransform is null
                    && grid.ContainerFromIndex(0) is GridViewItem { ActualHeight: > 0 });
                var viewer = DescendantsAndSelf<ScrollViewer>(grid).First();
                var mouse = new DesktopTestMouse(root);
                Assert.True(sort.Focus(FocusState.Keyboard));
                await SortAsync(VirtualKey.Down, SearchSortKey.Score, reverse: true);
                // 20 条时日期和评分顺序相同：切换键不应重建列表。
                await SortAsync(VirtualKey.Down, SearchSortKey.AirDate, reverse: count == 20);
                await SortAsync(VirtualKey.Up, SearchSortKey.Score, reverse: true);

                changes.Clear();
                viewer.ChangeView(null, 640, null, true);
                await UnoVisualEvidence.WaitForAsync(() => Math.Abs(viewer.VerticalOffset - 640) < 1);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                Assert.Equal(640, viewer.VerticalOffset, 1);
                Assert.Empty(changes);
                Assert.Equal(Enumerable.Range(0, count / 20).Select(i => i * 20), reads);

                async Task SortAsync(VirtualKey key, SearchSortKey expected, bool reverse)
                {
                    var ordered = titles.Take(count).ToArray();
                    if (reverse) Array.Reverse(ordered);
                    var same = entries.Select(e => e.Anime).SequenceEqual(ordered);
                    changes.Clear();
                    mouse.Key(key);
                    var edges = await CountSearchCardEdgesAsync(grid, sort);
                    Assert.Equal(expected, page.ViewModel.SortKey);
                    Assert.Same(entries, page.ViewModel.Results);
                    Assert.Same(sort, FocusManager.GetFocusedElement(root.XamlRoot!));
                    Assert.Equal(ordered, entries.Select(e => e.Anime));
                    Assert.True(changes.Count == (same ? 0 : 1) && edges > 100,
                        $"{count} 部按 {expected} 排序：通知 {changes.Count} 次，其中 Move {changes.Count(c => c == NotifyCollectionChangedAction.Move)} 次，首帧正文轮廓 {edges}");
                    Assert.Equal(0, viewer.VerticalOffset, 1);
                    var first = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0));
                    Assert.Equal(ordered[0].ID, Assert.Single(DescendantsAndSelf<AnimeCard>(first)).Anime?.ID);
                }
            }
            finally { await DetachAsync(root, page); await page.PendingActivation; }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [Trait("Category", "Mechanism")]
    public Task SearchKeepsCoversUntilChangedResultsCanPaint(DesktopVisualStyle visual, bool filter)
        => WithCachedSearchAsync(visual, async (root, page, _) =>
        {
            var grid = (GridView)page.FindName("ResultGrid");
            var layout = (Grid)page.FindName("SearchResultsLayout");
            var sort = (ComboBox)page.FindName("SortComboBox");
            var mouse = new DesktopTestMouse(root);
            var original = layout.Children.Count;
            var first = page.ViewModel.Results[0].Anime.ID;
            var before = await CachedImage.BluePixelsAsync(layout);
            if (filter)
                mouse.Click(Chip(AnimeMediaFormat.Movie));
            else
            {
                Assert.True(sort.Focus(FocusState.Keyboard));
                mouse.Key(VirtualKey.Down);
                Assert.Equal(SearchSortKey.Score, page.ViewModel.SortKey);
                Assert.Same(sort, FocusManager.GetFocusedElement(root.XamlRoot!));
            }
            // 不先强制布局或等图片解码，采样和用户看到的同一块结果区。
            var after = await CachedImage.BluePixelsAsync(layout);
            Assert.True(before > 30_000 && after > before / 3, $"筛选={filter}，切换首帧封面面积 {before} → {after}");
            Assert.NotEqual(first, page.ViewModel.Results[0].Anime.ID);
            Assert.Equal(page.ViewModel.Results[0].Anime.ID, FirstCard(grid).Anime?.ID);

            // 筛选和排序都在随列表滚动的页头内，旧画面仍在时也要能点到。
            Assert.Equal(original + 1, layout.Children.Count);
            var target = Chip(filter ? AnimeMediaFormat.Television : AnimeMediaFormat.Movie);
            await UnoVisualEvidence.WaitForAsync(() => target.IsLoaded);
            mouse.Click(target);
            Assert.Equal(filter ? AnimeMediaFormat.Television : AnimeMediaFormat.Movie, page.ViewModel.SelectedFormat);
            await UnoVisualEvidence.WaitForAsync(() => layout.Children.Count == original && HasDecodedCover(grid));
            Assert.Equal(page.ViewModel.Results[0].Anime.ID, FirstCard(grid).Anime?.ID);
            Assert.True(await CachedImage.BluePixelsAsync(grid) > 30_000);

            ToggleButton Chip(AnimeMediaFormat format) => DescendantsAndSelf<ToggleButton>(grid)
                .Single(button => button.Tag is PastSeasonFormatChip chip && chip.Format == format);
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [Trait("Category", "Mechanism")]
    public Task DelayedScoreSearchHoldsOnlyPublishedPostersAndKeepsLowVoteFilterAndRetryUsable(bool fail, bool allLowVotes)
        => WithCachedSearchAsync(DesktopVisualStyle.Fluent11, async (root, page, release) =>
        {
            var grid = (GridView)page.FindName("ResultGrid");
            var layout = (Grid)page.FindName("SearchResultsLayout");
            var model = page.ViewModel;
            var original = layout.Children.Count;
            var first = model.Results[0];
            var before = await CachedImage.BluePixelsAsync(layout);
            var mouse = new DesktopTestMouse(root);

            ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 1;
            root.UpdateLayout();
            Assert.True(model.IsSearching);
            Assert.Equal(original, layout.Children.Count);
            Assert.Same(first, model.Results[0]);
            Assert.True(Assert.Single(DescendantsAndSelf<ProgressRing>(layout), ring => ring.IsActive).ActualHeight < 24);
            release.SetResult();
            await UnoVisualEvidence.WaitForAsync(() => !model.IsSearching);
            Assert.Equal(fail, model.IsError);
            if (fail)
            {
                Assert.Equal(original, layout.Children.Count);
                Assert.Equal(first, model.Results[0]);
                var retry = DescendantsAndSelf<Button>(grid).Single(b => b.Content as string == "重试");
                await UnoVisualEvidence.WaitForAsync(() => retry.ActualHeight > 0);
                mouse.Click(retry);
                await UnoVisualEvidence.WaitForAsync(() => !model.IsSearching && !model.IsError);
                Assert.Equal(SearchSortKey.Match, model.SortKey);
                return;
            }

            Assert.Equal(SearchSortKey.Score, model.SortKey);
            Assert.Equal(allLowVotes, model.HasNoResults);
            Assert.Equal(allLowVotes ? 0 : 19, model.Results.Count);
            var after = await CachedImage.BluePixelsAsync(layout);
            if (allLowVotes)
            {
                Assert.Equal(original, layout.Children.Count);
                Assert.True(after < before / 10, $"评分筛选无结果，仍显示旧图：{before} → {after}");
            }
            else
                Assert.True(after > before / 3, $"异步评分结果首帧：{before} → {after}");

            var votes = (CheckBox)page.FindName("IncludeLowVotes");
            Assert.Equal(Visibility.Visible, votes.Visibility);
            mouse.Click(votes);
            await UnoVisualEvidence.WaitForAsync(() => model.IncludeLowVotes && !model.IsSearching && model.Results.Count == 20);
            await UnoVisualEvidence.WaitForAsync(() => layout.Children.Count == original && HasDecodedCover(grid));
            Assert.False(model.HasNoResults);
            Assert.Equal(model.Results[0].Anime.ID, FirstCard(grid).Anime?.ID);
        }, (covers, release) => new SortResponses(fail, covers, release, allLowVotes));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public Task SearchLetsTheMouseWheelTakeOverAsSoonAsTheOrderChanges(bool afterLayerLoaded)
        => WithCachedSearchAsync(DesktopVisualStyle.Paper, async (root, page, _) =>
        {
            var grid = (GridView)page.FindName("ResultGrid");
            var viewer = DescendantsAndSelf<ScrollViewer>(grid).First();
            Assert.True(viewer.ScrollableHeight > 0);
            var layout = (Grid)page.FindName("SearchResultsLayout");
            var original = layout.Children.Count;
            ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 1;
            Assert.Equal(0, viewer.VerticalOffset);
            Assert.Equal(original + 1, layout.Children.Count);
            if (afterLayerLoaded)
            {
                var layer = Assert.IsType<Border>(layout.Children[^1]);
                await UnoVisualEvidence.WaitForAsync(() => layer.IsLoaded && layer.ActualHeight > 0);
                Assert.Equal(original + 1, layout.Children.Count);
            }
            var mouse = new DesktopTestMouse(root);
            mouse.MoveTo(FirstCard(grid), 50, 60);
            mouse.Wheel(-120);
            Assert.Equal(original, layout.Children.Count);
            Assert.True(grid.ItemsPanelRoot.IsHitTestVisible);
            Assert.True(((UIElement)grid.Footer).IsHitTestVisible);
            await UnoVisualEvidence.WaitForAsync(() => viewer.VerticalOffset > 0);
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task NewSearchReplacesThePreviousCardsWithLoadingAndThenEmpty()
        => WithCachedSearchAsync(DesktopVisualStyle.Fluent11, async (root, page, release) =>
        {
            var layout = (Grid)page.FindName("SearchResultsLayout");
            var original = layout.Children.Count;
            var before = await CachedImage.BluePixelsAsync(layout);
            ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 2;
            Assert.Equal(SearchSortKey.AirDate, page.ViewModel.SortKey);
            var search = page.SearchAsync("查无此作");
            Assert.True(page.ViewModel.IsSearching);
            Assert.False(page.ViewModel.HasNoResults);
            Assert.Equal(original, layout.Children.Count);
            var pending = await CachedImage.BluePixelsAsync(layout);
            Assert.True(before > 30_000 && pending < before / 10, $"提交新查询仍可见旧封面：{before} → {pending}");
            var ring = Assert.Single(DescendantsAndSelf<ProgressRing>(layout), item => item.IsActive);
            var edges = await CountSearchCardEdgesAsync((GridView)page.FindName("ResultGrid"), (ComboBox)page.FindName("SortComboBox"));
            Assert.True(ring.ActualHeight >= 24 && edges > 50, $"新查询首帧加载环高度：{ring.ActualHeight}，页头以下轮廓：{edges}");
            release.SetResult();
            await search;
            root.UpdateLayout();
            Assert.True(page.ViewModel.HasNoResults);
            Assert.Contains(DescendantsAndSelf<TextBlock>(layout), label => label.Text == page.ViewModel.EmptyText && label.ActualHeight > 0);
            Assert.DoesNotContain(DescendantsAndSelf<ProgressRing>(layout), ring => ring.IsActive);
        });

    private static AnimeCard FirstCard(GridView grid)
        => Assert.Single(DescendantsAndSelf<AnimeCard>(Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0))));

    private static bool HasDecodedCover(GridView grid)
        => DescendantsAndSelf<Image>(grid).Count(i => i.Name == "CoverImage" && i.Source is BitmapImage { PixelWidth: > 0 }) >= 4;

    private static Task WithCachedSearchAsync(DesktopVisualStyle visual, Func<Grid, GlobalSearchPage, TaskCompletionSource, Task> check,
        Func<CachedImage[], Task, HttpMessageHandler>? metadata = null)
        => DesktopTestTheme.RunAsync(visual, false, async root =>
        {
            var covers = Enumerable.Range(0, 20).Select(_ => new CachedImage(false, 172, 258)).ToArray();
            var titles = covers.Select((cover, index) => Item(cover.Id, $"灯塔 {index}") with
            {
                CoverURL = cover.Url, Score = 3 + index * .25, AirDate = new DateOnly(2021, 1, 1).AddDays(index),
                MediaFormat = index < 10 ? AnimeMediaFormat.Television : AnimeMediaFormat.Movie,
            }).ToList();
            var release = NewCompletion();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Search = async (query, _, token) =>
                {
                    if (query == "灯塔") return (titles, titles.Count, titles.Count);
                    await release.Task.WaitAsync(token);
                    return ([], 0, 0);
                },
            });
            using var client = metadata == null ? null : new HttpClient(metadata(covers, release.Task));
            var page = fixture.SearchPage(client == null ? null : MetadataDataSource.Create(client,
                new CacheService(fixture.Factory), NullLogger<MetadataDataSource>.Instance));
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                ((AutoSuggestBox)page.FindName("SearchBox")).Text = "灯塔";
                await page.SearchAsync("灯塔");
                if (metadata == null) await page.ViewModel.SelectFormatAsync(AnimeMediaFormat.Television);
                var grid = (GridView)page.FindName("ResultGrid");
                await UnoVisualEvidence.WaitForAsync(() => ((Grid)page.FindName("SearchResultsLayout")).RenderTransform is null && HasDecodedCover(grid));
                await check(root, page, release);
            }
            finally
            {
                release.TrySetResult();
                await DetachAsync(root, page);
                foreach (var cover in covers) cover.Dispose();
            }
        });

    private static async Task<int> CountSearchCardEdgesAsync(GridView grid, ComboBox sort)
    {
        // 只看排序栏以下的卡片区，不强制布局，防止把仍有标题的空白列表当作已就绪。
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(grid);
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        var start = sort.TransformToVisual(grid).TransformPoint(default).Y + sort.ActualHeight + 20;
        var top = (int)(start * bitmap.PixelHeight / grid.ActualHeight);
        var edges = 0;
        for (var y = top; y < bitmap.PixelHeight - 12; ++y)
        for (var x = 24; x < bitmap.PixelWidth - 24; ++x)
        {
            var i = (y * bitmap.PixelWidth + x) * 4;
            if (Math.Abs(pixels[i] - pixels[i - 4]) > 32 || Math.Abs(pixels[i + 3] - pixels[i - 1]) > 32) ++edges;
        }
        return edges;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetadataSortOnlyPublishesAfterSuccessAndMayChangeTheCount(bool fail)
    {
        await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
        using var client = new HttpClient(new SortResponses(fail));
        var source = MetadataDataSource.Create(client, new CacheService(fixture.Factory), NullLogger<MetadataDataSource>.Instance);
        var vm = fixture.SearchModel(source);
        await vm.SearchAsync("灯塔");
        var entries = vm.Results;
        var original = entries.ToArray();
        Assert.Equal(20, entries.Count);
        var changes = new List<NotifyCollectionChangedAction>();
        entries.CollectionChanged += (_, args) => changes.Add(args.Action);
        await vm.SetSortAsync(SearchSortKey.Score);
        Assert.Same(entries, vm.Results);
        Assert.Equal(fail, vm.IsError);
        if (fail)
        {
            Assert.Equal(SearchSortKey.Match, vm.SortKey);
            Assert.Equal(original, entries);
            Assert.Empty(changes);
            return;
        }
        Assert.Equal(SearchSortKey.Score, vm.SortKey);
        Assert.Equal(Enumerable.Range(1, 19).Reverse(), entries.Select(e => e.Anime.ID));
        Assert.Equal("灯塔19", entries[0].MatchedName);
        Assert.Equal(NotifyCollectionChangedAction.Reset, Assert.Single(changes));
        changes.Clear();
        await vm.SetSortAsync(SearchSortKey.AirDate);
        Assert.Equal(Enumerable.Range(1, 20), entries.Select(e => e.Anime.ID));
        Assert.Equal(NotifyCollectionChangedAction.Reset, Assert.Single(changes));
        changes.Clear();
        vm.CancelPendingSearch();
        await vm.ResumePendingSearchAsync();
        Assert.Empty(changes);
    }

    private sealed class SortResponses(bool fail, CachedImage[]? covers = null, Task? release = null, bool allLowVotes = false) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int Key(int id) => covers?[id - 1].Id ?? id;
            var ids = Enumerable.Range(1, 20);
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/search/brief" && release != null) await release.WaitAsync(ct);
            var reject = fail && path == "/v1/search/brief";
            object body = path switch
            {
                "/v1/version" => new { data = new { search = new { searchVersion = "test", completeWorkSort = true } } },
                "/v1/search" => new { searchVersion = "test", total = 20, items = ids.Select(id => new { id = Key(id) }) },
                "/v1/works" => new { total = 20, items = ids.Select(id => new { id = Key(id), format = "tv",
                    names = new[] { new { kind = "main", lang = "ja", text = $"灯塔{id}" } } }) },
                "/v1/search/brief" when reject => new { code = "full_sort_unavailable" },
                "/v1/search/brief" => new { searchVersion = "test", complete = true, total = 20, items = ids.Select(id => new
                {
                    id = Key(id), matchedName = $"灯塔{id}", mainNames = new { ja = $"灯塔{id}" }, firstDate = "2020-01-01", format = "tv",
                    ratings = new[] { new { platform = "bangumi", score = id / 2.0, votes = allLowVotes || id == 20 ? 100 : 500 } }
                }) },
                _ => throw new InvalidOperationException(path)
            };
            var response = new HttpResponseMessage(reject ? System.Net.HttpStatusCode.UnprocessableEntity : System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body))
            };
            response.Headers.Add("X-Data-Version", "fixture-v1");
            return response;
        }
    }

    [Fact]
    public Task SearchResultTemplateKeepsItsTypedAnimeAndMatchedName()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var page = fixture.SearchPage();
            var entry = new PastSeasonEntry(Item(7, "作品标题"), AnimeTrackingStatus.Following)
            { MatchedName = "匹配到的别名很长时也不应挤宽当前海报或下一列" };
            var presenter = new ContentPresenter
            {
                Content = entry, DataContext = entry,
                ContentTemplate = (DataTemplate)page.Resources["ResultCardTemplate"],
            };
            await AttachAsync(root, presenter);
            root.UpdateLayout();
            var card = Assert.Single(DescendantsAndSelf<AnimeCard>(presenter));
            Assert.Same(entry.Anime, card.Anime);
            Assert.Equal("作品标题", ((TextBlock)card.FindName("TitleText")).Text);
            var alias = Assert.Single(DescendantsAndSelf<TextBlock>(presenter), text => text.Text == entry.MatchedName && text.ActualHeight > 0);
            Assert.Equal(card.ActualWidth, alias.ActualWidth);
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task TagPublishesItsFirstResultsOnlyOnceAcrossAReturn()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var reply = NewCompletion<List<Anime>>();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var page = fixture.TagPage(fixture.TagViewModel((_, _, _, _) => reply.Task));
            var ready = 0;
            page.LoadSurface.Ready += (_, _) => ++ready;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Null(page.LoadSurface.ReadyTarget);
                var loading = page.OnNavigatedToAsync("科幻");
                Assert.Null(page.LoadSurface.ReadyTarget);
                reply.SetResult([Item(1, "首批作品")]);
                await loading;
                Assert.Same(page.FindName("ResultGrid"), page.LoadSurface.ReadyTarget);
                await page.PendingFavorite;
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
                Assert.Equal(1, ready);
            }
            finally
            {
                reply.TrySetResult([]);
                await page.PendingActivation;
                await DetachAsync(root, page);
                await page.PendingFavorite;
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public Task PersonRevealsReadableRowsBeforeTheLastWorkAndSettlesEmptyOrFailedResults(bool fail)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var last = NewCompletion<Anime?>();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Works = (id, _) => id == 1
                    ? Task.FromResult(Enumerable.Range(1, 5).Select(i => new PersonWork(i, $"作品 {i}", "配音")).ToList())
                    : fail ? Task.FromException<List<PersonWork>>(new IOException("合成错误")) : Task.FromResult(new List<PersonWork>()),
                Detail = (id, _) => id == 5 ? last.Task : Task.FromResult<Anime?>(Item(id, $"作品 {id}")),
            });
            var page = fixture.PersonPage();
            try
            {
                await AttachAsync(root, page);
                var loading = page.OnNavigatedToAsync((1, "首批人物"));
                var overlay = (Grid)page.FindName("LoadingOverlay");
                await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(page.LoadSurface.ReadyTarget, page.FindName("ResultScroller"))
                    && overlay.Visibility == Visibility.Collapsed);
                Assert.NotEmpty(page.ViewModel.Results);
                Assert.False(loading.IsCompleted);
                last.SetResult(Item(5, "末项"));
                await loading;

                await page.OnNavigatedToAsync((2, "另一位人物"));
                await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(page.FindName("ResultCount"), page.LoadSurface.ReadyTarget)
                    && overlay.Visibility == Visibility.Collapsed);
                Assert.Empty(page.ViewModel.Results);
                Assert.False(((ProgressRing)page.FindName("LoadingRing")).IsActive);
                Assert.False(string.IsNullOrWhiteSpace(((TextBlock)page.FindName("ResultCount")).Text));
            }
            finally
            {
                last.TrySetResult(null);
                await page.PendingActivation;
                await DetachAsync(root, page);
            }
        });

    [Fact]
    public Task TagReturnKeepsTheSelectedYearsSortAndPage()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var queries = 0;
            var vm = fixture.TagViewModel((_, _, _, _) =>
            {
                ++queries;
                return Task.FromResult(Enumerable.Range(1, 25).Select(id => Item(id, $"作品 {id}")).ToList());
            });
            var page = fixture.TagPage(vm);
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("科幻");
                await page.PendingFavorite;
                ((ComboBox)page.FindName("SortSelector")).SelectedIndex = 1;
                vm.NextPage();
                Assert.Equal(20, vm.CurrentOffset);
                await DetachAsync(root, page);
                await page.OnNavigatedToAsync("科幻");
                await AttachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
                Assert.Equal(1, queries);
                Assert.Equal(20, vm.CurrentOffset);
                Assert.Equal(1, ((ComboBox)page.FindName("SortSelector")).SelectedIndex);
                Assert.Equal("2 / 2", ((TextBlock)page.FindName("PageInfo")).Text);
                Assert.False(((ProgressRing)page.FindName("LoadingRing")).IsActive);
            }
            finally { await DetachAsync(root, page); await Task.WhenAll(page.PendingActivation, page.PendingFavorite); }
        });

    [Fact]
    public Task TagFavoriteDisablesTheButtonUntilTheWriteFinishesAndKeepsItsStateOnFailure()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var page = fixture.TagPage(fixture.TagViewModel((_, _, _, _) => Task.FromResult(new List<Anime>())));
            Task writing = Task.CompletedTask;
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("科幻");
                await page.PendingFavorite;
                using var connection = await fixture.Factory.OpenAsync();
                using var transaction = connection.BeginTransaction();
                var button = (Button)page.FindName("FavoriteTagButton");
                (Windows.Foundation.Point, double) Position()
                {
                    root.UpdateLayout();
                    return (button.TransformToVisual(page).TransformPoint(default), button.ActualWidth);
                }
                var before = Position();
                DesktopTestPages.Invoke(button);
                await UnoVisualEvidence.WaitForAsync(() => !button.IsEnabled);
                writing = page.PendingFavorite;
                Assert.False(writing.IsCompleted);
                Assert.False(button.IsEnabled);
                Assert.Equal("收藏标签", button.Content);
                transaction.Rollback();
                await writing.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(await fixture.SavedTags.IsTagSavedAsync("科幻"));
                Assert.Equal("已收藏", button.Content);
                Assert.True(button.IsEnabled);
                Assert.Equal(before, Position());

                using var command = connection.CreateCommand();
                command.CommandText = "DROP TABLE saved_tags";
                await command.ExecuteNonQueryAsync();
                DesktopTestPages.Invoke(button);
                await UnoVisualEvidence.WaitForAsync(() => ((TextBlock)page.FindName("FavoriteMessage")).Text.Length > 0);
                await page.PendingFavorite;
                Assert.Equal("已收藏", button.Content);
                Assert.Equal("收藏未能更改，请重试。", ((TextBlock)page.FindName("FavoriteMessage")).Text);
                Assert.True(button.IsEnabled);
                Assert.Equal(before, Position());
            }
            finally { await writing; await DetachAsync(root, page); }
        });

    [Fact]
    public Task ChangingTagsClearsTheOldSavedCaptionBeforeItsRemovalCompletes()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            await fixture.SavedTags.SaveTagAsync("科幻");
            var page = fixture.TagPage(fixture.TagViewModel((_, _, _, _) => Task.FromResult(new List<Anime>())));
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("科幻");
                await page.PendingFavorite;
                var button = (Button)page.FindName("FavoriteTagButton");
                Assert.Equal("已收藏", button.Content);
                using (var connection = await fixture.Factory.OpenAsync())
                using (var transaction = connection.BeginTransaction())
                {
                    DesktopTestPages.Invoke(button);
                    Assert.False(page.PendingFavorite.IsCompleted);
                    _ = page.OnNavigatedToAsync("冒险");
                    Assert.Contains(Descendants(page).OfType<TextBlock>()
                        .SelectMany(block => block.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>()), run => run.Text == "冒险");
                    Assert.False(button.IsEnabled);
                    Assert.Equal("收藏标签", button.Content);
                }
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
                Assert.True(button.IsEnabled);
                Assert.Equal("收藏标签", button.Content);
                Assert.False(await fixture.SavedTags.IsTagSavedAsync("科幻"));
            }
            finally
            {
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
                await DetachAsync(root, page);
            }
        });

    [Fact]
    public Task TagFavoriteRetryReadsTheStoredValueWithoutTogglingItOrReloadingTheResults()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            await fixture.SavedTags.SaveTagAsync("科幻");
            using var connection = await fixture.Factory.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE saved_tags RENAME TO unavailable_tags";
            await command.ExecuteNonQueryAsync();
            var queries = 0;
            var page = fixture.TagPage(fixture.TagViewModel((_, _, _, _) =>
            {
                ++queries;
                return Task.FromResult(new List<Anime> { Item(42, "作品") });
            }));
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("科幻");
                await page.PendingFavorite;
                var result = Assert.Single(page.ViewModel.Items);
                var button = (Button)page.FindName("FavoriteTagButton");
                var message = (TextBlock)page.FindName("FavoriteMessage");
                Assert.Equal("重试", button.Content);
                Assert.True(button.IsEnabled);
                Assert.Equal("收藏状态读取失败", message.Text);

                command.CommandText = "ALTER TABLE unavailable_tags RENAME TO saved_tags";
                await command.ExecuteNonQueryAsync();
                DesktopTestPages.Invoke(button);
                await UnoVisualEvidence.WaitForAsync(() => Equals(button.Content, "已收藏"));
                await page.PendingFavorite;
                Assert.True(button.IsEnabled);
                Assert.Empty(message.Text);
                Assert.True(await fixture.SavedTags.IsTagSavedAsync("科幻"));
                Assert.Same(result, Assert.Single(page.ViewModel.Items));
                Assert.Equal(1, queries);
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingFavorite;
            }
        });

    [Fact]
    public Task SwitchingPersonRejectsTheOldReplyAndRendersTheNewYearGroup()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var oldReply = NewCompletion<List<PersonWork>>();
            var entered = NewCompletion();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Works = (id, _) =>
                {
                    if (id == 1) { entered.TrySetResult(); return oldReply.Task; }
                    return Task.FromResult(new List<PersonWork> { new(7, "作品 7", "配音", AirDate: new DateOnly(2026, 7, 1)) });
                },
            });
            var page = fixture.PersonPage();
            Task old = Task.CompletedTask;
            try
            {
                await AttachAsync(root, page);
                old = page.OnNavigatedToAsync((1, "旧人物"));
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await page.OnNavigatedToAsync((2, "新人物"));
                oldReply.TrySetResult([new(1, "旧作品", "配音")]);
                await old;
                await WaitForAsync(() => DescendantsAndSelf<AnimeCard>(page).Any(card => card.Anime != null));
                root.UpdateLayout();
                Assert.Equal("声优作品：新人物", ((TextBlock)page.FindName("TitleBlock")).Text);
                Assert.Equal(7, Assert.Single(page.ViewModel.Results).ID);
                var card = Assert.Single(DescendantsAndSelf<AnimeCard>(page));
                Assert.Equal(7, card.Anime!.ID);
                Assert.Equal(card.Anime.Title, ((TextBlock)card.FindName("TitleText")).Text);
                Assert.Contains(DescendantsAndSelf<TextBlock>(page), text => text.Text == "2026");
                Assert.Contains(DescendantsAndSelf<TextBlock>(page), text => text.Text == "配音");
            }
            finally { oldReply.TrySetResult([]); await old; await DetachAsync(root, page); await page.PendingActivation; }
        });

    [Fact]
    public Task ParticipantAlbumsRemainReadableWithoutWorkCardsAndDisappearInVoiceOnlyView()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            using var client = new HttpClient(new ParticipantResponses());
            var source = MetadataDataSource.Create(client, new CacheService(fixture.Factory), NullLogger<MetadataDataSource>.Instance);
            var page = fixture.PersonPage(source);
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync(new ParticipantNameResult(7, "音乐人", "", null));
                Assert.Equal("合成专辑", Assert.Single(page.ViewModel.Albums).DisplayTitle);
                var scroller = (ScrollViewer)page.FindName("ResultScroller");
                await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(scroller, page.LoadSurface.ReadyTarget) &&
                    DescendantsAndSelf<TextBlock>(scroller).Any(t => t.Text == "合成专辑" && t.ActualHeight > 0));
                foreach (var label in new[] { "参与专辑", "作曲、编曲", "2026-11-25" })
                    Assert.Contains(DescendantsAndSelf<TextBlock>(scroller), t => t.Text == label && t.ActualHeight > 0);

                await page.OnNavigatedToAsync((7, "音乐人"));
                await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(page.FindName("ResultCount"), page.LoadSurface.ReadyTarget));
                Assert.Empty(page.ViewModel.Albums);
                Assert.Equal("声优作品：音乐人", ((TextBlock)page.FindName("TitleBlock")).Text);
            }
            finally { await DetachAsync(root, page); await page.PendingActivation; }
        });

    private sealed class ParticipantResponses : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath switch
            {
                "/v1/participants/7/albums" => """{"total":1,"items":[{"id":9,"title":"合成专辑","releaseDate":"2026-11-25","roles":["作曲","编曲"]}]}""",
                "/v1/participants/7/works" => """{"total":0,"items":[]}""",
                _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath),
            };
            var response = new HttpResponseMessage { Content = new StringContent(body) };
            response.Headers.Add("X-Data-Version", "fixture-v1");
            return Task.FromResult(response);
        }
    }

    [Fact]
    public void PersonRowsKeepEveryWorkAndUseSnapshotDatesOnlyForMissingDates()
    {
        var anime = new[] { Item(1, "一"), Item(2, "二"), Item(3, "三") with { AirDate = null }, Item(4, "四") with { AirDate = null } };
        var rows = DesktopPersonRow.Create(anime,
            [new(1, "一", "原作", AirDate: new DateOnly(2000, 1, 1)), new(3, "三", "配音", AirDate: new DateOnly(2025, 1, 1))], 1);
        Assert.Equal(new string?[] { "2026", null, "2025", "日期未知" }, rows.Select(row => row.YearLabel));
        Assert.Equal(new[] { 1, 2, 3, 4 }, rows.SelectMany(row => row.Works).Select(work => work.Anime.ID));
        Assert.Equal("原作", rows[0].Works[0].Role);
        Assert.Equal("配音", rows[2].Works[0].Role);
    }

    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<T> NewCompletion<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Anime Item(int id, string title) => new(id, title, null, [], new DateOnly(2026, 7, 1), null,
        "合成详情", 2026, 7, Score: 8, MediaFormat: AnimeMediaFormat.Television);

    private sealed class SearchFixture(Fixture pages, ServiceProvider services) : IAsyncDisposable
    {
        internal IAppDataPaths Paths => pages;
        internal SqliteConnectionFactory Factory => pages.Factory;
        internal SavedTagService SavedTags => services.GetRequiredService<SavedTagService>();

        internal static async Task<SearchFixture> CreateAsync(SearchSource source)
        {
            var registrations = new ServiceCollection().AddLogging();
            await new BasePlugin().InitializeAsync(registrations);
            var pages = await Fixture.CreateAsync();
            try
            {
                registrations.AddSingleton(pages.Factory);
                registrations.AddSingleton<IAnimeDataSource>(source);
                return new(pages, pages.BuildServices(registrations));
            }
            catch
            {
                await pages.DisposeAsync();
                throw;
            }
        }

        internal GlobalSearchViewModel SearchModel(IAnimeDataSource source) => new(source,
            services.GetRequiredService<TrackingService>(), services.GetRequiredService<PersonalFeatureStateStore>(),
            services.GetRequiredService<LocalSearchService>(), SavedTags, NullLogger.Instance);
        internal GlobalSearchPage SearchPage(IAnimeDataSource? source = null) => new(services.GetRequiredService<DragDropService>(),
            source ?? services.GetRequiredService<IAnimeDataSource>(), services.GetRequiredService<TrackingService>(),
            services.GetRequiredService<PersonalFeatureStateStore>(), services.GetRequiredService<LocalSearchService>(),
            SavedTags, pages.Navigation, NullLogger<GlobalSearchPage>.Instance);
        internal TagSearchResultsViewModel TagViewModel(Func<string, int, int, CancellationToken, Task<List<Anime>>> load)
            => new(load, services.GetRequiredService<TrackingService>().GetBlockedAnimeIdsAsync, NullLogger.Instance);
        internal TagSearchResultPage TagPage(TagSearchResultsViewModel vm)
            => new(vm, services.GetRequiredService<DragDropService>(), SavedTags, pages.Navigation, NullLogger<TagSearchResultPage>.Instance);
        internal PersonSearchResultPage PersonPage(IAnimeDataSource? source = null) => new(source ?? services.GetRequiredService<IAnimeDataSource>(),
            services.GetRequiredService<TrackingService>(), services.GetRequiredService<DragDropService>(),
            pages.Navigation, NullLogger<PersonSearchResultPage>.Instance);

        public ValueTask DisposeAsync() => pages.DisposeAsync();
    }

    private sealed class SearchSource : StrictAnimeDataSource
    {
        internal Func<string, int, CancellationToken, Task<(List<Anime>, int, int)>> Search { get; init; }
            = (_, _, _) => Task.FromResult((new List<Anime>(), 0, 0));
        internal Func<int, CancellationToken, Task<List<PersonWork>>> Works { get; init; }
            = (_, _) => Task.FromResult(new List<PersonWork>());
        public override Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(string keyword, int offset, CancellationToken ct) => Search(keyword, offset, ct);
        public override Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct) => Works(personId, ct);
        internal Func<int, CancellationToken, Task<Anime?>> Detail { get; init; }
            = (id, _) => Task.FromResult<Anime?>(Item(id, $"作品 {id}"));
        public override Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct) => Detail(animeID, ct);
    }
}
