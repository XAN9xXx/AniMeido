using AniMeido.App.Services;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;
using CachedImage = AniMeido.Desktop.Tests.DesktopManagedImageLifetimeTests.CachedImage;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopPersonResultScrollTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10, 1f)]
    [InlineData(DesktopVisualStyle.Fluent11, 1.25f)]
    [InlineData(DesktopVisualStyle.Paper, 1.25f)]
    public Task ReturningFromDetailsKeepsTheClickedWorkAtItsScreenPosition(DesktopVisualStyle visual, float scale)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, visual != DesktopVisualStyle.Paper, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var tracking = new TrackingService(fixture.Factory);
            var images = Enumerable.Range(0, 41).Select(_ => new CachedImage(false, 176, 252)).ToArray();
            var source = new Credits(images.Select((image, index) => new PersonWork(image.Id, $"灯塔 {100 + index}",
                "配音", image.Url, 9.1 - .037 * index, new DateOnly(2026, 5, index % 7 + 1))).ToList());
            var page = new PersonSearchResultPage(source, tracking,
                new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance),
                fixture.Navigation, NullLogger<PersonSearchResultPage>.Instance);
            var frame = new Frame
            {
                Content = page, Width = 1015, Height = 710,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            root.Children.Add(frame);
            try
            {
                SetScale(root.XamlRoot!, scale);
                var viewer = (ScrollViewer)page.FindName("ResultScroller");
                var rows = (ItemsRepeater)page.FindName("ResultRows");
                await page.OnNavigatedToAsync(new ParticipantNameResult(105, "测试公司 105", "测试人员 105", null));
                await WaitForAsync(() => page.IsLoaded && page.ViewModel.Results.Count == 41 && viewer.ScrollableHeight > 1500);
                await SettleAsync(root);
                viewer.ChangeView(null, 910, null, true);
                await SettleAsync(root);
                var card = Card();
                var before = Top(card);
                var offset = viewer.VerticalOffset;
                Assert.InRange(before, Top(viewer), Top(viewer) + viewer.ViewportHeight - 80);
                new DesktopTestMouse(root).Click(card, 50, 70);
                Assert.Equal(typeof(AnimeDetailPage), fixture.Navigation.Page);
                Assert.Equal(images[16].Id, fixture.Navigation.Parameter);
                frame.Content = new Page();
                await WaitForAsync(() => !page.IsLoaded);
                frame.Content = page;
                await WaitForAsync(() => page.IsLoaded);
                await page.PendingActivation;
                await SettleAsync(root);
                Assert.InRange(Math.Abs(Top(Card()) - before), 0, 0.5);

                // 后续批次追加在同一年末尾，不能推动已在阅读的作品。
                for (var id = 141; id < 172; ++id)
                    page.ViewModel.Results.Add(Item(id) with { AirDate = new DateOnly(2026, 5, 10) });
                await SettleAsync(root);
                Assert.Equal(15, rows.ItemsSourceView.Count);
                Assert.Null(rows.TryGetElement(14));
                Assert.InRange(Math.Abs(Top(Card()) - before), 0, 0.5);
                frame.Width = 820;
                await SettleAsync(root);
                Assert.Equal(18, rows.ItemsSourceView.Count);
                Assert.InRange(Math.Abs(viewer.VerticalOffset - offset), 0, 0.5);
                frame.Width = 1015;
                await SettleAsync(root);
                Assert.InRange(Math.Abs(Top(Card()) - before), 0, 0.5);

                var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
                var at = viewer.TransformToVisual(root).TransformPoint(new(160, 90));
                var trace = new List<double> { viewer.VerticalOffset };
                viewer.ViewChanged += (_, _) => trace.Add(viewer.VerticalOffset);
                mouse.InjectMouseInput([
                    new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)at.X, DeltaY = (int)at.Y },
                    new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120, TimeOffsetInMilliseconds = 1 },
                ]);
                await SettleAsync(root);
                Assert.True(viewer.VerticalOffset > offset + 15);
                Assert.All(trace.Zip(trace.Skip(1)), pair => Assert.True(pair.Second >= pair.First - 0.5));

                AnimeCard Card() => Descendants(rows.TryGetElement(3)).OfType<AnimeCard>()
                    .Single(c => c.IsLoaded && c.ActualWidth > 0 && c.Anime?.ID == images[16].Id);
                double Top(FrameworkElement item) => item.TransformToVisual(root).TransformPoint(default).Y;
            }
            finally
            {
                root.Children.Remove(frame);
                SetScale(root.XamlRoot!, 0);
                foreach (var image in images) image.Dispose();
            }
        }, visual == DesktopVisualStyle.Paper ? DesktopFontStyle.Serif : DesktopFontStyle.System);

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Fluent11, false)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    public Task ReturningTwiceAfterJumpingPastUnmeasuredRowsKeepsThePosterInPlace(DesktopVisualStyle style, bool catalog)
        => DesktopInteractionRenderTests.WithThemeAsync(style, false, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var tracking = new TrackingService(fixture.Factory);
            var drag = new DragDropService(tracking, new PersonalFeatureStateStore(fixture.Factory), NullLogger<DragDropService>.Instance);
            var images = Enumerable.Range(0, catalog ? 65 : 41).Select(_ => new CachedImage(false, 176, 252)).ToArray();
            var items = images.Select((image, index) => Item(image.Id) with
            {
                Title = $"灯塔 {100 + index}", CoverURL = image.Url, Score = 9.1 - index * .037,
                AirDate = new DateOnly(2026, 5, index % 7 + 1),
            }).ToList();
            Page page = catalog
                ? new PastSeasonPage(new Source { Seasonal = _ => Task.FromResult(items) }, new CacheService(fixture.Factory),
                    drag, tracking, fixture.Navigation, NullLogger<PastSeasonPage>.Instance)
                : new PersonSearchResultPage(new Credits(items.Select(a => new PersonWork(a.ID, a.Title, "配音", a.CoverURL, a.Score, a.AirDate)).ToList()),
                    tracking, drag, fixture.Navigation, NullLogger<PersonSearchResultPage>.Instance);
            var frame = new Frame { Content = page, Width = 1083, Height = 752,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            root.Children.Add(frame);
            try
            {
                SetScale(root.XamlRoot!, 1.25f);
                var viewer = (ScrollViewer)page.FindName(catalog ? "CatalogScroller" : "ResultScroller");
                if (page is PersonSearchResultPage works) await works.OnNavigatedToAsync(new ParticipantNameResult(105, "测试公司", "测试人员", null));
                await WaitForAsync(() => page.IsLoaded && viewer.ScrollableHeight > 1500);
                await SettleAsync(root);
                // 一次跳过尚未实现的行。保持 VerticalOffset 不变并不代表作品还在原位。
                viewer.ChangeView(null, catalog ? 2040 : 1380, null, true);
                await SettleAsync(root);
                var card = Cards().First(c => Top(c) > 1 && Top(c) + 100 < viewer.ViewportHeight && c.TransformToVisual(root).TransformPoint(default).X < 500);
                var id = card.Anime!.ID;
                var before = Top(card);
                var mouse = new DesktopTestMouse(root);
                for (var trip = 1; trip <= 2; trip++)
                {
                    mouse.Click(card, 50, 70);
                    Assert.Equal(typeof(AnimeDetailPage), fixture.Navigation.Page);
                    frame.Content = new Page();
                    await WaitForAsync(() => !page.IsLoaded);
                    frame.Content = page;
                    await WaitForAsync(() => page.IsLoaded);
                    await SettleAsync(root);
                    card = Cards().Single(c => c.Anime!.ID == id);
                    Assert.True(Math.Abs(Top(card) - before) <= 1, $"第 {trip} 次返回时，卡片顶部 {before:F1} → {Top(card):F1}");
                }

                IEnumerable<AnimeCard> Cards() => Descendants(viewer).OfType<AnimeCard>()
                    .Where(c => c.IsLoaded && c.ActualWidth > 0 && c.Anime != null);
                double Top(AnimeCard c) => c.TransformToVisual(viewer).TransformPoint(default).Y;
            }
            finally
            {
                root.Children.Remove(frame);
                SetScale(root.XamlRoot!, 0);
                foreach (var image in images) image.Dispose();
            }
        });

    private static async Task SettleAsync(Grid root)
    {
        // 等滚动和重复器完成后续的虚拟行高修正；只看第一次布局会漏掉回跳。
        for (var tick = 0; tick < 12; tick++)
        {
            root.UpdateLayout();
            await Task.Delay(16);
        }
    }

    private sealed class Credits(List<PersonWork> works) : IAnimeDataSource
    {
        public Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct) => Task.FromResult(works);
        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<(List<Anime>, int)> SearchByTagAsync(string tag, int offset, string sort, CancellationToken ct,
            string? airDateFrom = null, string? airDateTo = null) => throw new NotSupportedException();
        public Task<(List<Anime>, int, int)> SearchByKeywordAsync(string keyword, int offset, CancellationToken ct) => throw new NotSupportedException();
    }
}
