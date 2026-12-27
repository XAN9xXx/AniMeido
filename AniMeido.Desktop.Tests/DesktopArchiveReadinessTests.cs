using AniMeido.App.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.System;
using Xunit;
using CachedImage = AniMeido.Desktop.Tests.DesktopManagedImageLifetimeTests.CachedImage;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopArchiveReadinessTests
{
    [Theory]
    [InlineData("Fluent10", false, false, false)]
    [InlineData("Fluent10", true, false, false)]
    [InlineData("Fluent11", true, false, false)]
    [InlineData("Paper", true, true, false)]
    [InlineData("Paper", false, false, false)]
    [InlineData("Paper", true, false, true)]
    [InlineData("Fluent11", true, false, true)]
    public Task ColdArchiveWaitsForTheListBeforePublishingSelectionOrAnEmptyState(
        string style, bool enabled, bool empty, bool covered)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var archive = new ArchiveService(fixture.Factory);
            if (!empty)
            {
                await archive.SaveArchiveWithTagsAsync(1, "作品一", 8, "笔记", []);
                await archive.SaveArchiveWithTagsAsync(2, "作品二", 9, "笔记", []);
            }
            var target = (await archive.GetArchiveListAsync()).LastOrDefault();
            var page = fixture.Archives(new Source());
            if (covered) page.Opacity = 0;
            await page.OnNavigatedToAsync(target?.Archive.AnimeId);
            var emptyHint = (FrameworkElement)page.FindName("ArchiveSelectionEmptyState");
            var listHint = (FrameworkElement)page.FindName("ArchiveListEmptyState");
            var title = (TextBlock)page.FindName("ArchiveTitle");
            var titles = new List<string>();
            title.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => titles.Add(title.Text));
            try
            {
                var loader = (Grid)page.FindName("LoadingOverlay");
                (bool Shown, bool BlocksClicks)? atLayout = null;
                page.LoadSurface.Ready += (_, _) =>
                    atLayout = (loader.Visibility == Visibility.Visible, loader.IsHitTestVisible);
                var prematureEmpty = false;
                void Observe(object? sender, object args)
                    => prematureEmpty |= emptyHint.Visibility == Visibility.Visible || listHint.Visibility == Visibility.Visible;
                using (await LockDatabaseAsync(fixture))
                {
                    CompositionTarget.Rendering += Observe;
                    try
                    {
                        await AttachAsync(root, page);
                        // Fluent 把加载提示放在低优先级队列，缓存命中时可以撤销。
                        // 首帧可能先于该队列；等待期间每帧都不能露出任一空态。
                        await DesktopPageLoadSurfaceTests.AfterQueuedShowsAsync(page).WaitAsync(TimeSpan.FromSeconds(5));
                        await NextFrameAsync();
                        root.UpdateLayout();
                        Assert.False(page.PendingActivation.IsCompleted);
                        Assert.False(prematureEmpty);
                        Assert.Equal(Visibility.Collapsed, emptyHint.Visibility);
                        Assert.Equal(Visibility.Collapsed, listHint.Visibility);
                        Assert.Equal(Visibility.Visible, loader.Visibility);
                        Assert.True(loader.ActualHeight > 0);
                        await WaitForAsync(() => loader.Opacity > .99);
                        if (!covered)
                        {
                            var tab = (ToggleButton)page.FindName("ArchivesSectionButton");
                            Assert.True(tab.Focus(FocusState.Keyboard));
                            AssertKeepsFocusOnTab(root, page, "Archives", (TextBox)page.FindName("ArchiveFilter"));
                        }
                    }
                    finally { CompositionTarget.Rendering -= Observe; }
                }
                var fading = false;
                void ObserveReveal(object? sender, object args)
                    => fading |= atLayout is not null && loader is { Visibility: Visibility.Visible, Opacity: > .01 and < .99 };
                CompositionTarget.Rendering += ObserveReveal;
                try
                {
                    await page.PendingActivation;
                    await page.PendingRead;
                    await WaitForAsync(() => atLayout is not null && loader.Visibility == Visibility.Collapsed);
                }
                finally { CompositionTarget.Rendering -= ObserveReveal; }
                // 旧页还盖着档案馆时只做整页交接，不能让加载提示跟着新页闪一下。
                var reveal = enabled && !covered;
                Assert.Equal((reveal, reveal), atLayout);
                Assert.Equal(reveal, fading);
                Assert.False(loader.IsHitTestVisible);
                if (!covered)
                {
                    var filter = (TextBox)page.FindName("ArchiveFilter");
                    Assert.True(filter.Focus(FocusState.Keyboard));
                    Assert.Same(filter, FocusManager.GetFocusedElement(root.XamlRoot!));
                }
                var expected = empty ? Visibility.Visible : Visibility.Collapsed;
                Assert.Equal(expected, emptyHint.Visibility);
                Assert.Equal(expected, listHint.Visibility);
                if (empty) Assert.Empty(titles);
                else Assert.Equal([target!.Title], titles);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task ArchiveTimelineDoesNotJumpWhenExistingScreenshotsArrive()
        => WithPageAsync(async (root, _, page) =>
        {
            var list = (ListView)page.FindName("ArchiveList");
            var timeline = (TextBlock)page.FindName("ArchiveTimelineTitle");
            var strip = (ItemsControl)page.FindName("ArchiveScreenshotStrip");
            var selected = Assert.IsType<ArchiveListItem>(list.SelectedItem);
            Assert.Equal(2, selected.ScreenshotCount);
            list.SelectedItem = null;
            list.SelectedItem = selected;
            root.UpdateLayout();
            double y = timeline.TransformToVisual(page).TransformPoint(default).Y;
            await page.PendingRead;
            root.UpdateLayout();
            Assert.Equal(2, strip.Items.Count);
            double after = timeline.TransformToVisual(page).TransformPoint(default).Y;
            Assert.True(Math.Abs(y - after) < 1, $"截图到达前后，档案时间线 Y={y} → {after}");
        }, "Fluent10", false, 2, localScreenshots: true);

    [Theory]
    [InlineData("Paper", true, false)]
    [InlineData("Fluent10", true, false)]
    [InlineData("Fluent11", false, false)]
    [InlineData("Paper", true, true)]
    public Task ColdGalleryShowsTheVisibleThumbnailsAndPreviewTogether(string style, bool enabled, bool missingPreview)
        => WithPageAsync(async (root, fixture, page) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            var previous = (Grid)page.FindName("ArchivesPanel");
            var gallery = (Grid)page.FindName("ScreenshotsPanel");
            var grid = (GridView)page.FindName("ScreenshotList");
            var preview = (Border)page.FindName("DesktopScreenshotPreview");
            var strip = (ItemsControl)page.FindName("ArchiveScreenshotStrip");
            await WaitForAsync(() => Descendants(strip).OfType<Image>().Count(i => i.Source is BitmapImage { PixelWidth: > 0 }) == 2);
            if (missingPreview)
            {
                // 首项缺失时不能只靠右侧预览判断已经可以显示整页。
                await new ArchiveService(fixture.Factory).ImportScreenshotsAsync([
                    new AnimeScreenshot("missing", Path.Combine(fixture.BackupDirectory, "missing.png"), "synthetic",
                        DateTimeOffset.Now.AddDays(1), "合成窗口", "demo", 288, 162, null, null, null, null, "", false),
                ]);
            }
            Task<int[]> CaptureAsync() => Task.WhenAll(CachedImage.BluePixelsAsync(grid), CachedImage.BluePixelsAsync(preview));
            Task<int[]>? first = null;
            var changed = previous.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
            {
                // 只采样交接的那一帧。等到下一轮调度后再采样可能已经解码完了。
                if (previous.Visibility == Visibility.Collapsed) first ??= CaptureAsync();
            });
            try
            {
                new DesktopTestMouse(root).Click((ToggleButton)page.FindName("ScreenshotsSectionButton"));
                await page.PendingRead;
                await WaitForAsync(() => first != null && body.IsHitTestVisible);
                Assert.Equal(Visibility.Visible, gallery.Visibility);
                Assert.Equal(1, gallery.Opacity);
                Assert.Equal("1 / 3", ((TextBlock)page.FindName("ScreenshotPageText")).Text);
                Assert.Equal(enabled, body.RenderTransform is CompositeTransform);
                var pixels = await first!;
                await WaitForAsync(() => body.RenderTransform == null
                    && (missingPreview || ((Image)page.FindName("ScreenshotDetailImage")).Source is BitmapImage { PixelWidth: > 0 })
                    && Descendants(grid).OfType<Image>().Count(i => i.Source is BitmapImage { PixelWidth: > 0 }) >= 12);
                var steady = await CaptureAsync();
                var previewReady = missingPreview ? pixels[1] == 0 && steady[1] == 0 : steady[1] > 35_000 && pixels[1] > steady[1] * .9;
                Assert.True(steady[0] > 80_000 && pixels[0] > steady[0] * .9 && previewReady,
                    $"截图首帧面积：缩略图 {pixels[0]} → {steady[0]}，预览 {pixels[1]} → {steady[1]}");
            }
            finally { previous.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, changed); }
        }, style, enabled, 124, localScreenshots: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task GalleryWaitsForAVisibleThumbnailButNotForOffscreenPixels(bool placeholder)
        => WithPageAsync(async (root, _, page) =>
        {
            var strip = (ItemsControl)page.FindName("ArchiveScreenshotStrip");
            var body = (Grid)page.FindName("SectionBody");
            await WaitForAsync(() => Descendants(strip).OfType<Image>().Count(i => i.Source is BitmapImage { PixelWidth: > 0 }) == 2);
            var originals = Descendants(strip).OfType<Image>().ToArray();
            var ready = originals[0].Source;
            var pending = new BitmapImage();
            if (placeholder)
            {
                originals[1].Source = pending;
                pending.UriSource = ImageCacheHelper.PlaceholderUri;
                await WaitForAsync(() => pending.PixelWidth > 0);
            }
            Choose(root, page, "Screenshots");
            await page.PendingRead;
            var grid = (GridView)page.FindName("ScreenshotList");
            var preview = (Image)page.FindName("ScreenshotDetailImage");
            // 预览和其他图片都已就绪，只剩一张在解码。移出视口后不再等它。
            var thumbnail = Find<Image>(grid.ContainerFromIndex(1), _ => true);
            preview.Source = ready;
            foreach (var image in Descendants(grid).OfType<Image>()) image.Source = ready;
            thumbnail.Source = pending;
            await NextFrameAsync();
            Assert.False(body.IsHitTestVisible, $"截图仍是占位：{placeholder}，缩略图：{(thumbnail.Source as BitmapImage)?.UriSource}。");
            thumbnail.RenderTransform = new TranslateTransform { Y = grid.ActualHeight };
            await NextFrameAsync();
            Assert.True(body.IsHitTestVisible, $"视口高度 {grid.ActualHeight}，仍在等待位置 {thumbnail.TransformToVisual(grid).TransformPoint(default).Y} 的截图。");
            Assert.Equal(Visibility.Collapsed, ((Grid)page.FindName("ArchivesPanel")).Visibility);
        }, localScreenshots: true);

    [Theory]
    [InlineData("back")]
    [InlineData("leave")]
    [InlineData("timeout")]
    public Task WaitingForTheLocalPreviewBlocksBothPanelsAndCannotOutliveTheSwitch(string action)
        => WithPageAsync(async (root, _, page) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            var previous = (Grid)page.FindName("ArchivesPanel");
            var gallery = (Grid)page.FindName("ScreenshotsPanel");
            var preview = (Image)page.FindName("ScreenshotDetailImage");
            var incoming = (TextBox)page.FindName("ScreenshotFilter");
            var input = (TextBox)page.FindName("ArchiveFilter");
            // 模拟只有右侧大图始终未解码完成，不依赖本机磁盘速度。
            var stalled = new BitmapImage();
            var changed = preview.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
            {
                if (preview.Source is BitmapImage image && image != stalled) preview.Source = stalled;
            });
            try
            {
                Choose(root, page, "Screenshots");
                await page.PendingRead;
                Assert.Equal(Visibility.Visible, previous.Visibility);
                Assert.Equal(Visibility.Visible, gallery.Visibility);
                Assert.Equal(0, gallery.Opacity);
                Assert.False(body.IsHitTestVisible);
                AssertKeepsFocusOnTab(root, page, "Screenshots", input);
                AssertKeepsFocusOnTab(root, page, "Screenshots", incoming);
                var mouse = new DesktopTestMouse(root);
                mouse.Click(input);
                mouse.Click(incoming);
                Assert.Equal(FocusState.Unfocused, input.FocusState);
                Assert.Equal(FocusState.Unfocused, incoming.FocusState);
                if (action == "back") Choose(root, page, "Archives");
                else if (action == "leave") await DetachAsync(root, page);
                else await WaitForAsync(() => body.IsHitTestVisible);
                Assert.True(body.IsHitTestVisible);
                Assert.Equal(1, gallery.Opacity);
                if (action != "timeout") await Task.Delay(230);
                Assert.Equal(action == "timeout" ? Visibility.Visible : Visibility.Collapsed, gallery.Visibility);
                if (action != "timeout") Assert.Null(body.RenderTransform);
            }
            finally { preview.UnregisterPropertyChangedCallback(Image.SourceProperty, changed); }
        }, localScreenshots: true);

    [Theory]
    [InlineData("Paper", "Screenshots", true)]
    [InlineData("Fluent10", "Screenshots", true)]
    [InlineData("Fluent11", "Screenshots", true)]
    [InlineData("Paper", "Screenshots", false)]
    [InlineData("Paper", "Statistics", true)]
    [InlineData("Paper", "Review", true)]
    public Task AFirstVisitSelectsTheTabImmediatelyButRevealsOnlyPopulatedContent(string style, string tab, bool enabled)
        => WithPageAsync(async (root, fixture, page) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            var incoming = (FrameworkElement)page.FindName(tab + "Panel");
            var previous = (Grid)page.FindName("ArchivesPanel");
            var input = (TextBox)page.FindName("ArchiveFilter");
            using (await LockDatabaseAsync(fixture))
            {
                Choose(root, page, tab);
                await NextFrameAsync();
                Assert.False(page.PendingRead.IsCompleted);
                Assert.Equal(Visibility.Visible, previous.Visibility);
                Assert.Equal(Visibility.Collapsed, incoming.Visibility);
                Assert.False(body.IsHitTestVisible);
                AssertKeepsFocusOnTab(root, page, tab, input);
                Assert.Null(body.RenderTransform);
                Choose(root, page, tab);
                Assert.Null(body.RenderTransform);
            }
            await page.PendingRead;
            root.UpdateLayout();
            Assert.Equal(Visibility.Visible, incoming.Visibility);
            Assert.Equal(Visibility.Collapsed, previous.Visibility);
            Assert.True(body.IsHitTestVisible);
            if (enabled)
            {
                var motion = Assert.IsType<CompositeTransform>(body.RenderTransform);
                if (style == "Paper") Assert.True(motion.TranslateX > 0);
                Choose(root, page, tab);
                Assert.Same(motion, body.RenderTransform);
            }
            else Assert.Null(body.RenderTransform);
            if (tab == "Screenshots")
            {
                Assert.Equal("1 / 2", ((TextBlock)page.FindName("ScreenshotPageText")).Text);
                Assert.Equal("截图 55 张", ((TextBlock)page.FindName("ScreenshotCountText")).Text);
                var list = (GridView)page.FindName("ScreenshotList");
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ScreenshotDetailsPanel")).Visibility);
                await NextFrameAsync();
                Assert.IsType<GridViewItem>(list.ContainerFromIndex(0));
            }
            else if (tab == "Review") Assert.Equal("1 条", ((TextBlock)page.FindName("ReviewEntryCount")).Text);
            else Assert.Equal("1 部", ((TextBlock)page.FindName("StatisticsArchiveCountText")).Text);
            await WaitForAsync(() => body.RenderTransform is null);
            Choose(root, page, tab);
            Assert.Null(body.RenderTransform);
            Assert.Equal(1, body.Opacity);
        }, style, enabled);

    [Theory]
    [InlineData("Paper", "Screenshots")]
    [InlineData("Fluent10", "Screenshots")]
    [InlineData("Fluent11", "Screenshots")]
    [InlineData("Fluent10", "Statistics")]
    [InlineData("Fluent11", "Statistics")]
    [InlineData("Paper", "Statistics")]
    [InlineData("Fluent10", "Review")]
    [InlineData("Fluent11", "Review")]
    [InlineData("Paper", "Review")]
    public Task AColdSwitchKeepsRenderedContentUntilTheIncomingPanelHasItsFirstLayout(string style, string tab)
        => WithPageAsync(async (root, fixture, page) =>
        {
            var previous = (Grid)page.FindName("ArchivesPanel");
            var incoming = (FrameworkElement)page.FindName(tab + "Panel");
            var list = (GridView)page.FindName("ScreenshotList");
            var body = (Grid)page.FindName("SectionBody");
            var before = await CountBodyEdgesAsync(page, body);
            Assert.True(before > 100);
            bool arranged = false;
            string? handoff = null;
            var token = previous.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
            {
                if (previous.Visibility != Visibility.Collapsed || handoff != null) return;
                var ready = tab != "Screenshots" || list.ContainerFromIndex(0) is GridViewItem { ActualHeight: > 0 };
                arranged = incoming.Visibility == Visibility.Visible && incoming.Opacity > 0
                    && incoming.ActualWidth > 0 && incoming.ActualHeight > 0 && ready;
                handoff = $"{incoming.Visibility}, {incoming.ActualWidth} × {incoming.ActualHeight}, 首项已布局：{ready}";
            });
            try
            {
                using (await LockDatabaseAsync(fixture))
                {
                    Choose(root, page, tab);
                    await NextFrameAsync();
                    var waiting = await CountBodyEdgesAsync(page, body);
                    Assert.True(waiting > before * .9, $"旧正文轮廓：切换前 {before}，等待读取时 {waiting}");
                }
                var read = page.PendingRead;
                async Task<int> AtCommitAsync()
                {
                    await read;
                    return await CountBodyEdgesAsync(page, body);
                }
                var atCommit = AtCommitAsync();
                var samples = new List<int>();
                while (!read.IsCompleted && samples.Count < 12)
                {
                    await NextFrameAsync();
                    samples.Add(await CountBodyEdgesAsync(page, body));
                }
                samples.Add(await atCommit);
                Assert.True(arranged && samples.All(n => n > 100), $"旧正文收起时：{handoff}；正文轮廓 {before} → {string.Join(", ", samples)}");
                Assert.True(body.IsHitTestVisible);

                await WaitForAsync(() => body.RenderTransform is null);
                Choose(root, page, "Archives");
                Assert.Equal(Visibility.Visible, previous.Visibility);
                Assert.True(await CountBodyEdgesAsync(page, body) > 100);
                Choose(root, page, tab);
                Assert.Equal(Visibility.Visible, incoming.Visibility);
                Assert.True(await CountBodyEdgesAsync(page, body) > 100);
            }
            finally { previous.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token); }
        }, style, screenshotCount: 124);

    private static async Task<int> CountBodyEdgesAsync(ArchivePage page, Grid body)
    {
        // 不强制布局。统计正文内相邻像素的明显色差，避免把只有页头、标签的纯底色当成就绪。
        var image = new RenderTargetBitmap();
        await image.RenderAsync(page);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        int top = (int)(body.TransformToVisual(page).TransformPoint(default).Y * image.PixelHeight / page.ActualHeight) + 4;
        int edges = 0;
        for (int i = top * image.PixelWidth * 4; i < pixels.Length; i += 4)
        {
            if (Math.Abs(pixels[i] - pixels[i - 4]) > 32 || Math.Abs(pixels[i + 3] - pixels[i - 1]) > 32) edges++;
        }
        return edges;
    }

    [Fact]
    public Task WaitingPreservesTheActualRowAndButtonSurfacesButBlocksInteraction()
        => WithPageAsync(async (root, fixture, page) =>
        {
            var row = Find<Border>((ListView)page.FindName("ArchiveList"), b => b.Name == "DesktopListSurface");
            var entry = Find<Border>((ListView)page.FindName("EntryList"), b => b.Name == "DesktopListSurface");
            var edit = Find<Button>(page, b => b.Content as string == "编辑档案");
            var action = Find<ContentPresenter>(edit, p => p.Name == "Surface");
            var input = (TextBox)page.FindName("ArchiveFilter");
            var original = (row.Opacity, entry.Opacity, action.Opacity);
            Assert.Equal((1d, 1d, 1d), original);
            int edits = 0, focusEntries = 0;
            edit.Click += (_, _) => edits++;
            input.GotFocus += (_, _) => focusEntries++;
            using (await LockDatabaseAsync(fixture))
            {
                Choose(root, page, "Screenshots");
                await NextFrameAsync();
                Assert.Equal(original, (row.Opacity, entry.Opacity, action.Opacity));
                AssertKeepsFocusOnTab(root, page, "Screenshots", edit);
                var mouse = new DesktopTestMouse(root);
                mouse.Key(VirtualKey.Enter);
                mouse.Key(VirtualKey.Tab);
                mouse.Click(edit);
                mouse.Click(input);
                await NextFrameAsync();
                Assert.Equal(0, edits);
                Assert.Equal(0, focusEntries);
                Assert.Equal(FocusState.Unfocused, input.FocusState);
                Assert.NotSame(input, FocusManager.GetFocusedElement(root.XamlRoot!));
                Choose(root, page, "Archives");
                mouse.Click(input);
                await WaitForAsync(() => focusEntries > 0);
                Assert.Same(input, FocusManager.GetFocusedElement(root.XamlRoot!));
                Assert.NotEqual(FocusState.Unfocused, input.FocusState);
            }
        });

    [Fact]
    public Task ReturningToTheVisiblePanelCancelsAWaitAndNewerSelectionsWin()
        => WithPageAsync(async (root, fixture, page) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            var archive = (Grid)page.FindName("ArchivesPanel");
            var input = (TextBox)page.FindName("ArchiveFilter");
            using (await LockDatabaseAsync(fixture))
            {
                Choose(root, page, "Screenshots");
                Choose(root, page, "Archives");
                Assert.Equal(Visibility.Visible, archive.Visibility);
                Assert.True(body.IsHitTestVisible);
                Assert.True(input.Focus(FocusState.Keyboard));
                Assert.Same(input, FocusManager.GetFocusedElement(root.XamlRoot!));
                Assert.Equal(FocusState.Keyboard, input.FocusState);
                Assert.Null(body.RenderTransform);
                Choose(root, page, "Review");
                Choose(root, page, "Statistics");
                await NextFrameAsync();
                Assert.Equal(Visibility.Visible, archive.Visibility);
                Assert.False(body.IsHitTestVisible);
            }
            await page.PendingRead;
            Assert.True(body.IsHitTestVisible);
            Assert.True(Assert.IsType<CompositeTransform>(body.RenderTransform).TranslateX > 0);
            Assert.Equal(Visibility.Visible, ((ScrollViewer)page.FindName("StatisticsPanel")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((ScrollViewer)page.FindName("ReviewPanel")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Grid)page.FindName("ScreenshotsPanel")).Visibility);
        });

    [Fact]
    public Task ReviewOpensTheFilteredGalleryOnlyWhenItsFirstPageIsReady()
        => WithPageAsync(async (root, fixture, page) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            Choose(root, page, "Review");
            await page.PendingRead;
            await WaitForAsync(() => body.RenderTransform is null);
            var review = (ScrollViewer)page.FindName("ReviewPanel");
            using (await LockDatabaseAsync(fixture))
            {
                var more = Find<Button>(review, b => b.Content as string == "查看更多截图");
                var keyboard = new DesktopTestMouse(root);
                var clicks = 0;
                more.Click += (_, _) => clicks++;
                Assert.True(more.Focus(FocusState.Keyboard));
                Assert.Same(more, FocusManager.GetFocusedElement(root.XamlRoot!));
                keyboard.Key(VirtualKey.Enter);
                await NextFrameAsync();
                var tab = (ToggleButton)page.FindName("ScreenshotsSectionButton");
                Assert.True(tab.IsChecked);
                Assert.Same(tab, FocusManager.GetFocusedElement(root.XamlRoot!));
                AssertKeepsFocusOnTab(root, page, "Screenshots", more);
                keyboard.Key(VirtualKey.Enter);
                Assert.Equal(1, clicks);
                Assert.Equal(Visibility.Visible, review.Visibility);
                Assert.False(body.IsHitTestVisible);
                Assert.Null(body.RenderTransform);
            }
            await page.PendingRead;
            Assert.Equal("1 / 2", ((TextBlock)page.FindName("ScreenshotPageText")).Text);
            Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ScreenshotsPanel")).Visibility);
            Assert.True(body.IsHitTestVisible);
            Assert.True(Assert.IsType<CompositeTransform>(body.RenderTransform).TranslateX > 0);
            await WaitForAsync(() => body.RenderTransform is null);
            Choose(root, page, "Review");
            Assert.Equal(Visibility.Visible, review.Visibility);
            Assert.True(Assert.IsType<CompositeTransform>(body.RenderTransform).TranslateX < 0);
        });

    [Fact]
    public Task RefreshDuringTheFirstVisitRevealsOnceAndLaterRefreshDoesNotReplay()
        => WithPageAsync(async (root, fixture, page) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            int successes = 0;
            using (await LockDatabaseAsync(fixture))
            {
                Choose(root, page, "Screenshots");
                Assert.True(page.TryRefreshFromKeyboard(_ => successes++));
                Assert.False(body.IsHitTestVisible);
                Assert.Null(body.RenderTransform);
            }
            await page.PendingRead;
            Assert.Equal(1, successes);
            Assert.True(body.IsHitTestVisible);
            Assert.True(Assert.IsType<CompositeTransform>(body.RenderTransform).TranslateX > 0);
            await WaitForAsync(() => body.RenderTransform is null);
            Assert.True(page.TryRefreshFromKeyboard(_ => successes++));
            await page.PendingRead;
            Assert.Equal(2, successes);
            Assert.Null(body.RenderTransform);
        });

    [Fact]
    public Task UnloadingDuringTheFirstVisitRestoresInputAndDoesNotPlayALateEntrance()
        => WithPageAsync(async (root, fixture, page) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            using (await LockDatabaseAsync(fixture))
            {
                Choose(root, page, "Screenshots");
                Assert.False(body.IsHitTestVisible);
                await DetachAsync(root, page);
                Assert.True(body.IsHitTestVisible);
            }
            await page.PendingRead;
            await AttachAsync(root, page);
            await page.PendingActivation;
            await page.PendingRead;
            Assert.True(body.IsHitTestVisible);
            Assert.Null(body.RenderTransform);
            Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ScreenshotsPanel")).Visibility);
            Assert.Equal("1 / 2", ((TextBlock)page.FindName("ScreenshotPageText")).Text);
        });

    [Fact]
    public Task EmptyScreenshotsAreShownOnlyAfterTheQueryCompletes()
        => WithPageAsync(async (root, fixture, page) =>
        {
            var gallery = (Grid)page.FindName("ScreenshotsPanel");
            using (await LockDatabaseAsync(fixture))
            {
                Choose(root, page, "Screenshots");
                await NextFrameAsync();
                Assert.Equal(Visibility.Collapsed, gallery.Visibility);
            }
            await page.PendingRead;
            Assert.Equal(Visibility.Visible, gallery.Visibility);
            Assert.Equal("截图 0 张", ((TextBlock)page.FindName("ScreenshotCountText")).Text);
            Assert.Equal(Visibility.Visible, ((StackPanel)page.FindName("ScreenshotEmptyState")).Visibility);
            Assert.True(((Grid)page.FindName("SectionBody")).IsHitTestVisible);
        }, screenshotCount: 0);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AFailedFirstReadAllowsRefreshOrReturningToTheCachedPanel(bool retry)
        => WithPageAsync(async (root, fixture, page) =>
        {
            var body = (Grid)page.FindName("SectionBody");
            using (var connection = fixture.Factory.CreateConnection()) SqliteConnection.ClearPool(connection);
            using (File.Open(fixture.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Choose(root, page, "Screenshots");
                await page.PendingRead;
            }
            Assert.True(((InfoBar)page.FindName("StatusInfoBar")).IsOpen);
            Assert.True(body.IsHitTestVisible);
            Assert.Null(body.RenderTransform);
            var gallery = (Grid)page.FindName("ScreenshotsPanel");
            Assert.Equal(Visibility.Collapsed, gallery.Visibility);
            if (retry)
            {
                int successes = 0;
                Assert.True(page.TryRefreshFromKeyboard(_ => successes++));
                await page.PendingRead;
                Assert.Equal(1, successes);
                Assert.Equal(Visibility.Visible, gallery.Visibility);
                Assert.Equal("1 / 2", ((TextBlock)page.FindName("ScreenshotPageText")).Text);
                Assert.True(body.IsHitTestVisible);
                Assert.Null(body.RenderTransform);
            }
            else
            {
                Choose(root, page, "Archives");
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ArchivesPanel")).Visibility);
                var input = (TextBox)page.FindName("ArchiveFilter");
                Assert.True(input.Focus(FocusState.Keyboard));
                Assert.Same(input, FocusManager.GetFocusedElement(root.XamlRoot!));
                Assert.Equal(FocusState.Keyboard, input.FocusState);
            }
        });

    private static Task WithPageAsync(Func<Grid, Fixture, ArchivePage, Task> verify,
        string style = "Paper", bool enabled = true, int screenshotCount = 55, bool localScreenshots = false)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var archive = new ArchiveService(fixture.Factory);
            await archive.SaveArchiveWithTagsAsync(1, "档案", 8, "笔记", ["旅行"]);
            await archive.AddEntryAsync(1, DateTimeOffset.Now, 1, "开篇");
            var start = new DateTimeOffset(new DateTime(DateTime.Today.Year, 1, 1, 12, 0, 0, DateTimeKind.Local));
            var shots = Enumerable.Range(0, screenshotCount).Select(id => new AnimeScreenshot(
                $"shot{id}", Path.Combine(fixture.BackupDirectory, $"shot{id}.png"), "synthetic",
                start.AddMinutes(-id), "合成窗口", "demo", 288, 162, localScreenshots && id < 2 ? 1 : null,
                null, null, null, "合成备注", localScreenshots)).ToArray();
            if (localScreenshots)
            {
                Directory.CreateDirectory(fixture.BackupDirectory);
                using var bitmap = new SKBitmap(288, 162);
                bitmap.Erase(SKColors.DarkBlue);
                using var image = SKImage.FromBitmap(bitmap);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                foreach (var shot in shots)
                {
                    using var file = File.Create(shot.FilePath);
                    png.SaveTo(file);
                }
            }
            await archive.ImportScreenshotsAsync(shots);
            var page = fixture.Archives(new Source());
            try
            {
                if (localScreenshots)
                {
                    page.Width = 1083;
                    page.Height = 752;
                    SetScale(root.XamlRoot!, 1.25f);
                }
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.PendingRead;
                root.UpdateLayout();
                // 页内切换从已可见的档案开始，不能让首屏加载层替旧面板挡住测试点击。
                var loader = (Grid)page.FindName("LoadingOverlay");
                await WaitForAsync(() => page.LoadSurface.ReadyTarget != null && loader.Visibility == Visibility.Collapsed);
                await verify(root, fixture, page);
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
                if (localScreenshots) SetScale(root.XamlRoot!, 1);
            }
        });

    private static void AssertKeepsFocusOnTab(Grid root, ArchivePage page, string tab, Control previous)
    {
        Assert.True(previous.IsEnabled);
        // Uno 的 Focus 可能在 GettingFocus 取消后仍返回 true，以实际焦点为准。
        previous.Focus(FocusState.Keyboard);
        Assert.Equal(FocusState.Unfocused, previous.FocusState);
        Assert.Same(page.FindName(tab + "SectionButton"), FocusManager.GetFocusedElement(root.XamlRoot!));
    }

    private static void Choose(Grid root, ArchivePage page, string tab)
    {
        var button = (ToggleButton)page.FindName(tab + "SectionButton");
        Assert.True(button.Focus(FocusState.Keyboard));
        new DesktopTestMouse(root).Key(VirtualKey.Space);
        Assert.True(button.IsChecked);
    }

    private static async Task NextFrameAsync()
    {
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendering(object? sender, object args) => frame.TrySetResult();
        CompositionTarget.Rendering += OnRendering;
        try { await frame.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        finally { CompositionTarget.Rendering -= OnRendering; }
    }
}
