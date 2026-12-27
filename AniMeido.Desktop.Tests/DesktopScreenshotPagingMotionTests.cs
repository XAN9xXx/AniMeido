using AniMeido.App.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopScreenshotPagingMotionTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, "unassigned", true)]
    [InlineData(DesktopVisualStyle.Fluent10, "year", true)]
    [InlineData(DesktopVisualStyle.Paper, "text", true)]
    [InlineData(DesktopVisualStyle.Paper, "unassigned", false)]
    public Task ApplyingAndClearingGalleryFiltersKeepsTheFirstFramePainted(DesktopVisualStyle visual, string filter, bool enabled)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Light" });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var start = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
            var shots = Enumerable.Range(1, 124).Select(id => new AnimeScreenshot(
                $"shot{id}", Path.Combine(fixture.BackupDirectory, $"shot{id}.png"), "synthetic",
                start.AddYears(id > 111 ? -1 : 0).AddMinutes(-id), "合成窗口", "demo", 145, 82,
                id % 9 == 0 ? null : 1, null, null, null, id % 9 == 0 ? "限定" : "备注", true)).ToArray();
            CreateScreenshotFiles(fixture.BackupDirectory, shots);
            await new ArchiveService(fixture.Factory).ImportScreenshotsAsync(shots);
            var page = fixture.Archives(new Source());
            page.Width = 1083;
            page.Height = 752;
            try
            {
                SetScale(root.XamlRoot!, 1.25f);
                await OpenGalleryAsync(root, page, "shot1");
                var grid = (GridView)page.FindName("ScreenshotList");
                var gallery = (Grid)VisualTreeHelper.GetParent(grid);
                var details = (Grid)VisualTreeHelper.GetParent((Grid)page.FindName("ScreenshotDetailsPanel"));
                var layers = (gallery.Children.Count, details.Children.Count);
                var count = (TextBlock)page.FindName("ScreenshotCountText");
                var text = (TextBox)page.FindName("ScreenshotFilter");
                var year = (NumberBox)page.FindName("ScreenshotYearFilter");
                var preview = (Image)page.FindName("ScreenshotDetailImage");
                var mouse = new DesktopTestMouse(root);
                Task<int[]> CaptureAsync() => Task.WhenAll(
                    DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(gallery),
                    DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(details), CountGridEdgesAsync(grid));
                Task<int[]>? edited = null;
                // 编辑通知可能异步送达，紧跟页面处理器采样，不等下一次布局。
                text.TextChanged += (_, _) => edited ??= CaptureAsync();
                year.ValueChanged += (_, _) => edited ??= CaptureAsync();
                await ReadyAsync();
                var before = await CaptureAsync();
                var narrow = await ChangeAsync(true);
                var filtered = await CaptureAsync();
                var full = await ChangeAsync(false);
                var after = await CaptureAsync();
                Assert.All(new[] { before, filtered, after }, frame => Assert.True(frame[0] > 80_000 && frame[1] > 35_000));
                Assert.True(Painted(before, narrow) && Painted(filtered, full),
                    $"{visual} {filter} 截图首帧（缩略图、预览、文字轮廓）：{string.Join(", ", before)} → {string.Join(", ", narrow)}；"
                    + $"{string.Join(", ", filtered)} → {string.Join(", ", full)}");

                static bool Painted(int[] previous, int[] first)
                    => first[0] > previous[0] / 2 && first[1] > previous[1] / 2 && first[2] > 200;

                Task ReadyAsync() => WaitForAsync(() => (gallery.Children.Count, details.Children.Count) == layers
                    && preview.Source is BitmapImage { PixelWidth: > 0 }
                    && Descendants(grid).OfType<Image>().Count(i => i.Source is BitmapImage { PixelWidth: > 0 }) >= 12);

                async Task<int[]> ChangeAsync(bool apply)
                {
                    edited = null;
                    if (filter == "unassigned") mouse.Click((CheckBox)page.FindName("ScreenshotUnassignedOnly"));
                    else
                    {
                        if (filter == "year") year.Value = apply ? 2025 : double.NaN;
                        else text.Text = apply ? "限定" : "";
                        await WaitForAsync(() => edited != null);
                    }
                    var first = await (edited ?? CaptureAsync());
                    Assert.Equal(apply ? "截图 13 张" : "截图 124 张", count.Text);
                    await ReadyAsync();
                    Assert.Null(grid.RenderTransform);
                    var card = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0));
                    Assert.Equal(apply ? filter == "year" ? "shot112" : "shot9" : "shot1",
                        Assert.IsType<AnimeScreenshot>(card.Content).ScreenshotId);
                    if (filter != "year") Assert.Equal("shot9", Assert.IsType<AnimeScreenshot>(preview.DataContext).ScreenshotId);
                    return first;
                }
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
                SetScale(root.XamlRoot!, 1);
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, DesktopFontStyle.Classic)]
    [InlineData(DesktopVisualStyle.Fluent11, DesktopFontStyle.System)]
    [InlineData(DesktopVisualStyle.Paper, DesktopFontStyle.Serif)]
    public Task ThumbnailsIdentifyBothSidesOfLocalMidnightWithoutRelyingOnGroupHeaders(
        DesktopVisualStyle visual, DesktopFontStyle font)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, visual == DesktopVisualStyle.Fluent10, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var first = new DateTimeOffset(new DateTime(2026, 1, 1, 0, 15, 0, DateTimeKind.Local));
            var shots = Enumerable.Range(0, 2).Select(i => new AnimeScreenshot(
                $"shot{i}", Path.Combine(fixture.BackupDirectory, $"missing{i}.png"), "synthetic",
                first.AddMinutes(-30 * i), "合成窗口", i == 0 ? "demo" : "SyntheticPlayerWithALongProcessName.exe",
                800, 450, null, null, null, null, "", false)).ToArray();
            await new ArchiveService(fixture.Factory).ImportScreenshotsAsync(shots);
            var page = fixture.Archives(new Source());
            try
            {
                await OpenGalleryAsync(root, page, "shot0");
                var grid = (GridView)page.FindName("ScreenshotList");
                foreach (var width in new[] { 1120, 620 })
                {
                    page.Width = width;
                    root.UpdateLayout();
                    Assert.Equal(width < 680 ? 1 : 0, Grid.GetRow((Border)page.FindName("DesktopScreenshotDetailPane")));
                    for (var i = 0; i < shots.Length; ++i)
                    {
                        var card = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(i));
                        Assert.Equal(shots[i].ScreenshotId, Assert.IsType<AnimeScreenshot>(card.Content).ScreenshotId);
                        AssertCaption(card);
                    }
                }
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
            }
        }, font);

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("leave")]
    [InlineData("wheel")]
    public Task NewScreenshotStateNeverShowsAnUnrelatedPreviousPicture(string destination)
        => DesktopInteractionRenderTests.WithThemeAsync(DesktopVisualStyle.Fluent11, false, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var shots = Enumerable.Range(1, 3).Select(id => new AnimeScreenshot(
                $"shot{id}", Path.Combine(fixture.BackupDirectory, $"shot{id}.png"), "synthetic",
                new DateTimeOffset(2026 - id, 5, 8, 12, 0, 0, TimeSpan.Zero), "合成窗口", "demo", 145, 82,
                null, null, null, null, $"合成备注{id}", id != 3)).ToArray();
            CreateScreenshotFiles(fixture.BackupDirectory, shots[..2]);
            await new ArchiveService(fixture.Factory).ImportScreenshotsAsync(shots);
            var page = fixture.Archives(new Source());
            try
            {
                await OpenGalleryAsync(root, page, "shot1");
                var grid = (GridView)page.FindName("ScreenshotList");
                var gallery = (Grid)VisualTreeHelper.GetParent(grid);
                var details = (Grid)VisualTreeHelper.GetParent((Grid)page.FindName("ScreenshotDetailsPanel"));
                var preview = (Image)page.FindName("ScreenshotDetailImage");
                var year = (NumberBox)page.FindName("ScreenshotYearFilter");
                await WaitForAsync(() => preview.Source is BitmapImage { PixelWidth: > 0 }
                    && Descendants(grid).OfType<Image>().Any(i => i.Source is BitmapImage { PixelWidth: > 0 }));
                root.UpdateLayout();
                var layers = (Gallery: gallery.Children.Count, Preview: details.Children.Count);
                if (destination == "wheel")
                {
                    var viewer = Descendants(details).OfType<ScrollViewer>().Single(v => Descendants(v).Contains(preview));
                    viewer.MaxHeight = 170;
                    root.UpdateLayout();
                    Assert.True(viewer.ScrollableHeight > 50);
                    grid.SelectedIndex = 1;
                    await WaitForAsync(() => details.Children.Count > layers.Preview
                        && details.Children[^1] is FrameworkElement { IsLoaded: true, ActualHeight: > 0 });
                    var more = (Button)page.FindName("ScreenshotDetailMoreButton");
                    var invoked = false;
                    more.Click += (_, _) => invoked = true;
                    new DesktopTestMouse(root).Click(more);
                    Assert.False(invoked);
                    var point = viewer.TransformToVisual(root).TransformPoint(new(70, 60));
                    var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
                    mouse.InjectMouseInput([
                        new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)point.X, DeltaY = (int)point.Y },
                        new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120, TimeOffsetInMilliseconds = 12 },
                    ]);
                    Assert.Equal(layers.Preview, details.Children.Count);
                    Assert.True(((Grid)page.FindName("DesktopScreenshotDetailActions")).IsHitTestVisible);
                    await WaitForAsync(() => viewer.VerticalOffset > 10);
                    Assert.Equal("shot2", Assert.IsType<AnimeScreenshot>(preview.DataContext).ScreenshotId);
                }
                else if (destination == "missing")
                {
                    grid.SelectedIndex = 1;
                    Assert.True(details.Children.Count > layers.Preview);
                    grid.SelectedIndex = 2;
                    Assert.Equal(Visibility.Visible, ((TextBlock)page.FindName("ScreenshotDetailFileState")).Visibility);
                }
                else
                {
                    year.Value = 2024;
                    Assert.True(gallery.Children.Count > layers.Gallery);
                    if (destination == "empty")
                    {
                        year.Value = 2021;
                        Assert.Empty(grid.Items);
                        Assert.Equal(Visibility.Visible, ((StackPanel)page.FindName("ScreenshotEmptyState")).Visibility);
                    }
                    else new DesktopTestMouse(root).Click((ToggleButton)page.FindName("StatisticsSectionButton"));
                }
                Assert.Equal(layers, (gallery.Children.Count, details.Children.Count));
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, 1120)]
    [InlineData(DesktopVisualStyle.Fluent10, 620)]
    [InlineData(DesktopVisualStyle.Paper, 970)]
    public Task ScreenshotToolbarStaysUnderThePointerAsCountsAndBatchModeChange(DesktopVisualStyle visual, int width)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString() });
            await using var theme = new ThemeService(settings, null, () => true);
            await theme.InitializeThemeAsync(root);
            var start = new DateTimeOffset(2026, 5, 8, 12, 0, 0, TimeSpan.Zero);
            var shots = Enumerable.Range(1, 481).Select(id => new AnimeScreenshot(
                $"shot{id}", Path.Combine(fixture.BackupDirectory, $"missing{id}.png"), "synthetic",
                start.AddMinutes(-id), "合成窗口", "demo", 145, 82, id % 9 == 0 ? null : 1, null, null, null, "", false)).ToArray();
            await new ArchiveService(fixture.Factory).ImportScreenshotsAsync(shots);
            var page = fixture.Archives(new Source());
            page.Width = width;
            page.Height = 678;
            try
            {
                await OpenGalleryAsync(root, page, "shot433");
                var mouse = new DesktopTestMouse(root);
                var grid = (GridView)page.FindName("ScreenshotList");
                var pager = (TextBlock)page.FindName("ScreenshotPageText");
                var batch = (Button)page.FindName("ScreenshotBatchButton");
                var unassigned = (CheckBox)page.FindName("ScreenshotUnassignedOnly");
                var previous = (Button)page.FindName("ScreenshotPreviousButton");
                var next = (Button)page.FindName("ScreenshotNextButton");
                var year = (NumberBox)page.FindName("ScreenshotYearFilter");
                var tag = (Button)page.FindName("ScreenshotBatchTagButton");
                var controls = new FrameworkElement[] { previous, next, unassigned, batch, year };
                var anchors = controls.ToDictionary(item => item, Bounds);
                var moved = new List<string>();
                Assert.Equal("10 / 11", pager.Text);
                mouse.Click(previous);
                Check("9 / 11");
                mouse.Click(unassigned);
                Check("1 / 2");
                var actions = (FrameworkElement)page.FindName("ScreenshotBatchActions");
                double GalleryTop() => grid.TransformToVisual(page).TransformPoint(default).Y;
                var startY = GalleryTop();
                mouse.Click(batch);
                Check("1 / 2");
                Assert.Equal(ListViewSelectionMode.Multiple, grid.SelectionMode);
                Assert.InRange(Math.Abs(GalleryTop() - startY), 0, 1);
                Assert.False(actions.IsHitTestVisible);
                if (Grid.GetRow(actions) == 1)
                {
                    await WaitForAsync(() => GalleryTop() > startY + 1);
                    Assert.True(GalleryTop() < startY + batch.ActualHeight - 1);
                }
                await WaitForAsync(() => actions.IsHitTestVisible);
                root.UpdateLayout();
                var openY = GalleryTop();
                if (Grid.GetRow(actions) == 1) Assert.True(openY > startY + 24);
                else Assert.InRange(Math.Abs(openY - startY), 0, 2);
                var before = Bounds(tag);
                var groups = (CollectionViewSource)page.Resources["ScreenshotGroupsSource"];
                grid.SelectedItems.Clear();
                foreach (var item in ((ScreenshotDayGroup[])groups.Source).SelectMany(day => day).Take(12))
                    grid.SelectedItems.Add(item);
                root.UpdateLayout();
                Assert.Equal(12, grid.SelectedItems.Count);
                Compare(tag, before);
                mouse.Click(batch);
                Check("1 / 2");
                Assert.Equal(ListViewSelectionMode.Single, grid.SelectionMode);
                Assert.InRange(Math.Abs(GalleryTop() - openY), 0, 1);
                Assert.False(actions.IsHitTestVisible);
                await WaitForAsync(() => actions.Visibility == Visibility.Collapsed);
                root.UpdateLayout();
                Assert.InRange(Math.Abs(GalleryTop() - startY), 0, 1);
                mouse.Click(unassigned);
                Check("1 / 11");
                Assert.Empty(moved);

                (int Left, int Width) Bounds(FrameworkElement control)
                    => ((int)Math.Round(control.TransformToVisual(page).TransformPoint(default).X),
                        (int)Math.Round(control.ActualWidth));

                void Check(string expected)
                {
                    root.UpdateLayout();
                    Assert.Equal(expected, pager.Text);
                    foreach (var control in controls) Compare(control, anchors[control]);
                }

                void Compare(FrameworkElement control, (int Left, int Width) origin)
                {
                    var now = Bounds(control);
                    if (Math.Abs(now.Left - origin.Left) > 1 || Math.Abs(now.Width - origin.Width) > 1)
                        moved.Add($"{control.Name}: {origin} → {now}");
                }
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
            }
        });

    private static async Task OpenGalleryAsync(Grid root, ArchivePage page, string screenshotId)
    {
        await page.OnNavigatedToAsync(screenshotId);
        await AttachAsync(root, page);
        await page.PendingActivation;
        await page.PendingRead;
        await WaitForArchiveInputAsync(page);
    }

    private static void CreateScreenshotFiles(string directory, AnimeScreenshot[] shots)
    {
        Directory.CreateDirectory(directory);
        using var bitmap = new SKBitmap(145, 82);
        bitmap.Erase(SKColors.DarkCyan);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        foreach (var shot in shots)
        {
            using var file = File.Create(shot.FilePath);
            png.SaveTo(file);
        }
    }

    private static async Task<int> CountGridEdgesAsync(GridView grid)
    {
        // 不调用 UpdateLayout。纯色缩略图尚未解码时，网格也应该已经能看到日期和进程名。
        var image = new RenderTargetBitmap();
        await image.RenderAsync(grid);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        int edges = 0;
        for (int y = 0; y < image.PixelHeight; ++y)
        for (int x = 24; x < image.PixelWidth - 24; ++x)
        {
            int i = (y * image.PixelWidth + x) * 4;
            if (Math.Abs(pixels[i] - pixels[i - 4]) > 32 || Math.Abs(pixels[i + 3] - pixels[i - 1]) > 32) edges++;
        }
        return edges;
    }

    private static void AssertCaption(GridViewItem card)
    {
        var shot = Assert.IsType<AnimeScreenshot>(card.Content);
        var expected = $"{shot.CapturedAt.ToLocalTime():yyyy/MM/dd HH:mm}";
        var labels = Descendants(card).OfType<TextBlock>().ToArray();
        Assert.Contains(expected, labels.Select(t => t.Text));
        var stamp = Assert.Single(labels, t => t.Text == expected);
        var process = Assert.Single(labels, t => t.Text == shot.ProcessName);
        var image = Find<Image>(card, _ => true);
        Assert.Equal(145, image.ActualWidth);
        Assert.Equal(82, image.ActualHeight);
        Assert.True(stamp.TransformToVisual(image).TransformPoint(default).Y >= image.ActualHeight);
        Assert.True(process.TransformToVisual(stamp).TransformPoint(default).Y >= stamp.ActualHeight);
        Assert.Equal(TextTrimming.CharacterEllipsis, process.TextTrimming);
        Assert.True(process.ActualWidth > 0 && process.ActualHeight > 0);
        var full = new TextBlock
        {
            Text = stamp.Text, FontSize = stamp.FontSize, FontFamily = stamp.FontFamily, FontWeight = stamp.FontWeight,
        };
        full.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.True(stamp.ActualWidth >= full.DesiredSize.Width - .5,
            $"日期时间需要 {full.DesiredSize.Width}，实际 {stamp.ActualWidth}");
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ScreenshotFiltersStartAtTheFirstGroupAndInterruptAPageTurn(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString() });
            await using var theme = new ThemeService(store, null, () => true);
            await theme.InitializeThemeAsync(root);
            var start = new DateTimeOffset(2026, 5, 8, 12, 0, 0, TimeSpan.Zero);
            await new ArchiveService(fixture.Factory).ImportScreenshotsAsync(Enumerable.Range(1, 124).Select(id => new AnimeScreenshot(
                $"shot{id}", Path.Combine(fixture.BackupDirectory, $"missing{id}.png"), "synthetic",
                start.AddYears(id > 84 ? -1 : 0).AddHours(-id), "合成窗口", "demo", 800, 450,
                id % 4 == 0 ? null : 1, null, null, null, id % 4 == 0 ? "限定" : id % 2 == 0 ? "限" : "备注", false)).ToArray());
            var page = fixture.Archives(new Source());
            try
            {
                await OpenGalleryAsync(root, page, "shot7");
                var grid = (GridView)page.FindName("ScreenshotList");
                var viewer = Find<ScrollViewer>(grid, _ => true);
                var count = (TextBlock)page.FindName("ScreenshotCountText");
                var pageText = (TextBlock)page.FindName("ScreenshotPageText");
                var year = (NumberBox)page.FindName("ScreenshotYearFilter");
                var query = (TextBox)page.FindName("ScreenshotFilter");
                var unassigned = (CheckBox)page.FindName("ScreenshotUnassignedOnly");
                var mouse = new DesktopTestMouse(root);

                mouse.Click((Button)page.FindName("ScreenshotNextButton"));
                Assert.Equal("2 / 3", pageText.Text);
                Assert.IsType<CompositeTransform>(grid.RenderTransform);
                query.Text = "限";
                await CheckStartAsync(62, "shot2");
                viewer.ChangeView(null, 75, null, disableAnimation: true);
                await Task.Delay(250);
                Assert.Equal(75, viewer.VerticalOffset, 1);
                Assert.Null(grid.RenderTransform);
                await ChangeAsync(() => query.Text = "", 124, "shot1");

                await ChangeAsync(() => mouse.Click(unassigned), 31, "shot4");
                await ChangeAsync(() => mouse.Click(unassigned), 124, "shot1");
                await ChangeAsync(() => year.Value = 2025, 40, "shot85");
                await ChangeAsync(() => year.Value = double.NaN, 124, "shot1");
                await ChangeAsync(() => query.Text = "限", 62, "shot2");
                await ChangeAsync(() => query.Text = "限定", 31, "shot4");
                await ChangeAsync(() => query.Text = "", 124, "shot1");

                async Task ChangeAsync(Action change, int total, string firstId)
                {
                    await WaitForAsync(() => viewer.ScrollableHeight > 0);
                    viewer.ChangeView(null, viewer.ScrollableHeight, null, disableAnimation: true);
                    await WaitForAsync(() => viewer.VerticalOffset > 0);
                    change();
                    await CheckStartAsync(total, firstId);
                }

                async Task CheckStartAsync(int total, string firstId)
                {
                    await WaitForAsync(() => count.Text == $"截图 {total} 张");
                    root.UpdateLayout();
                    Assert.StartsWith("1 / ", pageText.Text);
                    Assert.Null(grid.RenderTransform);
                    Assert.Equal(1, grid.Opacity);
                    Assert.Equal(0, viewer.VerticalOffset);
                    var first = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0));
                    var shot = Assert.IsType<AnimeScreenshot>(first.Content);
                    Assert.Equal(firstId, shot.ScreenshotId);
                    var date = $"{shot.CapturedAt.ToLocalTime():yyyy年M月d日} · ";
                    var groups = (CollectionViewSource)page.Resources["ScreenshotGroupsSource"];
                    var group = Assert.IsType<ScreenshotDayGroup[]>(groups.Source)[0];
                    Assert.StartsWith(date, group.Header);
                    Assert.Equal(firstId, group[0].ScreenshotId);
                    AssertCaption(first);
                    Assert.InRange(first.TransformToVisual(viewer).TransformPoint(default).Y, 0, 48);
                }
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
            }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ExplicitPagingMovesOnlyTheScreenshotGridToTheTop(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var enabled = true;
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Dark" });
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var archive = new ArchiveService(fixture.Factory);
            var start = new DateTimeOffset(2026, 5, 8, 12, 0, 0, TimeSpan.Zero);
            var shots = Enumerable.Range(1, 124).Select(id => new AnimeScreenshot(
                $"shot{id}", Path.Combine(fixture.BackupDirectory, $"shot{id}.png"), "synthetic",
                start.AddHours(-id), "合成窗口", "demo", 145, 82, null, null, null, null, $"合成备注{id}", true)).ToArray();
            CreateScreenshotFiles(fixture.BackupDirectory, shots);
            await archive.ImportScreenshotsAsync(shots);
            var page = fixture.Archives(new Source());
            try
            {
                await OpenGalleryAsync(root, page, "shot7");
                var grid = (GridView)page.FindName("ScreenshotList");
                var viewer = Find<ScrollViewer>(grid, _ => true);
                var details = (Border)page.FindName("DesktopScreenshotDetailPane");
                var pageText = (TextBlock)page.FindName("ScreenshotPageText");
                var next = (Button)page.FindName("ScreenshotNextButton");
                var previous = (Button)page.FindName("ScreenshotPreviousButton");
                var mouse = new DesktopTestMouse(root);
                await WaitForAsync(() => viewer.ScrollableHeight > 300);
                Assert.Equal("shot7", Assert.IsType<AnimeScreenshot>(grid.SelectedItem).ScreenshotId);
                Assert.Null(grid.RenderTransform);
                await TurnAsync(next, 2, "shot49");

                viewer.ChangeView(null, 245, null, disableAnimation: true);
                await WaitForAsync(() => Math.Abs(viewer.VerticalOffset - 245) < .5);
                var refreshed = false;
                Assert.True(page.TryRefreshFromKeyboard(_ => refreshed = true));
                await page.PendingRead;
                root.UpdateLayout();
                Assert.True(refreshed);
                Assert.Equal(245, viewer.VerticalOffset, 1);
                Assert.Null(grid.RenderTransform);

                mouse.Click((ToggleButton)page.FindName("StatisticsSectionButton"));
                await page.PendingRead;
                mouse.Click((ToggleButton)page.FindName("ScreenshotsSectionButton"));
                await page.PendingRead;
                await WaitForAsync(() => ((Grid)page.FindName("SectionBody")).RenderTransform is null);
                root.UpdateLayout();
                Assert.Equal("2 / 3", pageText.Text);
                Assert.Equal(245, viewer.VerticalOffset, 1);
                Assert.Null(grid.RenderTransform);

                await TurnAsync(previous, 1, "shot1", interrupt: true);
                await TurnAsync(next, 2, "shot49");
                enabled = true;
                theme.RefreshSystemMotionPreference();
                mouse.Click((Button)page.FindName("ScreenshotBatchButton"));
                root.UpdateLayout();
                Assert.Equal(ListViewSelectionMode.Multiple, grid.SelectionMode);
                await TurnAsync(next, 3, "shot97");
                Assert.Equal(ListViewSelectionMode.Multiple, grid.SelectionMode);
                Assert.Equal("合成备注97", ((TextBlock)page.FindName("ScreenshotDetailContext")).Text);

                static async Task<int> VisibleBeforeClickAsync(FrameworkElement surface)
                {
                    // 滚到底部时，回收池里已解码的缩略图并不等于当前视口已画出图片。
                    for (var i = 0; i < 60; ++i)
                    {
                        var area = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(surface);
                        if (area > 5_000) return area;
                        await Task.Delay(16);
                    }
                    return 0;
                }

                static async Task AssertNoWhiteGapsAsync(Grid gallery)
                {
                    // 深色底、纯青色缩略图，只有少量文字会接近白色。旧帧不能把透明的图间空隙涂白。
                    using var frame = new RenderTargetBitmap();
                    await frame.RenderAsync(gallery);
                    var pixels = (await frame.GetPixelsAsync()).ToArray();
                    int white = 0;
                    for (int i = 0; i < pixels.Length; i += 4)
                        if (pixels[i] > 230 && pixels[i + 1] > 230 && pixels[i + 2] > 230) white++;
                    var ratio = (double)white / (frame.PixelWidth * frame.PixelHeight);
                    Assert.True(ratio < .05, $"深色截图库翻页首帧出现大面积白底：{ratio:P1}");
                }

                async Task TurnAsync(Button button, int number, string firstId, bool interrupt = false)
                {
                    viewer.ChangeView(null, viewer.ScrollableHeight, null, disableAnimation: true);
                    await WaitForAsync(() => viewer.VerticalOffset > 300);
                    root.UpdateLayout();
                    Assert.True(button.IsEnabled);
                    var gallery = (Grid)VisualTreeHelper.GetParent(grid);
                    var thumbnails = await VisibleBeforeClickAsync(gallery);
                    var preview = await VisibleBeforeClickAsync(details);
                    Assert.True(thumbnails > 5_000 && preview > 5_000, $"翻页前尚未显示图片：缩略图 {thumbnails}，预览 {preview}。");
                    mouse.Click(button);
                    await AssertNoWhiteGapsAsync(gallery);
                    var edges = await CountGridEdgesAsync(grid);
                    var firstThumbnails = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(gallery);
                    var firstPreview = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(details);
                    Assert.True(firstThumbnails > thumbnails / 3 && firstPreview > preview / 3,
                        $"截图翻页首帧：缩略图 {thumbnails} → {firstThumbnails}，预览 {preview} → {firstPreview}");
                    Assert.True(edges > 200, $"翻到第 {number} 页时，网格轮廓：{edges}");
                    var firstCard = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0));
                    Assert.True(firstCard.ActualHeight > 0);
                    Assert.Equal(firstId, Assert.IsType<AnimeScreenshot>(firstCard.Content).ScreenshotId);
                    var image = (Image)page.FindName("ScreenshotDetailImage");
                    Assert.Equal(firstId, Assert.IsType<AnimeScreenshot>(image.DataContext).ScreenshotId);
                    root.UpdateLayout();
                    Assert.Equal($"{number} / 3", pageText.Text);
                    Assert.Equal(0, viewer.VerticalOffset);
                    Assert.Null(details.RenderTransform);
                    Assert.Null(((Grid)page.FindName("SectionBody")).RenderTransform);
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
                    if (!enabled) Assert.Null(grid.RenderTransform);
                    await WaitForAsync(() => grid.RenderTransform is null);
                    Assert.Equal(1, grid.Opacity);
                    Assert.Equal(0, viewer.VerticalOffset);
                    var first = Assert.IsType<GridViewItem>(grid.ContainerFromIndex(0));
                    Assert.Equal(firstId, Assert.IsType<AnimeScreenshot>(first.Content).ScreenshotId);
                    await WaitForAsync(() => image.Source is BitmapImage { PixelWidth: > 0 }
                        && Find<Image>(first, _ => true).Source is BitmapImage { PixelWidth: > 0 });
                    AssertCaption(first);
                    Assert.InRange(first.TransformToVisual(viewer).TransformPoint(default).Y, 0, 48);
                }
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingRead;
            }
        });
}
