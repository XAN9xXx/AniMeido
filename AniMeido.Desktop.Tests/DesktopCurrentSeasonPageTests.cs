using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using DesktopVisualStyle = AniMeido.App.Services.DesktopVisualStyle;
using Windows.System;
using Windows.Foundation;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using Xunit.Abstractions;
using AniMeido.Plugin.Base.Views.Controls;
using System.Reflection;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopCurrentSeasonPageTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    public Task TodayTextStaysReadableOnBothSelectedAndPlainDays(DesktopVisualStyle visual, bool dark)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, dark, async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource { ReadSchedule = _ => Task.FromResult(new List<Anime> { Item(1, "今天", 8) }) });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                var today = UnoVisualEvidence.Descendants(page).OfType<Button>().Single(b => b.Tag is CalendarDay { IsToday: true });
                var label = UnoVisualEvidence.Descendants(today).OfType<TextBlock>().Single(t => t.Text == "今天");
                var foreground = ((SolidColorBrush)label.Foreground).Color;
                var card = ((SolidColorBrush)Application.Current.Resources["DesktopCardBrush"]).Color;
                var selected = (SolidColorBrush)Application.Current.Resources["DesktopCalendarSelectedBrush"];
                int Mix(byte channel, byte overlay) => (int)Math.Round(channel + (overlay - channel) * selected.Opacity);
                var text = $"#{foreground.R:X2}{foreground.G:X2}{foreground.B:X2}";
                var background = $"#{Mix(card.R, selected.Color.R):X2}{Mix(card.G, selected.Color.G):X2}{Mix(card.B, selected.Color.B):X2}";
                foreach (var fill in new[] { background, $"#{card.R:X2}{card.G:X2}{card.B:X2}" })
                {
                    var ratio = DesktopButtonColorsTests.Contrast(text, fill);
                    Assert.True(ratio >= 4.5, $"{visual} 今天 {text} / {fill} = {ratio:F2}");
                }
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Theory]
    [InlineData(804, 4)]
    [InlineData(1140, 6)]
    public Task CalendarShelfShowsWholeCoversOrAPeekAtTheNextOne(int width, int full)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(Enumerable.Range(1, 6)
                    .Select(id => Item(id, $"长标题作品第{id}季的最后一趟列车", 8)).ToList()),
            });
            page.Width = width;
            page.Height = 780;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                var shelf = (ScrollViewer)page.FindName("ShelfScroller");
                var right = PosterBounds(shelf).Select(r => r.Right).ToArray();
                Assert.Equal(full, right.Count(x => x <= shelf.ViewportWidth + 1));
                var tail = shelf.ViewportWidth - right[full - 1];
                if (full == 6)
                {
                    Assert.InRange(tail, -1, 6);
                    Assert.InRange(shelf.ScrollableWidth, 0, 1);
                }
                else Assert.InRange(tail, 40, 78);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Theory]
    [InlineData(650, 3)]
    [InlineData(998, 5)]
    public Task CalendarSearchFitsLongTitlesAndKeepsTheWholeWeekReadable(int width, int columns)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(Enumerable.Range(1, 20)
                    .Select(id => Item(id, $"合成作品第{id}季的最后一趟末班车", 8)).ToList()),
            });
            page.Width = width;
            page.Height = 900;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ViewModel.SearchText = "合成";
                var grid = (ScrollViewer)page.FindName("ResultsScroller");
                await UnoVisualEvidence.WaitForAsync(() => PosterBounds(grid).Length > columns);
                root.UpdateLayout();
                var boxes = PosterBounds(grid);
                var first = boxes.TakeWhile(r => Math.Abs(r.Top - boxes[0].Top) < 1).ToArray();
                Assert.Equal(columns, first.Length);
                Assert.InRange(grid.ViewportWidth - first[^1].Right, -1, 6);
                Assert.All(first, r => Assert.True(boxes[columns].Top - r.Bottom >= 10, "下行封面盖住了上行的日期。"));
                var days = UnoVisualEvidence.Descendants(page).OfType<Button>().Where(b => b.Tag is CalendarDay).ToArray();
                Assert.Equal(8, days.Length);
                Assert.All(days, d => Assert.True(d.ActualWidth >= 78, "星期和今天的标签不能互相挤压。"));
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    private static Rect[] PosterBounds(ScrollViewer viewport) =>
        UnoVisualEvidence.Descendants(viewport).OfType<AnimeCard>()
            .Where(c => c.IsLoaded && c.ActualWidth > 0)
            .Select(c =>
            {
                var cover = (FrameworkElement)c.FindName("CoverHost");
                var date = (TextBlock)c.FindName("AirDateText");
                var start = cover.TransformToVisual(viewport).TransformPoint(default);
                var bottom = date.TransformToVisual(viewport).TransformPoint(new Point(0, date.ActualHeight)).Y;
                return new Rect(start.X, start.Y, cover.ActualWidth, bottom - start.Y);
            }).OrderBy(r => r.Top).ThenBy(r => r.Left).ToArray();

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    public Task ChangingTheYearKeepsTheLastPaintedPicksButNeverAcceptsAnOldClick(DesktopVisualStyle visual, bool motion)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, true, async root =>
        {
            Application.Current.Resources["DesktopMotionEnabled"] = motion;
            await using var fixture = await CalendarFixture.CreateAsync();
            using var cover = new DesktopManagedImageLifetimeTests.CachedImage(false, 80, 120);
            var held = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(new List<Anime> { Item(11, "本周作品", 8) }),
                ReadSeason = (year, ct) => year < DateTime.Today.Year - 15
                    ? held.Task.WaitAsync(ct)
                    : Task.FromResult(new List<Anime> { Item(cover.Id, $"往年作品 {year}", 8) with { CoverURL = cover.Url } }),
            });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.PendingTimeMachineLoad;
                var body = (ScrollViewer)page.FindName("BodyScroller");
                var panel = (Border)page.FindName("DiscoverPanel");
                var rows = (ItemsRepeater)page.FindName("DesktopTimeMachineRepeater");
                var host = (Grid)panel.Child;
                var count = host.Children.Count;
                var mouse = new DesktopTestMouse(root);
                var earlier = (FrameworkElement)page.FindName("YearTwentyButton");
                var later = (FrameworkElement)page.FindName("YearFiveButton");
                root.UpdateLayout();
                body.ChangeView(null, body.ScrollableHeight, null, true);
                await UnoVisualEvidence.WaitForAsync(() => Painted() && !page.ViewModel.IsTimeMachineLoading);
                var before = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel);
                Assert.True(before > 1400, $"时光机初始封面面积 {before}");
                var row = (FrameworkElement)rows.TryGetElement(0);
                var point = row.TransformToVisual(root).TransformPoint(new Point(24, 32));

                mouse.Click(earlier);
                root.UpdateLayout();
                Assert.True(page.ViewModel.IsTimeMachineLoading);
                Assert.Empty(page.ViewModel.TimeMachinePicks);
                var pending = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel);
                Assert.True(pending > before * .8, $"切年份前 {before}，新一季返回前 {pending}");
                mouse.Click(root, point.X, point.Y);
                Assert.Null(fixture.Navigation.Page);

                mouse.Click(later);
                await page.ViewModel.PendingTimeMachineLoad;
                Assert.Equal(5, page.ViewModel.TimeMachineYearsAgo);
                await UnoVisualEvidence.WaitForAsync(() => Painted() && host.Children.Count == count);
                Assert.Contains(page.ViewModel.TimeMachineTarget.Year.ToString(), Assert.Single(page.ViewModel.TimeMachinePicks).Anime.Title);

                // 请求慢时不能一直显示旧年份。加载说明要露出来，旧图层不能继续挡住重试。
                mouse.Click(earlier);
                await UnoVisualEvidence.WaitForAsync(() => host.Children.Count == count && page.ViewModel.IsTimeMachineLoading);
                Assert.True(await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel) < before * .65);
                held.SetResult([]);
                await page.ViewModel.PendingTimeMachineLoad;
                Assert.Empty(page.ViewModel.TimeMachinePicks);
                Assert.True(page.ViewModel.HasTimeMachineStatusText);

                bool Painted() => UnoVisualEvidence.Descendants(rows).OfType<Image>().Any(image =>
                    image.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 } picture
                    && picture.UriSource == new Uri(cover.Path));
            }
            finally
            {
                held.TrySetResult([]);
                await fixture.StopPageAsync(root, page);
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    public Task DailyPickKeepsItsCoverAndProtectsTheNewWorkWhileThePreviousOneIsVisible(DesktopVisualStyle visual, bool dark)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, dark, async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var covers = Enumerable.Range(0, 3).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 120, 168)).ToArray();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(covers.Select((entry, index) =>
                    Item(entry.Id, $"抽选作品 {index}", 8) with { CoverURL = entry.Url }).ToList()),
            });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var body = (ScrollViewer)page.FindName("BodyScroller");
                var panel = (Border)page.FindName("DailyPickPanel");
                var pick = (Button)page.FindName("DailyPickCoverButton");
                var next = UnoVisualEvidence.Descendants(panel).OfType<Button>().Single(b => Equals(b.Content, "换一个"));
                var photo = (Image)page.FindName("DailyPickCover");
                var host = (Grid)panel.Child;
                var count = host.Children.Count;
                var mouse = new DesktopTestMouse(root);
                root.UpdateLayout();
                body.ChangeView(null, body.ScrollableHeight, null, true);
                await UnoVisualEvidence.WaitForAsync(() => photo.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 });
                var previous = page.ViewModel.DailyPick!.Anime.ID;
                var before = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel);
                Assert.True(before > 15_000);

                mouse.Click(next);
                root.UpdateLayout();
                var current = page.ViewModel.DailyPick!.Anime.ID;
                Assert.NotEqual(previous, current);
                var first = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel);
                mouse.Click(pick);
                Assert.Null(fixture.Navigation.Page);
                Assert.True(first > before * .8, $"换一抽之前 {before}，交接首帧 {first}");
                await page.ViewModel.NextDailyPickCommand.ExecutionTask!;
                mouse.Click(next);
                Assert.NotEqual(current, page.ViewModel.DailyPick!.Anime.ID);
                var selected = page.ViewModel.DailyPick.Anime;
                var url = new Uri(covers.Single(entry => entry.Id == selected.ID).Path);
                await UnoVisualEvidence.WaitForAsync(() => host.Children.Count == count
                    && photo.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 } bitmap && bitmap.UriSource == url);
                Assert.Equal(selected.Title, ((TextBlock)page.FindName("DailyPickTitle")).Text);
                mouse.Click(pick);
                Assert.Equal(selected.ID, fixture.Navigation.Parameter);
            }
            finally
            {
                await fixture.StopPageAsync(root, page);
                foreach (var cover in covers) cover.Dispose();
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, 914)]
    [InlineData(DesktopVisualStyle.Fluent11, 926)]
    [InlineData(DesktopVisualStyle.Paper, 740)]
    public Task DailyPickActionsStayUnderThePointerWhenTheirLabelsChange(DesktopVisualStyle visual, double width)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, false, async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(new List<Anime> { Item(11, "本周作品", 8) }),
            });
            page.Width = width;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var body = (ScrollViewer)page.FindName("BodyScroller");
                var panel = (Border)page.FindName("DailyPickPanel");
                var watch = (Button)page.FindName("DailyPickWatchButton");
                var follow = UnoVisualEvidence.Descendants(panel).OfType<Button>().Single(b => Equals(b.Content, "关注"));
                var item = page.ViewModel.DailyPick!;
                var mouse = new DesktopTestMouse(root);
                root.UpdateLayout();
                body.ChangeView(null, body.ScrollableHeight, null, true);
                root.UpdateLayout();
                Rect Bounds(Button button) => button.TransformToVisual(panel).TransformBounds(
                    new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                mouse.Click(watch);
                await UnoVisualEvidence.WaitForAsync(() => item.Status == AnimeTrackingStatus.Watching && !item.IsSavingStatus);
                root.UpdateLayout();
                var anchor = Bounds(watch);
                var neighbor = Bounds(follow);
                Assert.InRange(neighbor.Right, 1, panel.ActualWidth);
                mouse.Click(panel, anchor.Right - 6, anchor.Y + anchor.Height / 2);
                await UnoVisualEvidence.WaitForAsync(() => item.Status == AnimeTrackingStatus.None && !item.IsSavingStatus);
                root.UpdateLayout();
                var cleared = (Bounds(watch), Bounds(follow));
                mouse.Click(panel, anchor.Right - 6, anchor.Y + anchor.Height / 2);
                await UnoVisualEvidence.WaitForAsync(() => !item.IsSavingStatus);
                Assert.Equal(AnimeTrackingStatus.Watching, item.Status);
                Assert.Equal((anchor, neighbor), cleared);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, true, 926)]
    [InlineData(DesktopVisualStyle.Fluent11, true, 740)]
    [InlineData(DesktopVisualStyle.Fluent10, false, 926)]
    [InlineData(DesktopVisualStyle.Fluent11, false, 740)]
    [InlineData(DesktopVisualStyle.Paper, false, 926)]
    public Task TimeMachineActionsLeaveTheTitleInPlaceAndFollowTheActualPointerOrFocus(
        DesktopVisualStyle visual, bool motion, double width)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, true, async root =>
        {
            Application.Current.Resources["DesktopMotionEnabled"] = motion;
            await using var fixture = await CalendarFixture.CreateAsync();
            const string name = "雾天和失去钟摆的城市：在海滨列车的终点等你";
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(new List<Anime> { Item(11, "本周作品", 8) }),
                ReadSeason = (_, _) => Task.FromResult(new List<Anime> { Item(12, name, 9) }),
            });
            page.Width = width;
            try
            {
                await new TrackingService(fixture.Factory).SetStatusAsync(12, AnimeTrackingStatus.Following);
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.PendingTimeMachineLoad;
                var rows = (ItemsRepeater)page.FindName("DesktopTimeMachineRepeater");
                var body = (ScrollViewer)page.FindName("BodyScroller");
                root.UpdateLayout();
                body.ChangeView(null, body.ScrollableHeight, null, true);
                await UnoVisualEvidence.WaitForAsync(() => rows.TryGetElement(0) is FrameworkElement { ActualWidth: > 0 });
                var row = (FrameworkElement)rows.TryGetElement(0);
                var title = UnoVisualEvidence.Descendants(row).OfType<TextBlock>().Single(t => t.Text == name);
                var open = UnoVisualEvidence.Descendants(row).OfType<Button>().Single(b => b.Content is Grid);
                Assert.DoesNotContain(UnoVisualEvidence.Descendants(row), e => e is FrameworkElement { Name: "PickActions" });
                var mouse = new DesktopTestMouse(root);
                Rect Bounds(FrameworkElement item) => item.TransformToVisual(row).TransformBounds(
                    new Rect(0, 0, item.ActualWidth, item.ActualHeight));
                var original = Bounds(title);
                mouse.MoveTo(row, 20, 26);
                var actions = UnoVisualEvidence.Descendants(row).OfType<FrameworkElement>().Single(e => e.Name == "PickActions");
                bool Ready() => actions.Visibility == Visibility.Visible && actions.Opacity == 1 && actions.IsHitTestVisible;
                var immediate = actions.Visibility == Visibility.Visible && actions.Opacity == 1;
                await UnoVisualEvidence.WaitForAsync(Ready);
                root.UpdateLayout();
                Assert.True(Bounds(actions).Top >= Bounds(title).Bottom,
                    $"操作区域 {Bounds(actions)} 压住了片名 {Bounds(title)}");
                Assert.Equal(original, Bounds(title));
                Assert.Equal(!motion, immediate);
                Assert.InRange(Bounds(actions).Right, 1, row.ActualWidth);
                Assert.InRange(Bounds(actions).Bottom, 1, row.ActualHeight);
                var selected = Assert.Single(page.ViewModel.TimeMachinePicks);
                var plan = UnoVisualEvidence.Descendants(actions).OfType<Button>().First();
                var follow = UnoVisualEvidence.Descendants(actions).OfType<Button>().Last();
                Assert.Equal(selected.PlanLabel, plan.Content);
                Assert.Equal(selected.FollowLabel, follow.Content);
                Assert.Same(selected.Anime, follow.Tag);
                var anchor = Bounds(follow);
                var neighbor = Bounds(plan);
                mouse.Click(row, anchor.X + 6, anchor.Y + anchor.Height / 2);
                await UnoVisualEvidence.WaitForAsync(() => selected.Status == AnimeTrackingStatus.None && !selected.IsSavingStatus);
                root.UpdateLayout();
                var cleared = (Bounds(follow), Bounds(plan));
                Assert.Equal(selected.FollowLabel, follow.Content);
                mouse.Click(row, anchor.X + 6, anchor.Y + anchor.Height / 2);
                await UnoVisualEvidence.WaitForAsync(() => !selected.IsSavingStatus);
                Assert.Equal(AnimeTrackingStatus.Following, selected.Status);
                Assert.Equal((anchor, neighbor), cleared);
                mouse.Click(plan);
                await UnoVisualEvidence.WaitForAsync(() => selected.Status == AnimeTrackingStatus.PlanToWatch && !selected.IsSavingStatus);
                Assert.True(Ready());
                Assert.Null(fixture.Navigation.Page);

                mouse.MoveTo(root, 5, 5);
                Assert.False(actions.Visibility == Visibility.Visible && actions.IsHitTestVisible);
                mouse.MoveTo(row, 16, 27);
                await UnoVisualEvidence.WaitForAsync(Ready);
                mouse.MoveTo(root, 5, 5);
                await UnoVisualEvidence.WaitForAsync(() => actions.Visibility == Visibility.Collapsed);
                Assert.Equal(original, Bounds(title));
                Assert.True(open.Focus(FocusState.Keyboard));
                await UnoVisualEvidence.WaitForAsync(Ready);
                Assert.True(follow.Focus(FocusState.Keyboard));
                await Task.Yield();
                Assert.True(Ready());
                var target = Bounds(follow);
                Assert.True(((Button)page.FindName("DailyPickCoverButton")).Focus(FocusState.Keyboard));
                await UnoVisualEvidence.WaitForAsync(() => actions.Visibility == Visibility.Collapsed);

                // 已量过尺寸的按钮也不能接住令它出现的那次按下，用户此时看到的是简介。
                root.UpdateLayout();
                var changed = false;
                follow.Click += (_, _) => changed = true;
                mouse.Click(row, target.X + target.Width / 2, target.Y + target.Height / 2);
                await UnoVisualEvidence.WaitForAsync(() => !selected.IsSavingStatus);
                Assert.False(changed);
                Assert.Equal(AnimeTrackingStatus.PlanToWatch, selected.Status);
                Assert.Equal(typeof(AnimeDetailPage), fixture.Navigation.Page);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    public Task TimeMachineKeyboardEntersActionsWithoutHoverAndTargetsTheNewYear(DesktopVisualStyle visual, bool motion)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, false, async root =>
        {
            Application.Current.Resources["DesktopMotionEnabled"] = motion;
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(new List<Anime> { Item(11, "本周作品", 8) }),
                ReadSeason = (year, _) => Task.FromResult(new List<Anime> { Item(year, $"旧番 {year}", 9) }),
            });
            var input = new DesktopTestMouse(root);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.PendingTimeMachineLoad;
                var rows = (ItemsRepeater)page.FindName("DesktopTimeMachineRepeater");
                var tracking = new TrackingService(fixture.Factory);
                async Task<TimeMachineEntry> EnterAsync()
                {
                    var item = Assert.Single(page.ViewModel.TimeMachinePicks);
                    await UnoVisualEvidence.WaitForAsync(() => rows.TryGetElement(0) is FrameworkElement { ActualWidth: > 0 } current
                        && ReferenceEquals(current.DataContext, item));
                    var row = rows.TryGetElement(0);
                    var open = UnoVisualEvidence.Descendants(row).OfType<Button>().Single(button => button.Content is Grid);
                    Assert.True(open.Focus(FocusState.Keyboard));
                    await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(row)
                        .Any(e => e is Border { Name: "PickActions", Visibility: Visibility.Visible, IsHitTestVisible: true }));
                    root.UpdateLayout();
                    input.Key(VirtualKey.Tab);
                    var plan = Assert.IsType<Button>(FocusManager.GetFocusedElement(root.XamlRoot!));
                    Assert.Equal(item.PlanLabel, plan.Content);
                    Assert.Same(item.Anime, plan.Tag);
                    return item;
                }

                var first = await EnterAsync();
                var yearButton = (Control)page.FindName("YearFiveButton");
                Assert.True(yearButton.Focus(FocusState.Keyboard));
                input.Key(VirtualKey.Space);
                await UnoVisualEvidence.WaitForAsync(() => page.ViewModel.TimeMachineYearsAgo == 5);
                await page.ViewModel.PendingTimeMachineLoad;
                var next = await EnterAsync();
                Assert.NotEqual(first.Anime.ID, next.Anime.ID);
                input.Key(VirtualKey.Space);
                await UnoVisualEvidence.WaitForAsync(() => !next.IsSavingStatus && next.Status == AnimeTrackingStatus.PlanToWatch);
                Assert.Null(await tracking.GetStatusAsync(first.Anime.ID));
                Assert.Equal(AnimeTrackingStatus.PlanToWatch, await tracking.GetStatusAsync(next.Anime.ID));
                Assert.Null(fixture.Navigation.Page);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TabFromCalendarPosterReachesItsOwnTrackingActions(bool filtering)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            using var cover = new DesktopManagedImageLifetimeTests.CachedImage(false, 180, 270);
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(new List<Anime> { Item(cover.Id, "本周作品", 8) with { CoverURL = cover.Url } }),
            });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                if (filtering) page.ViewModel.SearchText = "本周";
                var rows = (ItemsRepeater)page.FindName(filtering ? "ResultsRepeater" : "ShelfRepeater");
                await UnoVisualEvidence.WaitForAsync(() => rows.TryGetElement(0) is FrameworkElement { ActualWidth: > 0 });
                var card = Assert.Single(UnoVisualEvidence.Descendants(rows.TryGetElement(0)).OfType<AnimeCard>());
                Assert.True(card.Focus(FocusState.Keyboard));
                await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(card)
                    .Any(e => e is Grid { Name: "QuickActions", Visibility: Visibility.Visible, IsHitTestVisible: true }));
                root.UpdateLayout();
                var input = new DesktopTestMouse(root);
                foreach (var name in new[] { "WatchActionButton", "FollowActionButton" })
                {
                    input.Key(VirtualKey.Tab);
                    var focused = Assert.IsType<Button>(FocusManager.GetFocusedElement(root.XamlRoot!));
                    Assert.Equal(name, focused.Name);
                    Assert.Same(card.FindName(name), focused);
                }
                input.Key(VirtualKey.Space);
                await UnoVisualEvidence.WaitForAsync(() => !card.IsTrackingActionPending && card.TrackingStatus == AnimeTrackingStatus.Following);
                Assert.Equal(AnimeTrackingStatus.Following, await new TrackingService(fixture.Factory).GetStatusAsync(cover.Id));
                Assert.Null(fixture.Navigation.Page);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Fact]
    public Task SwitchingDaysKeepsCachedPostersVisibleWhileTheNewRowDecodes()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var cached = Enumerable.Range(0, 10).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 200, 300)).ToArray();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(cached.Select((entry, index) => Item(entry.Id, $"放送作品 {index}", 9 - index * .1) with
                { CoverURL = entry.Url, Weekday = index < 5 ? 1 : 2 }).ToList()),
            });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ViewModel.SelectDay(1);
                var results = (Grid)page.FindName("DayResults");
                var panel = (Grid)VisualTreeHelper.GetParent(results);
                var next = UnoVisualEvidence.Descendants(page).OfType<Button>().Single(b => b.Tag is CalendarDay { Weekday: 2 });
                await UnoVisualEvidence.WaitForAsync(() => results.ActualHeight > 20 && page.ViewModel.VisibleEntries.Count == 5);
                await Task.Delay(300);
                var before = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel);
                Assert.True(before > 70_000);
                new DesktopTestMouse(root).Click(next);
                Assert.Equal(2, page.ViewModel.SelectedWeekday);
                var samples = new List<int>();
                for (var i = 0; i < 8; i++)
                {
                    root.UpdateLayout();
                    samples.Add(await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel));
                    await Task.Delay(12);
                }
                Assert.True(samples.Min() > before / 2, $"原封面面积 {before}；切天后逐帧：{string.Join(", ", samples)}");
            }
            finally
            {
                await fixture.StopPageAsync(root, page);
                foreach (var cover in cached) cover.Dispose();
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task CalendarReordersKeepPostersButEmptyResultsNeverKeepOldCards(DesktopVisualStyle visual)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, false, async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var cached = Enumerable.Range(0, 10).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 200, 300)).ToArray();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(cached.Select((entry, index) => Item(entry.Id,
                    $"放送{(index < 5 ? "甲" : "乙")} {index}{(index is 0 or 9 ? " 夏日" : "")}", 9 - index * .1) with
                { CoverURL = entry.Url, Weekday = index < 5 ? 1 : 2, AirDate = new DateOnly(2026, 4, 20 - index) }).ToList()),
            });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ViewModel.SelectDay(1);
                var results = (Grid)page.FindName("DayResults");
                var panel = (Grid)VisualTreeHelper.GetParent(results);
                var count = panel.Children.Count;
                var sort = (ComboBox)page.FindName("SortBox");
                var filter = (TextBox)page.FindName("FilterBox");
                var days = UnoVisualEvidence.Descendants(page).OfType<Button>().Where(b => b.Tag is CalendarDay)
                    .ToDictionary(b => ((CalendarDay)b.Tag).Weekday);
                var mouse = new DesktopTestMouse(root);
                var samples = new List<string>();
                await SettleAsync();
                var reference = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel);
                Assert.True(reference > 70_000);

                mouse.Click(days[1]);
                await SampleAsync("同一天", handoff: false);
                await SettleAsync();
                Assert.True(sort.Focus(FocusState.Keyboard));
                mouse.Key(VirtualKey.Down);
                Assert.Equal(cached[4].Id, page.ViewModel.VisibleEntries[0].Anime.ID);
                await SampleAsync("横条排序");
                await SettleAsync();
                await TypeAsync("放", "搜索", 10);
                await SettleAsync();
                await TypeAsync("放送", "相同结果", 10, handoff: false);
                await SettleAsync();
                await TypeAsync("放送甲", "缩小范围", 5, handoff: false);
                await SettleAsync();
                Assert.True(sort.Focus(FocusState.Keyboard));
                mouse.Key(VirtualKey.Down);
                Assert.Equal(cached[0].Id, page.ViewModel.VisibleEntries[0].Anime.ID);
                await SampleAsync("网格排序");
                await SettleAsync();
                await TypeAsync("放送乙", "替换全部匹配", 5);
                await SettleAsync();
                // [5..9] → [0,9] → [0..4]。首帧只有沿用的那一张时，蓝色面积不足两张。
                await TypeAsync("夏日", "部分重排，新增首张", 2);
                Assert.Equal([cached[0].Id, cached[9].Id], page.ViewModel.VisibleEntries.Select(entry => entry.Anime.ID));
                await SettleAsync();
                await TypeAsync("放送甲", "部分重排，沿用首张", 5);
                await SettleAsync();
                await TypeAsync("", "清空搜索", 5);
                await SettleAsync();
                mouse.Click(days[2]);
                mouse.Click(days[1]);
                mouse.Click(days[2]);
                Assert.Equal(2, page.ViewModel.SelectedWeekday);
                await SampleAsync("快速来回");
                await SettleAsync();
                mouse.Click((FrameworkElement)page.FindName("MineScopeButton"));
                Assert.True(page.ViewModel.ShowMineOnly);
                Assert.Empty(page.ViewModel.VisibleEntries);
                await SampleAsync("我的空组", empty: true);
                mouse.Click((FrameworkElement)page.FindName("AllScopeButton"));
                await SettleAsync();
                mouse.Click(days[1]);
                await TypeAsync("无匹配", "切天后未匹配", 0);
                Assert.True(samples.Count == 0, $"原封面面积 {reference}；异常首帧：{string.Join("，", samples)}");

                async Task SettleAsync()
                {
                    await Task.Delay(200);
                    await UnoVisualEvidence.WaitForAsync(() => panel.Children.Count == count);
                    root.UpdateLayout();
                    var surface = (ScrollViewer)page.FindName(page.ViewModel.IsFiltering ? "ResultsScroller" : "ShelfScroller");
                    var first = Assert.IsType<ItemsRepeater>(surface.Content).TryGetElement(0);
                    var poster = UnoVisualEvidence.Descendants(first).OfType<AnimeCard>().Single();
                    Assert.Equal(page.ViewModel.VisibleEntries[0].Anime.ID, poster.Anime!.ID);
                }

                async Task SampleAsync(string label, bool empty = false, bool handoff = true)
                {
                    var pixels = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel);
                    var unexpectedOverlay = (empty || !handoff) && panel.Children.Count != count;
                    if (unexpectedOverlay || (empty ? pixels > reference / 20 : pixels < reference / 3))
                        samples.Add($"{label} {pixels} 像素，附加层 {panel.Children.Count - count}");
                }

                async Task TypeAsync(string text, string label, int expected, bool handoff = true)
                {
                    // TextChanged 可能延后派发；必须在事件内取首帧，不能等解码后再截图。
                    var changed = new TaskCompletionSource<Task>();
                    void Changed(object sender, TextChangedEventArgs e) => changed.TrySetResult(SampleAsync(label, expected == 0, handoff));
                    filter.TextChanged += Changed;
                    try
                    {
                        filter.Text = text;
                        await changed.Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(3));
                        Assert.Equal(expected, page.ViewModel.VisibleEntries.Count);
                    }
                    finally { filter.TextChanged -= Changed; }
                }
            }
            finally
            {
                await fixture.StopPageAsync(root, page);
                foreach (var cover in cached) cover.Dispose();
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    public Task CalendarScopeChangesPaintPostersOnTheFirstFrameInBothDirections(DesktopVisualStyle visual, bool dark)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, dark, async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var covers = Enumerable.Range(0, 15).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 200, 300)).ToArray();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(covers.Select((entry, index) =>
                    Item(entry.Id, $"放送 {index}", 9 - index * .1) with { CoverURL = entry.Url, Weekday = index < 3 ? 2 : 1 }).ToList()),
            });
            try
            {
                var tracking = new TrackingService(fixture.Factory);
                foreach (var cover in covers.Skip(3)) await tracking.SetStatusAsync(cover.Id, AnimeTrackingStatus.Watching);
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ViewModel.SelectDay(2);
                var results = (Grid)page.FindName("DayResults");
                var panel = (Grid)VisualTreeHelper.GetParent(results);
                var count = panel.Children.Count;
                var mouse = new DesktopTestMouse(root);
                await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(results).OfType<Image>().Count(i =>
                    i.Name == "CoverImage" && i.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapSource { PixelWidth: > 0 }) >= 3);
                var before = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel);
                Assert.True(before > 60_000);
                var frames = new List<int>();
                foreach (var mine in new[] { true, false })
                {
                    mouse.Click((FrameworkElement)page.FindName(mine ? "MineScopeButton" : "AllScopeButton"));
                    // 不在测试里补排版。切换横排和网格时，隐藏旧容器的同一帧也要有封面。
                    frames.Add(await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel));
                    Assert.Equal(mine, page.ViewModel.ShowMineOnly);
                    Assert.Equal(mine ? 12 : 3, page.ViewModel.VisibleEntries.Count);
                    await UnoVisualEvidence.WaitForAsync(() => panel.Children.Count == count && results.RenderTransform is null);
                    frames.Add(await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(panel));
                }
                Assert.True(frames.All(n => n > before / 2), $"原封面 {before}，我的/全部首帧与结束帧：{string.Join(", ", frames)}");
            }
            finally
            {
                await fixture.StopPageAsync(root, page);
                foreach (var cover in covers) cover.Dispose();
            }
        });

    [Fact]
    public Task RapidCalendarQueriesKeepTheLatestMatchingCardsAndScrollToTheStart()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(Enumerable.Range(1, 65)
                    .Select(id => Item(id, $"放送{(id <= 5 ? "甲" : "乙")} {id}", 9 - id * .01)).ToList()),
            });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var grid = (ScrollViewer)page.FindName("ResultsScroller");
                var rows = (ItemsRepeater)grid.Content;
                var search = (TextBox)page.FindName("FilterBox");
                search.Text = "放";
                await UnoVisualEvidence.WaitForAsync(() => grid.ScrollableHeight > 500);
                grid.ChangeView(null, grid.ScrollableHeight, null, disableAnimation: true);
                await WaitForScrollAsync(() => grid.VerticalOffset > 500);
                foreach (var (query, firstId) in new[] { ("放送", 1), ("放送甲", 1), ("放送", 1), ("放送乙", 6), ("放送", 1), ("放送甲", 1) })
                {
                    search.Text = query;
                    await UnoVisualEvidence.WaitForAsync(() => page.ViewModel.SearchText == query);
                    root.UpdateLayout();
                    Assert.Equal(0, grid.VerticalOffset);
                    var card = UnoVisualEvidence.Descendants(rows.TryGetElement(0)).OfType<AnimeCard>().Single();
                    Assert.Equal(firstId, card.Anime!.ID);
                    Assert.Equal(page.ViewModel.VisibleEntries.Count, rows.ItemsSourceView.Count);
                }
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Fact]
    public Task CalendarDayAndScopeSwitchMoveOnlyTheResults()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            Application.Current.Resources["DesktopSectionMotionStyle"] = "Paper";
            var page = fixture.Page(new CalendarSource { ReadSchedule = _ => Task.FromResult(new List<Anime> { Item(3, "作品", 7) }) });
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var host = (Grid)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent((Grid)page.FindName("ShelfHost"));
                var days = UnoVisualEvidence.Descendants(page).OfType<Button>().Where(b => b.Tag is CalendarDay).ToArray();
                var next = days.First(b => ((CalendarDay)b.Tag).Weekday != page.ViewModel.SelectedWeekday);
                Click(next);
                var t = Assert.IsType<Microsoft.UI.Xaml.Media.CompositeTransform>(host.RenderTransform);
                Click(next);
                Assert.Same(t, host.RenderTransform);
                Click((Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)page.FindName("MineScopeButton"));
                Assert.True(page.ViewModel.ShowMineOnly);
                Assert.Same(t, host.RenderTransform);
                await UnoVisualEvidence.WaitForAsync(() => host.RenderTransform is null);
                Click((Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)page.FindName("AllScopeButton"));
                Assert.False(page.ViewModel.ShowMineOnly);
                var reverse = Assert.IsType<Microsoft.UI.Xaml.Media.CompositeTransform>(host.RenderTransform);
                Assert.NotSame(t, reverse);
                Assert.True(reverse.TranslateX < 0);
                Assert.Null(((Grid)page.FindName("DiscoverHost")).RenderTransform);
            }
            finally { await fixture.StopPageAsync(root, page); }
            static void Click(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase b) =>
                typeof(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(b, null);
        });

    [Theory]
    [InlineData(600, 900)]
    [InlineData(600, 600)]
    [InlineData(900, 600)]
    public Task NarrowCalendarAndDailyPickStopReplacingSourcesAfterResizeAndHover(int pixelWidth, int pixelHeight)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var cached = Enumerable.Range(0, 4).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, pixelWidth, pixelHeight)).ToArray();
            var source = new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(cached.Select((entry, index) => Item(entry.Id, $"日历封面{index}", 9 - index) with
                { CoverURL = entry.Url, Weekday = 4 }).ToList()),
            };
            var page = fixture.Page(source);
            page.Width = 650;
            page.Height = 720;
            var traces = new Dictionary<Image, DesktopManagedImageLifetimeTests.ImageReloadTrace>();
            var cards = new List<AnimeCard>();
            var dailyPick = (Image)page.FindName("DailyPickCover");
            traces.Add(dailyPick, new(dailyPick));
            var shelf = (ItemsRepeater)page.FindName("ShelfRepeater");
            shelf.ElementPrepared += (_, args) =>
            {
                if (args.Element is Grid row && row.Children.OfType<AnimeCard>().FirstOrDefault() is { } card)
                {
                    cards.Add(card);
                    var image = (Image)card.FindName("CoverImage");
                    if (!traces.ContainsKey(image)) traces.Add(image, new(image));
                }
            };
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ViewModel.SelectDay(4);
                using var work = new DesktopManagedImageLifetimeTests.ImageWorkSample();
                for (var frame = 0; frame < 80; frame++)
                {
                    if (frame is 15 or 25)
                    {
                        foreach (var card in cards)
                        {
                            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                            typeof(AnimeCard).GetField("_pointerOver", flags)!.SetValue(card, frame == 15);
                            typeof(AnimeCard).GetMethod("RefreshInteraction", flags)!.Invoke(card, null);
                        }
                    }
                    if (frame == 30) page.Width = 620;
                    if (frame == 40) page.Width = 680;
                    root.UpdateLayout();
                    await Task.Delay(16);
                }
                output.WriteLine($"image={pixelWidth}x{pixelHeight}; cards={cards.Count}; dailyPick={page.ViewModel.DailyPick?.Anime.ID}; {work}");
                foreach (var (image, trace) in traces)
                    output.WriteLine($"{(ReferenceEquals(image, dailyPick) ? "dailyPick" : "shelf")}: {trace}");
                Assert.NotEmpty(cards);
                Assert.NotNull(page.ViewModel.DailyPick);
                Assert.InRange(traces[dailyPick].Widths.Count, 1, 4);
                Assert.All(traces.Values, trace => Assert.InRange(trace.Widths.Count, 1, 6));
                var settled = traces.Values.Sum(trace => trace.Widths.Count);
                using var idle = new DesktopManagedImageLifetimeTests.ImageWorkSample();
                for (var frame = 0; frame < 40; frame++) { root.UpdateLayout(); await Task.Delay(16); }
                output.WriteLine($"idleSourceChanges={traces.Values.Sum(trace => trace.Widths.Count) - settled}; idle: {idle}");
                Assert.Equal(settled, traces.Values.Sum(trace => trace.Widths.Count));
            }
            finally
            {
                await fixture.StopPageAsync(root, page);
                foreach (var image in traces.Keys) ManagedImageLoader.Cancel(image);
                foreach (var trace in traces.Values) trace.Dispose();
                await Task.Delay(1500);
                foreach (var entry in cached) entry.Dispose();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CalendarStartsOneTimeMachineReadPerLoadAndOnlyResumesInterruptedWork(bool slow)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var replies = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!slow) replies.SetResult([Item(2, "往年作品", 8)]);
            var reads = new List<CancellationToken>();
            var source = new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(new List<Anime> { Item(1, "本周作品", 9) }),
                ReadSeason = (year, ct) =>
                {
                    if (year == DateTime.Today.Year) return Task.FromResult(new List<Anime>());
                    reads.Add(ct);
                    return replies.Task.WaitAsync(ct);
                },
            };
            var page = fixture.Page(source);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                if (!slow) await page.ViewModel.PendingTimeMachineLoad;
                Assert.False(Assert.Single(reads).IsCancellationRequested);
                Assert.True(page.ViewModel.HasDailyPick);

                await page.RefreshAsync();
                if (!slow) await page.ViewModel.PendingTimeMachineLoad;
                Assert.Equal(2, reads.Count);
                Assert.Equal(slow, reads[0].IsCancellationRequested);
                Assert.False(reads[1].IsCancellationRequested);
                Assert.True(page.ViewModel.HasDailyPick);

                await DetachAsync(root, page);
                await page.ViewModel.PendingTimeMachineLoad;
                Assert.Equal(slow, reads[1].IsCancellationRequested);
                await AttachAsync(root, page);
                await page.PendingActivation;
                replies.TrySetResult([Item(2, "往年作品", 8)]);
                await page.ViewModel.PendingTimeMachineLoad;
                Assert.Equal(2, source.ScheduleCalls);
                Assert.Equal(slow ? 3 : 2, reads.Count);
                Assert.False(reads[^1].IsCancellationRequested);
                await UnoVisualEvidence.WaitForAsync(() => page.ViewModel.HasTimeMachinePicks);
                Assert.Equal(2, Assert.Single(page.ViewModel.TimeMachinePicks).Anime.ID);
            }
            finally
            {
                replies.TrySetResult([]);
                await fixture.StopPageAsync(root, page);
            }
        });

    [Fact]
    public Task ADetachedPageRejectsAnOldScheduleAndLoadsAgainOnReturn()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var oldSchedule = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new CalendarSource
            {
                ReadSchedule = call =>
                {
                    if (call != 1) return Task.FromResult(new List<Anime> { Item(2, "新作品", 7.5) });
                    entered.SetResult();
                    return oldSchedule.Task;
                },
            };
            var page = fixture.Page(source);
            Assert.Equal(0, source.ScheduleCalls);
            try
            {
                await AttachAsync(root, page);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var interrupted = page.PendingActivation;
                await DetachAsync(root, page);
                oldSchedule.TrySetResult([Item(1, "旧作品", 9)]);
                await interrupted;
                Assert.False(page.ViewModel.HasData);
                Assert.Empty(page.ViewModel.VisibleEntries);

                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Equal(2, source.ScheduleCalls);
                Assert.Equal(2, Assert.Single(page.ViewModel.VisibleEntries).Anime.ID);
                Assert.False(((ProgressRing)page.FindName("LoadingRing")).IsActive);
            }
            finally
            {
                oldSchedule.TrySetResult([]);
                await fixture.StopPageAsync(root, page);
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ReturningToTheCalendarKeepsTheDiscoveryAndShelfPositions(DesktopVisualStyle visual)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, false, async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(Enumerable.Range(1, 12)
                    .Select(id => Item(id, $"合成放送作品 {id}", 8)).ToList()),
            });
            page.Width = 760;
            page.Height = 675;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                var body = (ScrollViewer)page.FindName("BodyScroller");
                var shelf = (ScrollViewer)page.FindName("ShelfScroller");
                shelf.ChangeView(240, null, null, disableAnimation: true);
                body.ChangeView(null, body.ScrollableHeight, null, disableAnimation: true);
                await WaitForScrollAsync(() => body.VerticalOffset > 200 && shelf.HorizontalOffset > 200);
                var position = (body.VerticalOffset, shelf.HorizontalOffset);
                var mouse = new DesktopTestMouse(root);
                var pick = (Button)page.FindName("DailyPickCoverButton");
                var season = UnoVisualEvidence.Descendants(page).OfType<Button>().Single(b => Equals(b.Content, "查看这一季全部"));
                foreach (var (button, destination) in new[] { (pick, typeof(AnimeDetailPage)), (season, typeof(PastSeasonPage)) })
                {
                    mouse.Click(button);
                    Assert.Equal(destination, fixture.Navigation.Page);
                    await DetachAsync(root, page);
                    await AttachAsync(root, page);
                    root.UpdateLayout();
                    Assert.Equal(position, (body.VerticalOffset, shelf.HorizontalOffset));
                    await page.PendingActivation;
                    root.UpdateLayout();
                    Assert.Equal(position, (body.VerticalOffset, shelf.HorizontalOffset));
                }

                page.ViewModel.SearchText = "合成";
                page.ViewModel.SearchText = "";
                root.UpdateLayout();
                Assert.Equal(0, body.VerticalOffset);
                Assert.Equal(0, shelf.HorizontalOffset);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Fact]
    public Task ReturningToCalendarSearchKeepsTheGridPositionUntilTheQueryChanges()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(Enumerable.Range(1, 24)
                    .Select(id => Item(id, $"合成放送作品 {id}", 8)).ToList()),
            });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ViewModel.SearchText = "合成";
                var results = (ScrollViewer)page.FindName("ResultsScroller");
                await UnoVisualEvidence.WaitForAsync(() => results.ScrollableHeight > 500);
                results.ChangeView(null, 400, null, disableAnimation: true);
                await WaitForScrollAsync(() => results.VerticalOffset > 350);
                var offset = results.VerticalOffset;

                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                Assert.Equal(offset, results.VerticalOffset);

                page.ViewModel.SearchText = "作品 1";
                root.UpdateLayout();
                Assert.Equal(0, results.VerticalOffset);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Fact]
    public Task SearchSortAndClearingSearchSwitchTheActualResultsSurface()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var source = new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(new List<Anime>
                {
                    Item(1, "作品甲", 7.5), Item(2, "作品乙", 8.5),
                }),
            };
            var page = fixture.Page(source);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var filter = (TextBox)page.FindName("FilterBox");
                filter.Text = "作品";
                await Task.Delay(30); // 等待 TextChanged 更新结果区。
                Assert.True(page.ViewModel.IsFiltering);
                Assert.Equal(Visibility.Visible, ((ScrollViewer)page.FindName("ResultsScroller")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((Grid)page.FindName("DiscoverHost")).Visibility);
                ((ComboBox)page.FindName("SortBox")).SelectedIndex = 2;
                Assert.Equal(CalendarSort.Title, page.ViewModel.Sort);

                page.ViewModel.SelectDay(CalendarDay.OtherKey);
                Assert.Empty(filter.Text);
                Assert.False(page.ViewModel.IsFiltering);
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ShelfHost")).Visibility);
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("DiscoverHost")).Visibility);
                Assert.False(((ComboBox)page.FindName("SortBox")).IsEnabled);
                Assert.Equal(1, source.ScheduleCalls);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Fact]
    public Task RefreshUsesOneRequestAndPreservesTheSelectedDayAndSort()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var second = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new CalendarSource
            {
                ReadSchedule = call =>
                {
                    if (call == 1) return Task.FromResult(new List<Anime> { Item(1, "作品", 8) });
                    entered.SetResult();
                    return second.Task;
                },
            };
            var page = fixture.Page(source);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ViewModel.SelectDay(2);
                page.ViewModel.Sort = CalendarSort.Title;
                var refresh = page.RefreshAsync();
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await page.RefreshAsync();
                Assert.Equal(2, source.ScheduleCalls);
                second.SetResult([Item(2, "刷新后的作品", 9) with { Weekday = 2 }]);
                await refresh;
                Assert.Equal(2, page.ViewModel.SelectedWeekday);
                Assert.Equal(CalendarSort.Title, page.ViewModel.Sort);
                Assert.Equal(2, Assert.Single(page.ViewModel.VisibleEntries).Anime.ID);
            }
            finally
            {
                second.TrySetResult([]);
                await fixture.StopPageAsync(root, page);
            }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task PageF5RefreshesTheCalendarWithoutShowingAnAutomaticTooltip()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var source = new CalendarSource
            {
                ReadSchedule = call => Task.FromResult(new List<Anime> { Item(call, "合成放送作品", 8) }),
            };
            var page = fixture.Page(source);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var accelerator = Assert.Single(page.KeyboardAccelerators, entry => entry.Key == VirtualKey.F5);
                Assert.True(accelerator.IsEnabled);
                Assert.Equal(1, source.ScheduleCalls);

                // Headless 没有原生键盘消息；让 Uno 从实际页面宿主分发快捷键。
                var args = (ProcessKeyboardAcceleratorEventArgs)Activator.CreateInstance(
                    typeof(ProcessKeyboardAcceleratorEventArgs), BindingFlags.Instance | BindingFlags.NonPublic,
                    null, [VirtualKey.F5, VirtualKeyModifiers.None], null)!;
                page.TryInvokeKeyboardAccelerator(args);
                Assert.True(args.Handled);
                await page.ViewModel.LoadSeasonalAnimeCommand.ExecutionTask!;
                Assert.Equal(2, source.ScheduleCalls);
                Assert.Equal(2, Assert.Single(page.ViewModel.VisibleEntries).Anime.ID);
                Assert.Equal(KeyboardAcceleratorPlacementMode.Hidden, page.KeyboardAcceleratorPlacementMode);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WheelDuringCalendarTurnUsesTheNewGridOrShelf(bool filtering)
        => DesktopInteractionRenderTests.WithThemeAsync(DesktopVisualStyle.Paper, false, async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var covers = Enumerable.Range(0, 24).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 200, 300)).ToArray();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(covers.Select((entry, index) =>
                    Item(entry.Id, $"放送 {index}", 9 - index * .1) with { CoverURL = entry.Url, Weekday = index < 12 ? 1 : 2 }).ToList()),
            });
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ViewModel.SelectDay(1);
                var panel = (Grid)VisualTreeHelper.GetParent((Grid)page.FindName("DayResults"));
                var count = panel.Children.Count;
                var shelf = (ScrollViewer)page.FindName("ShelfScroller");
                await UnoVisualEvidence.WaitForAsync(() => shelf.ScrollableWidth > 200 &&
                    UnoVisualEvidence.Descendants(shelf).OfType<Image>().Any(i => i.Name == "CoverImage"
                        && i.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapSource { PixelWidth: > 0 }));
                if (filtering) ((TextBox)page.FindName("FilterBox")).Text = "放送";
                else new DesktopTestMouse(root).Click(UnoVisualEvidence.Descendants(page).OfType<Button>()
                    .Single(b => b.Tag is CalendarDay { Weekday: 2 }));
                var target = filtering ? (ScrollViewer)page.FindName("ResultsScroller") : shelf;
                await UnoVisualEvidence.WaitForAsync(() => panel.Children.Count > count
                    && panel.Children[^1] is FrameworkElement { IsLoaded: true, ActualHeight: > 0 }
                    && (filtering ? target.ScrollableHeight : target.ScrollableWidth) > 200);
                var point = target.TransformToVisual(root).TransformPoint(new Point(90, 68));
                var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
                mouse.InjectMouseInput([
                    new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)point.X, DeltaY = (int)point.Y },
                    new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120, TimeOffsetInMilliseconds = 380 },
                ]);
                Assert.Equal(count, panel.Children.Count);
                await UnoVisualEvidence.WaitForAsync(() => (filtering ? target.VerticalOffset : target.HorizontalOffset) > 10);
                Assert.True(((ItemsRepeater)page.FindName("ShelfRepeater")).IsHitTestVisible);
                Assert.True(((ItemsRepeater)page.FindName("ResultsRepeater")).IsHitTestVisible);
            }
            finally
            {
                await fixture.StopPageAsync(root, page);
                foreach (var cover in covers) cover.Dispose();
            }
        });

    [Fact]
    public Task CalendarWheelKeepsScrollingThePageWhenTheShelfMovesUnderTheMouse()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await CalendarFixture.CreateAsync();
            var page = fixture.Page(new CalendarSource
            {
                ReadSchedule = _ => Task.FromResult(Enumerable.Range(1, 12)
                    .Select(id => Item(id, $"合成放送作品 {id}", 8)).ToList()),
            });
            page.Width = 700;
            page.Height = 480;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                var shelf = (ScrollViewer)page.FindName("ShelfScroller");
                var body = (ScrollViewer)page.FindName("BodyScroller");
                Assert.True(shelf.ScrollableWidth > 240);
                Assert.True(body.ScrollableHeight > 200);
                var origin = shelf.TransformToVisual(root).TransformPoint(new Point(38, -14));
                var viewportY = origin.Y - body.TransformToVisual(root).TransformPoint(default).Y;
                Assert.InRange(viewportY, 0, body.ActualHeight);
                Assert.True(body.IsEnabled);
                var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
                mouse.InjectMouseInput([new()
                {
                    MouseOptions = InjectedInputMouseOptions.Move,
                    DeltaX = (int)origin.X, DeltaY = (int)origin.Y,
                }]);
                var shelfHits = 0;
                var height = body.ScrollableHeight;
                var jumps = new List<double>();
                body.LayoutUpdated += CheckHeight;
                void CheckHeight(object? sender, object args)
                {
                    if (body.ScrollableHeight != height) jumps.Add(body.ScrollableHeight);
                }
                shelf.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => shelfHits++), true);

                Wheel(1);
                await WaitForScrollAsync(() => body.VerticalOffset > 20);
                Assert.Equal(0, shelfHits);
                var offset = body.VerticalOffset;

                Wheel(40);
                Assert.Equal(1, shelfHits);
                await WaitForScrollAsync(() => body.VerticalOffset > offset + 20 || shelf.HorizontalOffset > 20);
                Assert.True(body.VerticalOffset > offset + 20);
                Assert.Equal(0, shelf.HorizontalOffset);

                Wheel(350);
                await WaitForScrollAsync(() => shelf.HorizontalOffset > 20);
                Assert.Equal(2, shelfHits);
                body.LayoutUpdated -= CheckHeight;
                Assert.Empty(jumps);

                void Wheel(uint elapsed) => mouse.InjectMouseInput([new()
                {
                    MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120,
                    TimeOffsetInMilliseconds = elapsed,
                }]);
            }
            finally { await fixture.StopPageAsync(root, page); }
        });

    private static async Task WaitForScrollAsync(Func<bool> moved)
    {
        for (var frame = 0; frame < 100 && !moved(); frame++) await Task.Delay(16);
        Assert.True(moved(), "滚动容器未到达预期偏移。");
    }

    private static Anime Item(int id, string title, double score)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        return new(id, title, null, [], today.AddDays(-14), null, "合成验收简介", today.Year, today.Month,
            today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek,
            score, MediaFormat: AnimeMediaFormat.Television);
    }

    private static async Task AttachAsync(Grid root, Page page)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded(object sender, RoutedEventArgs args) => loaded.TrySetResult();
        page.Loaded += OnLoaded;
        try { root.Children.Add(page); await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { page.Loaded -= OnLoaded; }
    }

    private static async Task DetachAsync(Grid root, Page page)
    {
        if (!root.Children.Contains(page)) return;
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnUnloaded(object sender, RoutedEventArgs args) => unloaded.TrySetResult();
        page.Unloaded += OnUnloaded;
        try { root.Children.Remove(page); await unloaded.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { page.Unloaded -= OnUnloaded; }
    }

    private sealed class CalendarFixture : IAppDataPaths, IAsyncDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("AniMeido-calendar-ui-").FullName;
        internal SqliteConnectionFactory Factory { get; }
        private CalendarFixture() => Factory = new(this);
        public string DatabasePath => Path.Combine(_directory, "personal.db");
        public string BackupDirectory => Path.Combine(_directory, "backups");
        public string LogDirectory => Path.Combine(_directory, "logs");

        internal static async Task<CalendarFixture> CreateAsync()
        {
            var fixture = new CalendarFixture();
            using var connection = await fixture.Factory.OpenAsync();
            await PersonalDatabaseSchema.CreateInitialBusinessTablesBeforeConfigAsync(connection);
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE config(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)";
            await command.ExecuteNonQueryAsync();
            await PersonalDatabaseSchema.CreateInitialBusinessTablesAfterConfigAsync(connection);
            await PersonalDatabaseSchema.RunMigrationsAsync(connection);
            await PersonalDatabaseSchema.UpgradeEmptyDatabaseAsync(connection);
            CurrentSeasonViewModel.ResetTimeMachineSession();
            return fixture;
        }

        internal DesktopTodayRecommendationPageTests.Navigator Navigation { get; } = new();

        internal CurrentSeasonPage Page(CalendarSource source)
        {
            var tracking = new TrackingService(Factory);
            var state = new PersonalFeatureStateStore(Factory);
            return new(source, new DragDropService(tracking, state, NullLogger<DragDropService>.Instance),
                tracking, state, Navigation, NullLogger<CurrentSeasonPage>.Instance);
        }

        internal async Task StopPageAsync(Grid root, CurrentSeasonPage page)
        {
            await DetachAsync(root, page);
            await page.PendingActivation;
            await Task.WhenAll(page.ViewModel.PendingOthersLoad, page.ViewModel.PendingTimeMachineLoad,
                page.ViewModel.LoadDailyPickDetailsCommand.ExecutionTask ?? Task.CompletedTask,
                page.ViewModel.NextDailyPickCommand.ExecutionTask ?? Task.CompletedTask,
                page.ViewModel.PendingTimeMachineShownSave);
        }

        public async ValueTask DisposeAsync()
        {
            await Factory.StopAsync();
            using var connection = Factory.CreateConnection();
            SqliteConnection.ClearPool(connection);
            Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class CalendarSource : IAnimeDataSource
    {
        internal int ScheduleCalls { get; private set; }
        internal required Func<int, Task<List<Anime>>> ReadSchedule { get; init; }
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct) => ReadSchedule(++ScheduleCalls);
        internal Func<int, CancellationToken, Task<List<Anime>>>? ReadSeason { get; init; }
        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
            => ReadSeason?.Invoke(year, ct) ?? Task.FromResult(new List<Anime>());
        public Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct) => Task.FromResult<Anime?>(Item(animeID, "详情", 7));
        public Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct) => Task.FromResult(new List<Tag>());
        public Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct) => throw new NotSupportedException();
        public Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort,
            CancellationToken ct, string? airDateFrom = null, string? airDateTo = null) => throw new NotSupportedException();
        public Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(string keyword, int offset,
            CancellationToken ct) => throw new NotSupportedException();
    }
}
