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
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopSeasonGuideTests
{
    [Fact]
    public void GuideIsAnIndependentBaseRouteAndWinterBelongsToNextYear()
    {
        var item = Assert.Single(new BasePlugin().GetNavigationItems(), i => i.Label == "新番导视");
        Assert.Equal(typeof(SeasonGuidePage), item.PageType);
        Assert.False(item.IsSettingsPage);
        Assert.Equal((2027, Season.Winter), SeasonGuidePage.NextSeason(new(2026, 12, 31)));
        Assert.Equal((2027, Season.Spring), SeasonGuidePage.NextSeason(new(2027, 1, 1)));
    }

    [Fact]
    public Task OpenFollowAndReturnUseTheSameWorkAndRefreshPersonalState()
        => DesktopInteractionRenderTests.WithThemeAsync(DesktopVisualStyle.Paper, false, async root =>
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
                fixture.Navigation, NullLogger<SeasonGuidePage>.Instance);
            try
            {
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                var buttons = DesktopAcceptanceInputTests.Descendants(page).OfType<Button>().ToArray();
                var follows = buttons.Where(b => Equals(b.Content, "关注")).ToArray();
                Assert.Equal(2, follows.Length);
                Invoke(follows[0]);
                await page.PendingSave;
                Assert.Equal(AnimeTrackingStatus.Following, await tracking.GetStatusAsync(cover.Id));
                Assert.All(follows, follow => Assert.Equal("取消关注", follow.Content));
                Invoke(Assert.Single(buttons, b => b.Name == "OpenDetail"));
                Assert.Equal(typeof(AnimeDetailPage), fixture.Navigation.Page);
                Assert.Equal(cover.Id, fixture.Navigation.Parameter);
                await DetachAsync(root, page);
                await tracking.SetStatusAsync(cover.Id, AnimeTrackingStatus.Completed);
                await AttachAsync(root, page);
                await page.PendingLoad;
                root.UpdateLayout();
                Assert.Equal(cover.Id, ((SeasonGuideRow)((ContentControl)page.FindName("Spotlight")).Content).Anime.ID);
                Assert.Contains(DesktopAcceptanceInputTests.Descendants(page).OfType<Button>(),
                    b => Equals(b.Content, "已看完") && !b.IsEnabled);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task ReturningToARealizedEntryKeepsScrollOffsetWithoutReloadingTheGuide()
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
                Invoke(next);
                var selected = Assert.IsType<SeasonGuideRow>(spotlight.Content);
                Assert.Same(next.DataContext, selected);
                Assert.True(selected.IsSelected);
                Assert.False(featured.IsSelected);
                var pane = (Border)page.FindName("InspectorPane");
                Assert.Equal(1, Grid.GetColumn(pane));
                await UnoVisualEvidence.WaitForAsync(() => DesktopAcceptanceInputTests.Descendants(spotlight)
                    .OfType<Image>().Any(image => image.Source is not null));
                await UnoVisualEvidence.CaptureAsync(page, "guide", "Fluent11");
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
                var buttons = DesktopAcceptanceInputTests.Descendants(entries).OfType<Button>().ToArray();
                if (theme == DesktopVisualStyle.Paper)
                {
                    var action = buttons.First(b => Equals(b.Content, "关注"));
                    Assert.Same(Application.Current.Resources["DesktopPrimaryButtonBrush"], action.Background);
                }
                else
                {
                    var jump = DesktopAcceptanceInputTests.Descendants(page).OfType<Button>().Single(b => Equals(b.Content, "漫画改编"));
                    Assert.True(Assert.IsType<SolidColorBrush>(jump.Background).Color.A > 0);
                    await AssertCoverHighlightsAsync(buttons.First(b => b.Name == "OpenDetail"));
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

    private static async Task AssertCoverHighlightsAsync(Button tile)
    {
        async Task<byte[]> Pixels()
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(tile);
            return (await bitmap.GetPixelsAsync()).ToArray();
        }
        var normal = await Pixels();
        Assert.True(VisualStateManager.GoToState(tile, "PointerOver", false));
        tile.UpdateLayout();
        var hover = await Pixels();
        Assert.True(Enumerable.Range(0, normal.Length / 4).Count(i =>
            Math.Abs(normal[i * 4] - hover[i * 4]) > 16 || Math.Abs(normal[i * 4 + 2] - hover[i * 4 + 2]) > 16) > 100,
            "悬停时必须在不透明封面上方看见高亮。");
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
