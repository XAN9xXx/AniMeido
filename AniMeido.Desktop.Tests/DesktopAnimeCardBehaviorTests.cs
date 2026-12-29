using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopAnimeCardBehaviorTests
{
    [Fact]
    public Task RecycledCardShowsTheProgressRingOnlyForAnExplicitRetry()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            // 两个地址都由图片下载器在本地拒绝，首次取图和手动重试都会回到可重试状态。
            using var first = new CachedImage(false, ready: false);
            using var next = new CachedImage(false, ready: false);
            var card = new AnimeCard { Anime = Example(first.Id, "上一部") with { CoverURL = first.Url }, Width = 180 };
            root.Children.Add(card);
            try
            {
                await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(card)
                    .OfType<Button>().Any(button => button.Name == "RetryButton" && button.Visibility == Visibility.Visible));
                var ring = (ProgressRing)card.FindName("RetryRing");
                Assert.Same(Application.Current.Resources["DesktopAccentBrush"], ring.Foreground);
                var alternate = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);
                Application.Current.Resources["DesktopAccentBrush"] = alternate;
                card.RefreshAppearance();
                Assert.Same(alternate, ring.Foreground);
                var retry = (Button)card.FindName("RetryButton");
                var started = 0;
                var token = ring.RegisterPropertyChangedCallback(ProgressRing.IsActiveProperty, (_, _) =>
                {
                    if (ring.IsActive) started++;
                });
                try
                {
                    card.Anime = Example(next.Id, "下一部") with { CoverURL = next.Url };
                    await UnoVisualEvidence.WaitForAsync(() => retry.Visibility == Visibility.Visible && retry.ActualWidth > 0);
                    Assert.Equal(0, started);
                    new DesktopTestMouse(root).Click(retry);
                    await UnoVisualEvidence.WaitForAsync(() => started == 1 && retry.Visibility == Visibility.Visible);
                    Assert.False(ring.IsActive);
                }
                finally { ring.UnregisterPropertyChangedCallback(ProgressRing.IsActiveProperty, token); }
            }
            finally { root.Children.Remove(card); }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task CachedCardBuildsActionsWithTheCurrentStatusOnlyOnFirstInteraction()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            using var entry = new CachedImage(false, 180, 270);
            var card = new AnimeCard { Anime = Example(entry.Id, "已缓存") with { CoverURL = entry.Url }, Width = 180, Height = 338 };
            var mouse = new DesktopTestMouse(root);
            mouse.MoveTo(root, 5, 5);
            root.Children.Add(card);
            try
            {
                await UnoVisualEvidence.WaitForAsync(() => ((Image)card.FindName("CoverImage")).Source
                    is Microsoft.UI.Xaml.Media.Imaging.BitmapSource { PixelWidth: > 0 });
                bool Has(string name) => UnoVisualEvidence.Descendants(card).OfType<FrameworkElement>().Any(e => e.Name == name);
                Assert.False(Has("RetryRing"));
                Assert.False(Has("WatchActionButton"));
                card.ShowQuickActions = true;
                card.TrackingStatus = AnimeTrackingStatus.Watching;
                Assert.False(Has("WatchActionButton"));
                mouse.MoveTo(card, 72, 32);
                await UnoVisualEvidence.WaitForAsync(() => Has("WatchActionButton"));
                var watch = (Button)card.FindName("WatchActionButton");
                Assert.Equal("追番中 ✓", watch.Content);
                Assert.Same(Application.Current.Resources["DesktopButtonStyle"], watch.Style);
                card.ShowQuickActions = false;
                Assert.Equal(Visibility.Collapsed, ((Grid)card.FindName("QuickActions")).Visibility);
                mouse.MoveTo(root, 5, 5);
                card.ShowWatchAction = false;
                card.TrackingStatus = AnimeTrackingStatus.Following;
                card.ShowQuickActions = true;
                Assert.True(card.Focus(FocusState.Keyboard));
                await UnoVisualEvidence.WaitForAsync(() => ((Grid)card.FindName("QuickActions")).IsHitTestVisible);
                Assert.Same(watch, card.FindName("WatchActionButton"));
                Assert.Equal(Visibility.Collapsed, watch.Visibility);
                var follow = (Button)card.FindName("FollowActionButton");
                Assert.Equal("关注中 ✓", follow.Content);
                Assert.Equal(2, Grid.GetColumnSpan(follow));
            }
            finally { root.Children.Remove(card); }
        });

    [Fact]
    public Task RecyclingAcrossTheScoreThresholdChangesBothBrushesAndRestoresTheAccent()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var high = Example(1, "高分") with { Score = 7.5 };
            var card = new AnimeCard { Anime = high };
            root.Children.Add(card);
            await UnoVisualEvidence.WaitForAsync(() => card.IsLoaded);

            var resources = Application.Current.Resources;
            var badge = (Border)card.FindName("ScoreBadge");
            var score = Text(card, "ScoreText");
            Assert.Same(resources["DesktopAccentBrush"], badge.Background);
            Assert.Same(resources["DesktopOnAccentBrush"], score.Foreground);
            Assert.Equal("7.5", score.Text);

            card.Anime = Example(2, "低分") with { Score = 7.4 };
            var dark = Assert.IsType<SolidColorBrush>(badge.Background);
            Assert.Equal(Microsoft.UI.Colors.Black, dark.Color);
            Assert.Equal(.65, dark.Opacity, 4);
            Assert.Same(resources["SystemControlForegroundChromeWhiteBrush"], score.Foreground);
            Assert.Equal("7.4", score.Text);

            card.Anime = high;
            Assert.Same(resources["DesktopAccentBrush"], badge.Background);
            Assert.Same(resources["DesktopOnAccentBrush"], score.Foreground);
        });

    [Theory]
    [InlineData(AnimeCardDisplayMode.Poster)]
    [InlineData(AnimeCardDisplayMode.Compact)]
    [InlineData(AnimeCardDisplayMode.Detailed)]
    public Task ParentWrapperDoesNotReplaceTheCardsAnimeOrCaption(AnimeCardDisplayMode mode)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var anime = Example(1, "桐山零和3月的狮子");
            var wrapper = new Grid { DataContext = new { Title = "外层行数据" } };
            var card = new AnimeCard { Anime = anime, DisplayMode = mode, CardWidth = 150, Width = mode == AnimeCardDisplayMode.Detailed ? 520 : 150 };
            wrapper.Children.Add(card);
            root.Children.Add(wrapper);
            var cover = (Grid)card.FindName("CoverHost");
            await UnoVisualEvidence.WaitForAsync(() => card.IsLoaded && cover.ActualHeight > 0);
            root.UpdateLayout();

            Assert.Equal(mode == AnimeCardDisplayMode.Detailed ? (130d, 195d) : (150d, 225d), (cover.Width, cover.Height));
            Assert.Same(wrapper.DataContext, card.DataContext);
            Assert.Same(anime, card.Anime);
            Assert.Equal(anime.Title, Text(card, "TitleText").Text);
            if (mode == AnimeCardDisplayMode.Detailed)
            {
                Assert.Equal(anime.Title, Text(card, "DetailedTitle").Text);
                Assert.Equal(anime.Description, Text(card, "DescriptionText").Text);
            }
            else
                Assert.DoesNotContain(UnoVisualEvidence.Descendants(card), e => e is FrameworkElement { Name: "DescriptionText" });
            var caption = Text(card, mode == AnimeCardDisplayMode.Detailed ? "DetailedTitle" : "TitleText");
            Assert.True(caption.ActualWidth > 0);
            Assert.True(caption.ActualHeight > 0);
            Assert.True(((SolidColorBrush)caption.Foreground).Color.A > 0);

            wrapper.DataContext = new { Title = "另一个外层对象" };
            Assert.Same(wrapper.DataContext, card.DataContext);
            Assert.Equal(anime.Title, caption.Text);
            card.DisplayMode = AnimeCardDisplayMode.Detailed;
            root.UpdateLayout();
            Assert.Equal((130d, 195d), (cover.Width, cover.Height));
            Assert.Equal(anime.Title, Text(card, "DetailedTitle").Text);
            Assert.Equal(anime.Description, Text(card, "DescriptionText").Text);
        });

    [Fact]
    public Task RecyclingUpdatesEveryTextFieldAndClearsTheRemovedAnime()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var first = Example(1, "第一部");
            var second = Example(2, "第二部") with { Description = "新的简介", Score = 6.2, AirDate = new DateOnly(2026, 2, 3) };
            var card = new AnimeCard { Anime = first, DisplayMode = AnimeCardDisplayMode.Detailed, Width = 520 };
            root.Children.Add(card);
            await UnoVisualEvidence.WaitForAsync(() => card.IsLoaded);
            card.Anime = second;
            Assert.Equal(second.Title, Text(card, "TitleText").Text);
            Assert.Equal(second.Title, Text(card, "DetailedTitle").Text);
            Assert.Equal(second.Description, Text(card, "DescriptionText").Text);
            Assert.Equal("6.2", Text(card, "DetailedScore").Text);
            Assert.Contains(second.AirDate.Value.ToString(), Text(card, "DetailedMetadata").Text);

            card.Anime = null;
            Assert.Empty(Text(card, "TitleText").Text);
            Assert.Empty(Text(card, "DescriptionText").Text);
            Assert.Empty(Text(card, "DetailedScore").Text);
            Assert.False(((ProgressRing)card.FindName("RetryRing")).IsActive);
        });

    [Fact]
    public Task PendingTrackingKeepsButtonsPresentAndRestoresTheirOpacity()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var card = new AnimeCard { Anime = Example(1, "番剧"), ShowQuickActions = true };
            root.Children.Add(card);
            await UnoVisualEvidence.WaitForAsync(() => card.IsLoaded);
            Assert.True(card.Focus(FocusState.Keyboard));
            await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(card)
                .OfType<Grid>().Any(grid => grid.Name == "QuickActions" && grid.IsHitTestVisible));
            var watch = (Button)card.FindName("WatchActionButton");
            var follow = (Button)card.FindName("FollowActionButton");
            card.IsTrackingActionPending = true;
            Assert.True(watch.IsEnabled && follow.IsEnabled);
            Assert.Equal(.55, watch.Opacity);
            Assert.Equal(.55, follow.Opacity);
            card.IsTrackingActionPending = false;
            Assert.Equal(1, watch.Opacity);
            Assert.Equal(1, follow.Opacity);
        });

    private static TextBlock Text(AnimeCard card, string name) => (TextBlock)card.FindName(name);
    private static Anime Example(int id, string title) => new(id, title, null, [], new DateOnly(2026, 1, 1), null,
        "用于检查卡片文字的合成简介。", 2026, 1, Score: 8.7);
}
