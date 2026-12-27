using System.Runtime.InteropServices.WindowsRuntime;
using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopTagPagingMotionTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    public Task UserSortsAndQueriesStartAtTheNewFirstCard(DesktopVisualStyle visual, bool requery)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var enabled = true;
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString() });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            var reads = 0;
            Func<bool, List<Anime>> results = include => Enumerable.Range(1, 62).Select(id => Item(include ? id + 100 : id)
                with { Score = 9.9 - .05 * id, AirDate = new DateOnly(2021, 1, 1).AddDays(id) }).ToList();
            var vm = new TagSearchResultsViewModel(async (_, _, _, include, token) =>
            {
                ++reads;
                await Task.Delay(45, token);
                return results(include);
            }, tracking.GetBlockedAnimeIdsAsync, NullLogger.Instance);
            var page = new TagSearchResultPage(vm,
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                new SavedTagService(fixture.Factory), fixture.Navigation, NullLogger<TagSearchResultPage>.Instance);
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("原创");
                await Task.WhenAll(page.PendingFavorite, page.PendingActivation);
                root.UpdateLayout();
                var grid = (GridView)page.FindName("ResultGrid");
                var viewer = Find<ScrollViewer>(grid, _ => true);
                var order = (ToggleButton)page.FindName("SortOrderToggle");
                var sort = (ComboBox)page.FindName("SortSelector");
                var from = (ComboBox)page.FindName("YearFromCombo");
                var to = (ComboBox)page.FindName("YearToCombo");
                var lowVotes = (CheckBox)page.FindName("IncludeLowVotesCheckBox");
                var mouse = new DesktopTestMouse(root);
                Assert.Null(grid.RenderTransform);
                if (requery)
                {
                    await ChangeAsync(() => from.SelectedIndex = 4, 1);
                    // 连续选两次年份；已作废的查询不能让网格再次入场。
                    await ChangeAsync(() =>
                    {
                        to.SelectedIndex = 2;
                        to.SelectedIndex = 1;
                    }, 1);
                    await ChangeAsync(() => mouse.Click(lowVotes), 101);
                    enabled = false;
                    theme.RefreshSystemMotionPreference();
                    await ChangeAsync(() => mouse.Click(lowVotes), 1);
                    enabled = true;
                    theme.RefreshSystemMotionPreference();

                    mouse.Click(order);
                    Assert.IsType<CompositeTransform>(grid.RenderTransform);
                    results = _ => throw new HttpRequestException("合成失败");
                    to.SelectedIndex = 0;
                    Assert.Null(grid.RenderTransform);
                    await page.PendingActivation;
                    Assert.Contains("合成失败", vm.ResultText);
                    Assert.Empty(vm.Items);
                    Assert.Null(grid.RenderTransform);
                    results = _ => [];
                    from.SelectedIndex = 3;
                    await page.PendingActivation;
                    Assert.Empty(vm.Items);
                    Assert.Null(grid.RenderTransform);
                    Assert.Equal(1, grid.Opacity);
                    Assert.Same(page.FindName("ResultCount"), page.LoadSurface.ReadyTarget);
                }
                else
                {
                    await ChangeAsync(() => mouse.Click(order), 62);
                    await ChangeAsync(() => sort.SelectedIndex = 1, 1, secondPage: false);
                    await ChangeAsync(() => mouse.Click(order), 62);
                    await ChangeAsync(() => sort.SelectedIndex = 0, 1);
                    Assert.Equal(1, reads);
                }

                async Task ChangeAsync(Action change, int firstId, bool secondPage = true)
                {
                    if (secondPage) vm.NextPage();
                    Assert.Equal(secondPage ? 20 : 0, vm.CurrentOffset);
                    root.UpdateLayout();
                    await WaitForAsync(() => viewer.ScrollableHeight > 300);
                    await ScrollToEndAsync(root, viewer);
                    var offsets = new HashSet<double>();
                    void Record(object? sender, object args)
                    {
                        if (!vm.IsLoading && vm.Items.Count > 0) offsets.Add(viewer.VerticalOffset);
                    }
                    CompositionTarget.Rendering += Record;
                    try
                    {
                        change();
                        await page.PendingActivation;
                        root.UpdateLayout();
                        Assert.Equal(0, vm.CurrentOffset);
                        Assert.Equal(0, viewer.VerticalOffset);
                        Assert.Null(((Border)page.FindName("TagFilterPanel")).RenderTransform);
                        if (enabled) Assert.IsType<CompositeTransform>(grid.RenderTransform);
                        else
                        {
                            Assert.Null(grid.RenderTransform);
                            await Task.Delay(60);
                        }
                        await WaitForAsync(() => grid.RenderTransform is null);
                        Assert.True(offsets.All(y => Math.Abs(y) < .5), $"筛选偏移：{string.Join(", ", offsets)}");
                    }
                    finally { CompositionTarget.Rendering -= Record; }
                    Assert.Equal(0, viewer.VerticalOffset);
                    Assert.Equal(1, grid.Opacity);
                    var first = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0));
                    Assert.InRange(first.TransformToVisual(viewer).TransformPoint(default).Y, -.5, 1);
                    Assert.Equal(firstId, Find<AnimeCard>(first, _ => true).Anime?.ID);
                }
            }
            finally
            {
                await DetachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task PagingStartsAtTheFirstCardButReturningKeepsTheReadingPosition(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var enabled = true;
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString() });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            var reads = 0;
            var vm = new TagSearchResultsViewModel((_, _, _, _) =>
            {
                ++reads;
                return Task.FromResult(Enumerable.Range(1, 62).Select(id => Item(id) with { Score = 9.9 - .05 * id }).ToList());
            }, tracking.GetBlockedAnimeIdsAsync, NullLogger.Instance);
            var page = new TagSearchResultPage(vm,
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                new SavedTagService(fixture.Factory), fixture.Navigation, NullLogger<TagSearchResultPage>.Instance);
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("原创");
                await Task.WhenAll(page.PendingFavorite, page.PendingActivation);
                root.UpdateLayout();
                var grid = (GridView)page.FindName("ResultGrid");
                var viewer = Find<ScrollViewer>(grid, _ => true);
                var filters = (Border)page.FindName("TagFilterPanel");
                var next = (Button)page.FindName("NextButton");
                var previous = (Button)page.FindName("PrevButton");
                var mouse = new DesktopTestMouse(root);
                await WaitForAsync(() => viewer.ScrollableHeight > 300);
                await TurnAsync(next, 20);

                viewer.ChangeView(null, 245, null, disableAnimation: true);
                await WaitForAsync(() => Math.Abs(viewer.VerticalOffset - 245) < .5);
                await DetachAsync(root, page);
                await page.OnNavigatedToAsync("原创");
                await AttachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
                root.UpdateLayout();
                Assert.Equal(20, vm.CurrentOffset);
                Assert.Equal(245, viewer.VerticalOffset, 1);
                Assert.Null(grid.RenderTransform);

                await TurnAsync(next, 40, interrupt: true);
                await TurnAsync(previous, 20);
                enabled = true;
                theme.RefreshSystemMotionPreference();
                await TurnAsync(next, 40);
                await TurnAsync(next, 60);
                await TurnAsync(previous, 40);
                Assert.Equal(1, reads);

                async Task TurnAsync(Button button, int offset, bool interrupt = false)
                {
                    await ScrollToEndAsync(root, viewer);
                    Assert.True(button.IsEnabled);
                    var offsets = new HashSet<double>();
                    void Record(object? sender, object args) => offsets.Add(viewer.VerticalOffset);
                    CompositionTarget.Rendering += Record;
                    try
                    {
                        mouse.Click(button);
                        root.UpdateLayout();
                        Assert.Equal(offset, vm.CurrentOffset);
                        offsets.Add(viewer.VerticalOffset);
                        AssertFirstCard(offset);
                        Assert.Null(filters.RenderTransform);
                        if (enabled)
                        {
                            var motion = Assert.IsType<CompositeTransform>(grid.RenderTransform);
                            if (visual == DesktopVisualStyle.Paper)
                                Assert.True(button == next ? motion.TranslateX > 0 : motion.TranslateX < 0);
                        }
                        if (interrupt)
                        {
                            enabled = false;
                            theme.RefreshSystemMotionPreference();
                        }
                        if (!enabled)
                        {
                            Assert.Null(grid.RenderTransform);
                            await Task.Delay(60);
                        }
                        await WaitForAsync(() => grid.RenderTransform is null);
                        Assert.True(offsets.All(y => Math.Abs(y) < .5), $"翻页偏移：{string.Join(", ", offsets)}");
                    }
                    finally { CompositionTarget.Rendering -= Record; }
                    Assert.Equal(1, grid.Opacity);
                    Assert.Equal(0, viewer.VerticalOffset);
                    AssertFirstCard(offset);
                }

                void AssertFirstCard(int offset)
                {
                    var first = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0));
                    Assert.InRange(first.TransformToVisual(viewer).TransformPoint(default).Y, -.5, 1);
                    Assert.Equal(offset + 1, Find<AnimeCard>(first, _ => true).Anime?.ID);
                }
            }
            finally
            {
                await DetachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    public Task SynchronousPageAndSortPaintCardsOnTheFirstFrame(DesktopVisualStyle visual, bool sort)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString() });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            var items = CachedItems(810000 + (int)visual * 1000 + (sort ? 100 : 0));
            var vm = new TagSearchResultsViewModel((_, _, _, _) => Task.FromResult(items),
                tracking.GetBlockedAnimeIdsAsync, NullLogger.Instance);
            var page = new TagSearchResultPage(vm,
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                new SavedTagService(fixture.Factory), fixture.Navigation, NullLogger<TagSearchResultPage>.Instance);
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("测试标签");
                await Task.WhenAll(page.PendingFavorite, page.PendingActivation);
                if (sort) vm.NextPage();
                root.UpdateLayout();
                var grid = (GridView)page.FindName("ResultGrid");
                var viewer = Find<ScrollViewer>(grid, _ => true);
                await WaitForAsync(() => viewer.ScrollableHeight > 300);
                await ScrollToEndAsync(root, viewer);
                var workspace = (Grid)page.FindName("TagWorkspace");
                await WaitForAsync(() => grid.ContainerFromIndex(vm.Items.Count - 1) is GridViewItem last
                    && Descendants(last).OfType<Image>().Any(i => i.Name == "CoverImage" && i.Source is BitmapImage { PixelWidth: > 0 }));
                var childCount = workspace.Children.Count;
                var coversBefore = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(workspace);
                var before = await CountCardEdgesAsync(page, grid);
                var mouse = new DesktopTestMouse(root);
                mouse.Click((ButtonBase)page.FindName(sort ? "SortOrderToggle" : "NextButton"));

                // 不在测试里调用 UpdateLayout，否则会掩盖旧容器移走到新卡布局之间的纯色帧。
                var samples = new List<int> { await CountCardEdgesAsync(page, grid) };
                var firstPaint = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(workspace);
                Assert.True(coversBefore > 30_000 && firstPaint > coversBefore / 3,
                    $"标签首帧封面面积 {coversBefore} → {firstPaint}");
                Assert.Equal(items[sort ? 64 : 20].ID, vm.Items[0].ID);
                // 重排或忙碌的 UI 线程可能在第一帧前就用完 150ms。此时新封面还没有一次绘制机会。
                if (sort) Thread.Sleep(180);
                var covers = new List<Task<int>>();
                var delayedFrame = -1;
                void Record(object? sender, object args)
                {
                    var images = Descendants(grid).OfType<Image>().Where(i => i.Name == "CoverImage" && i.IsLoaded).ToArray();
                    covers.Add(MeasureAsync(covers.Count == delayedFrame ? images : []));
                    if (delayedFrame < 0 && covers.Count >= 2 && images.Length > 0
                        && images.All(i => i.Source is BitmapImage { PixelWidth: > 0 }))
                    {
                        // 模拟实窗两次绘制之间约 80ms 的调度空档，而不是赌当前机器的解码速度。
                        delayedFrame = covers.Count;
                        Thread.Sleep(80);
                    }
                }

                async Task<int> MeasureAsync(Image[] pending)
                {
                    // 解码尺寸已有值，但这一帧合成器还未交付封面。保留新标题、评分和真实交接层。
                    foreach (var image in pending) image.Opacity = 0;
                    try { return await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(workspace); }
                    finally { foreach (var image in pending) image.ClearValue(UIElement.OpacityProperty); }
                }

                CompositionTarget.Rendering += Record;
                try
                {
                    for (var frame = 0; frame < 3; ++frame)
                    {
                        await Task.Delay(16);
                        samples.Add(await CountCardEdgesAsync(page, grid));
                    }
                    await WaitForAsync(() => grid.RenderTransform is null && workspace.Children.Count == childCount);
                }
                finally { CompositionTarget.Rendering -= Record; }
                var areas = await Task.WhenAll(covers);
                Assert.InRange(delayedFrame, 0, areas.Length - 1);
                Assert.True(areas.All(n => n > coversBefore / 3),
                    $"原封面面积 {coversBefore}，调度空档后第 {delayedFrame + 1} 帧，逐帧：{string.Join(", ", areas)}");
                var after = await CountCardEdgesAsync(page, grid);
                Assert.True(before > 100 && samples.All(n => n > 100) && after > 100,
                    $"结果区轮廓：{before} → {string.Join(", ", samples)} → {after}");
            }
            finally
            {
                await DetachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, true, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true, false)]
    [InlineData(DesktopVisualStyle.Paper, true, false)]
    [InlineData(DesktopVisualStyle.Fluent11, false, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true, true)]
    public Task RequeryKeepsVisibleCardsInertUntilTheLatestResultIsReady(
        DesktopVisualStyle visual, bool enabled, bool cancelInline)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString() });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            var items = CachedItems(820000 + (int)visual * 1000 + (enabled ? 100 : 0));
            var earlier = new TaskCompletionSource<List<Anime>>(cancelInline
                ? TaskCreationOptions.None : TaskCreationOptions.RunContinuationsAsynchronously);
            var latest = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            var vm = new TagSearchResultsViewModel((_, _, _, include, token) =>
            {
                if (++reads == 1) return Task.FromResult(items);
                if (include) return latest.Task;
                if (cancelInline) token.Register(() => earlier.TrySetCanceled(token));
                return earlier.Task;
            }, () => Task.FromResult(new HashSet<int>()), NullLogger.Instance);
            var page = new TagSearchResultPage(vm,
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                new SavedTagService(fixture.Factory), fixture.Navigation, NullLogger<TagSearchResultPage>.Instance);
            var workspace = (Grid)page.FindName("TagWorkspace");
            var wide = VisualStateManager.GetVisualStateGroups(workspace).Single().States.Single(s => s.Name == "TagWide");
            Assert.IsType<AdaptiveTrigger>(wide.StateTriggers.Single()).MinWindowWidth = 900;
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("测试标签");
                await page.PendingFavorite;
                vm.NextPage();
                root.UpdateLayout();
                var grid = (GridView)page.FindName("ResultGrid");
                var viewer = Find<ScrollViewer>(grid, _ => true);
                var mouse = new DesktopTestMouse(root);
                await WaitForAsync(() => viewer.ScrollableHeight > 300);
                await ScrollToEndAsync(root, viewer);
                var offset = viewer.VerticalOffset;
                var last = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(19));
                var surface = Find<Border>(last, border => border.Name == "DesktopListSurface");
                var oldCard = Find<AnimeCard>(last, _ => true);
                Assert.Equal(1, surface.Opacity);
                var before = await CountCardEdgesAsync(page, grid);
                ((ComboBox)page.FindName("YearFromCombo")).SelectedIndex = 4;
                var previous = page.PendingActivation;
                var firstFrame = await CountCardEdgesAsync(page, grid);
                mouse.Click((CheckBox)page.FindName("IncludeLowVotesCheckBox"));
                mouse.Click((ToggleButton)page.FindName("SortOrderToggle"));
                Assert.Equal(cancelInline, earlier.Task.IsCanceled);
                earlier.TrySetResult([]);
                await previous;
                var waiting = await CountCardEdgesAsync(page, grid);
                Assert.True(before > 100 && firstFrame > 100 && waiting > 100,
                    $"重查时结果区轮廓：{before} → {firstFrame} → {waiting}");
                Assert.True(vm.IsLoading);
                Assert.Equal(((TextBlock)page.FindName("LoadingText")).Text, ((TextBlock)page.FindName("ResultCount")).Text);
                Assert.False(((ProgressRing)page.FindName("LoadingRing")).IsActive);
                Assert.Equal(offset, viewer.VerticalOffset, 1);
                Assert.Null(grid.RenderTransform);
                Assert.Equal(items[20].ID, vm.Items[0].ID);
                Assert.False(grid.IsHitTestVisible);
                Assert.False(((Button)page.FindName("NextButton")).IsEnabled);
                Assert.False(((Button)page.FindName("PrevButton")).IsEnabled);
                Assert.Equal(1, surface.Opacity);
                var focus = FocusManager.GetFocusedElement(root.XamlRoot!);
                oldCard.Focus(FocusState.Keyboard);
                Assert.Equal(FocusState.Unfocused, oldCard.FocusState);
                Assert.Same(focus, FocusManager.GetFocusedElement(root.XamlRoot!));
                mouse.Click(oldCard, 50, 70);
                Assert.Null(fixture.Navigation.Page);

                latest.SetResult(items.Take(30).ToList());
                await page.PendingActivation;
                Assert.True(await CountCardEdgesAsync(page, grid) > 100);
                Assert.Equal(0, viewer.VerticalOffset);
                Assert.Equal(0, vm.CurrentOffset);
                Assert.Equal(items[29].ID, vm.Items[0].ID);
                Assert.Equal(vm.ResultText, ((TextBlock)page.FindName("ResultCount")).Text);
                Assert.True(grid.IsHitTestVisible);
                Assert.True(((Button)page.FindName("NextButton")).IsEnabled);
                var first = Find<AnimeCard>(Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0)), _ => true);
                await WaitForAsync(() => first.IsLoaded && grid.RenderTransform is null);
                Assert.InRange(first.TransformToVisual(viewer).TransformPoint(default).Y, -.5, 1);
                Assert.Equal(items[29].ID, first.Anime?.ID);
                Assert.True(first.IsEnabled);
                mouse.Click(first, 50, 70);
                Assert.Equal(items[29].ID, fixture.Navigation.Parameter);
                Assert.True(first.Focus(FocusState.Keyboard));
            }
            finally
            {
                earlier.TrySetResult([]);
                latest.TrySetResult([]);
                await DetachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task PagingAndSortingKeepTheArrangedPosterColumnsAndTitlesFromTheFirstFrame(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString() });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            var items = CachedItems(830000 + (int)visual * 1000).Select((item, i) => item with
            {
                Title = i == 64 ? $"夏日观测站的灯塔和远方的小小旅馆 {i}" : $"灯塔{i}",
                AirDate = new DateOnly(2026, 1, 1)
            }).ToList();
            var vm = new TagSearchResultsViewModel((_, _, _, _) => Task.FromResult(items),
                tracking.GetBlockedAnimeIdsAsync, NullLogger.Instance);
            var page = new TagSearchResultPage(vm,
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                new SavedTagService(fixture.Factory), fixture.Navigation, NullLogger<TagSearchResultPage>.Instance);
            page.Width = 1016;
            page.HorizontalAlignment = HorizontalAlignment.Left;
            var workspace = (Grid)page.FindName("TagWorkspace");
            var wide = VisualStateManager.GetVisualStateGroups(workspace).Single().States.Single(s => s.Name == "TagWide");
            Assert.IsType<AdaptiveTrigger>(wide.StateTriggers.Single()).MinWindowWidth = 900;
            try
            {
                SetScale(root.XamlRoot!, 1.25f);
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("测试标签");
                await Task.WhenAll(page.PendingFavorite, page.PendingActivation);
                var grid = (GridView)page.FindName("ResultGrid");
                var viewer = Find<ScrollViewer>(grid, _ => true);
                var mouse = new DesktopTestMouse(root);
                await WaitForAsync(() => viewer.ScrollableHeight > 300);
                Assert.Equal(1, Grid.GetColumn(grid));
                var traces = new List<string>();
                await CheckAsync("NextButton", items[20].ID);
                await CheckAsync("PrevButton", items[0].ID);
                await CheckAsync("SortOrderToggle", items[64].ID);
                Assert.True(traces.Count == 0, string.Join(Environment.NewLine, traces));

                async Task CheckAsync(string button, int id)
                {
                    await ScrollToEndAsync(root, viewer);
                    mouse.Click((ButtonBase)page.FindName(button));
                    Assert.Equal(id, vm.Items[0].ID);
                    // 不在点击后补布局，记录临时窄列以及标题二次换行。
                    var frames = new[] { Measure(), await NextAsync(), await NextAsync(), await NextAsync() };
                    await WaitForAsync(() => grid.RenderTransform is null);
                    var settled = Measure();
                    Assert.Equal(3, settled.Columns);
                    if (id == items[64].ID) Assert.True(settled.TitleHeight > 20);
                    if (frames.Any(f => f.Columns != settled.Columns || Math.Abs(f.Width - settled.Width) > 1
                        || Math.Abs(f.TitleWidth - settled.TitleWidth) > 1 || Math.Abs(f.TitleHeight - settled.TitleHeight) > 1))
                        traces.Add($"{button} 列数/封面宽/标题宽高：{string.Join(", ", frames)} → {settled}");
                }

                async Task<(int Columns, double Width, double TitleWidth, double TitleHeight)> NextAsync()
                {
                    await Task.Delay(16);
                    return Measure();
                }

                (int Columns, double Width, double TitleWidth, double TitleHeight) Measure()
                {
                    var first = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0));
                    var y = first.TransformToVisual(viewer).TransformPoint(default).Y;
                    var columns = Enumerable.Range(0, vm.Items.Count).Select(grid.ContainerFromIndex).OfType<GridViewItem>()
                        .Count(cell => Math.Abs(cell.TransformToVisual(viewer).TransformPoint(default).Y - y) <= 1);
                    var card = Find<AnimeCard>(first, _ => true);
                    var cover = (Grid)card.FindName("CoverHost");
                    var title = (TextBlock)card.FindName("TitleText");
                    Assert.Equal(vm.Items[0].Title, title.Text);
                    return (columns, cover.ActualWidth, title.ActualWidth, title.ActualHeight);
                }
            }
            finally
            {
                await DetachAsync(root, page);
                SetScale(root.XamlRoot!, 0);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
            }
        });

    private static List<Anime> CachedItems(int start)
    {
        var items = Enumerable.Range(1, 65).Select(id => Item(start + id) with
        {
            Score = 9.9 - .05 * id,
            CoverURL = $"https://img.animeido.com/uno-fixture/{start + id}.jpg"
        }).ToList();
        using var poster = new SKBitmap(172, 258);
        poster.Erase(SKColors.DarkCyan);
        using var image = SKImage.FromBitmap(poster);
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        foreach (var item in items)
        {
            var path = ImageCacheHelper.GetLocalPath(item.ID);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = File.Create(path);
            jpeg.SaveTo(file);
        }
        return items;
    }

    private static async Task<int> CountCardEdgesAsync(TagSearchResultPage page, GridView grid)
    {
        // 只看网格左侧三分之一，排除居中的分页栏、滚动条和筛选面板。
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(page);
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        var point = grid.TransformToVisual(page).TransformPoint(default);
        var left = (int)(point.X * bitmap.PixelWidth / page.ActualWidth) + 4;
        var right = (int)((point.X + grid.ActualWidth / 3) * bitmap.PixelWidth / page.ActualWidth);
        var top = (int)(point.Y * bitmap.PixelHeight / page.ActualHeight) + 4;
        var bottom = Math.Min(bitmap.PixelHeight, (int)((point.Y + grid.ActualHeight) * bitmap.PixelHeight / page.ActualHeight));
        var edges = 0;
        for (var y = top; y < bottom; ++y)
        for (var x = left; x < right; ++x)
        {
            var i = (y * bitmap.PixelWidth + x) * 4;
            if (Math.Abs(pixels[i] - pixels[i - 4]) > 32 || Math.Abs(pixels[i + 2] - pixels[i - 2]) > 32) ++edges;
        }
        return edges;
    }

    private static async Task ScrollToEndAsync(Grid root, ScrollViewer viewer)
    {
        // 虚拟网格实现末行后会修正估算高度，等页脚真正可点。
        for (var i = 0; i < 8 && viewer.VerticalOffset < viewer.ScrollableHeight - .5; i++)
        {
            viewer.ChangeView(null, viewer.ScrollableHeight, null, disableAnimation: true);
            await Task.Delay(32);
            root.UpdateLayout();
        }
        Assert.Equal(viewer.ScrollableHeight, viewer.VerticalOffset, 1);
    }
}
