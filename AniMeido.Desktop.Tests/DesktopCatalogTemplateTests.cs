using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.App.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Xunit;
using Xunit.Abstractions;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Diagnostics;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Input.Preview.Injection;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopCatalogTemplateTests(ITestOutputHelper output)
{
    [Theory]
    [MemberData(nameof(DesktopInteractionRenderTests.Modes), MemberType = typeof(DesktopInteractionRenderTests))]
    public Task SeasonFiltersFitTheToolbarAndSelectedCountUsesTheLabelColor(DesktopVisualStyle visual, bool dark)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, dark, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((year, _, _) => Task.FromResult(Enumerable.Range(1, 12)
                .Select(i => Item(i, $"作品 {i}") with { AirDate = new DateOnly(year, 4, i), MediaFormat = AnimeMediaFormat.Ova }).ToList()));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = 800, Height = 680 };
            try
            {
                await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
                await AttachAsync(root, page);
                await WaitAsync(root, () => page.ViewModel.Entries.Count == 12);
                var all = Find<ToggleButton>(page, c => c.Tag is PastSeasonFormatChip { Format: null });
                Assert.True(all.IsChecked);
                var label = Find<TextBlock>(all, text => text.Text == "全部");
                var count = Find<TextBlock>(all, text => text.Text == "12");
                Assert.Equal(((SolidColorBrush)label.Foreground).Color, ((SolidColorBrush)count.Foreground).Color);
                var gap = count.TransformToVisual(label).TransformPoint(default).X - label.ActualWidth;
                Assert.InRange(gap, 4, 13);
                var shelf = Find<DesktopWheelShelf>(page, s => DesktopAcceptanceInputTests.Descendants(s).Contains(all));
                Assert.InRange(shelf.ScrollableWidth, 0, 1);
                var heading = (ContentControl)page.FindName("PageHeading");
                var picker = (Button)page.FindName("SeasonPickerButton");
                Assert.InRange(picker.TransformToVisual(heading).TransformPoint(new Point(0, picker.ActualHeight / 2)).Y, 0, heading.ActualHeight);
                Assert.True(picker.TransformToVisual(heading).TransformPoint(default).X > heading.ActualWidth);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task SeasonPickerBuildsOnFirstOpeningAndPreservesButtonsAcrossYearChanges()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((year, _, _) => Task.FromResult(SeasonItems(year)));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance);
            var picker = (Button)page.FindName("SeasonPickerButton");
            var flyout = Assert.IsType<Flyout>(picker.Flyout);
            var content = (FrameworkElement)flyout.Content;
            try
            {
                await page.OnNavigatedToAsync(new PastSeasonTarget(2023, Season.Spring));
                await AttachAsync(root, page);
                await WaitAsync(root, () => page.ViewModel.Entries.Count == 2);
                Assert.Empty(Children<NumberBox>(content));
                flyout.ShowAt(picker);
                var year = Assert.Single(Children<NumberBox>(content));
                Assert.Equal(2023, year.Value);
                ToggleButton[] Choices() => Children<ToggleButton>(content).Where(b => b.Content is string).ToArray();
                var choices = Choices();
                Assert.Equal(4, choices.Length);
                Assert.True(choices[1].IsChecked);
                year.Value = 2024;
                Assert.Equal(choices, Choices());
                Assert.All(choices, button => Assert.False(button.IsChecked));
                typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(choices[2], null);
                await WaitAsync(root, () => page.ViewModel.Entries.FirstOrDefault()?.Anime.SeasonYear == 2024 && !flyout.IsOpen);
                flyout.ShowAt(picker);
                Assert.Same(year, Assert.Single(Children<NumberBox>(content)));
                Assert.Equal(2024, year.Value);
                Assert.Equal(choices, Choices());
                Assert.True(choices[2].IsChecked);
            }
            finally { flyout.Hide(); await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(960, 5)]
    [InlineData(900, 5)]
    [InlineData(660, 3)]
    [InlineData(440, 2)]
    public Task CatalogSearchAndPosterRowsShareTheContentEdges(int width, int columns)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((year, _, _) => Task.FromResult(Enumerable.Range(1, 10)
                .Select(i => Item(i, $"第 {i} 部") with { AirDate = new DateOnly(year, 4, i) }).ToList()));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = width, Height = 780 };
            var previous = DesktopPresentationPreferences.UseDetailedCatalogCards;
            DesktopPresentationPreferences.Apply(false, DesktopPresentationPreferences.ShowPlanReminders);
            try
            {
                await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
                await AttachAsync(root, page);
                var rows = (ItemsRepeater)page.FindName("CatalogRows");
                var viewer = (ScrollViewer)page.FindName("CatalogScroller");
                await WaitAsync(root, () => VisibleCards(rows).Length >= columns);
                var cards = VisibleCards(rows).OrderBy(Top).ThenBy(Left).ToArray();
                var first = cards.Where(card => Math.Abs(Top(card) - Top(cards[0])) < 1).ToArray();
                Assert.Equal(columns, first.Length);
                Assert.InRange(Math.Abs(Left(first[0])), 0, 1);
                Assert.InRange(viewer.ViewportWidth - Right(first[^1]), -1, columns);
                for (var i = 1; i < columns; i++)
                    Assert.InRange(Left(first[i]) - Right(first[i - 1]), 15, 17);
                var search = (AutoSuggestBox)page.FindName("FilterBox");
                var toggle = (ToggleSwitch)page.FindName("HideCompletedSwitch");
                var sort = (Button)page.FindName("SortDirectionButton");
                var summary = (TextBlock)page.FindName("SeasonSummary");
                var prev = (Button)page.FindName("PrevSeasonButton");
                Assert.True(Right(summary) < Left(prev));
                Assert.True(Right((Button)page.FindName("NextSeasonButton")) <= viewer.ViewportWidth + 1);
                Assert.InRange(Math.Abs(Left(search)), 0, 1);
                Assert.InRange(search.ActualWidth, 180, 360);
                Assert.InRange(Math.Abs(Right(sort) - viewer.ViewportWidth), 0, 1);
                Assert.True(Right(search) < Left(toggle) || Top(search) + search.ActualHeight < Top(toggle));
                Assert.InRange(Math.Abs(Top(sort) + sort.ActualHeight / 2 - Top(toggle) - toggle.ActualHeight / 2), 0, 1);
                Assert.True(toggle.ActualHeight <= 36);
                var label = Find<TextBlock>(page, text => text.Text == "隐藏看过");
                var track = Find<Grid>(toggle, element => element.Name == "SwitchAreaGrid");
                Assert.True(label.ActualWidth > 0 && Right(label) < Left(track));
                Assert.InRange(Math.Abs(Top(track) + track.ActualHeight / 2 - Top(label) - label.ActualHeight / 2), 0, 1);

                double Top(FrameworkElement item) => item.TransformToVisual(viewer).TransformPoint(default).Y;
                double Left(FrameworkElement item) => item.TransformToVisual(viewer).TransformPoint(default).X;
                double Right(FrameworkElement item) => Left(item) + item.ActualWidth;
            }
            finally
            {
                await DetachAsync(root, page);
                DesktopPresentationPreferences.Apply(previous, DesktopPresentationPreferences.ShowPlanReminders);
            }
        });

    [Theory]
    [InlineData(960, false)]
    [InlineData(660, true)]
    public Task SeasonFormatButtonsKeepTheirPositionsAndSelectionWhileCountsChange(int width, bool selectOva)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new AniMeido.App.Services.DesktopSettingsStore(fixture);
            await store.SaveAsync(new AniMeido.App.Services.DesktopSettings { VisualStyle = "Paper", ThemeSetting = "Dark", FontStyle = "Serif", CatalogCardStyle = selectOva ? "Cover" : "Detailed" });
            await using var theme = new AniMeido.App.Services.ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var winter = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            static List<Anime> Items(int total, int ova, int tv, int ona, int movie, int year, int month)
                => Enumerable.Range(0, total).Select(i => Item(month * 10_000 + i, $"合成季度作品 {i:D3}") with
                {
                    AirDate = new DateOnly(year, month, 1),
                    MediaFormat = i < ova ? AnimeMediaFormat.Ova
                        : i < ova + tv ? AnimeMediaFormat.Television
                        : i < ova + tv + ona ? AnimeMediaFormat.Ona
                        : i < ova + tv + ona + movie ? AnimeMediaFormat.Movie : AnimeMediaFormat.Unknown,
                }).ToList();
            var source = new SeasonSource((year, season, _) => season == Season.Spring
                ? Task.FromResult(Items(253, 17, 100, 9, 2, year, 4)) : winter.Task);
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = width, Height = 720 };
            await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
            try
            {
                await AttachAsync(root, page);
                await WaitAsync(root, () => Chips().Length == 6 && page.ViewModel.Entries.Count == 253);
                var mouse = new DesktopTestMouse(root);
                var original = Chips();
                var ova = original.Single(chip => Format(chip) == AnimeMediaFormat.Ova);
                var shelf = DesktopAcceptanceInputTests.Descendants(page).OfType<DesktopWheelShelf>()
                    .Single(viewer => DesktopAcceptanceInputTests.Descendants(viewer).Contains(ova));
                if (selectOva)
                {
                    await WaitAsync(root, () => shelf.ScrollableWidth > 0);
                    shelf.ChangeView(shelf.ScrollableWidth, null, null, true);
                    await WaitAsync(root, () => shelf.HorizontalOffset > 0);
                    mouse.Click(ova);
                    await WaitAsync(root, () => page.ViewModel.SelectedFormat == AnimeMediaFormat.Ova && page.ViewModel.Entries.Count == 17);
                    Assert.Equal(original, Chips());
                }
                var selected = selectOva ? ova : original[0];
                var movie = original.Single(chip => Format(chip) == AnimeMediaFormat.Movie);
                Assert.True(movie.IsEnabled);
                var positions = original.Select(chip => (X: chip.TransformToVisual(shelf).TransformPoint(default).X, Width: chip.ActualWidth)).ToArray();
                var shelfOffset = shelf.HorizontalOffset;
                var name = width == 960 ? "wide" : "narrow";
                var prev = Assert.IsType<Button>(page.FindName("PrevSeasonButton"));
                mouse.MoveTo(prev);
                await UnoVisualEvidence.CaptureAsync(page, "E-acceptance", $"season-chips-{name}-00-spring");
                var rows = (ItemsRepeater)page.FindName("CatalogRows");
                var heading = (TextBlock)page.FindName("SeasonSummary");
                await WaitAsync(root, () => VisibleCards(rows).Length > 0);
                var springHeading = heading.Text;
                var oldSource = rows.ItemsSource;
                mouse.Click(prev);
                for (var frame = 0; frame < 22; frame++)
                {
                    root.UpdateLayout();
                    Assert.Same(oldSource, rows.ItemsSource);
                    Assert.Equal(springHeading, heading.Text);
                    Assert.NotEmpty(VisibleCards(rows));
                    Assert.All(VisibleCards(rows), card => Assert.Equal(4, card.Anime!.AirDate!.Value.Month));
                    Assert.Equal(Visibility.Collapsed, ((ItemsRepeater)page.FindName("SkeletonRepeater")).Visibility);
                    await Task.Delay(16);
                }
                await WaitAsync(root, () => page.ViewModel.IsLoading);
                await UnoVisualEvidence.CaptureAsync(page, "E-acceptance", $"season-chips-{name}-01-loading");
                AssertStable("spring", "17");

                var resultRegion = (Grid)VisualTreeHelper.GetParent((ScrollViewer)page.FindName("CatalogScroller"));
                Assert.Null(resultRegion.RenderTransform);
                winter.SetResult(Items(249, 9, 99, 10, 0, 2025, 1));
                await WaitAsync(root, () => resultRegion.RenderTransform is CompositeTransform { TranslateX: < 0 });
                for (var frame = 0; frame < 8; frame++)
                {
                    root.UpdateLayout();
                    var cards = VisibleCards(rows);
                    Assert.NotEmpty(cards);
                    int expectedMonth = heading.Text.Contains("冬", StringComparison.Ordinal) ? 1 : 4;
                    Assert.All(cards, card => Assert.Equal(expectedMonth, card.Anime!.AirDate!.Value.Month));
                    await Task.Delay(16);
                }
                await WaitAsync(root, () => !page.ViewModel.IsLoading && page.ViewModel.LoadedAnime.Count == 249);
                await UnoVisualEvidence.CaptureAsync(page, "E-acceptance", $"season-chips-{name}-02-winter");
                await WaitAsync(root, () => VisibleCards(rows).Length > 0 &&
                    VisibleCards(rows).All(card => card.Anime?.AirDate?.Month == 1));
                Assert.Contains("冬", heading.Text);
                AssertStable("winter", "9");
                Assert.False(movie.IsEnabled);
                Assert.Equal("0", Count(movie));
                Assert.Equal(selectOva ? 9 : 249, page.ViewModel.Entries.Count);

                void AssertStable(string stage, string ovaCount)
                {
                    var actual = Chips();
                    output.WriteLine($"{name}/{stage}: {string.Join(" | ", actual.Select(c => $"{Format(c)}:{Count(c)},selected={c.IsChecked},x={c.TransformToVisual(shelf).TransformPoint(default).X:0.#},width={c.ActualWidth:0.#}"))}");
                    Assert.Equal(original, actual);
                    Assert.Equal(selected, Assert.Single(actual, chip => chip.IsChecked == true));
                    Assert.Equal(ovaCount, Count(ova));
                    Assert.InRange(Math.Abs(shelfOffset - shelf.HorizontalOffset), 0, .5);
                    for (var i = 0; i < original.Length; i++)
                    {
                        Assert.InRange(Math.Abs(positions[i].X - original[i].TransformToVisual(shelf).TransformPoint(default).X), 0, .5);
                        Assert.InRange(Math.Abs(positions[i].Width - original[i].ActualWidth), 0, .5);
                    }
                }

                ToggleButton[] Chips() => DesktopAcceptanceInputTests.Descendants(page).OfType<ToggleButton>()
                    .Where(chip => chip.Tag is PastSeasonFormatChip || chip.Name.StartsWith("FormatChip", StringComparison.Ordinal)).ToArray();
                static AnimeMediaFormat? Format(ToggleButton chip) => chip.Tag switch
                {
                    PastSeasonFormatChip item => item.Format,
                    AnimeMediaFormat format => format,
                    _ => null,
                };
                static string Count(ToggleButton chip) => DesktopAcceptanceInputTests.Descendants(chip).OfType<TextBlock>()
                    .First(text => int.TryParse(text.Text, out _)).Text;
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task ChangingSeasonFromDeepInTheCatalogPaintsTheNewFirstRowImmediately(DesktopVisualStyle visual)
        => WithDeepCatalogAsync(visual, async (root, page) =>
        {
            var body = (Grid)page.FindName("SeasonBody");
            var rows = (ItemsRepeater)page.FindName("CatalogRows");
            var viewer = (ScrollViewer)page.FindName("CatalogScroller");
            var mouse = new DesktopTestMouse(root);
            await WaitAsync(root, () => viewer.ScrollableHeight > 1980 && VisibleCards(rows).Length >= 5);
            var samples = new List<int>();
            await SwitchAsync("PrevSeasonButton", 1);
            await SwitchAsync("NextSeasonButton", 4);
            Assert.True(samples.All(n => n > 100), $"季度切换正文轮廓：{string.Join(", ", samples)}");

            async Task SwitchAsync(string button, int month)
            {
                viewer.ChangeView(null, 1980, null, disableAnimation: true);
                await WaitAsync(root, () => Math.Abs(viewer.VerticalOffset - 1980) < .5 && VisibleCards(rows).Any(card =>
                    card.TransformToVisual(viewer).TransformPoint(default).Y is > 0 and < 400));
                var before = await CountSeasonEdgesAsync(body);
                Assert.True(before > 100);
                Task<int>? first = null;
                var offset = -1d;
                var token = body.RegisterPropertyChangedCallback(UIElement.RenderTransformProperty, (_, _) =>
                {
                    if (body.RenderTransform is null || first != null) return;
                    // 在入场的起点直接读正文，不替页面调用 UpdateLayout。
                    offset = viewer.VerticalOffset;
                    first = CountSeasonEdgesAsync(body);
                });
                try
                {
                    mouse.Click((Button)page.FindName(button));
                    await UnoVisualEvidence.WaitForAsync(() => first != null);
                    samples.Add(await first!);
                    for (var i = 0; i < 4; ++i)
                    {
                        await Task.Delay(16);
                        samples.Add(await CountSeasonEdgesAsync(body));
                    }
                    await UnoVisualEvidence.WaitForAsync(() => body.RenderTransform is null);
                    samples.Add(await CountSeasonEdgesAsync(body));
                    output.WriteLine($"{button}: {before} → {string.Join(", ", samples.TakeLast(6))}，首帧偏移 {offset}");
                    Assert.Equal(0, offset, 1);
                    Assert.Equal(0, viewer.VerticalOffset, 1);
                    Assert.NotEmpty(VisibleCards(rows));
                    Assert.All(VisibleCards(rows), card => Assert.Equal(month, card.Anime!.AirDate!.Value.Month));
                }
                finally { body.UnregisterPropertyChangedCallback(UIElement.RenderTransformProperty, token); }
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    public Task HomeAndEndLeaveNoEmptyCatalogFrame(DesktopVisualStyle visual)
        => WithDeepCatalogAsync(visual, async (root, page) =>
        {
            var body = (Grid)page.FindName("SeasonBody");
            var rows = (ItemsRepeater)page.FindName("CatalogRows");
            var viewer = (ScrollViewer)page.FindName("CatalogScroller");
            var mouse = new DesktopTestMouse(root);
            await WaitAsync(root, () => viewer.ScrollableHeight > 1980 && VisibleCards(rows).Length >= 5);
            Assert.True(await CountSeasonEdgesAsync(body) > 100);
            var samples = new List<int>();
            await JumpAsync(VirtualKey.End);
            await Task.Delay(700);
            Assert.True(viewer.VerticalOffset > 1980);
            await JumpAsync(VirtualKey.Home);
            Assert.Equal(0, viewer.VerticalOffset, 1);
            Assert.True(samples.All(n => n > 100), $"End/Home 目录轮廓：{string.Join(", ", samples)}");

            async Task JumpAsync(VirtualKey key)
            {
                // End 后首行会被回收，按 Home 前要让当前屏的真实卡片获得焦点。
                var card = VisibleCards(rows).First(item => item.TransformToVisual(viewer).TransformPoint(default).Y is >= 0 and < 400);
                Assert.True(card.Focus(FocusState.Keyboard));
                mouse.Key(key);
                samples.Add(await CountSeasonEdgesAsync(body));
                await Task.Delay(32);
                samples.Add(await CountSeasonEdgesAsync(body));
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ReversingTheCatalogKeepsCachedCoversOnTheFirstPaint(DesktopVisualStyle visual)
        => WithDeepCatalogAsync(visual, async (root, page) =>
        {
            var body = (Grid)page.FindName("SeasonBody");
            var rows = (ItemsRepeater)page.FindName("CatalogRows");
            var mouse = new DesktopTestMouse(root);
            var order = (Button)page.FindName("SortDirectionButton");
            await WaitAsync(root, () => VisibleCards(rows).Length >= 5);
            ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 2;
            await WaitAsync(root, () => VisibleCards(rows).All(card => ((Image)card.FindName("CoverImage")).Source is BitmapSource { PixelWidth: > 0 }));
            await Task.Delay(300);
            var baseline = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(body);
            Assert.True(baseline > 100_000);
            var first = page.ViewModel.Entries[0];
            var steadyLayers = body.Children.Count;
            var samples = new List<int>();
            mouse.Click(order);
            Assert.NotSame(first, page.ViewModel.Entries[0]);
            for (var i = 0; i < 9; i++)
            {
                root.UpdateLayout();
                samples.Add(await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(body));
                await Task.Delay(10);
            }
            Assert.True(samples.Min() > baseline / 2, $"原封面面积 {baseline}；排序后逐帧：{string.Join(", ", samples)}");
            await WaitAsync(root, () => body.Children.Count == steadyLayers);
            Assert.DoesNotContain(UnoVisualEvidence.Descendants(body).OfType<Image>(), image => image.Source is RenderTargetBitmap);
        });

    [Fact]
    public Task FirstWheelDuringCatalogReorderMovesTheViewportWithoutClickingANewCard()
        => WithDeepCatalogAsync(DesktopVisualStyle.Paper, async (root, page) =>
        {
            var body = (Grid)page.FindName("SeasonBody");
            var viewer = (ScrollViewer)page.FindName("CatalogScroller");
            var rows = (ItemsRepeater)page.FindName("CatalogRows");
            await WaitAsync(root, () => viewer.ScrollableHeight > 500 && VisibleCards(rows).Length >= 5
                && VisibleCards(rows).All(c => ((Image)c.FindName("CoverImage")).Source is BitmapSource { PixelWidth: > 0 }));
            var layers = body.Children.Count;
            ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 2;
            await Task.Yield();
            await WaitAsync(root, () => body.Children.Count == layers);
            var first = page.ViewModel.Entries[0];
            var mouse = new DesktopTestMouse(root);
            mouse.Click((Button)page.FindName("SortDirectionButton"));
            Assert.NotSame(first, page.ViewModel.Entries[0]);
            await WaitAsync(root, () => body.Children.Count > layers && body.Children[^1] is FrameworkElement { IsLoaded: true, ActualHeight: > 0 });
            var card = VisibleCards(rows).First(c => c.TransformToVisual(viewer).TransformPoint(default).Y is >= 0 and < 250);
            var clicks = 0;
            card.CardClicked += (_, _) => ++clicks;
            mouse.Click(card);
            Assert.Equal(0, clicks);
            Assert.Equal(layers + 1, body.Children.Count);
            Assert.False(rows.IsHitTestVisible);
            var point = viewer.TransformToVisual(root).TransformPoint(new Point(106, 80));
            var input = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
            input.InjectMouseInput([
                new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)point.X, DeltaY = (int)point.Y },
                new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120, TimeOffsetInMilliseconds = 10 },
            ]);
            Assert.Equal(layers, body.Children.Count);
            Assert.True(rows.IsHitTestVisible);
            await WaitAsync(root, () => viewer.VerticalOffset > 10);
        });

    private static Task WithDeepCatalogAsync(DesktopVisualStyle visual, Func<Grid, PastSeasonPage, Task> run)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), CatalogCardStyle = "Cover" });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var covers = Enumerable.Range(0, 130).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 176, 252)).ToArray();
            var source = new SeasonSource((year, season, _) =>
            {
                var month = season == Season.Spring ? 4 : 1;
                return Task.FromResult(covers.Skip(month == 4 ? 65 : 0).Take(65)
                    .Select((cover, i) => Item(cover.Id, $"{month} 月合成作品 {i:D2}") with
                    {
                        CoverURL = cover.Url, SeasonYear = year, SeasonMonth = month, AirDate = new DateOnly(year, month, 1)
                    }).ToList());
            });
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance);
            try
            {
                await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
                await AttachAsync(root, page);
                await run(root, page);
            }
            finally
            {
                await DetachAsync(root, page);
                foreach (var cover in covers) cover.Dispose();
            }
        });

    private static async Task<int> CountSeasonEdgesAsync(Grid body)
    {
        var image = new RenderTargetBitmap();
        await image.RenderAsync(body);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        var edges = 0;
        for (var y = 12; y < image.PixelHeight - 12; ++y)
        for (var x = 24; x < image.PixelWidth - 24; ++x)
        {
            var i = (y * image.PixelWidth + x) * 4;
            if (Math.Abs(pixels[i] - pixels[i - 4]) > 32 || Math.Abs(pixels[i + 3] - pixels[i - 1]) > 32) ++edges;
        }
        return edges;
    }

    [Fact]
    public Task CatalogFiltersKeepScrollUntilResultsChange()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((_, _, _) => Task.FromResult(Enumerable.Range(1, 100)
                .Select(i => Item(i, $"作品{(i % 2 == 0 ? "甲" : "乙")}{i}")).ToList()));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = 800, Height = 650 };
            try
            {
                await AttachAsync(root, page);
                var viewer = (ScrollViewer)page.FindName("CatalogScroller");
                var search = (AutoSuggestBox)page.FindName("FilterBox");
                await WaitAsync(root, () => page.ViewModel.Entries.Count == 100 && viewer.ScrollableHeight > 1600);
                viewer.ChangeView(null, 1200, null, true);
                await SettleLayoutAsync();
                var offset = viewer.VerticalOffset;
                Assert.True(offset > 1000);

                ((ToggleSwitch)page.FindName("HideCompletedSwitch")).IsOn = true;
                await SettleLayoutAsync();
                Assert.True(page.ViewModel.HideCompleted);
                Assert.InRange(Math.Abs(viewer.VerticalOffset - offset), 0, .5);

                search.Text = "作品";
                await SettleLayoutAsync();
                Assert.Equal("作品", page.ViewModel.Query);
                Assert.InRange(Math.Abs(viewer.VerticalOffset - offset), 0, .5);

                search.Text = "甲";
                await WaitAsync(root, () => page.ViewModel.Entries.Count == 50 && viewer.VerticalOffset < .5);
                Assert.True(viewer.ScrollableHeight > 1200);

                async Task SettleLayoutAsync()
                {
                    for (var i = 0; i < 6; i++) { root.UpdateLayout(); await Task.Delay(16); }
                }
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReturningToTheSamePosterSeasonKeepsTheFirstVisibleWorkAndItsRelativeTop(bool mixedTitles)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((year, _, _) => Task.FromResult(
                Enumerable.Range(0, 180).Select(i => Item(34_000 + i, $"合成作品 {i:D3}"
                    + (mixedTitles && i % 3 == 0 ? " 有一个需要换行显示的较长标题" : "")) with
                { AirDate = new DateOnly(year, 4, 1), MediaFormat = AnimeMediaFormat.Television }).ToList()));
            var tracking = new TrackingService(fixture.Factory);
            var previous = DesktopPresentationPreferences.UseDetailedCatalogCards;
            DesktopPresentationPreferences.Apply(false, DesktopPresentationPreferences.ShowPlanReminders);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance);
            var frame = new Frame { Content = page, Width = 960, Height = 720 };
            await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
            root.Children.Add(frame);
            try
            {
                var viewer = (ScrollViewer)page.FindName("CatalogScroller");
                var rows = (ItemsRepeater)page.FindName("CatalogRows");
                await WaitAsync(root, () => page.ViewModel.Entries.Count == 180 && viewer.ScrollableHeight > 1000);
                frame.Width = 640;
                await SettleAsync();
                frame.Width = 960;
                ((AutoSuggestBox)page.FindName("FilterBox")).Text = "作品";
                ((ComboBox)page.FindName("SortComboBox")).SelectedIndex = 2;
                await SettleAsync();
                viewer.ChangeView(null, 800, null, true);
                await SettleAsync();
                var expected = Anchor();
                var offset = viewer.VerticalOffset;
                Assert.True(offset > 700);
                for (var visit = 0; visit < 3; visit++)
                {
                    frame.Content = new Page { Content = new TextBlock { Text = "作品详情" } };
                    await WaitAsync(root, () => !page.IsLoaded);
                    frame.Content = page;
                    await WaitAsync(root, () => page.IsLoaded && VisibleCards(rows).Length > 0);
                    await SettleAsync();
                    var actual = Anchor();
                    output.WriteLine($"poster-return={visit}; expected={expected}; actual={actual}; offset={offset}->{viewer.VerticalOffset}");
                    Assert.Equal(expected.Id, actual.Id);
                    Assert.InRange(Math.Abs(expected.Y - actual.Y), 0, 0.5);
                    Assert.InRange(Math.Abs(offset - viewer.VerticalOffset), 0, 0.5);
                }

                frame.Content = new Page();
                await WaitAsync(root, () => !page.IsLoaded);
                frame.Content = page;
                await WaitAsync(root, () => page.IsLoaded && VisibleCards(rows).Length > 0);
                var point = viewer.TransformToVisual(root).TransformPoint(new Point(160, 90));
                var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
                var trace = new List<double>();
                viewer.ViewChanged += (_, _) => trace.Add(viewer.VerticalOffset);
                var received = new List<(int Delta, bool Horizontal)>();
                viewer.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
                {
                    var properties = args.GetCurrentPoint(viewer).Properties;
                    received.Add((properties.MouseWheelDelta, properties.IsHorizontalMouseWheel));
                }), handledEventsToo: true);
                mouse.InjectMouseInput([
                    new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)point.X, DeltaY = (int)point.Y },
                ]);
                await RollAsync(-120);
                Assert.True(viewer.VerticalOffset > offset + 15, "返回番剧库后向下滚动不应被拉回。");
                await RollAsync(120);

                async Task RollAsync(int delta)
                {
                    var before = viewer.VerticalOffset;
                    received.Clear();
                    trace.Clear();
                    trace.Add(before);
                    // Uno 7.0 的离屏注入器用 DeltaY 传轮值；在实际滚动容器验证收到的方向和幅度。
                    mouse.InjectMouseInput([
                        new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = delta, TimeOffsetInMilliseconds = 1 },
                    ]);
                    await SettleAsync();
                    await SettleAsync();
                    Assert.Equal((delta, false), Assert.Single(received));
                    var direction = -Math.Sign(delta);
                    output.WriteLine($"wheel={delta}; offset={before:0.##}->{viewer.VerticalOffset:0.##}; updates={trace.Count - 1}");
                    Assert.True((viewer.VerticalOffset - before) * direction > 15, "滚轮一格应移动到输入方向，不能只短暂跳动。");
                    Assert.All(trace.Zip(trace.Skip(1)), pair =>
                        Assert.True((pair.Second - pair.First) * direction >= -.5, $"同一格滚轮滚动时偏移反向：{pair.First:0.##} → {pair.Second:0.##}。"));
                }

                (int Id, double Y) Anchor() => VisibleCards(rows)
                    .Select(card => (Card: card, Location: card.TransformToVisual(viewer).TransformPoint(default)))
                    .Where(item => item.Location.Y + item.Card.ActualHeight > 0 && item.Location.Y < viewer.ViewportHeight)
                    .OrderBy(item => item.Location.Y).ThenBy(item => item.Location.X)
                    .Select(item => (item.Card.Anime!.ID, item.Location.Y)).First();

                async Task SettleAsync()
                {
                    for (var tick = 0; tick < 12; tick++)
                    {
                        root.UpdateLayout();
                        await Task.Delay(16);
                    }
                }
            }
            finally
            {
                root.Children.Remove(frame);
                DesktopPresentationPreferences.Apply(previous, DesktopPresentationPreferences.ShowPlanReminders);
            }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task ScrollingSixHundredPostersKeepsOnlyANearbyBandOfRealizedCards()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((year, _, _) => Task.FromResult(
                Enumerable.Range(0, 600).Select(i => Item(30_000 + i, $"合成番剧 {i:D3}") with
                { AirDate = new DateOnly(year, 4, 1), MediaFormat = AnimeMediaFormat.Television }).ToList()));
            var tracking = new TrackingService(fixture.Factory);
            var previous = DesktopPresentationPreferences.UseDetailedCatalogCards;
            DesktopPresentationPreferences.Apply(false, DesktopPresentationPreferences.ShowPlanReminders);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = 960, Height = 720 };
            await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
            try
            {
                await AttachAsync(root, page);
                var rows = (ItemsRepeater)page.FindName("CatalogRows");
                var viewer = (ScrollViewer)page.FindName("CatalogScroller");
                await WaitAsync(root, () => page.ViewModel.Entries.Count == 600 && VisibleCards(rows).Length > 0);
                await Task.Delay(420);
                var itemTemplate = Assert.IsType<ItemsControl>(rows.TryGetElement(0)).ItemTemplate;
                output.WriteLine($"poster-scroll initial={VisibleCards(rows).Length}; viewport={viewer.ViewportWidth:F0}x{viewer.ViewportHeight:F0}; extent={viewer.ExtentHeight:F0}; scrollable={viewer.ScrollableHeight:F0}");
                var workTimes = new List<double>();
                var peak = 0;
                using var work = new DesktopManagedImageLifetimeTests.ImageWorkSample();
                for (var i = 0; i < 30; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    viewer.ChangeView(null, i * 108, null, disableAnimation: true);
                    root.UpdateLayout();
                    workTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    await Task.Delay(16);
                    peak = Math.Max(peak, VisibleCards(rows).Length);
                }
                workTimes.Sort();
                output.WriteLine($"poster-scroll cache={rows.VerticalCacheLength}; peakRealized={peak}; offset={viewer.VerticalOffset:F0}; p50LayoutMs={workTimes[14]:F2}; p95LayoutMs={workTimes[28]:F2}; {work}");
                Assert.InRange(peak, 8, 32);
                Assert.True(viewer.VerticalOffset > 2700);
                // 每行直接生成海报，避免滚动时为每张卡再创建一层带绑定的容器。
                Assert.Same(page.Resources["DesktopPosterTemplate"], itemTemplate);
            }
            finally
            {
                await DetachAsync(root, page);
                DesktopPresentationPreferences.Apply(previous, DesktopPresentationPreferences.ShowPlanReminders);
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    public Task ReducingMotionCancelsPendingAndRunningCatalogSlides(DesktopVisualStyle visual, bool beforeLayout)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var enabled = true;
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), CatalogCardStyle = "Cover" });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var source = new SeasonSource((year, _, _) => Task.FromResult(Enumerable.Range(1, 12)
                .Select(i => Item(i, $"作品 {i:D2}") with
                {
                    AirDate = new DateOnly(year, 4, i),
                    MediaFormat = i == 2 ? AnimeMediaFormat.Movie : AnimeMediaFormat.Television,
                }).ToList()));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = 740, Height = 690 };
            try
            {
                await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
                await AttachAsync(root, page);
                var rows = (ItemsRepeater)page.FindName("CatalogRows");
                bool Moving() => VisibleCards(rows).Any(card => card.RenderTransform is TranslateTransform);
                await WaitAsync(root, () => VisibleCards(rows).Any(card => card.Anime?.ID == 2));
                var tv = Find<ToggleButton>(page, button => button.Tag is PastSeasonFormatChip { Format: AnimeMediaFormat.Television });
                var all = Find<ToggleButton>(page, button => button.Tag is PastSeasonFormatChip { Format: null });
                var mouse = new DesktopTestMouse(root);
                mouse.Click(tv);
                Assert.True(tv.IsChecked);
                if (beforeLayout) Assert.False(Moving());
                else await WaitAsync(root, Moving);

                enabled = false;
                theme.RefreshSystemMotionPreference();
                Assert.False(Moving());
                await WaitAsync(root, () => VisibleCards(rows) is { Length: > 2 } cards
                    && cards.All(card => card.Anime?.ID != 2));
                Assert.False(Moving());

                enabled = true;
                theme.RefreshSystemMotionPreference();
                mouse.Click(all);
                await WaitAsync(root, Moving);
                var moving = VisibleCards(rows).Where(card => card.RenderTransform is TranslateTransform).ToArray();
                await DetachAsync(root, page);
                Assert.All(moving, card => Assert.Null(card.RenderTransform));
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public Task ActualFormatFilterRemovesOnePosterAndKeepsTheSurvivingCoversWhenTheyMove(bool crossRow, bool motion)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var order = Enumerable.Range(0, 6).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 360, 540)).ToArray();
            var removedIndex = crossRow ? 1 : 3;
            var colors = new[] { "#596788", "#396F78", "#8D5262", "#76512F", "#4C7561", "#674E79" };
            for (var i = 0; i < order.Length; i++)
            {
                using var bitmap = new SKBitmap(360, 540);
                bitmap.Erase(SKColor.Parse(colors[i]));
                using var canvas = new SKCanvas(bitmap);
                using var ink = new SKPaint { Color = SKColor.Parse("#E6C686"), IsAntialias = true };
                canvas.DrawCircle(105 + i * 27, 180, 40, ink);
                using var bytes = bitmap.Encode(SKEncodedImageFormat.Jpeg, 92);
                using var file = File.Create(order[i].Path);
                bytes.SaveTo(file);
            }
            var calls = 0;
            var source = new SeasonSource((year, _, _) =>
            {
                calls++;
                return Task.FromResult(order.Select((cover, index) => Item(cover.Id, $"春季短篇第 {index + 1} 部") with
                {
                    AirDate = new DateOnly(year, 4, 1 + index), CoverURL = cover.Url,
                    MediaFormat = index == removedIndex ? AnimeMediaFormat.Movie : AnimeMediaFormat.Television,
                }).ToList());
            });
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = 640, Height = 1010 };
            var previous = DesktopPresentationPreferences.UseDetailedCatalogCards;
            var resources = Application.Current.Resources;
            EventHandler<object>? observeLayout = null;
            var previousMotion = resources["DesktopMotionEnabled"];
            resources["DesktopMotionEnabled"] = motion;
            DesktopPresentationPreferences.Apply(false, DesktopPresentationPreferences.ShowPlanReminders);
            await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
            try
            {
                await AttachAsync(root, page);
                var rows = (ItemsRepeater)page.FindName("CatalogRows");
                await WaitAsync(root, () => VisibleCards(rows).Length == 6
                    && VisibleCards(rows).All(card => Cover(card) is BitmapSource { PixelWidth: > 0 }));
                Assert.Equal(2, ((System.Collections.ICollection)rows.ItemsSource).Count);
                var cards = VisibleCards(rows).ToDictionary(card => card.Anime!.ID, card => (Card: card, Source: Cover(card)));
                // 小幅拖动窗口时只改几何，不要让同一张图退回占位或再次解码。
                var initialWidth = cards.First().Value.Card.ActualWidth;
                page.Width += 12;
                await WaitAsync(root, () => cards.First().Value.Card.ActualWidth > initialWidth + 1);
                Assert.All(VisibleCards(rows), card => Assert.Same(cards[card.Anime!.ID].Source, Cover(card)));
                var destination = order[crossRow ? 3 : 4].Id;
                var before = cards[destination].Card.TransformToVisual(rows).TransformPoint(default);
                var chip = Find<ToggleButton>(page, button => button.Tag is PastSeasonFormatChip { Format: AnimeMediaFormat.Television });
                var sequence = !motion ? "catalog-reduced" : crossRow ? "catalog-cross-row" : "catalog-format";
                var sampled = new List<double>();
                var layoutAndFrames = new List<double>();
                var body = (Grid)page.FindName("SeasonBody");
                var color = SKColor.Parse(colors[crossRow ? 3 : 4]);
                var originalArea = await CountPosterPixelsAsync(body, color);
                Assert.True(originalArea > 20_000);
                int[]? firstLayout = null;
                Task<int>? firstPaint = null;
                await UnoVisualEvidence.CaptureAsync(page, "C-motion", $"{sequence}-00-six-before");
                // 跨行卡在第一次排版后才触发 Loaded。即时检查布局和实际合成图，不能等卡片加载后才取首帧。
                observeLayout = (_, _) =>
                {
                    var arranged = ArrangedCards(rows).ToArray();
                    if (firstLayout is null && arranged.Length != 6)
                    {
                        firstLayout = arranged.Select(card => card.Anime!.ID).Order().ToArray();
                        firstPaint = CountPosterPixelsAsync(body, color);
                    }
                    if (arranged.Length == 5 && arranged.SingleOrDefault(c => c.Anime?.ID == destination) is { } card)
                    {
                        var point = card.TransformToVisual(rows).TransformPoint(default);
                        layoutAndFrames.Add(crossRow ? point.Y : point.X);
                    }
                };
                page.LayoutUpdated += observeLayout;
                typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(chip, null);
                Assert.True(chip.IsChecked);

                var frames = new List<Task>();
                void Record(object? sender, object args) => frames.Add(CheckFrameAsync());
                CompositionTarget.Rendering += Record;
                try
                {
                    for (var i = 0; i < 4; i++)
                    {
                        if (i > 0) await Task.Delay(i == 3 ? 90 : 16);
                        await UnoVisualEvidence.CaptureAsync(page, "C-motion", $"{sequence}-{i + 1:00}-reflow");
                    }
                }
                finally { CompositionTarget.Rendering -= Record; }
                Assert.NotEmpty(frames);
                await Task.WhenAll(frames);
                Assert.Equal(order.Where((_, index) => index != removedIndex).Select(c => c.Id).Order(), firstLayout);
                Assert.NotNull(firstPaint);
                Assert.True(await firstPaint > originalArea / 2, "重新排版时跨行的封面不能消失。");

                // 在真正渲染时检查加载状态；定时器回调里强制排版会卡在新卡的 Loading 和 Loaded 之间。
                async Task CheckFrameAsync()
                {
                    var visible = VisibleCards(rows);
                    if (visible.SingleOrDefault(c => c.Anime?.ID == destination) is { } moving)
                    {
                        var pos = moving.TransformToVisual(rows).TransformPoint(default);
                        sampled.Add(crossRow ? pos.Y : pos.X);
                        layoutAndFrames.Add(sampled[^1]);
                    }
                    Assert.InRange(visible.Length, 5, 6);
                    Assert.Equal(visible.Length, visible.Select(card => card.Anime!.ID).Distinct().Count());
                    Assert.False(page.ViewModel.IsLoading);
                    Assert.Equal(Visibility.Collapsed, ((ItemsRepeater)page.FindName("SkeletonRepeater")).Visibility);
                    foreach (var card in visible.Where(card => card.Anime!.ID != order[removedIndex].Id))
                    {
                        var original = cards[card.Anime!.ID].Source;
                        if (crossRow && card.Anime.ID == destination)
                        {
                            var actual = Assert.IsType<BitmapImage>(Cover(card));
                            Assert.Equal(Assert.IsType<BitmapImage>(original).UriSource, actual.UriSource);
                            Assert.True(actual.UriSource.IsFile, "跨行封面直接读本地缓存。");
                        }
                        else Assert.Same(original, Cover(card));
                        Assert.Equal(card.Anime.Title, ((TextBlock)card.FindName("TitleText")).Text);
                    }
                    if (!motion) Assert.True(await CountPosterPixelsAsync(body, color) > originalArea / 2);
                }

                var final = VisibleCards(rows);
                Assert.Equal(5, final.Length);
                Assert.DoesNotContain(final, card => card.Anime!.ID == order[removedIndex].Id);
                await Task.Delay(220);
                var after = final.Single(card => card.Anime!.ID == destination).TransformToVisual(rows).TransformPoint(default);
                Assert.True(crossRow ? after.Y < before.Y : after.X < before.X);
                var start = crossRow ? before.Y : before.X;
                var end = crossRow ? after.Y : after.X;
                Assert.True(motion == sampled.Any(position => position > end + .1 && position < start - .1),
                    $"motion={motion}, start={start}, frames=[{string.Join(", ", sampled)}], end={end}");
                var positions = layoutAndFrames.Prepend(start).Append(end).ToArray();
                Assert.True(positions.Zip(positions.Skip(1)).All(pair => pair.Second <= pair.First + .1),
                    $"移动中途不能回跳：{string.Join(", ", positions)}");
                Assert.Equal(1, calls);
            }
            finally
            {
                page.LayoutUpdated -= observeLayout;
                await DetachAsync(root, page);
                resources["DesktopMotionEnabled"] = previousMotion;
                DesktopPresentationPreferences.Apply(previous, DesktopPresentationPreferences.ShowPlanReminders);
                foreach (var cover in order) cover.Dispose();
            }

            static ImageSource? Cover(AnimeCard card) => ((Image)card.FindName("CoverImage")).Source;
        });

    private static async Task<int> CountPosterPixelsAsync(Grid body, SKColor color)
    {
        using var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(body);
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        var count = 0;
        for (var i = 0; i < pixels.Length; i += 4)
            if (Math.Abs(pixels[i] - color.Blue) < 5 && Math.Abs(pixels[i + 1] - color.Green) < 5
                && Math.Abs(pixels[i + 2] - color.Red) < 5) ++count;
        return count;
    }

    [Fact]
    public Task FilteringOutAMiddlePosterRowKeepsRealizedCardsOnBothSides()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((year, _, _) => Task.FromResult(Enumerable.Range(1, 9)
                .Select(i => Item(i, $"{i:D2} {(i is >= 4 and <= 6 ? "短篇" : "长篇")}") with
                { AirDate = new DateOnly(year, 4, i) }).ToList()));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = 640, Height = 1010 };
            var previous = DesktopPresentationPreferences.UseDetailedCatalogCards;
            DesktopPresentationPreferences.Apply(false, DesktopPresentationPreferences.ShowPlanReminders);
            try
            {
                await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
                await AttachAsync(root, page);
                var rows = (ItemsRepeater)page.FindName("CatalogRows");
                await WaitAsync(root, () => VisibleCards(rows).Length == 9);
                var before = VisibleCards(rows).ToDictionary(card => card.Anime!.ID);
                Assert.Equal(3, ((System.Collections.ICollection)rows.ItemsSource).Count);
                page.ViewModel.SetQuery("长篇");
                await WaitAsync(root, () => VisibleCards(rows).Length == 6);
                Assert.Equal(new[] { 1, 2, 3, 7, 8, 9 }, VisibleCards(rows).Select(card => card.Anime!.ID).Order());
                Assert.All(VisibleCards(rows), card => Assert.Same(before[card.Anime!.ID], card));
            }
            finally
            {
                await DetachAsync(root, page);
                DesktopPresentationPreferences.Apply(previous, DesktopPresentationPreferences.ShowPlanReminders);
            }
        });

    [Fact]
    public Task SwitchingCatalogLayoutReleasesRowsOfTheInactiveTemplate()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((year, _, _) => Task.FromResult(SeasonItems(year)));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance);
            var previous = DesktopPresentationPreferences.UseDetailedCatalogCards;
            DesktopPresentationPreferences.Apply(false, DesktopPresentationPreferences.ShowPlanReminders);
            try
            {
                await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
                await AttachAsync(root, page);
                var repeater = (ItemsRepeater)page.FindName("CatalogRows");
                await WaitAsync(root, () => VisibleCards(repeater).Length == 2);
                var expected = VisibleCards(repeater).Select(c => c.Anime!.ID).Order().ToArray();
                foreach (var detailed in new[] { true, false })
                {
                    var oldRows = (System.Collections.ICollection)repeater.ItemsSource;
                    await DetachAsync(root, page);
                    DesktopPresentationPreferences.Apply(detailed, DesktopPresentationPreferences.ShowPlanReminders);
                    await AttachAsync(root, page);
                    await WaitAsync(root, () => repeater.ItemsSource is not null && !ReferenceEquals(oldRows, repeater.ItemsSource));
                    Assert.Empty(oldRows);
                    await WaitAsync(root, () => VisibleCards(repeater).Length == 2);
                    Assert.Equal(expected, VisibleCards(repeater).Select(c => c.Anime!.ID).Order());
                }
            }
            finally
            {
                await DetachAsync(root, page);
                DesktopPresentationPreferences.Apply(previous, DesktopPresentationPreferences.ShowPlanReminders);
            }
        });

    [Fact]
    public Task FilteringKeepsTheRowsWhoseContentsDidNotChange()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new SeasonSource((year, _, _) => Task.FromResult(SeasonItems(year)));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance);
            await page.OnNavigatedToAsync(new PastSeasonTarget(2025, Season.Spring));
            try
            {
                await AttachAsync(root, page);
                var rows = (ItemsRepeater)page.FindName("CatalogRows");
                await WaitAsync(root, () => VisibleCards(rows).Length == 2);
                var first = rows.TryGetElement(0);
                var children = VisibleCards(rows);
                var sourceList = rows.ItemsSource;
                await UnoVisualEvidence.CaptureAsync(page, "C-motion", "catalog-00-before-filter");
                page.ViewModel.SetHideCompleted(true);
                for (var i = 0; i < 4; i++)
                {
                    await Task.Delay(16); root.UpdateLayout();
                    Assert.Same(sourceList, rows.ItemsSource);
                    Assert.Same(first, rows.TryGetElement(0));
                    Assert.Equal(children, VisibleCards(rows));
                    await UnoVisualEvidence.CaptureAsync(page, "C-motion", $"catalog-{i + 1:00}-same-visible-rows");
                }
                page.ViewModel.SetQuery("这条搜索没有匹配的作品");
                await WaitAsync(root, () => page.ViewModel.Entries.Count == 0 && VisibleCards(rows).Length == 0);
                Assert.Same(sourceList, rows.ItemsSource);
                await UnoVisualEvidence.CaptureAsync(page, "C-motion", "catalog-05-empty-filter");
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [Trait("Category", "Mechanism")]
    public Task FlyoutYearAndSameQuarterClickReplaceTheActualCardsAndRejectAnOldReply(bool detailed, bool lateOldReply, bool singleNewEntry)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var previous = DesktopPresentationPreferences.UseDetailedCatalogCards;
            DesktopPresentationPreferences.Apply(detailed, DesktopPresentationPreferences.ShowPlanReminders);
            var requests = new List<PastSeasonTarget>();
            var oldReply = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new SeasonSource((year, season, _) =>
            {
                requests.Add(new(year, season));
                return year == 2024 && lateOldReply ? oldReply.Task
                    : Task.FromResult(SeasonItems(year).Take(year == 2025 && singleNewEntry ? 1 : 2).ToList());
            });
            var tracking = new TrackingService(fixture.Factory);
            await tracking.SetStatusAsync(20231, AnimeTrackingStatus.Watching);
            await tracking.SetStatusAsync(20251, AnimeTrackingStatus.Following);
            var state = new PersonalFeatureStateStore(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, state, NullLogger<DragDropService>.Instance), tracking,
                fixture.Navigation, NullLogger<PastSeasonPage>.Instance) { Width = 960, Height = 720 };
            var rows = (ItemsRepeater)page.FindName("CatalogRows");
            try
            {
                await page.OnNavigatedToAsync(new PastSeasonTarget(2023, Season.Spring));
                root.Children.Add(page);
                await WaitAsync(root, () => !page.ViewModel.IsLoading && page.ViewModel.LoadedAnime.Count == 2);
                await page.ViewModel.ReloadStatusesAsync();
                await AssertCardsAsync(root, page, 2023, requests);
                await SelectThroughFlyoutAsync(page, 2024, Season.Spring);
                await WaitAsync(root, () => requests.Contains(new(2024, Season.Spring)));
                if (!lateOldReply)
                {
                    await WaitAsync(root, () => !page.ViewModel.IsLoading);
                    await AssertCardsAsync(root, page, 2024, requests);
                }
                await SelectThroughFlyoutAsync(page, 2025, Season.Spring);
                await WaitAsync(root, () => requests.Contains(new(2025, Season.Spring)) && !page.ViewModel.IsLoading);
                await AssertCardsAsync(root, page, 2025, requests, singleNewEntry ? 1 : 2);
                output.WriteLine($"detailed={detailed}; lateOld={lateOldReply}; requests={string.Join(",", requests)}; vm={string.Join(",", page.ViewModel.Entries.Select(entry => entry.Anime.ID))}; cards={string.Join(",", VisibleCards(rows).Select(card => card.Anime!.ID))}");
                var expected = singleNewEntry ? new[] { 20251 } : new[] { 20251, 20252 };
                Assert.Equal(expected, VisibleCards(rows).Select(card => card.Anime!.ID).Order().ToArray());
                Assert.All(VisibleCards(rows), card => Assert.Equal(card.Anime!.Title,
                    ((TextBlock)card.FindName(detailed ? "DetailedTitle" : "TitleText")).Text));
                Assert.Equal(AnimeTrackingStatus.Following, VisibleCards(rows).Single(card => card.Anime!.ID == 20251).TrackingStatus);
                oldReply.TrySetResult(SeasonItems(2024));
                for (var i = 0; i < 20; i++) { root.UpdateLayout(); await Task.Delay(10); }
                Assert.Equal(expected, VisibleCards(rows).Select(card => card.Anime!.ID).Order().ToArray());
                if (singleNewEntry)
                {
                    var right = Children<ContentPresenter>(rows).Single(item => Grid.GetColumn(item) == 1
                        && ReferenceEquals(item.ContentTemplate, page.Resources["DesktopDetailedTemplate"]));
                    Assert.Null(right.Content);
                    Assert.Equal(Visibility.Collapsed, right.Visibility);
                }
            }
            finally
            {
                oldReply.TrySetResult(SeasonItems(2024));
                root.Children.Remove(page);
                DesktopPresentationPreferences.Apply(previous, DesktopPresentationPreferences.ShowPlanReminders);
                await Task.Delay(30);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EmptyOrFailedSeasonReplacesThePreviousCardsAndCanLoadAgain(bool fail)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var response = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new SeasonSource((year, _, _) => year == 2024 ? response.Task : Task.FromResult(SeasonItems(year)));
            var tracking = new TrackingService(fixture.Factory);
            var page = new PastSeasonPage(source, new CacheService(fixture.Factory),
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance);
            var rows = (ItemsRepeater)page.FindName("CatalogRows");
            var hint = (TextBlock)page.FindName("SeasonSwitchHint");
            await page.OnNavigatedToAsync(new PastSeasonTarget(2023, Season.Spring));
            try
            {
                await AttachAsync(root, page);
                await WaitAsync(root, () => VisibleCards(rows).Length == 2);
                await SelectThroughFlyoutAsync(page, 2024, Season.Spring);
                Assert.Equal(Visibility.Visible, hint.Visibility);
                if (fail) response.SetException(new HttpRequestException("合成断网"));
                else response.SetResult([]);
                await WaitAsync(root, () => !page.ViewModel.IsLoading && VisibleCards(rows).Length == 0);
                Assert.Equal(fail, page.ViewModel.IsError);
                Assert.Equal(!fail, page.ViewModel.HasNoResults);
                Assert.Equal(Visibility.Collapsed, hint.Visibility);
                Assert.Contains("2024", ((TextBlock)page.FindName("SeasonSummary")).Text);
                await SelectThroughFlyoutAsync(page, 2025, Season.Spring);
                await WaitAsync(root, () => VisibleCards(rows).Length == 2 && rows.IsHitTestVisible);
                Assert.All(VisibleCards(rows), card => Assert.Equal(2025, card.Anime!.SeasonYear));
            }
            finally { response.TrySetResult([]); await DetachAsync(root, page); }
        });

    private static async Task SelectThroughFlyoutAsync(PastSeasonPage page, int year, Season season)
    {
        var picker = (Button)page.FindName("SeasonPickerButton");
        var flyout = Assert.IsType<Flyout>(picker.Flyout);
        flyout.ShowAt(picker);
        Children<NumberBox>((DependencyObject)flyout.Content).Single().Value = year;
        await Task.Delay(30);
        var button = Children<ToggleButton>((DependencyObject)flyout.Content).Single(item => Equals(item.Content, PastSeasonBrowse.SeasonName(season)));
        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);
    }

    private async Task AssertCardsAsync(Grid root, PastSeasonPage page, int year, List<PastSeasonTarget> requests, int count = 2)
    {
        var rows = (ItemsRepeater)page.FindName("CatalogRows");
        var expected = Enumerable.Range(1, count).Select(id => year * 10 + id).ToArray();
        try { await WaitAsync(root, () => VisibleCards(rows).Select(card => card.Anime?.ID ?? -1).Order().SequenceEqual(expected)); }
        finally
        {
            output.WriteLine($"expectedYear={year}; requests={string.Join(",", requests)}; vmSeason={page.ViewModel.Season}; vm={string.Join(",", page.ViewModel.Entries.Select(entry => entry.Anime.ID))}; cards={string.Join(",", VisibleCards(rows).Select(card => card.Anime?.ID.ToString() ?? "null"))}");
            output.WriteLine($"rowContext={Describe((rows.TryGetElement(0) as FrameworkElement)?.DataContext)}; presenters={string.Join(";", Children<ContentPresenter>(rows).Where(item => ReferenceEquals(item.ContentTemplate, page.Resources["DesktopDetailedTemplate"])).Select(item => $"content={Describe(item.Content)}/context={Describe(item.DataContext)}/visibility={item.Visibility}"))}");
        }
    }

    private static string Describe(object? value) => value switch
    {
        PastSeasonEntry entry => entry.Anime.ID.ToString(),
        DesktopCatalogRow row => $"row({Describe(row.First)},{Describe(row.Second)})",
        _ => value?.GetType().Name ?? "null",
    };

    private static AnimeCard[] VisibleCards(ItemsRepeater rows)
        => ArrangedCards(rows).Where(card => card.IsLoaded).ToArray();

    private static IEnumerable<AnimeCard> ArrangedCards(ItemsRepeater rows)
        // 回收池中的旧模板仍在视觉树里，虽有尺寸却排在约 -10000 的位置。
        => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(rows))
            .Select(i => VisualTreeHelper.GetChild(rows, i)).OfType<UIElement>()
            .Where(row => rows.GetElementIndex(row) >= 0)
            .SelectMany(Children<AnimeCard>)
            .Where(card => card.ActualWidth > 0 && card.ActualHeight > 0 && IsVisible(card, rows));

    private static bool IsVisible(DependencyObject element, ItemsRepeater rows)
    {
        if (rows.Visibility == Visibility.Collapsed || rows.Opacity == 0) return false;
        for (DependencyObject? current = element; current is not null && !ReferenceEquals(current, rows); current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    private static List<Anime> SeasonItems(int year)
        => Enumerable.Range(1, 2).Select(id => Item(year * 10 + id, $"{year}春季作品{id}") with
        { SeasonYear = year, SeasonMonth = 4, AirDate = new DateOnly(year, 4, 1) }).ToList();

    private static async Task WaitAsync(Grid root, Func<bool> ready)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && timeout.Elapsed < TimeSpan.FromSeconds(5)) { root.UpdateLayout(); await Task.Delay(10); }
        Assert.True(ready(), "真实季度请求和卡片应在 5 秒内完成更新。");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NestedRowTemplatesPassEachAnimeToItsOwnCompleteCard(bool detailed)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var source = new SeasonSource((_, _, _) => Task.FromResult(new List<Anime>()));
            var page = new PastSeasonPage(source, null!, null!, new TrackingService(null!), null!, NullLogger<PastSeasonPage>.Instance);
            var first = new PastSeasonEntry(Item(1, "第一部"), AnimeTrackingStatus.Watching);
            var second = new PastSeasonEntry(Item(2, "第二部"), AnimeTrackingStatus.Following);
            object row = detailed ? new DesktopCatalogRow(first, second, true) : new DesktopCatalogPosterRow { Entries = { first, second } };
            var presenter = new ContentPresenter
            {
                Content = row,
                DataContext = row,
                ContentTemplate = (DataTemplate)page.Resources[detailed ? "DesktopDetailedRowTemplate" : "DesktopPosterRowTemplate"],
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            root.Children.Add(presenter);
            await Task.Delay(50);
            root.UpdateLayout();
            var cards = Children<AnimeCard>(presenter).ToArray();
            Assert.Equal(2, cards.Length);
            Assert.Equal(new[] { 1, 2 }, cards.Select(card => card.Anime!.ID));
            Assert.Equal(new[] { AnimeTrackingStatus.Watching, AnimeTrackingStatus.Following }, cards.Select(card => card.TrackingStatus));
            foreach (var card in cards)
            {
                var title = (TextBlock)card.FindName(detailed ? "DetailedTitle" : "TitleText");
                Assert.Equal(card.Anime!.Title, title.Text);
                Assert.True(title.ActualWidth > 0);
                Assert.True(title.ActualHeight > 0);
                Assert.False(card.ShowQuickActions);
                if (detailed)
                    Assert.Equal(card.Anime.Description, ((TextBlock)card.FindName("DescriptionText")).Text);
            }
        });

    [Fact]
    public async Task LateCanceledSeasonDoesNotReplaceTheNewSeasonOrEndItsLoadingState()
    {
        var oldReply = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newReply = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new PastSeasonViewModel(new SeasonSource((year, _, _) => year == 2025 ? oldReply.Task : newReply.Task),
            new TrackingService(null!), NullLogger.Instance);
        using var cancellation = new CancellationTokenSource();
        var old = vm.LoadPastSeasonAnimeAsync(2025, Season.Spring, cancellation.Token);
        cancellation.Cancel();
        vm.Suspend();
        var current = vm.LoadPastSeasonAnimeAsync(2026, Season.Summer);
        oldReply.SetResult([Item(1, "旧季度")]);
        await old.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.IsLoading);
        Assert.Empty(vm.Entries);
        newReply.SetResult([Item(2, "新季度")]);
        await current.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(vm.IsLoading);
        Assert.Equal(new PastSeasonTarget(2026, Season.Summer), vm.Season);
        Assert.Equal(2, Assert.Single(vm.Entries).Anime.ID);
    }

    [Fact]
    public async Task SuspendingASuccessfulSeasonKeepsItsBrowsingConditionsAndRows()
    {
        var vm = new PastSeasonViewModel(new SeasonSource((_, _, _) => Task.FromResult(new List<Anime> { Item(1, "作品一"), Item(2, "作品二") })),
            new TrackingService(null!), NullLogger.Instance);
        await vm.LoadPastSeasonAnimeAsync(2026, Season.Summer);
        vm.SetQuery("作品");
        vm.SelectFormat(AnimeMediaFormat.Television);
        vm.SetSortKey(PastSeasonSortKey.Title);
        vm.ToggleSortDirection();
        vm.SetHideCompleted(true);
        var entries = vm.Entries;
        vm.Suspend();
        Assert.Same(entries, vm.Entries);
        Assert.Equal("作品", vm.Query);
        Assert.Equal(AnimeMediaFormat.Television, vm.SelectedFormat);
        Assert.Equal(PastSeasonSortKey.Title, vm.SortKey);
        Assert.False(vm.SortAscending);
        Assert.True(vm.HideCompleted);
    }

    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T item) yield return item;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); ++index)
            foreach (var child in Children<T>(VisualTreeHelper.GetChild(parent, index))) yield return child;
    }

    private static Anime Item(int id, string title) => new(id, title, null, [], new DateOnly(2026, 7, 1), null,
        "实际模板使用的合成简介。", 2026, 7, Score: 8.7, MediaFormat: AnimeMediaFormat.Television);

    private sealed class SeasonSource(Func<int, Season, CancellationToken, Task<List<Anime>>> load) : IAnimeDataSource
    {
        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct) => load(year, season, ct);
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort, CancellationToken ct, string? airDateFrom = null, string? airDateTo = null) => throw new NotSupportedException();
        public Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct) => throw new NotSupportedException();
        public Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(string keyword, int offset, CancellationToken ct) => throw new NotSupportedException();
    }
}
