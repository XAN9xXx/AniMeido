using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.Specialized;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.System;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using CachedImage = AniMeido.Desktop.Tests.DesktopManagedImageLifetimeTests.CachedImage;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopManagementResultMotionTests
{
    [Theory]
    [InlineData("Fluent11", true)]
    [InlineData("Fluent10", false)]
    [InlineData("Paper", true)]
    public Task MineGridBuildsNearbyPostersAndFillsTheFirstFrameAfterJumping(string style, bool motion)
        => WithPageAsync(async (root, page, _) =>
        {
            var grid = Results(page, true);
            var scroll = Scroll(grid);
            var height = scroll.ScrollableHeight;
            var entries = page.ViewModel.Entries.ToArray();
            await CheckViewAsync(0);
            var distant = grid.ItemsPanelRoot.Children.OfType<GridViewItem>().Where(cell =>
                cell.TransformToVisual(grid).TransformPoint(default).Y > grid.ActualHeight + cell.ActualHeight + 1).ToArray();
            Assert.NotEmpty(distant);
            Assert.All(distant, cell => Assert.Empty(Descendants(cell).OfType<AnimeCard>()));
            await CheckViewAsync(height);
            await CheckViewAsync(height / 2);
            await CheckViewAsync(0);
            Assert.Equal(entries, page.ViewModel.Entries);

            async Task CheckViewAsync(double offset)
            {
                var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnFrame(object? sender, object args) => first.TrySetResult();
                CompositionTarget.Rendering += OnFrame;
                try
                {
                    scroll.ChangeView(null, offset, null, true);
                    root.UpdateLayout();
                    await first.Task.WaitAsync(TimeSpan.FromSeconds(2));
                }
                finally { CompositionTarget.Rendering -= OnFrame; }
                Assert.InRange(Math.Abs(scroll.VerticalOffset - offset), 0, 1);
                Assert.InRange(Math.Abs(scroll.ScrollableHeight - height), 0, 1);
                var visible = 0;
                foreach (var cell in grid.ItemsPanelRoot.Children.OfType<GridViewItem>())
                {
                    var top = cell.TransformToVisual(grid).TransformPoint(default).Y;
                    if (top + cell.ActualHeight <= 0 || top >= grid.ActualHeight) continue;
                    var card = Assert.Single(Descendants(cell).OfType<AnimeCard>());
                    Assert.True(card.IsLoaded && card.ActualHeight > 0);
                    Assert.Same(Assert.IsType<MineEntry>(cell.Content).Anime, card.Anime);
                    visible++;
                }
                Assert.True(visible >= 4);
            }
        }, style, motion);

    [Theory]
    [InlineData("Paper", true, true)]
    [InlineData("Paper", false, true)]
    [InlineData("Fluent11", true, true)]
    [InlineData("Fluent11", false, true)]
    [InlineData("Fluent10", true, true)]
    [InlineData("Fluent10", false, true)]
    [InlineData("Fluent11", true, false)]
    [InlineData("Fluent10", false, false)]
    public Task LateMineCardFillsItsOwnSlotWithoutReplayingTheSection(string style, bool grid, bool motion)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, () => motion);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            for (int id = 1; id <= 4; id++) await tracking.SetStatusAsync(id, AnimeTrackingStatus.Watching);
            var delayed = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Mine(new Source
            {
                Detail = (id, ct) => id == 4 ? delayed.Task.WaitAsync(ct) : Task.FromResult<Anime?>(Item(id)),
            });
            page.Width = 1140;
            page.Height = 705;
            var body = (Grid)page.FindName("SectionBody");
            var view = Results(page, grid);
            var observed = new List<double>();
            var heldCover = false;
            var rowFrames = new List<(double Background, double Caption)>();
            int late = -1;
            FrameworkElement? Cell(int index) => (view.ContainerFromIndex(index) as ContentControl)?.ContentTemplateRoot as FrameworkElement;
            void Observe(object? sender, object args)
            {
                if (Cell(late) is not { IsLoaded: true } cell) return;
                if (grid && cell.FindName("PosterContent") is AnimeCard poster)
                {
                    observed.Add(poster.Opacity);
                    if (poster.Opacity is > 0 and < 1
                        && cell.FindName("ArrivalBackdrop") is Border { Visibility: Visibility.Visible, ActualHeight: > 40 } backdrop)
                    {
                        heldCover = ReferenceEquals(Application.Current.Resources["DesktopLineBrush"], backdrop.Background)
                            && Math.Abs(backdrop.ActualHeight - Find<Grid>(poster, part => part.Name == "CoverHost").ActualHeight) <= 1;
                    }
                }
                else if (cell.FindName("RowCover") is Image cover && cell is Grid row)
                {
                    observed.Add(cover.Opacity);
                    rowFrames.Add((row.Opacity, row.Children.OfType<StackPanel>().Single().Opacity));
                }
            }
            try
            {
                await AttachAsync(root, page);
                if (!grid) new DesktopTestMouse(root).Click((FrameworkElement)page.FindName("ListLayoutButton"));
                await WaitForAsync(() => page.LoadSurface.ReadyTarget != null && page.ViewModel.Entries.Count == 4);
                await SettledAsync(page);
                Assert.True(page.ViewModel.IsLoading);
                Assert.False(page.ViewModel.HasNoEntries);
                var entries = page.ViewModel.Entries;
                var pending = entries.Single(item => item.Anime.ID == 4);
                var ready = entries.Single(item => item.Anime.ID == 3);
                Assert.Equal("作品3", ready.Anime.Title);
                late = entries.IndexOf(pending);
                var stable = entries.IndexOf(ready);
                if (grid)
                {
                    page.Width = 935;
                    root.UpdateLayout();
                }
                var other = Assert.IsAssignableFrom<FrameworkElement>(Cell(stable));
                var anchor = other.TransformToVisual(view).TransformPoint(default);
                var slot = Assert.IsAssignableFrom<FrameworkElement>(Cell(late));
                var target = slot.TransformToVisual(view).TransformPoint(default);
                Assert.False(slot.IsHitTestVisible);
                Assert.True(other.IsHitTestVisible);
                if (grid)
                {
                    // 等待资料时没有可交互的封面，不应先造一整套空卡片。
                    Assert.IsNotType<AnimeCard>(slot);
                    Assert.Empty(Descendants(slot).OfType<Image>());
                    var cover = Find<Grid>(other, part => part.Name == "CoverHost");
                    var block = Find<Border>(slot, part => part.ActualHeight > 40);
                    Assert.Same(Application.Current.Resources["DesktopLineBrush"], block.Background);
                    Assert.InRange(Math.Abs(cover.ActualWidth - block.ActualWidth), 0, 1);
                    Assert.InRange(Math.Abs(cover.ActualHeight - block.ActualHeight), 0, 1);
                    Assert.InRange(Math.Abs(other.ActualHeight - slot.ActualHeight), 0, 1);
                }
                else Assert.False(Find<DropDownButton>(slot, _ => true).IsEnabled);

                CompositionTarget.Rendering += Observe;
                delayed.SetResult(Item(4));
                await page.PendingActivation;
                root.UpdateLayout();
                await WaitForAsync(() => observed.Count > 3 && observed[^1] == 1);
                if (!grid)
                {
                    Assert.Equal(1, rowFrames.Min(frame => frame.Background));
                    Assert.Equal(observed, rowFrames.Select(frame => frame.Caption));
                }
                Assert.Equal(motion, observed.Any(value => value is > 0 and < 1));
                Assert.Null(body.RenderTransform);
                Assert.Same(other, Cell(stable));
                Assert.Same(ready, entries[stable]);
                Assert.Equal(anchor, other.TransformToVisual(view).TransformPoint(default));
                Assert.Equal(1, other.Opacity);
                var filled = Assert.IsAssignableFrom<FrameworkElement>(Cell(late));
                Assert.Equal(target, filled.TransformToVisual(view).TransformPoint(default));
                Assert.True(filled.IsHitTestVisible);
                Assert.Equal("作品4", entries[late].Anime.Title);
                if (grid)
                {
                    Assert.Equal(motion, heldCover);
                    Assert.False(filled.FindName("ArrivalBackdrop") is Border { Visibility: Visibility.Visible });
                    Assert.Equal(4, Find<AnimeCard>(filled, _ => true).Anime?.ID);
                }
                else Assert.True(Find<DropDownButton>(filled, _ => true).IsEnabled);
            }
            finally
            {
                CompositionTarget.Rendering -= Observe;
                delayed.TrySetResult(null);
                await DetachAsync(root, page);
                await page.PendingActivation;
            }
        });

    [Fact]
    public Task SwitchingBetweenTwoPartialSectionsDoesNotReplayTheSwitchWhenTheLastCardArrives()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = "Fluent11" });
            await using var theme = new ThemeService(settings, null, () => true);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            for (var id = 1; id <= 60; ++id)
                await tracking.SetStatusAsync(id, id <= 30 ? AnimeTrackingStatus.Watching : AnimeTrackingStatus.Following);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Mine(new Source
            {
                Detail = async (id, token) =>
                {
                    if (id is 30 or 60) await gate.Task.WaitAsync(token);
                    return Item(id);
                }
            });
            page.Width = 1120;
            page.Height = 715;
            var results = Results(page, true);
            try
            {
                await AttachAsync(root, page);
                await WaitForAsync(() => page.ViewModel.HasPendingCards && page.LoadSurface.ReadyTarget is not null);
                Assert.False(page.PendingActivation.IsCompleted);
                Invoke(Section(page, AnimeTrackingStatus.Following));
                await WaitForAsync(() => page.ViewModel.Entries.Any(e => e.IsPending && e.Anime.ID == 60)
                    && Scroll(results).ScrollableHeight > 500);
                await SettledAsync(page);
                Assert.False(page.PendingRead.IsCompleted);
                End(root, results);
                gate.SetResult();
                await page.PendingRead;
                root.UpdateLayout();
                Assert.False(page.ViewModel.HasPendingCards);
                Assert.Equal(30, page.ViewModel.Entries.Count);
                Assert.True(Scroll(results).VerticalOffset > 500, $"补卡后滚动位置 {Scroll(results).VerticalOffset}");
                Assert.Null(((Grid)page.FindName("SectionBody")).RenderTransform);
            }
            finally
            {
                gate.TrySetResult();
                await DetachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingRead);
            }
        });

    [Fact]
    public Task ListGroupSwitchAfterEmptyGridNeverRendersAnEmptyFrame()
        => WithCachedPageAsync("Paper", true, 6, async (root, page, source) =>
        {
            var mouse = new DesktopTestMouse(root);
            var body = (Grid)page.FindName("SectionBody");
            var list = Results(page, false);
            var children = body.Children.Count;
            await SelectAsync(AnimeTrackingStatus.Following);
            await SelectAsync(AnimeTrackingStatus.Completed);
            Assert.Empty(page.ViewModel.Entries);
            await SelectAsync(AnimeTrackingStatus.Watching);
            mouse.Click((FrameworkElement)page.FindName("ListLayoutButton"));
            await SettledAsync(page);
            Assert.Equal(Visibility.Visible, list.Visibility);
            await SelectAsync(AnimeTrackingStatus.Following);
            await WaitForAsync(() => Descendants(list).OfType<Image>().Count(i => i.Source is BitmapImage { PixelWidth: > 0 }) == 6);
            var before = await CachedImage.BluePixelsAsync(body);
            var reads = source.DetailCalls;
            var samples = new List<Task<int>>();
            void Capture(object? sender, object args)
            {
                if (samples.Count < 12) samples.Add(CachedImage.BluePixelsAsync(body));
            }
            CompositionTarget.Rendering += Capture;
            try
            {
                mouse.Click(Section(page, AnimeTrackingStatus.Watching));
                await page.PendingRead;
                // 不强制布局：旧行已回收，新行和交接层还没有机会等到下一轮排版。
                Capture(null, EventArgs.Empty);
                await AssertVisibleBodyAsync(page, list);
                await SettledAsync(page);
                await WaitForAsync(() => body.Children.Count == children);
            }
            finally { CompositionTarget.Rendering -= Capture; }
            Assert.Equal(AnimeTrackingStatus.Watching, page.ViewModel.SelectedSection.Status);
            Assert.Equal(6, page.ViewModel.Entries.Count);
            Assert.Equal(reads, source.DetailCalls);
            var first = await Task.WhenAll(samples);
            var after = await CachedImage.BluePixelsAsync(body);
            Assert.True(before > 10_000 && after > 10_000 && first.Min() > Math.Min(before, after) * .6,
                $"列表返回追番中封面面积：{before} → {string.Join(", ", first)} → {after}");

            async Task SelectAsync(AnimeTrackingStatus status)
            {
                mouse.Click(Section(page, status));
                await page.PendingRead;
                Assert.Equal(status, page.ViewModel.SelectedSection.Status);
                await SettledAsync(page);
                await WaitForAsync(() => body.Children.Count == children);
            }
        }, grouped: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FirstWheelAfterListSwitchAndSortReachesTheRealRows(bool enabled)
        => WithCachedPageAsync("Paper", enabled, 16, async (root, page, _) =>
        {
            var list = Results(page, false);
            var body = (Grid)page.FindName("SectionBody");
            var layers = body.Children.Count;
            await ShowLayoutAsync(root, page, false);
            await WheelAsync(-120);
            End(root, list);
            var bottom = Scroll(list).VerticalOffset;
            await ShowLayoutAsync(root, page, true);
            await ShowLayoutAsync(root, page, false);
            Assert.Equal(bottom, Scroll(list).VerticalOffset, 1);
            await WheelAsync(120);

            End(root, list);
            ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 1;
            await SettledAsync(page);
            await WaitForAsync(() => body.Children.Count == layers);
            AtStart(root, list);
            await WheelAsync(-120);

            async Task WheelAsync(int delta)
            {
                var viewer = Scroll(list);
                var before = viewer.VerticalOffset;
                var at = viewer.TransformToVisual(root).TransformPoint(new(180, 110));
                var input = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
                input.InjectMouseInput([
                    new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)at.X, DeltaY = (int)at.Y },
                    new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = delta, TimeOffsetInMilliseconds = 1 },
                ]);
                await WaitForAsync(() => (before - viewer.VerticalOffset) * Math.Sign(delta) > 10);
            }
        });

    [Theory]
    [InlineData("Paper", true, "sort", true)]
    [InlineData("Paper", false, "sort", true)]
    [InlineData("Paper", true, "group", true)]
    [InlineData("Paper", false, "group", true)]
    [InlineData("Paper", true, "search", true)]
    [InlineData("Paper", false, "search", true)]
    [InlineData("Fluent10", false, "sort", false)]
    [InlineData("Fluent11", true, "group", false)]
    public Task SameLayoutChangesKeepCachedCoversThroughTheFirstPaint(string style, bool grid, string change, bool enabled)
        => WithCachedPageAsync(style, enabled, 6, async (root, page, _) =>
        {
            var results = Results(page, grid);
            if (!grid)
            {
                Assert.True(((FrameworkElement)page.FindName("ListLayoutButton")).Focus(FocusState.Keyboard));
                new DesktopTestMouse(root).Key(VirtualKey.Space);
                await SettledAsync(page);
            }
            var body = (Grid)page.FindName("SectionBody");
            var children = body.Children.Count;
            await WaitForAsync(() => Descendants(results).OfType<Image>().Count(i => i.Source is BitmapImage { PixelWidth: > 0 }) >= 6);
            var before = await CachedImage.BluePixelsAsync(body);
            var previous = page.ViewModel.Entries[0].Anime.ID;
            var samples = new List<Task<int>>();
            void Capture(object? sender, object args)
            {
                if (samples.Count < 5 && !page.ViewModel.IsLoading && page.ViewModel.Entries[0].Anime.ID != previous)
                    samples.Add(CachedImage.BluePixelsAsync(body));
            }
            CompositionTarget.Rendering += Capture;
            try
            {
                if (change == "sort") ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 1;
                else if (change == "search") await SubmitAsync(root, page, "星空");
                else
                {
                    Invoke(Section(page, AnimeTrackingStatus.Following));
                    await page.PendingRead;
                }
                Assert.Equal(6, page.ViewModel.Entries.Count);
                Assert.NotEqual(previous, page.ViewModel.Entries[0].Anime.ID);
                var immediate = await CachedImage.BluePixelsAsync(body);
                Assert.True(immediate > before * .6, $"{results.Name} {change} 交接前后封面面积：{before} → {immediate}");
                root.UpdateLayout();
                await WaitForAsync(() => samples.Count == 5);
            }
            finally { CompositionTarget.Rendering -= Capture; }
            await SettledAsync(page);
            await WaitForAsync(() => body.Children.Count == children);
            var first = await Task.WhenAll(samples);
            var after = await CachedImage.BluePixelsAsync(body);
            Assert.True(before > 10_000 && after > 10_000 && first.Min() > Math.Min(before, after) * .6,
                $"{results.Name} {change} 封面面积：{before} → {string.Join(", ", first)} → {after}");
            AtStart(root, results);
        }, grouped: true);

    [Theory]
    [InlineData("Fluent11", true, true)]
    [InlineData("Fluent10", false, false)]
    public Task CachedResultHandoffEndsAtEmptyLayoutChangeAndUnload(string style, bool grid, bool enabled)
        => WithCachedPageAsync(style, enabled, 16, async (root, page, _) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            var layers = body.Children.Count;
            var results = Results(page, grid);
            var mouse = new DesktopTestMouse(root);
            var sort = (ComboBox)page.FindName("SortComboBox");
            await ShowLayoutAsync(root, page, grid);
            await SubmitAsync(root, page, "星空");
            await SettledAsync(page);
            await WaitForAsync(() => body.Children.Count == layers);
            End(root, results);
            await ReadyAsync(results);
            var before = await CachedImage.BluePixelsAsync(body);
            await SubmitAsync(root, page, "");
            Assert.Equal(MineView.Status, page.ViewModel.View);
            AtStart(root, results);
            Assert.True(before > 6000 && await CachedImage.BluePixelsAsync(body) > before / 2);
            await SettledAsync(page);
            await WaitForAsync(() => body.Children.Count == layers);

            sort.SelectedIndex = 1;
            root.UpdateLayout();
            Assert.Equal(layers + 1, body.Children.Count);
            Assert.Equal(Grid.GetRow(results), Grid.GetRow((FrameworkElement)body.Children.Last()));
            mouse.Click((FrameworkElement)page.FindName(grid ? "GridLayoutButton" : "ListLayoutButton"));
            Assert.Equal(layers + 1, body.Children.Count);
            mouse.Click(Section(page, AnimeTrackingStatus.Completed));
            await page.PendingRead;
            root.UpdateLayout();
            Assert.Empty(page.ViewModel.Entries);
            Assert.Equal(layers, body.Children.Count);
            Assert.True(await CachedImage.BluePixelsAsync(body) < 1000);

            Invoke(Section(page, AnimeTrackingStatus.Watching));
            await page.PendingRead;
            await SettledAsync(page);
            await ReadyAsync(results);
            sort.SelectedIndex = 0;
            Assert.Equal(layers + 1, body.Children.Count);
            await ShowLayoutAsync(root, page, !grid);
            Assert.Equal(layers, body.Children.Count);
            await ReadyAsync(Results(page, !grid));
            sort.SelectedIndex = 1;
            Assert.Equal(layers + 1, body.Children.Count);
            await DetachAsync(root, page);
            Assert.Equal(layers, body.Children.Count);
            Assert.True(body.IsHitTestVisible);

            static Task ReadyAsync(ListViewBase list)
                => WaitForAsync(() => Descendants(list).OfType<Image>().Count(i => i.Source is BitmapImage { PixelWidth: > 0 }) >= 4);
        }, grouped: true);

    [Fact]
    public Task MineGridPreparesNearbyCachedCoversBeforeAJumpAndKeyboardActivation()
        => WithCachedPageAsync("Fluent11", true, 30, async (root, page, source) =>
        {
            var grid = Results(page, true);
            var calls = source.DetailCalls;
            AnimeCard? LastCard() => grid.ContainerFromIndex(29) is GridViewItem last
                ? Descendants(last).OfType<AnimeCard>().SingleOrDefault() : null;

            // 等首屏稳定，有磁盘缓存的后几排也应陆续准备好。跳到底时不能先露出一整屏灰块。
            await WaitForAsync(() => LastCard()?.DisplayedCover is BitmapImage { PixelWidth: > 0 });
            End(root, grid);
            Assert.True(await CachedImage.BluePixelsAsync(grid) > 50_000);
            var card = Assert.IsType<AnimeCard>(LastCard());
            Assert.True(card.Focus(FocusState.Keyboard));
            var opened = 0;
            card.CardClicked += (_, e) => opened = e.Anime.ID;
            new DesktopTestMouse(root).Key(VirtualKey.Enter);
            Assert.Equal(page.ViewModel.Entries[29].Anime.ID, opened);
            Assert.Equal(calls, source.DetailCalls);
        });

    [Theory]
    [InlineData("Paper", true, 6)]
    [InlineData("Paper", true, 16)]
    [InlineData("Fluent11", true, 16)]
    [InlineData("Fluent10", false, 16)]
    public Task CachedCoversArePaintedOnTheFirstListFrame(string style, bool enabled, int count)
        => WithCachedPageAsync(style, enabled, count, async (root, page, source) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            var grid = Results(page, true);
            var list = Results(page, false);
            var samples = new List<Task<int>>();
            var heldAfterDecode = 0;
            Task<int>? firstGrid = null;
            var mouse = new DesktopTestMouse(root);
            void Capture(object? sender, object args)
            {
                if (grid.Visibility == Visibility.Visible && list.Opacity == 0)
                {
                    var images = Descendants(list).OfType<Image>().ToArray();
                    if (images.Length >= 4 && images.All(image => image.Source is BitmapSource { PixelWidth: > 0 }))
                        heldAfterDecode++;
                }
                if (list.Visibility == Visibility.Collapsed && grid.Opacity == 1)
                    firstGrid ??= CachedImage.BluePixelsAsync(body);
                if (grid.Visibility == Visibility.Collapsed && list.Opacity == 1 && samples.Count < 4)
                    samples.Add(CachedImage.BluePixelsAsync(list));
            }
            async Task CheckFirstPaintAsync()
            {
                await WaitForAsync(() => samples.Count == 4);
                await SettledAsync(page);
                await WaitForAsync(() => Descendants(list).OfType<Image>().Count(i => i.Source is BitmapImage { PixelWidth: > 0 }) >= 4);
                var first = await Task.WhenAll(samples);
                var steady = await CachedImage.BluePixelsAsync(list);
                Assert.True(steady > 6500 && first.Min() > steady * .85,
                    $"列表缓存封面首帧面积：{string.Join(", ", first)}，稳定后 {steady}");
                Assert.InRange(heldAfterDecode, 0, 2);
            }
            try
            {
                if (count == 6)
                {
                    ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 1;
                    await SettledAsync(page);
                }
                // 预取会先解码视口外的海报。切布局前等首行确实就绪，不拿任意四个已解码对象作基准。
                await WaitForAsync(() => Descendants(grid).OfType<AnimeCard>().Count(card =>
                {
                    if (card is not { IsLoaded: true, ActualHeight: > 0, Opacity: 1, DisplayedCover: BitmapImage { PixelWidth: > 0 } }) return false;
                    var top = card.TransformToVisual(grid).TransformPoint(default).Y;
                    return top >= 0 && top + card.ActualHeight <= grid.ActualHeight;
                }) >= 4);
                // 解码尺寸可能早于实际绘制。只在点击前确认网格基准，切换后仍从第一帧取样。
                var original = await CachedImage.BluePixelsAsync(body);
                for (var i = 0; original <= 50_000 && i < 8; ++i)
                {
                    await Task.Delay(16);
                    original = await CachedImage.BluePixelsAsync(body);
                }
                Assert.True(original > 50_000, $"{style} 初始网格封面面积 {original}，视口 {grid.ActualWidth} × {grid.ActualHeight}");
                var reads = source.DetailCalls;
                CompositionTarget.Rendering += Capture;
                var button = (FrameworkElement)page.FindName("ListLayoutButton");
                var reverse = (FrameworkElement)page.FindName("GridLayoutButton");
                if (count == 6)
                {
                    Assert.True(button.Focus(FocusState.Keyboard));
                    mouse.Key(VirtualKey.Space);
                }
                else
                {
                    if (!enabled)
                    {
                        // 行已排完但封面未加载，此刻撤回、立即重开不能让旧回调抢走输入。
                        mouse.Click(button);
                        root.UpdateLayout();
                        mouse.Click(reverse);
                        Assert.Equal(Visibility.Visible, grid.Visibility);
                        Assert.True(body.IsHitTestVisible);
                    }
                    mouse.Click(button);
                    // 冷开时首次布局本身可能超过解码预算，挂载前的时间不能冒充图片加载。
                    if (style == "Fluent11") Thread.Sleep(180);
                }
                await CheckFirstPaintAsync();
                Assert.True(reverse.Focus(FocusState.Keyboard));
                firstGrid = null;
                mouse.Key(VirtualKey.Space);
                root.UpdateLayout();
                // 有动效时首帧还是列表，不能提前要求它已经铺满网格封面。
                Assert.True(await CachedImage.BluePixelsAsync(body) > 6500);
                await WaitForAsync(() => firstGrid != null);
                Assert.True(await firstGrid! > 50_000);
                await SettledAsync(page);
                if (enabled)
                {
                    ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = count == 6 ? 0 : 1;
                    await SettledAsync(page);
                }
                samples.Clear();
                heldAfterDecode = 0;
                Assert.True(button.Focus(FocusState.Keyboard));
                mouse.Key(VirtualKey.Space);
                await CheckFirstPaintAsync();
                if (count == 16)
                {
                    var menuButton = Find<DropDownButton>(list.ContainerFromIndex(0), _ => true);
                    var menu = Assert.IsType<MenuFlyout>(menuButton.Flyout);
                    mouse.Click(menuButton);
                    try
                    {
                        await WaitForAsync(() => menu.IsOpen);
                        Assert.NotEmpty(menu.Items);
                    }
                    finally { menu.Hide(); }
                }
                Assert.Equal(reads, source.DetailCalls);
            }
            finally { CompositionTarget.Rendering -= Capture; }
        });

    private static Task WithCachedPageAsync(string style, bool enabled, int count,
        Func<Grid, ManagementPage, Source, Task> verify, bool grouped = false)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style, ThemeSetting = "Light" });
            await using var theme = new ThemeService(settings, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            var covers = Enumerable.Range(0, grouped ? count * 2 : count).Select(_ => new CachedImage(false, 640, 960)).ToArray();
            var items = covers.Select((cover, index) => Item(cover.Id) with
            {
                Title = (index < count ? "灯塔" : "星空") + (index * 5 + 1) % count,
                CoverURL = cover.Url,
            }).ToDictionary(item => item.ID);
            var source = new Source { Detail = (id, _) => Task.FromResult<Anime?>(items[id]) };
            var page = fixture.Mine(source);
            page.Width = count == 6 ? 1083 : 923;
            page.Height = count == 6 ? 752 : 666;
            try
            {
                for (var i = 0; i < covers.Length; i++)
                    await tracking.SetStatusAsync(covers[i].Id, i < count ? AnimeTrackingStatus.Watching : AnimeTrackingStatus.Following);
                if (count == 6) SetScale(root.XamlRoot!, 1.25f);
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                await verify(root, page, source);
            }
            finally
            {
                await DetachAsync(root, page);
                if (count == 6) SetScale(root.XamlRoot!, 1);
                foreach (var cover in covers) cover.Dispose();
            }
        });

    [Theory]
    [InlineData("Paper", true, true)]
    [InlineData("Fluent11", true, true)]
    [InlineData("Fluent10", true, true)]
    [InlineData("Paper", true, false)]
    [InlineData("Paper", false, true)]
    public Task LongSectionsKeepVisibleContentOnTheFirstFrameAfterSwitchingAtTheBottom(string style, bool grid, bool enabled)
        => WithPageAsync(async (root, page, _) =>
        {
            // 1120 × 715 的窗口扣去侧栏、标题栏和工作区边框。
            page.Width = 923;
            page.Height = 666;
            root.UpdateLayout();
            await ShowLayoutAsync(root, page, grid);
            var results = Results(page, grid);
            var mouse = new DesktopTestMouse(root);
            foreach (var status in new[] { AnimeTrackingStatus.Following, AnimeTrackingStatus.Watching })
            {
                End(root, results);
                mouse.Click(Section(page, status));
                await page.PendingRead;
                Assert.Equal(status, page.ViewModel.SelectedSection.Status);
                await AssertVisibleBodyAsync(page, results);
                await SettledAsync(page);
                AtStart(root, results);
            }
        }, style, enabled);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task SortingPublishesOnlyTheFinalOrderAndKeepsTheBatchSelection(bool search, bool batch)
        => WithPageAsync(async (root, page, source) =>
        {
            if (search)
            {
                await SubmitAsync(root, page, "灯塔");
                await SettledAsync(page);
            }
            var entries = page.ViewModel.Entries;
            Assert.Equal(search ? 60 : 33, entries.Count);
            var sort = (ComboBox)page.FindName("SortComboBox");
            var active = Results(page, !batch);
            var reads = source.DetailCalls;
            var selected = new[] { entries[1], entries[^1] };
            if (batch)
            {
                page.SetBatchMode(true);
                root.UpdateLayout();
                await WaitForAsync(() => Scroll(active).ScrollableHeight > 500);
                active.SelectedItems.Add(selected[0]);
            }
            End(root, active);
            if (batch) active.SelectedItems.Add(selected[1]);

            var before = entries.ToDictionary(entry => entry.Anime.ID);
            var changes = new List<NotifyCollectionChangedAction>();
            entries.CollectionChanged += (_, e) => changes.Add(e.Action);
            sort.SelectedIndex = 1;
            Assert.True(changes.Count == 1, $"{entries.Count} 部作品改为按标题排序，通知 {changes.Count} 次，"
                + $"其中 Move {changes.Count(action => action == NotifyCollectionChangedAction.Move)} 次");
            Assert.Same(entries, page.ViewModel.Entries);
            Assert.Equal(before.Keys.Order(), entries.Select(entry => entry.Anime.ID));
            Assert.All(entries, entry => Assert.Same(before[entry.Anime.ID], entry));
            await AssertVisibleBodyAsync(page, active);
            AtStart(root, active);
            await SettledAsync(page);
            CheckSelection();

            // 合成作品均无评分。更改排序键但次序不变时仍要回顶，不必重建容器。
            changes.Clear();
            End(root, active);
            sort.SelectedIndex = 2;
            Assert.Empty(changes);
            AtStart(root, active);
            await SettledAsync(page);
            CheckSelection();
            Assert.Equal(reads, source.DetailCalls);

            if (batch)
            {
                page.SetBatchMode(false);
                Assert.Empty(active.SelectedItems);
                Assert.Equal(Visibility.Visible, Results(page, true).Visibility);
                AtStart(root, Results(page, true));
            }
            else
            {
                sort.SelectedIndex = 1;
                await SettledAsync(page);
                End(root, active);
                await page.ViewModel.LoadAsync();
                Assert.Empty(changes);
                Assert.True(Scroll(active).VerticalOffset > 500);
            }

            void CheckSelection()
            {
                if (!batch) return;
                Assert.Equal(selected.Select(entry => entry.Anime.ID).Order(),
                    active.SelectedItems.Cast<MineEntry>().Select(entry => entry.Anime.ID).Order());
                Assert.Equal("已选 2 部", ((TextBlock)page.FindName("BatchCountText")).Text);
            }
        });

    [Theory]
    [InlineData("Fluent11", true, false)]
    [InlineData("Fluent10", true, true)]
    [InlineData("Paper", true, false)]
    [InlineData("Paper", false, true)]
    public Task LayoutAndBatchChangesKeepContentAndEachViewPosition(string style, bool enabled, bool batchFirst)
        => WithPageAsync(async (root, page, source) =>
        {
            page.Width = 923;
            page.Height = 666;
            var grid = Results(page, true);
            var list = Results(page, false);
            var mouse = new DesktopTestMouse(root);
            var reads = source.DetailCalls;
            End(root, grid);
            var gridOffset = Scroll(grid).VerticalOffset;
            await SwitchAsync(batchFirst ? "BatchButton" : "ListLayoutButton", list);
            End(root, list);
            var listOffset = Scroll(list).VerticalOffset;
            await SwitchAsync(batchFirst ? "BatchButton" : "GridLayoutButton", grid);
            Assert.Equal(gridOffset, Scroll(grid).VerticalOffset, 1);
            await SwitchAsync(batchFirst ? "ListLayoutButton" : "BatchButton", list);
            Assert.Equal(Math.Min(listOffset, Scroll(list).ScrollableHeight), Scroll(list).VerticalOffset, 1);
            if (!batchFirst)
            {
                await SwitchAsync("BatchButton", grid);
                Assert.Equal(gridOffset, Scroll(grid).VerticalOffset, 1);
                await SwitchAsync("ListLayoutButton", list);
            }
            // 底部会随批量工具条的高度自然贴边。中间位置不应改变。
            Scroll(list).ChangeView(null, 740, null, true);
            root.UpdateLayout();
            var previous = Scroll(list).VerticalOffset;
            await SwitchAsync("BatchButton", list);
            Assert.Equal(ListViewSelectionMode.Multiple, list.SelectionMode);
            Assert.Equal(previous, Scroll(list).VerticalOffset, 1);
            list.SelectedItems.Add(page.ViewModel.Entries[^1]);
            await SwitchAsync("ListLayoutButton", list);
            Assert.Single(list.SelectedItems);
            await SwitchAsync("BatchButton", list);
            Assert.Empty(list.SelectedItems);
            Assert.Equal(previous, Scroll(list).VerticalOffset, 1);
            Assert.Equal(reads, source.DetailCalls);

            async Task SwitchAsync(string button, ListViewBase target)
            {
                mouse.Click((FrameworkElement)page.FindName(button));
                Assert.Equal(Visibility.Visible, target.Visibility);
                await AssertVisibleBodyAsync(page, target);
                await WaitForAsync(() => (target == grid ? list : grid).Visibility == Visibility.Collapsed
                    && ((Grid)page.FindName("SectionBody")).IsHitTestVisible);
                await AssertVisibleBodyAsync(page, target);
                await SettledAsync(page);
                root.UpdateLayout();
            }
        }, style, enabled);

    [Theory]
    [InlineData("Fluent10", true)]
    [InlineData("Fluent11", true)]
    [InlineData("Paper", true)]
    [InlineData("Paper", false)]
    public Task BatchToolsKeepTheToggleInPlaceAndMoveTheListContinuously(string style, bool enabled)
        => WithPageAsync(async (root, page, _) =>
        {
            page.Width = 923;
            root.UpdateLayout();
            var mouse = new DesktopTestMouse(root);
            var toggle = (FrameworkElement)page.FindName("BatchButton");
            var tray = (Border)page.FindName("BatchBar");
            var body = (Grid)page.FindName("SectionBody");
            var grid = Results(page, true);
            var list = Results(page, false);
            var left = toggle.TransformToVisual(page).TransformPoint(default).X;
            var width = toggle.ActualWidth;
            double Top(FrameworkElement item) => item.TransformToVisual(body).TransformPoint(default).Y;
            var top = Top(grid);
            Click();
            if (!body.IsHitTestVisible)
            {
                // 冷开列表还未交接时，旧海报不能先被批量工具条推走一次。
                Assert.Equal(Visibility.Visible, grid.Visibility);
                Assert.Equal(top, Top(grid), 1);
            }
            await SettledAsync(page);
            await WaitForAsync(() => tray.Visibility == Visibility.Visible && tray.IsHitTestVisible);
            root.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, grid.Visibility);
            var opened = Top(list);
            Assert.True(opened > top + 40);
            Click();
            await SettledAsync(page);
            await WaitForAsync(() => tray.Visibility == Visibility.Collapsed);
            await ShowLayoutAsync(root, page, false);
            Assert.Equal(top, Top(list), 1);

            Click();
            if (enabled)
            {
                Assert.Equal(top, Top(list), 1);
                Assert.False(tray.IsHitTestVisible);
                await WaitForAsync(() => Top(list) > top + 1);
                var mid = Top(list);
                Assert.True(mid < opened - 1);
                Click();
                Assert.InRange(Math.Abs(Top(list) - mid), 0, 1);
                Assert.False(tray.IsHitTestVisible);
                await WaitForAsync(() => tray.Visibility == Visibility.Collapsed);
                root.UpdateLayout();
            }
            else
            {
                Assert.Equal(opened, Top(list), 1);
                Assert.True(tray.IsHitTestVisible);
                Click();
                Assert.Equal(Visibility.Collapsed, tray.Visibility);
            }
            Assert.Equal(top, Top(list), 1);
            Assert.Equal(ListViewSelectionMode.None, list.SelectionMode);

            void Click()
            {
                mouse.Click(toggle);
                root.UpdateLayout();
                Assert.Equal(left, toggle.TransformToVisual(page).TransformPoint(default).X, 1);
                Assert.Equal(width, toggle.ActualWidth, 1);
            }
        }, style, enabled);

    [Theory]
    [InlineData("reverse")]
    [InlineData("section")]
    [InlineData("leave")]
    public Task ColdListSwitchBlocksTheOldGridAndCanBeInterrupted(string interruption)
        => WithPageAsync(async (root, page, _) =>
        {
            page.Width = 923;
            page.Height = 666;
            var grid = Results(page, true);
            var list = Results(page, false);
            var body = (Grid)page.FindName("SectionBody");
            var mouse = new DesktopTestMouse(root);
            End(root, grid);
            var last = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(grid.Items.Count - 1));
            var card = Find<AnimeCard>(last, _ => true);
            await WaitForAsync(() => card.IsLoaded && card.ActualHeight > 0);
            Assert.InRange(card.TransformToVisual(grid).TransformPoint(default).Y, 0, grid.ActualHeight - 30);
            int clicks = 0;
            card.CardClicked += (_, _) => ++clicks;
            mouse.Click((FrameworkElement)page.FindName("ListLayoutButton"));
            Assert.Equal(Visibility.Visible, grid.Visibility);
            Assert.False(body.IsHitTestVisible);
            Assert.Null(body.RenderTransform);
            mouse.Click(card, 20, 30);
            card.Focus(FocusState.Keyboard);
            Assert.Equal(FocusState.Unfocused, card.FocusState);
            Assert.Equal(0, clicks);

            if (interruption == "reverse")
            {
                mouse.Click((FrameworkElement)page.FindName("GridLayoutButton"));
                Assert.Equal(Visibility.Collapsed, list.Visibility);
                Assert.True(body.IsHitTestVisible);
                Assert.Null(body.RenderTransform);
                mouse.Click(card, 20, 30);
                Assert.Equal(1, clicks);
                await AssertVisibleBodyAsync(page, grid);
            }
            else if (interruption == "leave")
            {
                // 首轮布局已有列表行，图片还没有接手。此时离页必须同时撤掉画面与输入等待。
                Task? leaving = null;
                void OnRendering(object? sender, object args)
                {
                    if (leaving == null && !body.IsHitTestVisible && list.ContainerFromIndex(0) is FrameworkElement { ActualHeight: > 0 })
                        leaving = DetachAsync(root, page);
                }
                CompositionTarget.Rendering += OnRendering;
                try { await WaitForAsync(() => leaving != null); }
                finally { CompositionTarget.Rendering -= OnRendering; }
                await leaving!;
                Assert.True(body.IsHitTestVisible);
                Assert.Equal(1, list.Opacity);
                Assert.Equal(Visibility.Collapsed, grid.Visibility);
                Assert.Null(body.RenderTransform);
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Null(body.RenderTransform);
            }
            else
            {
                mouse.Click(Section(page, AnimeTrackingStatus.Following));
                await page.PendingRead;
                Assert.Equal(27, page.ViewModel.Entries.Count);
            }

            await WaitForAsync(() => body.IsHitTestVisible && list.Opacity == 1);
            await SettledAsync(page);
            root.UpdateLayout();
            Assert.Equal(interruption == "reverse" ? Visibility.Visible : Visibility.Collapsed, grid.Visibility);
            if (interruption != "reverse") AtStart(root, list);
        });

    [Fact]
    public void ExplicitSortNotifiesOnceEvenWhenTheResultCountChanges()
    {
        var items = new ExplicitSortCollection<int> { 1, 2, 3 };
        var counts = new List<int>();
        ((System.ComponentModel.INotifyPropertyChanged)items).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(items.Count)) counts.Add(items.Count);
        };
        var results = new List<int[]>();
        items.CollectionChanged += (_, args) =>
        {
            Assert.Equal(NotifyCollectionChangedAction.Reset, args.Action);
            results.Add(items.ToArray());
        };

        items.ApplyOrder([3, 1]);
        Assert.Equal(new[] { 3, 1 }, Assert.Single(results));
        items.ApplyOrder([3, 1]);
        Assert.Single(results);
        items.ApplyOrder([1, 2, 3]);
        Assert.Equal(new[] { 1, 2, 3 }, results[1]);
        items.ApplyOrder([3, 2, 1]);
        Assert.Equal(3, results.Count);
        Assert.Equal(new[] { 2, 3 }, counts);
    }

    [Theory]
    [InlineData("Fluent10", 30, 913, 1f)]
    [InlineData("Fluent11", 2, 913, 1f)]
    [InlineData("Paper", 30, 880, 1.25f)]
    public Task MineReservesOnlyTheVisibleSlotsAsSoonAsTheFirstGroupSizeIsKnown(string style, int count, int width, float scale)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, () => false);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            for (var id = 1; id <= count; ++id) await tracking.SetStatusAsync(id, AnimeTrackingStatus.Watching);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Mine(new Source
            {
                Detail = async (id, ct) =>
                {
                    entered.TrySetResult();
                    await resume.Task.WaitAsync(ct);
                    return Item(id);
                }
            });
            page.Width = width;
            page.Height = 675;
            try
            {
                SetScale(root.XamlRoot!, scale);
                await AttachAsync(root, page);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                root.UpdateLayout();
                var grid = Results(page, true);
                var slots = Assert.IsType<ItemsRepeater>(page.FindName("InitialPosters"));
                Assert.Equal(Visibility.Visible, slots.Visibility);
                Assert.False(slots.IsHitTestVisible);
                Assert.Empty(page.ViewModel.Entries);
                var items = Assert.IsType<int[]>(slots.ItemsSource);
                Assert.InRange(items.Length, Math.Min(4, count), Math.Min(15, count));
                var positions = items.Select(i =>
                {
                    var slot = Assert.IsAssignableFrom<FrameworkElement>(slots.TryGetElement(i));
                    var p = slot.TransformToVisual(page).TransformPoint(default);
                    return (p.X, p.Y, slot.ActualWidth, slot.ActualHeight);
                }).ToArray();
                resume.SetResult();
                await page.PendingActivation;
                root.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, slots.Visibility);
                Assert.Null(slots.ItemsSource);
                Assert.Equal(count, page.ViewModel.Entries.Count);
                foreach (var index in items)
                {
                    var cell = (FrameworkElement)((GridViewItem)grid.ContainerFromIndex(index)).ContentTemplateRoot;
                    var p = cell.TransformToVisual(page).TransformPoint(default);
                    var before = positions[index];
                    Assert.InRange(Math.Abs(before.X - p.X) + Math.Abs(before.Y - p.Y), 0, 2);
                    Assert.InRange(Math.Abs(before.ActualWidth - cell.ActualWidth) + Math.Abs(before.ActualHeight - cell.ActualHeight), 0, 2);
                }
            }
            finally
            {
                resume.TrySetResult();
                SetScale(root.XamlRoot!, 0);
                await DetachAsync(root, page);
                await page.PendingActivation;
            }
        });

    [Theory]
    [InlineData("Paper")]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    public Task FirstReadAndCountChangesKeepTheMineHeaderAndStatusTargetsInPlace(string style)
        => WithPageAsync((root, page, _) =>
        {
            page.Width = 920;
            var vm = page.ViewModel;
            vm.IsLoading = true;
            var spinner = Descendants((ContentControl)page.FindName("PageHeading")).OfType<ProgressRing>().Single();
            var targets = vm.MainSections.Select(s => (FrameworkElement)Section(page, s.Status))
                .Append((Button)page.FindName("HiddenToggle")).Append((Button)page.FindName("TagsNavButton"))
                .Append(spinner).ToArray();
            (double X, double Width)[] Read(int count)
            {
                foreach (var section in vm.MainSections) section.Count = count;
                vm.TagCount = count;
                vm.SummaryText = count == 0 ? "" : $"共 {count * vm.MainSections.Count} 部";
                root.UpdateLayout();
                return targets.Select(b => (b.TransformToVisual(page).TransformPoint(default).X, b.ActualWidth)).ToArray();
            }
            var initial = Read(0);
            Assert.True(initial.All(b => b.Width > 0 && b.X + b.Width <= page.ActualWidth));
            Assert.Equal(initial, Read(30));
            Assert.Equal(initial, Read(999));
            Assert.Equal(initial, Read(9));
            return Task.CompletedTask;
        }, style);

    [Theory]
    [InlineData("Paper", false)]
    [InlineData("Fluent10", true)]
    [InlineData("Fluent11", false)]
    public Task MineLayoutReversesFromTheVisibleFrameAndSettlesOnAppearanceChange(string style, bool batch)
        => WithCachedPageAsync(style, true, 8, async (root, page, source) =>
        {
            var list = Results(page, false);
            var grid = Results(page, true);
            var body = (Grid)page.FindName("SectionBody");
            var mouse = new DesktopTestMouse(root);
            var reads = source.DetailCalls;
            void Switch(bool toGrid)
            {
                var name = batch ? "BatchButton" : toGrid ? "GridLayoutButton" : "ListLayoutButton";
                mouse.Click((FrameworkElement)page.FindName(name));
                Assert.Equal(Visibility.Visible, (toGrid ? grid : list).Visibility);
            }

            Switch(false);
            await WaitForAsync(() => list.Opacity >= .2);
            var current = (list.Opacity, grid.Opacity);
            Assert.InRange(list.Opacity, .2, .99999);
            Assert.False(body.IsHitTestVisible);
            Switch(true);
            Assert.Equal(current, (list.Opacity, grid.Opacity));
            await SettledAsync(page);
            Assert.Equal(Visibility.Collapsed, list.Visibility);
            Assert.Equal(Visibility.Visible, grid.Visibility);

            Switch(false);
            await WaitForAsync(() => list.Opacity >= .2);
            Assert.False(body.IsHitTestVisible);
            DesktopPresentationPreferences.NotifyAppearanceChanged();
            Assert.Equal(Visibility.Collapsed, grid.Visibility);
            Assert.Equal(Visibility.Visible, list.Visibility);
            Assert.True(body.IsHitTestVisible);
            Assert.Equal(1, list.Opacity);
            Assert.Equal(1, grid.Opacity);
            Assert.Equal(reads, source.DetailCalls);
        });

    [Fact]
    public Task EmptySectionsNeverWaitForANonexistentListRow()
        => WithPageAsync(async (root, page, _) =>
        {
            Invoke(Section(page, AnimeTrackingStatus.Completed));
            await page.PendingRead;
            await SettledAsync(page);
            Assert.Empty(page.ViewModel.Entries);
            var mouse = new DesktopTestMouse(root);
            mouse.Click((FrameworkElement)page.FindName("ListLayoutButton"));
            Assert.Equal(Visibility.Collapsed, Results(page, true).Visibility);
            Assert.True(((Grid)page.FindName("SectionBody")).IsHitTestVisible);
            Assert.Equal(1, Results(page, false).Opacity);
        });

    private static async Task AssertVisibleBodyAsync(ManagementPage page, ListViewBase results)
    {
        // 不强制布局。只采正文中间区域，工具栏、边框和滚动条都不能冒充新组的卡片。
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(page);
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        var body = (Grid)page.FindName("SectionBody");
        var start = Math.Max(body.TransformToVisual(page).TransformPoint(default).Y + 64,
            results.TransformToVisual(page).TransformPoint(default).Y);
        var top = (int)(start * bitmap.PixelHeight / page.ActualHeight) + 12;
        var edges = 0;
        for (var y = top; y < bitmap.PixelHeight - 12 && edges <= 100; ++y)
        {
            for (var x = bitmap.PixelWidth / 8; x < 7 * bitmap.PixelWidth / 8; ++x)
            {
                var i = (y * bitmap.PixelWidth + x) * 4;
                if (Math.Abs(pixels[i] - pixels[i - 4]) > 32 || Math.Abs(pixels[i + 3] - pixels[i - 1]) > 32) ++edges;
            }
        }
        var first = results.ContainerFromIndex(0) as FrameworkElement;
        Assert.True(edges > 100, $"{results.Name} 首帧正文边缘数 {edges}，滚动位置 {Descendants(results).OfType<ScrollViewer>().FirstOrDefault()?.VerticalOffset}，"
            + $"首项高度 {first?.ActualHeight}，已加载 {first?.IsLoaded}，正在读取 {page.ViewModel.IsLoading}，"
            + $"结果数 {results.Items.Count}，正文透明度 {body.Opacity}，层数 {body.Children.Count}，最上层高度 {((FrameworkElement)body.Children.Last()).ActualHeight}。");
    }

    [Theory]
    [InlineData("Paper", true, true)]
    [InlineData("Paper", false, true)]
    [InlineData("Fluent11", true, true)]
    [InlineData("Fluent10", false, true)]
    [InlineData("Fluent11", false, false)]
    public Task SortingShowsTheFirstWorkInBothLayoutsWithoutLosingPositionOnLayoutChanges(string style, bool grid, bool enabled)
        => WithPageAsync(async (root, page, source) =>
        {
            var sort = (ComboBox)page.FindName("SortComboBox");
            var body = (Grid)page.FindName("SectionBody");
            var reads = source.DetailCalls;
            await ShowLayoutAsync(root, page, grid);
            var active = Results(page, grid);
            var other = Results(page, !grid);
            End(root, active);
            await ShowLayoutAsync(root, page, !grid);
            End(root, other);
            await ShowLayoutAsync(root, page, grid);
            Assert.True(Scroll(active).VerticalOffset > 500);

            sort.SelectedIndex = 1;
            Assert.Equal(101, page.ViewModel.Entries[0].Anime.ID);
            if (enabled) Assert.IsType<CompositeTransform>(body.RenderTransform);
            else Assert.Null(body.RenderTransform);
            await AssertVisibleBodyAsync(page, active);
            AtStart(root, active);
            Assert.Null(sort.RenderTransform);
            await SettledAsync(page);
            AtStart(root, active);
            End(root, active);
            sort.SelectedIndex = 1;
            Assert.True(Scroll(active).VerticalOffset > 500);
            Assert.Null(body.RenderTransform);

            await ShowLayoutAsync(root, page, !grid);
            AtStart(root, other);
            End(root, other);
            sort.SelectedIndex = 0;
            AtStart(root, other);
            await SettledAsync(page);
            AtStart(root, other);
            Assert.Equal(reads, source.DetailCalls);
        }, style, enabled);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OnlyADifferentSectionStartsANewResult(bool grid)
        => WithPageAsync(async (root, page, _) =>
        {
            await ShowLayoutAsync(root, page, grid);
            var results = Results(page, grid);
            var body = (Grid)page.FindName("SectionBody");
            End(root, results);
            Invoke(Section(page, AnimeTrackingStatus.Watching));
            await page.PendingRead;
            Assert.True(Scroll(results).VerticalOffset > 500);
            Assert.Null(body.RenderTransform);

            Invoke(Section(page, AnimeTrackingStatus.Following));
            await page.PendingRead;
            Assert.Equal(27, page.ViewModel.Entries.Count);
            AtStart(root, results);
            Assert.True(Assert.IsType<CompositeTransform>(body.RenderTransform).TranslateX > 0);
            await SettledAsync(page);
            AtStart(root, results);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OnlyADifferentSubmittedQueryStartsANewResult(bool grid)
        => WithPageAsync(async (root, page, _) =>
        {
            await ShowLayoutAsync(root, page, grid);
            var results = Results(page, grid);
            var body = (Grid)page.FindName("SectionBody");
            foreach (var query in new[] { "灯塔", "灯塔 1" })
            {
                End(root, results);
                await SubmitAsync(root, page, query);
                Assert.Equal(query, page.ViewModel.Query);
                Assert.Equal(60, page.ViewModel.Entries.Count);
                AtStart(root, results);
                Assert.IsType<CompositeTransform>(body.RenderTransform);
                await SettledAsync(page);
                AtStart(root, results);
            }
            End(root, results);
            await SubmitAsync(root, page, " 灯塔 1 ");
            Assert.True(Scroll(results).VerticalOffset > 500);
            Assert.Null(body.RenderTransform);
            await SubmitAsync(root, page, "");
            Assert.Equal(MineView.Status, page.ViewModel.View);
            AtStart(root, results);
            Assert.True(Assert.IsType<CompositeTransform>(body.RenderTransform).TranslateX < 0);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ASlowSectionCannotStealTheScrollFromTheLastChoice(bool returnToOriginal)
        => WithPageAsync(async (root, page, source) =>
        {
            var results = Results(page, true);
            var body = (Grid)page.FindName("SectionBody");
            End(root, results);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var load = source.Detail;
            source.Detail = async (id, token) => { started.TrySetResult(); await gate.Task; return await load(id, token); };
            Invoke(Section(page, AnimeTrackingStatus.Following));
            var delayed = page.PendingRead;
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(Scroll(results).VerticalOffset > 500);
                Assert.Null(body.RenderTransform);
                source.Detail = load;
                Invoke(Section(page, returnToOriginal ? AnimeTrackingStatus.Watching : AnimeTrackingStatus.Following));
                await page.PendingRead;
                if (returnToOriginal)
                {
                    Assert.True(Scroll(results).VerticalOffset > 500);
                    Assert.Null(body.RenderTransform);
                }
                else
                {
                    AtStart(root, results);
                    Assert.IsType<CompositeTransform>(body.RenderTransform);
                    await SettledAsync(page);
                    End(root, results);
                }
            }
            finally { gate.TrySetResult(); await delayed; }
            Assert.True(Scroll(results).VerticalOffset > 500);
            Assert.Null(body.RenderTransform);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnOlderReadCannotTakeControlAfterARefreshOrWrite(bool write)
        => WithPageAsync(async (root, page, source) =>
        {
            var results = Results(page, true);
            var load = source.Detail;
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            source.Detail = async (id, token) => { started.TrySetResult(); await gate.Task; return await load(id, token); };
            var delayed = SubmitAsync(root, page, "灯塔");
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                source.Detail = load;
                if (write) await page.ChangeEntriesAsync([page.ViewModel.Entries[0]], AnimeTrackingStatus.Completed);
                else await page.ViewModel.LoadAsync();
                Assert.Equal(60, page.ViewModel.Entries.Count);
                await SettledAsync(page);
                End(root, results);
            }
            finally { gate.TrySetResult(); await delayed; }
            Assert.True(Scroll(results).VerticalOffset > 500);
            Assert.Null(((Grid)page.FindName("SectionBody")).RenderTransform);
        });

    [Fact]
    public Task ANewQueryShowsTheLatestSortingOnlyWhenTheRowsArrive()
        => WithPageAsync(async (root, page, source) =>
        {
            var results = Results(page, true);
            var body = (Grid)page.FindName("SectionBody");
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            End(root, results);
            source.Detail = async (id, _) => { await gate.Task; return Item(id) with { Title = $"灯塔 {id}" }; };
            var search = SubmitAsync(root, page, "灯塔");
            try
            {
                Assert.True(page.ViewModel.IsLoading);
                ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 1;
                Assert.Null(body.RenderTransform);
            }
            finally { gate.TrySetResult(); await search; }
            Assert.Equal(101, page.ViewModel.Entries[0].Anime.ID);
            AtStart(root, results);
            Assert.IsType<CompositeTransform>(body.RenderTransform);
        });

    [Fact]
    public Task FailedSearchPreservesThePreviousResultAndRetryStartsAtTheFirstMatch()
        => WithPageAsync(async (root, page, source) =>
        {
            var results = Results(page, true);
            End(root, results);
            var load = source.Detail;
            source.Detail = (_, _) => throw new InvalidOperationException("合成读取失败");
            await SubmitAsync(root, page, "灯塔");
            Assert.True(page.ViewModel.IsError);
            Assert.True(Scroll(results).VerticalOffset > 500);
            Assert.Null(((Grid)page.FindName("SectionBody")).RenderTransform);
            source.Detail = load;
            await SubmitAsync(root, page, "灯塔");
            Assert.False(page.ViewModel.IsError);
            AtStart(root, results);
        });

    [Fact]
    public Task RefreshAndBatchWritesKeepPositionAndReactivationDoesNotReplayMotion()
        => WithPageAsync(async (root, page, _) =>
        {
            await ShowLayoutAsync(root, page, false);
            var results = Results(page, false);
            End(root, results);
            await page.ViewModel.LoadAsync();
            root.UpdateLayout();
            Assert.True(Scroll(results).VerticalOffset > 500);
            await DetachAsync(root, page);
            await AttachAsync(root, page);
            await page.PendingActivation;
            root.UpdateLayout();
            await WaitForAsync(() => Scroll(results).ScrollableHeight > 500);
            Assert.Null(((Grid)page.FindName("SectionBody")).RenderTransform);
            End(root, results);
            page.SetBatchMode(true);
            await page.ChangeEntriesAsync(page.ViewModel.Entries.TakeLast(2).ToArray(), AnimeTrackingStatus.Completed);
            page.SetBatchMode(false);
            root.UpdateLayout();
            Assert.Equal(31, page.ViewModel.Entries.Count);
            Assert.True(Scroll(results).VerticalOffset > 500);
            Assert.Null(((Grid)page.FindName("SectionBody")).RenderTransform);
        });

    [Fact]
    public Task ChangingTheSavedTagStartsAtItsFirstPreviewButReselectingItDoesNot()
        => WithPageAsync(async (root, page, _) =>
        {
            Invoke((Button)page.FindName("TagsNavButton"));
            await page.PendingRead;
            await SettledAsync(page);
            var grid = Assert.IsType<GridView>(page.FindName("TagPreviewGrid"));
            var tag = page.ViewModel.TagList.Single(t => !t.IsSelected).TagName;
            Button Choice() => Find<Button>(page, b => Equals(b.Tag, tag) && b.Content is string);
            End(root, grid);
            Invoke(Choice());
            await page.PendingRead;
            Assert.Equal(tag, page.ViewModel.SelectedTag);
            await AssertVisibleBodyAsync(page, grid);
            AtStart(root, grid);
            await SettledAsync(page);
            End(root, grid);
            Invoke(Choice());
            await page.PendingRead;
            Assert.True(Scroll(grid).VerticalOffset > 500);
            Assert.Null(((Grid)page.FindName("SectionBody")).RenderTransform);
        });

    private static Task WithPageAsync(Func<Grid, ManagementPage, Source, Task> verify, string style = "Paper", bool enabled = true)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(settings, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var tracking = new TrackingService(fixture.Factory);
            for (int id = 101; id <= 160; id++)
                await tracking.SetStatusAsync(id, id <= 133 ? AnimeTrackingStatus.Watching : AnimeTrackingStatus.Following);
            var tags = new SavedTagService(fixture.Factory);
            await tags.SaveTagAsync("科幻");
            await tags.SaveTagAsync("旅行");
            var source = new Source
            {
                Detail = (id, _) => Task.FromResult<Anime?>(Item(id) with { Title = $"灯塔 {id}" }),
                Search = (_, _, _) => Task.FromResult((Enumerable.Range(101, 24).Select(Item).ToList(), 24)),
            };
            var page = fixture.Mine(source);
            page.Width = 1120;
            page.Height = 715;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                Assert.Equal(33, page.ViewModel.Entries.Count);
                await WaitForAsync(() => Scroll(Results(page, true)).ScrollableHeight > 500);
                await verify(root, page, source);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; await page.PendingOperation; }
        });

    private static Button Section(ManagementPage page, AnimeTrackingStatus status)
        => Find<Button>(page, b => b.Tag is TrackingStatusSection section && section.Status == status);

    private static ListViewBase Results(ManagementPage page, bool grid)
        => (ListViewBase)page.FindName(grid ? "MineGrid" : "MineList");

    private static ScrollViewer Scroll(ListViewBase results) => Find<ScrollViewer>(results, _ => true);

    private static Task SettledAsync(ManagementPage page)
        => WaitForAsync(() => (Grid)page.FindName("SectionBody") is { RenderTransform: null, IsHitTestVisible: true });

    private static async Task ShowLayoutAsync(Grid root, ManagementPage page, bool grid)
    {
        if (Results(page, grid).Visibility == Visibility.Visible) return;
        var button = (FrameworkElement)page.FindName(grid ? "GridLayoutButton" : "ListLayoutButton");
        Assert.True(button.Focus(FocusState.Keyboard));
        new DesktopTestMouse(root).Key(VirtualKey.Space);
        await SettledAsync(page);
        root.UpdateLayout();
        Assert.Equal(Visibility.Visible, Results(page, grid).Visibility);
        await WaitForAsync(() => Scroll(Results(page, grid)).ScrollableHeight > 500);
    }

    private static Task SubmitAsync(Grid root, ManagementPage page, string query)
    {
        var box = (AutoSuggestBox)page.FindName("SearchBox");
        box.Text = query;
        Assert.True(Find<TextBox>(box, _ => true).Focus(FocusState.Keyboard));
        new DesktopTestMouse(root).Key(VirtualKey.Enter);
        return page.PendingRead;
    }

    private static void End(Grid root, ListViewBase results)
    {
        root.UpdateLayout();
        var viewer = Scroll(results);
        viewer.ChangeView(null, viewer.ScrollableHeight, null, true);
        root.UpdateLayout();
        Assert.True(viewer.VerticalOffset > 500, $"滚动位置 {viewer.VerticalOffset}/{viewer.ScrollableHeight}");
    }

    private static void AtStart(Grid root, ListViewBase results)
    {
        root.UpdateLayout();
        Assert.InRange(Scroll(results).VerticalOffset, 0, 1);
        var first = Assert.IsAssignableFrom<FrameworkElement>(results.ContainerFromIndex(0));
        Assert.Same(results.Items[0], results.ItemFromContainer(first));
        Assert.InRange(first.TransformToVisual(results).TransformPoint(default).Y - first.Margin.Top, -1, 1);
    }
}
