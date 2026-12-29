using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Reflection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopArchivePageTests
{
    [Theory]
    [InlineData(760)]
    [InlineData(1120)]
    public Task EmptyArchiveIconAndTextFitBelowTheFilters(int width)
        => DesktopInteractionRenderTests.WithThemeAsync(AniMeido.App.Services.DesktopVisualStyle.Fluent10, true, async root =>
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
            var host = (Grid)page.FindName("SectionBody");
            string[] LoadedPanels() => host.Children.OfType<FrameworkElement>()
                .Where(child => child is Grid or ScrollViewer).Select(child => child.Name).ToArray();
            async Task Select(string section)
            {
                Invoke(ButtonBase(page, section + "SectionButton"));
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
                var button = ButtonBase(page, "StatisticsSectionButton");
                Invoke(button);
                await page.PendingRead;
                Assert.Equal(Visibility.Visible, ((ScrollViewer)page.FindName("StatisticsPanel")).Visibility);
                var motion = Assert.IsType<CompositeTransform>(host.RenderTransform);
                Assert.True(motion.TranslateX > 0);
                Invoke(button);
                Assert.Same(motion, host.RenderTransform);
                await UnoVisualEvidence.WaitForAsync(() => host.RenderTransform is null);
                Invoke(ButtonBase(page, "ArchivesSectionButton"));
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
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.PendingRead;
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
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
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
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.PendingRead;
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
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                Assert.Equal("作品1", ((TextBlock)page.FindName("ArchiveTitle")).Text);
                Assert.Equal(Visibility.Visible, ((Button)page.FindName("AddManualWatchButton")).Visibility);
                await DetachAsync(root, page); await page.PendingRead;
                await archive.AddEntryAsync(1, DateTimeOffset.Now, 2, "再看一集");
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                Assert.Equal("作品1", ((TextBlock)page.FindName("ArchiveTitle")).Text);
                Assert.Single(((ListView)page.FindName("EntryList")).Items);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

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
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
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
    public Task ConfirmedArchiveSaveFinishesBeforeReturningRead()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.UpsertArchiveAsync(1, "作品1", 6, "原笔记");
            var page = fixture.Archives(new Source());
            await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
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
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                Invoke(Find<Button>(page, b => b.Content as string == "写感想"));
                var dialog = await DialogAsync(page);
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
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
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
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.PendingRead;
                Assert.Equal(episode is null ? "未设置" : "第 2 集", ((TextBlock)page.FindName("ScreenshotDetailEpisode")).Text);
                Assert.Equal(position, ((TextBlock)page.FindName("ScreenshotDetailPosition")).Text);
                Assert.Equal("800 × 450", ((TextBlock)page.FindName("ScreenshotDetailSize")).Text);
                Assert.Equal(userText.Length == 0 ? "尚未添加备注" : userText,
                    ((TextBlock)page.FindName("ScreenshotDetailContext")).Text);

                Invoke(Find<Button>(page, button => button.Content as string == "编辑信息"));
                var dialog = await DialogAsync(page);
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
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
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
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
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
                Invoke(ButtonBase(page, "StatisticsSectionButton"));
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
                await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
                Invoke(ButtonBase(page, "StatisticsSectionButton"));
                await page.PendingRead;
                Assert.Equal("1 部", ((TextBlock)page.FindName("StatisticsArchiveCountText")).Text);
                Assert.Equal("100%", ((TextBlock)page.FindName("StatisticsCoveragePercentText")).Text);
                Assert.Equal(Visibility.Visible, ((Border)page.FindName("StatisticsWatchCard")).Visibility);
                Assert.Equal("2 小时 5 分钟", ((TextBlock)page.FindName("StatisticsDurationText")).Text);
                Invoke(ButtonBase(page, "ReviewSectionButton"));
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

    private static Microsoft.UI.Xaml.Controls.Primitives.ButtonBase ButtonBase(ArchivePage page, string name)
        => (Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)page.FindName(name);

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
            await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
            Invoke((Button)page.FindName("PendingReviewBanner")); await Task.Delay(20); root.UpdateLayout();
            var keep = Find<Button>(page, b => b.Content as string == "暂不处理");
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                Invoke(keep); Invoke(keep);
                Assert.False(page.PendingOperation.IsCompleted);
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
            await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
            Invoke(Find<Button>(page, b => b.Content as string == "编辑档案"));
            var dialog = await DialogAsync(page);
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
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.PendingRead;
                typeof(ArchivePage).GetMethod("OnCleanupScreenshotsClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(page, [page, new RoutedEventArgs()]);
                var dialog = await DialogAsync(page);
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
            await AttachAsync(root, page); await page.PendingActivation; await page.PendingRead;
            typeof(ArchivePage).GetMethod("OnScreenshotSettingsClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page, [page, new RoutedEventArgs()]);
            var dialog = await DialogAsync(page);
            var fields = Assert.IsType<StackPanel>(dialog.Content);
            fields.Children.OfType<ToggleSwitch>().First().IsOn = false;
            var path = Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, "screenshots");
            fields.Children.OfType<TextBox>().Single().Text = path;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton")); await Task.Delay(20);
                Assert.False(page.PendingOperation.IsCompleted);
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

    private static void Invoke(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button)
        => typeof(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);

    private static AnimeScreenshot Shot(Fixture fixture, int id) => new($"shot{id}", Path.Combine(Path.GetDirectoryName(fixture.DatabasePath)!, $"missing{id}.png"),
        "synthetic", DateTimeOffset.Now.AddMinutes(-id), "合成窗口", "test", 800, 450, null, null, null, null, "合成备注", false);

    private static async Task<ContentDialog> DialogAsync(ArchivePage page)
    {
        var field = typeof(ArchivePage).GetField("_dialog", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (field.GetValue(page) is null && DateTime.UtcNow < deadline) await Task.Delay(10);
        var dialog = Assert.IsType<ContentDialog>(field.GetValue(page)); await Task.Delay(20); return dialog;
    }
}
