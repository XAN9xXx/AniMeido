using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls.Primitives;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopArchivePageTests
{
    [Theory]
    [InlineData(760)]
    [InlineData(1120)]
    public Task EmptyArchiveIconAndTextFitBelowTheFilters(int width)
        => DesktopTestTheme.RunAsync(AniMeido.App.Services.DesktopVisualStyle.Fluent10, true, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Archives(new Source());
            page.Width = width;
            page.Height = 660;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var empty = (StackPanel)page.FindName("ArchiveListEmptyState");
                var slot = (Grid)VisualTreeHelper.GetParent(empty);
                var icon = Assert.Single(empty.Children.OfType<FontIcon>());
                var filter = Find<Expander>(page, e => e.Header as string == "筛选档案");
                foreach (var expanded in new[] { false, true })
                {
                    filter.IsExpanded = expanded;
                    root.UpdateLayout();
                    Assert.Equal(Visibility.Visible, empty.Visibility);
                    var first = icon.TransformToVisual(slot).TransformPoint(default).Y;
                    var last = empty.Children.OfType<TextBlock>().Last();
                    var bottom = last.TransformToVisual(slot).TransformPoint(default).Y + last.ActualHeight;
                    Assert.True(first >= -1 && bottom <= slot.ActualHeight + 1,
                        $"图标顶部 {first:F1}，说明底部 {bottom:F1}，可见高度 {slot.ActualHeight:F1}");
                    Assert.Equal(TextAlignment.Center, empty.Children.OfType<TextBlock>().First().TextAlignment);
                    await UnoVisualEvidence.CaptureAsync(page, "archive-empty", $"Fluent10-{width}-{expanded}");
                }
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task OpeningArchivesBuildsOnlyTheRequestedPanelAndKeepsVisitedPanels()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Archives(new Source());
            page.Width = 1120;
            page.Height = 720;
            var mouse = new DesktopTestMouse(root);
            var host = (Grid)page.FindName("SectionBody");
            string[] LoadedPanels() => host.Children.OfType<FrameworkElement>()
                .Where(child => child is Grid or ScrollViewer).Select(child => child.Name).ToArray();
            async Task Select(string section)
            {
                SelectSection(mouse, page, section);
                await page.PendingRead;
                root.UpdateLayout();
                await UnoVisualEvidence.WaitForAsync(() => host.IsHitTestVisible && host.RenderTransform is null);
                Assert.Equal(section + "Panel", Assert.Single(host.Children.OfType<FrameworkElement>(),
                    child => child is Grid or ScrollViewer && child.Visibility == Visibility.Visible).Name);
            }
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Equal(["ArchivesPanel"], LoadedPanels());
                page.Width = 685;
                root.UpdateLayout();
                Assert.Equal(["ArchivesPanel"], LoadedPanels());
                await Select("Review");
                var year = (NumberBox)page.FindName("ReviewYear");
                Assert.Equal(DateTime.Today.Year, year.Value);
                year.Value--;
                await page.PendingRead;
                Assert.Equal(["ArchivesPanel", "ReviewPanel"], LoadedPanels());
                await Select("Screenshots");
                Assert.Equal(188, ((Grid)page.FindName("ScreenshotsPanel")).RowDefinitions[1].Height.Value);
                Assert.Equal(["ArchivesPanel", "ReviewPanel", "ScreenshotsPanel"], LoadedPanels());
                await Select("Statistics");
                await Select("Review");
                Assert.Same(year, page.FindName("ReviewYear"));
                Assert.Equal(DateTime.Today.Year - 1, year.Value);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData("Review", 680, 720, "ReviewScreenshotStat", "ReviewWatchStat", "ReviewScreenshotsCard")]
    [InlineData("Statistics", 720, 760, "DesktopStatisticsEntryMetric", "DesktopStatisticsScreenshotMetric", "StatisticsWatchCard")]
    public Task MetricsAndDetailsWrapIndependentlyAsAvailableWidthChanges(
        string section, int metricsAt, int detailsAt, string third, string fourth, string detail)
        => WithSectionAsync(section, async page =>
        {
            await SetContentWidthAsync(page, metricsAt - 1);
            Assert.Equal((1, 0, 1), Cell(page, third));
            Assert.Equal((1, 1, 1), Cell(page, fourth));
            Assert.Equal((1, 0, 2), Cell(page, detail));

            await SetContentWidthAsync(page, metricsAt);
            Assert.Equal((0, 2, 1), Cell(page, third));
            Assert.Equal((0, 3, 1), Cell(page, fourth));
            await SetContentWidthAsync(page, detailsAt - 1);
            Assert.Equal((1, 0, 2), Cell(page, detail));
            await SetContentWidthAsync(page, detailsAt);
            Assert.Equal((0, 1, 1), Cell(page, detail));

            await SetContentWidthAsync(page, metricsAt - 1);
            Assert.Equal((1, 1, 1), Cell(page, fourth));
            Assert.Equal((1, 0, 2), Cell(page, detail));
        });

    [Fact]
    public Task ScreenshotActionsUseOneRowOnlyWhenThePreviewMovesBelowTheGallery()
        => WithSectionAsync("Screenshots", async page =>
        {
            var panel = (Grid)page.FindName("ScreenshotsPanel");
            var preview = (Border)page.FindName("DesktopScreenshotPreview");
            foreach (var (width, sidebar, height) in new[] { (679, 0, 88), (680, 260, 156), (999, 260, 156), (1000, 360, 220), (679, 0, 88) })
            {
                await SetContentWidthAsync(page, width);
                Assert.Equal(sidebar, panel.ColumnDefinitions[1].Width.Value);
                Assert.Equal(height, preview.Height);
                Assert.Equal(sidebar == 0 ? (0, 1, 1) : (1, 0, 2), Cell(page, "DesktopScreenshotMetadata"));
                Assert.Equal(sidebar == 0 ? (1, 0, 1) : (0, 1, 1), Cell(page, "DesktopScreenshotDetailPane"));
                Assert.Equal(sidebar == 0 ? (0, 2, 1) : (1, 0, 1), Cell(page, "ScreenshotExportButton"));
                Assert.Equal(sidebar == 0 ? (0, 3, 1) : (1, 1, 1), Cell(page, "ScreenshotDetailMoreButton"));
            }
        });

    private static (int Row, int Column, int Span) Cell(ArchivePage page, string name)
    {
        var item = Assert.IsAssignableFrom<FrameworkElement>(page.FindName(name));
        return (Grid.GetRow(item), Grid.GetColumn(item), Grid.GetColumnSpan(item));
    }

    private static Task SetContentWidthAsync(ArchivePage page, int width)
    {
        var padding = ((Grid)page.FindName("DesktopArchiveRoot")).Padding;
        page.Width = width + padding.Left + padding.Right;
        return WaitForLayoutAsync(page);
    }

    private static Task WithSectionAsync(string section, Func<ArchivePage, Task> check)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Archives(new Source());
            page.Width = 1120;
            page.Height = 720;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                SelectSection(new DesktopTestMouse(root), page, section);
                await page.PendingRead;
                await check(page);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task ArchiveTabMovesItsBodyOnlyOnAChangedSelection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            Application.Current.Resources["DesktopSectionMotionStyle"] = "Paper";
            var page = fixture.Archives(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var host = (FrameworkElement)VisualTreeHelper.GetParent((ScrollViewer)page.FindName("StatisticsPanel"));
                var mouse = new DesktopTestMouse(root);
                SelectSection(mouse, page, "Statistics");
                await page.PendingRead;
                Assert.Equal(Visibility.Visible, ((ScrollViewer)page.FindName("StatisticsPanel")).Visibility);
                var motion = Assert.IsType<CompositeTransform>(host.RenderTransform);
                Assert.True(motion.TranslateX > 0);
                SelectSection(mouse, page, "Statistics");
                Assert.Same(motion, host.RenderTransform);
                await UnoVisualEvidence.WaitForAsync(() => host.RenderTransform is null);
                SelectSection(mouse, page, "Archives");
                Assert.True(((CompositeTransform)host.RenderTransform).TranslateX < 0);
                await page.PendingRead;
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(1120, false)]
    [InlineData(1120, true)]
    [InlineData(760, false)]
    [InlineData(760, true)]
    public Task ArchiveTitleReturnsAfterWorkChangeOrExplicitRefreshWithoutMovingTheList(int width, bool manualRefresh)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var note = LongArchiveNote();
            for (var i = 1; i <= 32; ++i)
                await archive.UpsertArchiveAsync(i, $"长档案 {i:D2}", null, note);
            var page = fixture.Archives(new Source());
            page.Width = width;
            page.Height = 660;
            await page.OnNavigatedToAsync(20);
            try
            {
                await AttachArchiveAsync(root, page);
                var list = (ListView)page.FindName("ArchiveList");
                var field = (TextBox)page.FindName("ArchiveFilter");
                var detail = (ScrollViewer)page.FindName("ArchiveDetailPanel");
                var title = (TextBlock)page.FindName("ArchiveTitle");
                field.Text = "长档案";
                field.Select(1, 2);
                root.UpdateLayout();
                var left = Find<ScrollViewer>(list, viewer => viewer.ScrollableHeight > 220);
                Assert.Equal(width < 1000 ? 1 : 0, Grid.GetRow((Grid)page.FindName("DesktopArchiveDetailPane")));
                await UnoVisualEvidence.WaitForAsync(() => detail.ScrollableHeight > 220);
                var topAtRest = title.TransformToVisual(detail).TransformPoint(default).Y;
                detail.ChangeView(null, 180, null, true);
                left.ChangeView(null, 200, null, true);
                await UnoVisualEvidence.WaitForAsync(() => detail.VerticalOffset >= 179 && left.VerticalOffset == 200);
                await UnoVisualEvidence.CaptureAsync(page, "H-acceptance", $"archive-{width}-{manualRefresh}-middle");
                if (manualRefresh) await RefreshFromKeyboardAsync(page);
                else
                {
                    list.SelectedItem = list.Items.OfType<ArchiveListItem>().Single(item => item.Archive.AnimeId == 25);
                    await page.PendingRead;
                }
                var target = manualRefresh ? 20 : 25;
                Assert.Equal($"长档案 {target}", title.Text);
                await UnoVisualEvidence.WaitForAsync(() =>
                    detail.VerticalOffset <= .5 && Math.Abs(title.TransformToVisual(detail).TransformPoint(default).Y - topAtRest) <= 1);
                Assert.Equal(200, left.VerticalOffset);
                Assert.Equal(target, Assert.IsType<ArchiveListItem>(list.SelectedItem).Archive.AnimeId);
                Assert.Equal("长档案", field.Text);
                Assert.Equal(1, field.SelectionStart);
                Assert.Equal(2, field.SelectionLength);
                await UnoVisualEvidence.CaptureAsync(page, "H-acceptance", $"archive-{width}-{manualRefresh}-title");

                await WaitForLayoutAsync(page);
                detail.ChangeView(null, 180, null, true);
                await UnoVisualEvidence.WaitForAsync(() => detail.VerticalOffset >= 179);
                await archive.AddEntryAsync(target, DateTimeOffset.Now, 1, "后台新增的记录");
                await page.OnNavigatedToAsync(null);
                await page.PendingRead;
                Assert.Contains(((ListView)page.FindName("EntryList")).Items.OfType<ArchiveTimelineItem>(),
                    item => item.Entry?.Body == "后台新增的记录");
                Assert.InRange(detail.VerticalOffset, 179, 181);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task ArchiveF5KeepsTheListAndSelectionWhileRefreshingInTheBackground()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            const int selectedId = 27;
            for (var i = 1; i <= 32; ++i)
                await archive.UpsertArchiveAsync(i, $"合成档案 {i} 和一个比较长的中文标题", i == selectedId ? 8.5 : null, "旅途笔记");
            var page = fixture.Archives(new Source());
            page.Width = 1120; page.Height = 630;
            await page.OnNavigatedToAsync(selectedId);
            try
            {
                await AttachArchiveAsync(root, page);
                root.UpdateLayout();
                var list = (ListView)page.FindName("ArchiveList");
                var before = list.ItemsSource;
                var scroll = Find<ScrollViewer>(list, viewer => viewer.ScrollableHeight > 240);
                scroll.ChangeView(null, 240, null, true);
                await UnoVisualEvidence.WaitForAsync(() => scroll.VerticalOffset == 240);
                await RefreshFromKeyboardAsync(page);
                Assert.Same(before, list.ItemsSource);
                Assert.Equal(selectedId, Assert.IsType<ArchiveListItem>(list.SelectedItem).Archive.AnimeId);
                Assert.Equal(240, scroll.VerticalOffset);

                const string text = "离开前没看到的最新感想";
                await archive.AddEntryAsync(selectedId, DateTimeOffset.Now, 2, text);
                await RefreshFromKeyboardAsync(page);
                var timeline = (ListView)page.FindName("EntryList");
                Assert.Contains(timeline.Items.OfType<ArchiveTimelineItem>(), entry => entry.Entry?.Body == text);
                Assert.Equal(selectedId, Assert.IsType<ArchiveListItem>(list.SelectedItem).Archive.AnimeId);
                await UnoVisualEvidence.WaitForAsync(() => scroll.VerticalOffset == 240);
                await UnoVisualEvidence.CaptureAsync(page, "B-feedback", "archive-refreshed-keeps-selection");
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    private static async Task RefreshFromKeyboardAsync(ArchivePage page)
    {
        var completed = 0;
        Assert.True(page.TryRefreshFromKeyboard(_ => completed++));
        await page.PendingRead;
        Assert.Equal(1, completed);
    }

    [Fact]
    public Task AFailedArchiveReadDoesNotSendTheManualSuccessFeedback()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new ArchiveService(fixture.Factory).UpsertArchiveAsync(1, "已打开的档案", null, LongArchiveNote());
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachArchiveAsync(root, page);
                var detail = (ScrollViewer)page.FindName("ArchiveDetailPanel");
                await UnoVisualEvidence.WaitForAsync(() => detail.ScrollableHeight > 220);
                await WaitForLayoutAsync(page);
                detail.ChangeView(null, 180, null, true);
                await UnoVisualEvidence.WaitForAsync(() => detail.VerticalOffset >= 179);
                await fixture.Factory.StopAsync();
                var successes = 0;
                Assert.True(page.TryRefreshFromKeyboard(_ => successes++));
                await page.PendingRead;
                Assert.Equal(0, successes);
                var status = (InfoBar)page.FindName("StatusInfoBar");
                Assert.True(status.IsOpen);
                Assert.Equal(InfoBarSeverity.Warning, status.Severity);
                Assert.InRange(detail.VerticalOffset, 179, 181);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task ArchivesDeferReadsUntilMounted()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new ArchiveService(fixture.Factory).UpsertArchiveAsync(1, "合成档案", 8, "笔记");
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync(1);
            Assert.Empty(((ListView)page.FindName("ArchiveList")).Items);
        });

    [Fact]
    public Task ArchivesPreserveSelectionAndReloadRecordsAfterReturn()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.SaveArchiveWithTagsAsync(1, "作品1", 8, "原笔记", ["旅行"]);
            await archive.UpsertArchiveAsync(2, "作品2", null, "");
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachArchiveAsync(root, page);
                Assert.Equal("作品1", ((TextBlock)page.FindName("ArchiveTitle")).Text);
                Assert.Equal(Visibility.Visible, ((Button)page.FindName("AddManualWatchButton")).Visibility);
                await DetachAsync(root, page); await page.PendingRead;
                await archive.AddEntryAsync(1, DateTimeOffset.Now, 2, "再看一集");
                await AttachArchiveAsync(root, page);
                Assert.Equal("作品1", ((TextBlock)page.FindName("ArchiveTitle")).Text);
                Assert.Single(((ListView)page.FindName("EntryList")).Items);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    public enum ArchiveMetadata { Deactivated, Local, Missing, Available, DeactivatedDuringRead }

    [Theory]
    [InlineData(ArchiveMetadata.Deactivated)]
    [InlineData(ArchiveMetadata.Local)]
    [InlineData(ArchiveMetadata.Missing)]
    [InlineData(ArchiveMetadata.Available)]
    [InlineData(ArchiveMetadata.DeactivatedDuringRead)]
    public Task ArchiveAvailabilitySurvivesLateDetailsAndCachedRefresh(ArchiveMetadata state)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var id = state == ArchiveMetadata.Local ? -42 : 42;
            var expected = state == ArchiveMetadata.Available ? "2025" : "资料不可用";
            await new ArchiveService(fixture.Factory).UpsertArchiveAsync(id, "本机标题", null, "");
            if (state == ArchiveMetadata.Deactivated) await DeactivateAsync(fixture, id);
            var personal = new PersonalAnimeDataSource(fixture.CreateRatingSource(), fixture.Factory);
            var reply = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new Source { Detail = (_, _) => reply.Task };
            var page = fixture.Archives(source);
            var metadata = (TextBlock)page.FindName("ArchiveAnimeMetadata");
            try
            {
                await AttachArchiveAsync(root, page);
                Assert.Equal(state is ArchiveMetadata.Deactivated or ArchiveMetadata.Local ? "资料不可用" : "", metadata.Text);
                Assert.Equal(1, source.DetailCalls);
                if (state == ArchiveMetadata.DeactivatedDuringRead) await DeactivateAsync(fixture, id);
                var detail = state switch
                {
                    ArchiveMetadata.Missing => null,
                    ArchiveMetadata.Available => Item(id) with { AirDate = new DateOnly(2025, 1, 1) },
                    _ => await personal.GetAnimeDetailAsync(id, default),
                };
                reply.SetResult(detail);
                await UnoVisualEvidence.NextFrameAsync();
                Assert.Contains(expected, metadata.Text);

                await RefreshFromKeyboardAsync(page);
                await DetachAsync(root, page);
                await AttachArchiveAsync(root, page);
                Assert.Contains(expected, metadata.Text);
                Assert.Equal("本机标题", ((TextBlock)page.FindName("ArchiveTitle")).Text);
                Assert.Equal(1, source.DetailCalls);
            }
            finally
            {
                reply.TrySetResult(null);
                await DetachAsync(root, page);
                await page.PendingRead;
            }
        });

    [Fact]
    public Task DeactivationOnRefreshTakesPrecedenceOverCachedMetadata()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new ArchiveService(fixture.Factory).UpsertArchiveAsync(11, "本机标题", null, "");
            var source = new Source();
            var page = fixture.Archives(source);
            var metadata = (TextBlock)page.FindName("ArchiveAnimeMetadata");
            try
            {
                await AttachArchiveAsync(root, page);
                Assert.Contains(Item(11).AirDate!.Value.Year.ToString(), metadata.Text);
                await DeactivateAsync(fixture, 11);
                await RefreshFromKeyboardAsync(page);
                Assert.Equal("资料不可用", metadata.Text);
                Assert.Equal(1, source.DetailCalls);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    private static async Task DeactivateAsync(Fixture fixture, int id)
    {
        using var connection = await fixture.Factory.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO public_id_issues(AnimeId, Kind, TitleSnapshot, DetectedAt)
            VALUES (@id, 'deactivated', '停用资料', '2026-12-29')
            """;
        command.Parameters.AddWithValue("@id", id);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public Task OldMetadataCannotChangeTheNextArchiveSelection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.UpsertArchiveAsync(1, "作品1", null, LongArchiveNote());
            await archive.UpsertArchiveAsync(2, "作品2", null, LongArchiveNote());
            await archive.UpsertArchiveAsync(3, "作品3", null, LongArchiveNote());
            var late = new TaskCompletionSource<AniMeido.Contracts.Models.Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Archives(new Source { Detail = (id, _) => id == 1 ? late.Task : Task.FromResult<AniMeido.Contracts.Models.Anime?>(Item(id)) });
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachArchiveAsync(root, page);
                var list = (ListView)page.FindName("ArchiveList");
                var detail = (ScrollViewer)page.FindName("ArchiveDetailPanel");
                await UnoVisualEvidence.WaitForAsync(() => detail.ScrollableHeight > 220);
                detail.ChangeView(null, 120, null, true);
                await UnoVisualEvidence.WaitForAsync(() => detail.VerticalOffset >= 119);
                list.SelectedItem = list.Items.OfType<ArchiveListItem>().Single(a => a.Archive.AnimeId == 2);
                list.SelectedItem = list.Items.OfType<ArchiveListItem>().Single(a => a.Archive.AnimeId == 3);
                await page.PendingRead;
                await UnoVisualEvidence.WaitForAsync(() => detail.VerticalOffset <= .5);
                detail.ChangeView(null, 180, null, true);
                await UnoVisualEvidence.WaitForAsync(() => detail.VerticalOffset >= 179);
                late.SetResult(Item(1) with { AirDate = new DateOnly(1999, 1, 1) }); await Task.Delay(20);
                Assert.Equal("作品3", ((TextBlock)page.FindName("ArchiveTitle")).Text);
                Assert.DoesNotContain("1999", ((TextBlock)page.FindName("ArchiveAnimeMetadata")).Text);
                Assert.InRange(detail.VerticalOffset, 179, 181);
            }
            finally { late.TrySetResult(null); await DetachAsync(root, page); await page.PendingRead; }
        });

    private static string LongArchiveNote() => string.Join("\n\n", Enumerable.Range(1, 20)
        .Select(i => $"第 {i} 段。用较长的真实笔记排版，让正文有足够距离可滚动。"));

    private static Task WaitForLayoutAsync(FrameworkElement element)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(element.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            element.UpdateLayout();
            completed.SetResult();
        }));
        return completed.Task;
    }

    [Fact]
    public Task TimelineFilterSelectsEntriesWatchingAndStatusWithoutMixingTheirHeadings()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var date = new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
            await archive.SaveArchiveWithTagsAsync(1, "作品", null, "", ["旅行", "校园"]);
            await archive.AddEntryAsync(1, date, null, "整部感想");
            await archive.AddManualWatchEventAsync(new("manual", 1, "作品", date, 2, 4, 60, "", date));
            await new TrackingService(fixture.Factory).SetStatusAsync(1, AnimeTrackingStatus.Completed);
            var page = fixture.Archives(new Source());
            try
            {
                await AttachArchiveAsync(root, page);
                Assert.Equal("尚未评分", ((TextBlock)page.FindName("ArchiveRatingText")).Text);
                Assert.Equal("已看完", ((TextBlock)page.FindName("ArchiveStatusText")).Text);
                Assert.Equal("旅行 · 校园", ((TextBlock)page.FindName("ArchiveTagsText")).Text);
                var list = (ListView)page.FindName("EntryList");
                var filter = (ComboBox)page.FindName("ArchiveTimelineFilter");
                filter.SelectedIndex = 1;
                var entry = Assert.Single(list.Items.Cast<ArchiveTimelineItem>());
                Assert.Equal("观看感想", entry.Heading);
                Assert.Equal("整部感想", entry.Entry?.Body);
                filter.SelectedIndex = 2;
                Assert.Equal("第 2–4 集 · 手工补录", Assert.Single(list.Items.Cast<ArchiveTimelineItem>()).Heading);
                filter.SelectedIndex = 3;
                Assert.Equal("标记为已看完", Assert.Single(list.Items.Cast<ArchiveTimelineItem>()).Heading);
                filter.SelectedIndex = 0;
                Assert.Equal(3, list.Items.Count);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task ConfirmedArchiveSaveFinishesBeforeReturningRead()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.UpsertArchiveAsync(1, "作品1", 6, "原笔记");
            var page = fixture.Archives(new Source());
            await AttachArchiveAsync(root, page);
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                _ = page.SaveArchiveAsync(1, "作品1", 9, "新笔记", ["旅行"]);
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page); await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation; await page.PendingRead;
                var saved = await archive.GetArchiveAsync(1);
                Assert.Equal(9, saved!.PersonalRating); Assert.Equal("新笔记", saved.SummaryNote);
                Assert.Equal("旅行", Assert.Single(await archive.GetAnimeTagsAsync(1)));
                Assert.Equal("我的评分 9.0", ((TextBlock)page.FindName("ArchiveRatingText")).Text);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; await page.PendingOperation; }
        });

    [Fact]
    public Task EntryEditorKeepsInvalidInputOpenAndSavesAfterCorrection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.UpsertArchiveAsync(1, "作品1", null, "");
            var page = fixture.Archives(new Source());
            try
            {
                await AttachArchiveAsync(root, page);
                Invoke(Find<Button>(page, b => b.Content as string == "写感想"));
                var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
                Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton"));
                await page.PendingOperation; await Task.Delay(20);
                Assert.True(dialog.IsLoaded);
                var input = Assert.IsType<StackPanel>(dialog.Content).Children.OfType<TextBox>().Single();
                input.Text = "旅途从这里开始";
                Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton"));
                await page.PendingOperation; await page.PendingRead;
                Assert.Equal("旅途从这里开始", Assert.Single(await archive.GetEntriesAsync(1)).Body);
                Assert.Single(((ListView)page.FindName("EntryList")).Items);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; await page.PendingOperation; }
        });

    [Fact]
    public Task ScreenshotDeepLinkSelectsItsPageAndMissingOriginalDisablesFileActions()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var items = Enumerable.Range(0, 55).Select(i => Shot(fixture, i)).ToArray();
            await archive.ImportScreenshotsAsync(items);
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync("shot54");
            try
            {
                await AttachArchiveAsync(root, page);
                Assert.Equal("2 / 2", ((TextBlock)page.FindName("ScreenshotPageText")).Text);
                Assert.Equal("shot54", Assert.IsType<AnimeScreenshot>(((GridView)page.FindName("ScreenshotList")).SelectedItem).ScreenshotId);
                Assert.False(((Button)page.FindName("ScreenshotOpenButton")).IsEnabled);
                Assert.False(((Button)page.FindName("ScreenshotExportButton")).IsEnabled);
                Assert.Equal("原图文件已缺失", ((TextBlock)page.FindName("ScreenshotDetailFileState")).Text);
                Invoke((Button)page.FindName("ScreenshotPreviousButton"));
                Assert.Equal("1 / 2", ((TextBlock)page.FindName("ScreenshotPageText")).Text);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Theory]
    [InlineData(2, 62.75, "第 2 集 · 1:02", "00:01:02", "")]
    [InlineData(2, 3604.0, "第 2 集 · 1:00:04", "01:00:04", "")]
    [InlineData(2, null, "第 2 集", "未记录", "")]
    [InlineData(2, 62.0, "第 2 集 · 1:02 片头", "00:01:02", "第 2 集 · 1:02 片头")]
    [InlineData(null, 62.0, "第 2 集 · 1:02", "00:01:02", "第 2 集 · 1:02")]
    public Task ScreenshotDetailsAndEditorHideOnlyExactLegacyPlaybackNotes(
        int? episode, double? seconds, string note, string position, string userText)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var item = Shot(fixture, 1) with
            {
                EpisodeNumber = episode,
                PlaybackPositionSeconds = seconds,
                ContextNote = note,
            };
            await new ArchiveService(fixture.Factory).ImportScreenshotsAsync([item]);
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync(item.ScreenshotId);
            try
            {
                await AttachArchiveAsync(root, page);
                Assert.Equal(episode is null ? "未设置" : "第 2 集", ((TextBlock)page.FindName("ScreenshotDetailEpisode")).Text);
                Assert.Equal(position, ((TextBlock)page.FindName("ScreenshotDetailPosition")).Text);
                Assert.Equal("800 × 450", ((TextBlock)page.FindName("ScreenshotDetailSize")).Text);
                Assert.Equal(userText.Length == 0 ? "尚未添加备注" : userText,
                    ((TextBlock)page.FindName("ScreenshotDetailContext")).Text);

                Invoke(Find<Button>(page, button => button.Content as string == "编辑信息"));
                var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
                Assert.Equal(userText, Find<TextBox>(dialog, input => input.Header as string == "截图备注").Text);
                dialog.Hide();
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
            }
        });

    [Fact]
    public Task GalleryRefreshKeepsUnchangedThumbnailContainersAndReadsUpdatedMetadata()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.ImportScreenshotsAsync(Enumerable.Range(0, 8).Select(i => Shot(fixture, i)).ToArray());
            var page = fixture.Archives(new Source());
            await page.OnNavigatedToAsync("shot1");
            try
            {
                await AttachArchiveAsync(root, page);
                var list = (GridView)page.FindName("ScreenshotList");
                var groups = (Microsoft.UI.Xaml.Data.CollectionViewSource)page.Resources["ScreenshotGroupsSource"];
                var original = groups.Source;
                root.UpdateLayout();
                var container = list.ContainerFromItem(list.SelectedItem);
                Assert.NotNull(container);
                await RefreshFromKeyboardAsync(page);
                root.UpdateLayout();
                Assert.Same(original, groups.Source);
                Assert.Same(container, list.ContainerFromItem(list.SelectedItem));
                await archive.UpdateScreenshotMetadataAsync("shot1", null, null, 3, "更新后的截图备注");
                await RefreshFromKeyboardAsync(page);
                var selection = Assert.IsType<AnimeScreenshot>(list.SelectedItem);
                Assert.Equal("shot1", selection.ScreenshotId);
                Assert.Equal("更新后的截图备注", selection.ContextNote);
                Assert.Equal(3, selection.EpisodeNumber);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task ScreenshotFiltersResetPagingAndBatchSelectionKeepsThePreview()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.ImportScreenshotsAsync(Enumerable.Range(0, 55).Select(i => Shot(fixture, i) with { AnimeId = i == 54 ? null : 1 }).ToArray());
            var page = fixture.Archives(new Source()); await page.OnNavigatedToAsync("shot54");
            try
            {
                await AttachArchiveAsync(root, page);
                ((CheckBox)page.FindName("ScreenshotUnassignedOnly")).IsChecked = true; await Task.Delay(20);
                Assert.Equal("1 / 1", ((TextBlock)page.FindName("ScreenshotPageText")).Text);
                Assert.Equal("截图 1 张", ((TextBlock)page.FindName("ScreenshotCountText")).Text);
                Invoke((Button)page.FindName("ScreenshotBatchButton"));
                Assert.Equal(ListViewSelectionMode.Multiple, ((GridView)page.FindName("ScreenshotList")).SelectionMode);
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ScreenshotDetailsPanel")).Visibility);
                Invoke((Button)page.FindName("ScreenshotBatchButton"));
                Assert.Equal(ListViewSelectionMode.Single, ((GridView)page.FindName("ScreenshotList")).SelectionMode);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task StatisticsShowExactRatingCoverageAndTheSixMostUsedTagsRelativeToTheLeader()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.SaveArchiveWithTagsAsync(1, "甲", 8, "", ["A", "B", "G", "F", "E", "D", "C"]);
            await archive.SaveArchiveWithTagsAsync(2, "乙", null, "", ["B", "A"]);
            await archive.SaveArchiveWithTagsAsync(3, "丙", null, "", ["A"]);
            var page = fixture.Archives(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var mouse = new DesktopTestMouse(root);
                SelectSection(mouse, page, "Statistics");
                await page.PendingRead;

                Assert.Equal("33%", ((TextBlock)page.FindName("StatisticsCoveragePercentText")).Text);
                Assert.Equal(100d / 3, ((ProgressBar)page.FindName("StatisticsCoverageBar")).Value, 6);
                Assert.Equal("2 部未评分", ((TextBlock)page.FindName("StatisticsUnratedText")).Text);
                var bars = ((ItemsControl)page.FindName("StatisticsTagList")).Items.Cast<ArchiveTagBarData>().ToArray();
                Assert.Equal(["A", "B", "C", "D", "E", "F"], bars.Select(bar => bar.Name));
                Assert.Equal([3, 2, 1, 1, 1, 1], bars.Select(bar => bar.Count));
                Assert.Equal(100, bars[0].Percent);
                Assert.Equal(200d / 3, bars[1].Percent, 6);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task AnnualReviewTemplatesShowLocalDatesSingleLinePreviewsAndScreenshotFallbacks()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await using var cover = new CachedImage(false, 32, 32);
            var archive = new ArchiveService(fixture.Factory);
            var local = new DateTimeOffset(DateTime.Now.Year, 3, 1, 0, 15, 0, TimeSpan.Zero).ToLocalTime();
            var captured = local.ToOffset(TimeSpan.FromHours(-4));
            await archive.UpsertArchiveAsync(1, "回顾作品", null, "");
            await archive.AddEntryAsync(1, captured, 3, "第一行\r\n第二行");
            await archive.InsertScreenshotAsync(Shot(fixture, 1) with
            {
                FilePath = cover.Path, CapturedAt = captured, ContextNote = " ", AnimeTitle = null,
            });
            var page = fixture.Archives(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                SelectSection(new DesktopTestMouse(root), page, "Review");
                await page.PendingRead;
                var moments = (ItemsControl)page.FindName("ReviewMoments");
                var screenshots = (ItemsControl)page.FindName("ReviewScreenshots");
                await UnoVisualEvidence.WaitForAsync(() => Texts(screenshots).Contains("未关联作品"));
                Assert.Contains(local.ToString("M月d日"), Texts(moments));
                Assert.Contains("回顾作品", Texts(moments));
                Assert.Contains("第一行  第二行", Texts(moments));
                Assert.Contains(local.ToString("yyyy/MM/dd HH:mm"), Texts(screenshots));
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }

            static IEnumerable<string> Texts(ItemsControl items)
                => UnoVisualEvidence.Descendants(items).OfType<TextBlock>().Select(text => text.Text);
        });

    [Fact]
    public Task StatisticsAndReviewKeepPersonalCountsWithoutPlayer()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.SaveArchiveWithTagsAsync(1, "作品1", 8, "笔记", ["旅行"]);
            var now = DateTimeOffset.Now;
            await archive.AddEntryAsync(1, now, 1, "开篇");
            await archive.AddManualWatchEventAsync(new("manual", 1, "作品1", now, 1, 4, 125, "", now));
            var page = fixture.Archives(new Source());
            try
            {
                await AttachArchiveAsync(root, page);
                var mouse = new DesktopTestMouse(root);
                SelectSection(mouse, page, "Statistics");
                await page.PendingRead;
                Assert.Equal("1 部", ((TextBlock)page.FindName("StatisticsArchiveCountText")).Text);
                Assert.Equal("100%", ((TextBlock)page.FindName("StatisticsCoveragePercentText")).Text);
                Assert.Equal(Visibility.Visible, ((Border)page.FindName("StatisticsWatchCard")).Visibility);
                Assert.Equal("2 小时 5 分钟", ((TextBlock)page.FindName("StatisticsDurationText")).Text);
                SelectSection(mouse, page, "Review");
                await page.PendingRead;
                Assert.Equal("2 小时 5 分钟", ((TextBlock)page.FindName("ReviewWatchDuration")).Text);
                Assert.Equal("1 条", ((TextBlock)page.FindName("ReviewEntryCount")).Text);
                Assert.Single(((ItemsControl)page.FindName("ReviewMoments")).Items);
                Assert.Equal(Visibility.Visible, ((Border)page.FindName("ReviewScreenshotsCard")).Visibility);

                var year = (NumberBox)page.FindName("ReviewYear");
                year.Value = now.Year - 1;
                await page.PendingRead;
                Assert.Equal("这一年已结束", ((TextBlock)page.FindName("ReviewYearState")).Text);
                Assert.Equal("0 小时 0 分钟", ((TextBlock)page.FindName("ReviewWatchDuration")).Text);
                year.Value = now.Year + 1;
                await page.PendingRead;
                Assert.Equal("这一年尚未开始", ((TextBlock)page.FindName("ReviewYearState")).Text);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    private static void SelectSection(DesktopTestMouse mouse, ArchivePage page, string section)
    {
        page.UpdateLayout();
        mouse.Click(Assert.IsType<ToggleButton>(page.FindName(section + "SectionButton")));
    }

    [Fact]
    public Task PendingKeepSurvivesLeavingAndReturnsInTheKeptGroup()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            using (var connection = await fixture.Factory.OpenAsync())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "INSERT INTO public_id_issues(AnimeId,Kind,TitleSnapshot,DetectedAt) VALUES(1,'deleted','待确认作品','2026-01-01')";
                await command.ExecuteNonQueryAsync();
            }
            var page = fixture.Archives(new Source());
            await AttachArchiveAsync(root, page);
            Invoke((Button)page.FindName("PendingReviewBanner"));
            Button? keep = null;
            await UnoVisualEvidence.WaitForAsync(() => (keep = UnoVisualEvidence.Descendants(page)
                .OfType<Button>().SingleOrDefault(b => b.Content as string == "暂不处理")) is { IsLoaded: true });
            Assert.NotNull(keep);
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                Invoke(keep);
                var pending = page.PendingOperation;
                Assert.False(pending.IsCompleted);
                Assert.False(keep.IsEnabled);
                new DesktopTestMouse(root).Click(keep);
                Assert.Same(pending, page.PendingOperation);
                await DetachAsync(root, page); await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation; await page.PendingRead;
                Assert.Empty(((ItemsControl)page.FindName("PendingReviewList")).Items);
                Assert.Single(((ItemsControl)page.FindName("KeptReviewList")).Items);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; await page.PendingOperation; }
        });

    [Fact]
    public Task LeavingAnArchiveEditorDiscardsUnconfirmedChanges()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.UpsertArchiveAsync(1, "作品1", 6, "原笔记");
            var page = fixture.Archives(new Source());
            await AttachArchiveAsync(root, page);
            Invoke(Find<Button>(page, b => b.Content as string == "编辑档案"));
            var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
            Assert.IsType<StackPanel>(dialog.Content).Children.OfType<NumberBox>().Single().Value = 9;
            await DetachAsync(root, page); await Task.Delay(20);
            Assert.Equal(6, (await archive.GetArchiveAsync(1))!.PersonalRating);
            Assert.True(page.PendingOperation.IsCompleted);
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task ScreenshotCleanupShowsCountsAndNeverDeletesNewlyMissingRecords()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var offline = Shot(fixture, 3) with { FilePath = Path.Combine(fixture.BackupDirectory, "offline", "3.png") };
            await archive.ImportScreenshotsAsync([Shot(fixture, 1), Shot(fixture, 2), offline]);
            var page = fixture.Archives(new Source());
            try
            {
                await page.OnNavigatedToAsync("shot1");
                await AttachArchiveAsync(root, page);
                InvokeScreenshotMenu(page, "清理缺失记录");
                var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
                var prompt = Assert.IsType<TextBlock>(dialog.Content).Text;
                Assert.Contains("2 张", prompt);
                Assert.Contains("1 张", prompt);
                Assert.Equal(3, (await archive.GetScreenshotsAsync()).Count);
                await archive.ImportScreenshotsAsync([Shot(fixture, 4)]);
                Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton"));
                await page.PendingRead;
                await page.PendingOperation;
                Assert.Equal(["shot3", "shot4"], (await archive.GetScreenshotsAsync()).Select(s => s.ScreenshotId));
            }
            finally { await DetachAsync(root, page); await page.PendingRead; await page.PendingOperation; }
        });

    [Fact]
    public Task ScreenshotSettingsFinishAnAcceptedSaveAfterLeaving()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Archives(new Source());
            await AttachArchiveAsync(root, page);
            InvokeScreenshotMenu(page, "截图设置");
            var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
            var fields = Assert.IsType<StackPanel>(dialog.Content);
            fields.Children.OfType<ToggleSwitch>().First().IsOn = false;
            var path = Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "screenshots");
            fields.Children.OfType<TextBox>().Single().Text = path;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton"));
                await UnoVisualEvidence.WaitForAsync(() => !page.PendingOperation.IsCompleted);
                await DetachAsync(root, page); await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation; await page.PendingRead; await page.PendingOperation;
                var settings = await new ArchiveService(fixture.Factory).GetScreenshotSettingsAsync();
                Assert.False(settings.Enabled); Assert.Equal(path, settings.RootDirectory);
                Assert.False(fixture.ScreenshotShortcut!.IsEnabled);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    private static AnimeScreenshot Shot(Fixture fixture, int id) => new($"shot{id}", Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, $"missing{id}.png"),
        "synthetic", DateTimeOffset.Now.AddMinutes(-id), "合成窗口", "test", 800, 450, null, null, null, null, "合成备注", false);
}
