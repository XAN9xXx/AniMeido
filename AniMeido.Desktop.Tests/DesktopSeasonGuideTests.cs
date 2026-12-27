using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Net;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopSeasonGuideTests
{
    private static void AssertFeaturePoster(SeasonGuidePage page, string host)
    {
        var feature = (ContentControl)page.FindName(host);
        var image = Assert.Single(DesktopAcceptanceInputTests.Descendants(feature).OfType<Image>());
        var box = (FrameworkElement)VisualTreeHelper.GetParent(image);
        Assert.InRange(box.ActualWidth / box.ActualHeight, .64, .78);
        var edition = (FrameworkElement)page.FindName("Edition");
        var body = (FrameworkElement)page.FindName("GuideBody");
        Assert.True(body.TransformToVisual(edition).TransformPoint(default).Y - edition.ActualHeight >= 12);
    }

    [Fact]
    public void GuideIsAnIndependentBaseRouteAndWinterBelongsToNextYear()
    {
        var item = Assert.Single(new BasePlugin().GetNavigationItems(), i => i.Label == "新番导视");
        Assert.Equal(typeof(SeasonGuidePage), item.PageType);
        Assert.False(item.IsSettingsPage);
        Assert.Equal((2027, Season.Winter), SeasonGuidePage.NextSeason(new(2026, 12, 31)));
        Assert.Equal((2027, Season.Spring), SeasonGuidePage.NextSeason(new(2027, 1, 1)));
    }

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, 840)]
    [InlineData(DesktopVisualStyle.Fluent10, 840)]
    [InlineData(DesktopVisualStyle.Fluent11, 920)]
    [InlineData(DesktopVisualStyle.Fluent11, 580)]
    public Task OpenFollowAndReturnUseTheSameWorkAndRefreshPersonalState(DesktopVisualStyle theme, double width)
        => DesktopInteractionRenderTests.WithThemeAsync(theme, false, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            using var cover = new DesktopManagedImageLifetimeTests.CachedImage(false, 80, 120);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(fixture.Factory);
            services.AddMetadataService();
            services.AddHttpClient("AniMeidoMetadata").ConfigurePrimaryHttpMessageHandler(() => new Handler(cover.Id));
            using var provider = services.BuildServiceProvider();
            var tracking = provider.GetRequiredService<TrackingService>();
            var page = new SeasonGuidePage(provider.GetRequiredService<MetadataDataSource>(), tracking,
                fixture.Navigation, NullLogger<SeasonGuidePage>.Instance) { Width = width };
            // 列表和预览各解码一次同一张封面。PendingLoad 只等作品资料，不等这两次文件读取。
            var coverUri = new Uri(cover.Path);
            Task WaitForCoversAsync() => UnoVisualEvidence.WaitForAsync(() =>
                DesktopAcceptanceInputTests.Descendants(page).OfType<Image>()
                    .Count(i => i.IsLoaded && i.Source is BitmapImage { PixelWidth: > 0 } bitmap
                        && bitmap.UriSource == coverUri) == 2);
            try
            {
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                var buttons = DesktopAcceptanceInputTests.Descendants(page).OfType<Button>().ToArray();
                var follows = buttons.Where(b => Equals(b.Content, "关注")).ToArray();
                var split = theme == DesktopVisualStyle.Fluent11;
                Assert.Equal(split ? 1 : 2, follows.Length);
                var open = Assert.Single(buttons, b => b.Name == "OpenDetail");
                var targets = follows.Append(open).ToArray();
                static (double X, double Width) Position(Button b, Page page)
                    => (b.TransformToVisual(page).TransformPoint(default).X, b.ActualWidth);
                var before = targets.Select(b => Position(b, page)).ToArray();
                Invoke(follows[0]);
                await page.PendingSave;
                Assert.Equal(AnimeTrackingStatus.Following, await tracking.GetStatusAsync(cover.Id));
                Assert.All(follows, follow => Assert.Equal("取消关注", follow.Content));
                root.UpdateLayout();
                Assert.Equal(before, targets.Select(b => Position(b, page)).ToArray());
                await WaitForCoversAsync();
                Invoke(open);
                Assert.Equal(typeof(AnimeDetailPage), fixture.Navigation.Page);
                Assert.Equal(cover.Id, fixture.Navigation.Parameter);
                await DetachAsync(root, page);
                await tracking.SetStatusAsync(cover.Id, AnimeTrackingStatus.Completed);
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                var preview = (ContentControl)page.FindName(split ? "Inspector" : "Spotlight");
                Assert.Equal(cover.Id, ((SeasonGuideRow)preview.Content).Anime.ID);
                Assert.Contains(DesktopAcceptanceInputTests.Descendants(page).OfType<Button>(),
                    b => Equals(b.Content, "已看完") && !b.IsEnabled);
                await WaitForCoversAsync();
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ReturningToARealizedEntryKeepsScrollOffsetWithoutReloadingTheGuide(bool previousPainted)
        => DesktopInteractionRenderTests.WithThemeAsync(DesktopVisualStyle.Fluent11, false, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var covers = Enumerable.Range(0, 24).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 20, 30)).ToList();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(fixture.Factory);
            services.AddMetadataService();
            var reads = 0;
            services.AddHttpClient("AniMeidoMetadata").ConfigurePrimaryHttpMessageHandler(() => new Handler(1, () =>
            {
                ++reads;
                return JsonSerializer.Serialize(new { total = covers.Count, items = covers.Select((c, i) => new
                {
                    id = c.Id, format = "tv", sourceType = i == 0 ? "game" : "original",
                    names = new[] { new { kind = "main", lang = "ja", text = $"合成作品 {i}" } },
                    collections = new[] { new { platform = "mal", breakdown = new { wish = i == 0 ? (int?)null : i - 1 } } },
                }) });
            }));
            using var provider = services.BuildServiceProvider();
            var page = new SeasonGuidePage(provider.GetRequiredService<MetadataDataSource>(),
                provider.GetRequiredService<TrackingService>(), fixture.Navigation, NullLogger<SeasonGuidePage>.Instance)
                { Height = 460, Width = 880 };
            try
            {
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                var scroller = (ScrollViewer)page.FindName("Scroller");
                var sections = Assert.IsAssignableFrom<IEnumerable<SeasonGuideSection>>(
                    ((ItemsRepeater)page.FindName("Entries")).ItemsSource).ToArray();
                var section = sections[0];
                Assert.Equal(covers.Skip(1).Reverse().Select(c => c.Id), section.Works.Select(w => w.Anime.ID));
                var spotlight = (ContentControl)page.FindName("Inspector");
                var featured = Assert.IsType<SeasonGuideRow>(spotlight.Content);
                Assert.Contains(featured, section.Works.Take(10));
                Assert.False(Assert.Single(sections[1].Works).HasWishes);
                scroller.ChangeView(null, 540, null, true);
                for (int i = 0; i < 40 && scroller.VerticalOffset < 200; ++i) { await Task.Delay(16); root.UpdateLayout(); }
                var offset = scroller.VerticalOffset;
                Assert.True(offset > 200);
                var next = DesktopAcceptanceInputTests.Descendants(page).OfType<Button>().First(b =>
                    b.Name == "PreviewWork" && !ReferenceEquals(b.DataContext, featured));
                await UnoVisualEvidence.WaitForAsync(() => spotlight.IsLoaded && spotlight.ActualWidth > 0);
                Application.Current.Resources["DesktopMotionEnabled"] = true;
                Assert.Equal("Fluent11", Application.Current.Resources["DesktopSectionMotionStyle"]);
                await UnoVisualEvidence.WaitForAsync(() => DesktopAcceptanceInputTests.Descendants(spotlight)
                    .OfType<Image>().Any(i => i.Source is BitmapImage { PixelWidth: > 0 }));
                var body = (Grid)page.FindName("GuideBody");
                var original = body.Children.Count;
                var before = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(body);
                Assert.True(before > 15_000);
                if (!previousPainted)
                    Assert.Single(DesktopAcceptanceInputTests.Descendants(spotlight).OfType<Image>()).Source = null;
                double PreviewTop() => spotlight.TransformToVisual(body).TransformPoint(default).Y;
                var top = PreviewTop();
                Invoke(next);
                root.UpdateLayout();
                if (previousPainted)
                {
                    // 交接时相同的栏目名和操作按钮只能出现在一个位置。
                    Assert.Equal(original + 1, body.Children.Count);
                    Assert.InRange(Math.Abs(PreviewTop() - top), 0, .5);
                    Assert.Null(spotlight.RenderTransform);
                    var firstPaint = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(body);
                    Assert.True(firstPaint > before * .8, $"导视右栏首帧封面：{before} → {firstPaint}");
                    var frame = body.Children.Last();
                    Invoke(next);
                    Assert.Same(frame, body.Children.Last());
                }
                else
                {
                    Assert.Equal(original, body.Children.Count);
                    var preview = Assert.IsType<CompositeTransform>(spotlight.RenderTransform);
                    Assert.True(preview.TranslateY > 0);
                    Invoke(next);
                    Assert.Same(preview, spotlight.RenderTransform);
                }
                var selected = Assert.IsType<SeasonGuideRow>(spotlight.Content);
                Assert.Same(next.DataContext, selected);
                Assert.True(selected.IsSelected);
                Assert.Null(scroller.RenderTransform);
                await UnoVisualEvidence.WaitForAsync(() => spotlight.RenderTransform == null);
                Assert.Equal(1, spotlight.Opacity);
                Assert.False(featured.IsSelected);
                await UnoVisualEvidence.WaitForAsync(() => body.Children.Count == original);
                var pane = (Border)page.FindName("InspectorPane");
                Assert.Equal(1, Grid.GetColumn(pane));
                await UnoVisualEvidence.WaitForAsync(() => DesktopAcceptanceInputTests.Descendants(spotlight)
                    .OfType<Image>().Any(image => image.Source is not null));
                await UnoVisualEvidence.CaptureAsync(page, "guide", "Fluent11");
                AssertFeaturePoster(page, "Inspector");
                Assert.InRange(scroller.VerticalOffset, offset - 1, offset + 1);
                Invoke(DesktopAcceptanceInputTests.Descendants(spotlight).OfType<Button>().Single(b => b.Name == "OpenDetail"));
                Assert.Equal(selected.Anime.ID, fixture.Navigation.Parameter);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                Assert.InRange(scroller.VerticalOffset, offset - 1, offset + 1);
                Assert.Same(selected, spotlight.Content);
                page.Width = 560;
                root.UpdateLayout();
                Assert.Equal(1, Grid.GetRow(pane));
                Assert.Same(selected, spotlight.Content);
                Assert.Equal(1, reads);
                var resources = Microsoft.UI.Xaml.Application.Current.Resources;
                try
                {
                    resources["DesktopSectionMotionStyle"] = "Fluent10";
                    DesktopPresentationPreferences.NotifyAppearanceChanged();
                    root.UpdateLayout();
                    Assert.Null(spotlight.Content);
                    scroller.ChangeView(null, 0, null, true);
                    var links = (ItemsRepeater)page.FindName("CategoryLinks");
                    Invoke(DesktopAcceptanceInputTests.Descendants(links).OfType<Button>().Single(b => Equals(b.Content, "游戏改编")));
                    await UnoVisualEvidence.WaitForAsync(() => scroller.VerticalOffset > 0);
                    Assert.Equal(1, reads);
                }
                finally
                {
                    resources["DesktopSectionMotionStyle"] = "Fluent11";
                    DesktopPresentationPreferences.NotifyAppearanceChanged();
                }
            }
            finally
            {
                await DetachAsync(root, page);
                foreach (var cover in covers) cover.Dispose();
            }
        });

    [Fact]
    public Task GuideCategoryMovesThroughIntermediateOffsetsAndYieldsToInput()
        => DesktopInteractionRenderTests.WithThemeAsync(DesktopVisualStyle.Fluent10, false, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var services = new ServiceCollection().AddLogging().AddSingleton(fixture.Factory);
            services.AddMetadataService();
            services.AddHttpClient("AniMeidoMetadata").ConfigurePrimaryHttpMessageHandler(() => new Handler(1, () =>
                JsonSerializer.Serialize(new { total = 24, items = Enumerable.Range(1, 24).Select(id => new
                {
                    id, format = "tv", sourceType = id < 22 ? "original" : "game",
                    names = new[] { new { kind = "main", lang = "ja", text = $"作品 {id}" } }
                }) })));
            using var provider = services.BuildServiceProvider();
            var page = new SeasonGuidePage(provider.GetRequiredService<MetadataDataSource>(),
                provider.GetRequiredService<TrackingService>(), fixture.Navigation, NullLogger<SeasonGuidePage>.Instance)
                { Width = 820, Height = 540 };
            try
            {
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                var scroll = (ScrollViewer)page.FindName("Scroller");
                var links = (ItemsRepeater)page.FindName("CategoryLinks");
                var last = DesktopAcceptanceInputTests.Descendants(links).OfType<Button>().Single(b => Equals(b.Content, "游戏改编"));
                var resources = Application.Current.Resources;
                resources["DesktopMotionEnabled"] = false;
                Invoke(last);
                await UnoVisualEvidence.WaitForAsync(() => scroll.VerticalOffset > 0);
                var end = scroll.VerticalOffset;
                Assert.True(end > 400);
                scroll.ChangeView(null, 0, null, true);
                await UnoVisualEvidence.WaitForAsync(() => scroll.VerticalOffset < 1);
                resources["DesktopMotionEnabled"] = true;
                Invoke(last);
                await UnoVisualEvidence.WaitForAsync(() => scroll.VerticalOffset > 1);
                Assert.True(scroll.VerticalOffset < end - 1);
                var pointer = new DesktopTestMouse(root);
                pointer.MoveTo(scroll, 3, 50);
                pointer.Press();
                pointer.Release();
                await Task.Delay(40);
                var stopped = scroll.VerticalOffset;
                await Task.Delay(300);
                Assert.InRange(scroll.VerticalOffset, stopped - 1, stopped + 1);
                Assert.True(stopped < end - 1);
                Invoke(last);
                await UnoVisualEvidence.WaitForAsync(() => Math.Abs(scroll.VerticalOffset - end) < 1);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task EmptySeasonCanBeRetriedAfterAnInvalidResponse()
        => DesktopInteractionRenderTests.WithThemeAsync(DesktopVisualStyle.Fluent10, false, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(fixture.Factory);
            services.AddMetadataService();
            var reads = 0;
            services.AddHttpClient("AniMeidoMetadata").ConfigurePrimaryHttpMessageHandler(() =>
                new Handler(1, () => ++reads == 1 ? "{" : """{"total":0,"items":[]}"""));
            using var provider = services.BuildServiceProvider();
            var page = new SeasonGuidePage(provider.GetRequiredService<MetadataDataSource>(),
                provider.GetRequiredService<TrackingService>(), fixture.Navigation, NullLogger<SeasonGuidePage>.Instance);
            try
            {
                await AttachAsync(root, page);
                await page.PendingLoad;
                var retry = (Button)page.FindName("Retry");
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, retry.Visibility);
                Invoke(retry);
                await page.PendingLoad;
                Assert.Equal(2, reads);
                Assert.Contains("还没有", ((TextBlock)page.FindName("MessageText")).Text);
                Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, retry.Visibility);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper, false)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    public Task PostersKeepFollowActionsAlignedAcrossTitleLengthsAndMissingCounts(DesktopVisualStyle theme, bool dark)
        => DesktopInteractionRenderTests.WithThemeAsync(theme, dark, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            using var shortCover = new DesktopManagedImageLifetimeTests.CachedImage(false, 40, 60);
            using var longCover = new DesktopManagedImageLifetimeTests.CachedImage(false, 40, 60);
            var ids = new[] { shortCover.Id, longCover.Id };
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(fixture.Factory);
            services.AddMetadataService();
            services.AddHttpClient("AniMeidoMetadata").ConfigurePrimaryHttpMessageHandler(() => new Handler(1, () =>
                JsonSerializer.Serialize(new { total = 2, items = ids.Select((id, i) => new
                {
                    id, sourceType = "manga", firstDate = "2027-01-03",
                    names = new[] { new { kind = "main", lang = "ja", text = i == 0 ? "短标题" : "这是一部名字很长需要折成两行显示的合成动画" } },
                    collections = new[] { new { platform = "mal", breakdown = new { wish = i == 0 ? (int?)null : 45 } } },
                }) })));
            using var provider = services.BuildServiceProvider();
            var page = new SeasonGuidePage(provider.GetRequiredService<MetadataDataSource>(),
                provider.GetRequiredService<TrackingService>(), fixture.Navigation, NullLogger<SeasonGuidePage>.Instance)
                { Width = 560, Height = 720 };
            try
            {
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                var entries = (ItemsRepeater)page.FindName("Entries");
                await UnoVisualEvidence.WaitForAsync(() => DesktopAcceptanceInputTests.Descendants(entries)
                    .OfType<Image>().Any(image => image.Source is not null));
                await UnoVisualEvidence.CaptureAsync(page, "guide", dark ? $"{theme}-dark" : theme.ToString());
                AssertFeaturePoster(page, "Spotlight");
                var buttons = DesktopAcceptanceInputTests.Descendants(entries).OfType<Button>().ToArray();
                if (theme == DesktopVisualStyle.Paper)
                {
                    await AssertCoverHighlightsAsync(buttons.First(b => b.Name == "OpenDetail"), quiet: true);
                    var action = buttons.First(b => Equals(b.Content, "关注"));
                    Assert.Same(Application.Current.Resources["DesktopPrimaryButtonBrush"], action.Background);
                }
                else
                {
                    var jump = DesktopAcceptanceInputTests.Descendants(page).OfType<Button>().Single(b => Equals(b.Content, "漫画改编"));
                    Assert.True(Assert.IsType<SolidColorBrush>(jump.Background).Color.A > 0);
                    var cover = buttons.First(b => b.Name == "OpenDetail");
                    await AssertCoverHighlightsAsync(cover);
                    var follow = buttons.Single(b => Equals(b.Content, "关注") && ReferenceEquals(b.DataContext, cover.DataContext));
                    Assert.True(follow.TransformToVisual(cover).TransformPoint(default).Y >= cover.ActualHeight - 1,
                        "人数和关注按钮应排在封面下方。");
                    var title = UnoVisualEvidence.Descendants(entries).OfType<TextBlock>().First(text =>
                        text.Text == ((SeasonGuideRow)cover.DataContext).Anime.Title);
                    var y = title.TransformToVisual(cover).TransformPoint(default).Y;
                    Assert.InRange(cover.ActualHeight - y, 1, 28);
                    Invoke(jump);
                }
                var actions = buttons.Where(b => Equals(b.Content, "关注")).ToArray();
                Assert.Equal(2, actions.Length);
                var first = actions[0].TransformToVisual(entries).TransformPoint(default);
                var second = actions[1].TransformToVisual(entries).TransformPoint(default);
                Assert.True(Math.Abs(first.X - second.X) > 100);
                Assert.InRange(Math.Abs(first.Y - second.Y), 0, 1);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Paper)]
    [InlineData(DesktopVisualStyle.Fluent10)]
    public Task ScrollingASeasonKeepsItsExtentAndColumnsWithoutRealizingEveryCover(DesktopVisualStyle theme)
        => DesktopInteractionRenderTests.WithThemeAsync(theme, true, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var covers = Enumerable.Range(0, 94).Select(_ => new DesktopManagedImageLifetimeTests.CachedImage(false, 20, 30)).ToArray();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(fixture.Factory);
            services.AddMetadataService();
            services.AddHttpClient("AniMeidoMetadata").ConfigurePrimaryHttpMessageHandler(() => new Handler(1, () =>
                JsonSerializer.Serialize(new { total = covers.Length, items = covers.Select((cover, i) => new
                {
                    id = cover.Id, sourceType = i < 15 ? "original" : i < 56 ? "manga" : i < 75 ? "novel" : "game",
                    names = new[] { new { kind = "main", lang = "ja", text = $"作品 {i}" } },
                    collections = new[] { new { platform = "mal", breakdown = new { wish = 100 - i } } },
                }) })));
            using var provider = services.BuildServiceProvider();
            var page = new SeasonGuidePage(provider.GetRequiredService<MetadataDataSource>(),
                provider.GetRequiredService<TrackingService>(), fixture.Navigation, NullLogger<SeasonGuidePage>.Instance)
                { Width = 790, Height = 550 };
            try
            {
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                var scroll = (ScrollViewer)page.FindName("Scroller");
                var entries = (ItemsRepeater)page.FindName("Entries");
                var extent = scroll.ScrollableHeight;
                Assert.True(extent > 2000);
                foreach (var fraction in new[] { .15, .4, .75, 1, .55, 0 })
                {
                    scroll.ChangeView(null, extent * fraction, null, true);
                    await Task.Delay(100);
                    root.UpdateLayout();
                    Assert.InRange(scroll.ScrollableHeight, extent - 1, extent + 1);
                    Assert.InRange(scroll.VerticalOffset, extent * fraction - 1, extent * fraction + 1);
                    var cards = UnoVisualEvidence.Descendants(entries).OfType<Button>().Where(b => b.Name == "OpenDetail").ToArray();
                    Assert.InRange(cards.Length, 1, 55);
                    var columns = Math.Min(theme == DesktopVisualStyle.Paper ? 5 : 4,
                        (int)((entries.ActualWidth + (theme == DesktopVisualStyle.Paper ? 14 : 4)) / (148 + (theme == DesktopVisualStyle.Paper ? 14 : 4))));
                    var visible = cards.Where(b =>
                    {
                        var y = b.TransformToVisual(scroll).TransformPoint(default).Y;
                        return b.ActualHeight > 0 && y + b.ActualHeight > 0 && y < scroll.ViewportHeight;
                    }).ToArray();
                    Assert.NotEmpty(visible);
                    foreach (var card in visible)
                    {
                        var i = Array.FindIndex(covers, c => c.Id == (int)card.Tag);
                        Assert.InRange(i, 0, 93);
                        var first = i < 15 ? 0 : i < 56 ? 15 : i < 75 ? 56 : 75;
                        var x = card.TransformToVisual(entries).TransformPoint(default).X;
                        var gap = theme == DesktopVisualStyle.Paper ? 14 : 4;
                        Assert.InRange(Math.Abs(x - (i - first) % columns * (entries.ActualWidth + gap) / columns), 0, 2);
                    }
                }
                var injector = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
                var point = scroll.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(200, 220));
                injector.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move,
                    DeltaX = (int)point.X, DeltaY = (int)point.Y }]);
                var previous = scroll.VerticalOffset;
                foreach (var direction in new[] { -1, 1 })
                {
                    var start = previous;
                    for (var i = 0; i < 40; i++)
                    {
                        injector.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Wheel,
                            DeltaY = direction * 120, TimeOffsetInMilliseconds = 50 }]);
                        await Task.Delay(35);
                        var next = scroll.VerticalOffset;
                        Assert.True((next - previous) * direction <= 1, $"滚动反向：{previous} → {next}");
                        previous = next;
                    }
                    await Task.Delay(300);
                    previous = scroll.VerticalOffset;
                    Assert.True(Math.Abs(previous - start) > 1200);
                    Assert.InRange(scroll.ScrollableHeight, extent - 1, extent + 1);
                }
                page.Width = 540;
                root.UpdateLayout();
                Assert.True(scroll.ScrollableHeight > extent);
                page.Width = 790;
                root.UpdateLayout();
                Assert.InRange(scroll.ScrollableHeight, extent - 1, extent + 1);
            }
            finally { await DetachAsync(root, page); foreach (var cover in covers) cover.Dispose(); }
        });

    private static async Task AssertCoverHighlightsAsync(Button tile, bool quiet = false)
    {
        int width = 0;
        async Task<byte[]> Pixels()
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(tile);
            width = bitmap.PixelWidth;
            return (await bitmap.GetPixelsAsync()).ToArray();
        }
        var normal = await Pixels();
        Assert.True(VisualStateManager.GoToState(tile, "PointerOver", false));
        tile.UpdateLayout();
        var hover = await Pixels();
        if (quiet)
        {
            // 取不透明封面的边缘和中央：两处都只有轻微明暗变化，不应出现强调色描边。
            var y = normal.Length / (4 * width) / 4;
            foreach (var x in new[] { 1, width / 2 })
            {
                var at = (y * width + x) * 4;
                var difference = Enumerable.Range(0, 4).Max(c => Math.Abs(normal[at + c] - hover[at + c]));
                Assert.InRange(difference, 1, 20);
            }
            Assert.True(tile.UseSystemFocusVisuals);
        }
        else
        {
            Assert.True(Enumerable.Range(0, normal.Length / 4).Count(i =>
                Math.Abs(normal[i * 4] - hover[i * 4]) > 16 || Math.Abs(normal[i * 4 + 2] - hover[i * 4 + 2]) > 16) > 100,
                "悬停时必须在不透明封面上方看见高亮。");
        }
        Assert.True(VisualStateManager.GoToState(tile, "Normal", false));
        tile.UpdateLayout();
        Assert.Equal(normal, await Pixels());
    }

    private sealed class Handler(int id, Func<string>? read = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var json = JsonSerializer.Serialize(new { total = 1, items = new[] { new
            {
                id, format = "tv", sourceType = "manga", firstDate = "2027-01",
                collections = new[] { new { platform = "bangumi", breakdown = new { wish = 12 } } },
                names = new[] { new { kind = "main", lang = "zh-Hans", text = "导视测试" } },
            } } });
            if (request.Method == HttpMethod.Get && read is not null) json = read();
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            response.Headers.Add("X-Data-Version", "guide-test");
            return Task.FromResult(response);
        }
    }
}
