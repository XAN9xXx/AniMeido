using AniMeido.App.Services;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Reflection;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class DesktopRecommendationMotionTests
{
    [Theory]
    [InlineData("Fluent10")]
    [InlineData("Fluent11")]
    [InlineData("Paper")]
    public Task PagingRetargetsFromTheDisplayedPositionAndMovesOnlyTheWorkPreview(string style)
        => WithPageAsync(style, async (root, page, _) =>
        {
            var shelf = (ScrollViewer)page.FindName("CandidateScroll");
            var next = (Button)page.FindName("DesktopNextRecommendationButton");
            var previous = (Button)page.FindName("DesktopPreviousRecommendationButton");
            var preview = (StackPanel)page.FindName("SelectedPreviewContent");
            var cover = (Border)page.FindName("DesktopRecommendationCover");
            var stationary = new[] { "PageHeading", "DesktopRecommendationPager", "SelectedFollowButton", "TagPreferencesExpander" }
                .Select(name => (FrameworkElement)page.FindName(name)).ToArray();
            var positions = stationary.Select(element => element.TransformToVisual(root).TransformPoint(default)).ToArray();
            var start = shelf.HorizontalOffset;
            var originalTarget = Target(page);
            Invoke(next);
            root.UpdateLayout();
            Assert.Equal("9 / 18", ((TextBlock)page.FindName("DesktopRecommendationPageText")).Text);
            Assert.Equal(start, shelf.HorizontalOffset);
            var motion = Assert.IsType<CompositeTransform>(preview.RenderTransform);
            Assert.True(style switch
            {
                "Fluent10" => motion.ScaleX < 1 && motion.ScaleX == motion.ScaleY,
                "Fluent11" => motion.TranslateY > 0,
                _ => motion.TranslateX > 0 && preview.Opacity == 1,
            });
            Assert.IsType<CompositeTransform>(cover.RenderTransform);
            Assert.Equal(positions, stationary.Select(element => element.TransformToVisual(root).TransformPoint(default)));
            // 连续反向会经过原选项。先越过它的 1 像素就位范围，再验证改目标不会瞬移。
            await WaitForAsync(() => shelf.HorizontalOffset > Math.Max(start, originalTarget) + 1);
            var displayed = shelf.HorizontalOffset;
            Assert.True(displayed < Target(page) - 1);
            Invoke(next);
            Invoke(previous);
            Invoke(previous);
            Invoke(previous);
            Assert.Equal(7, page.ViewModel.SelectedItem?.Anime.ID);
            Assert.Same(motion, preview.RenderTransform);
            Assert.Equal(displayed, shelf.HorizontalOffset);
            var target = Target(page);
            Assert.True(target < start);
            var samples = new List<double>();
            shelf.ViewChanged += (_, _) => samples.Add(shelf.HorizontalOffset);
            await WaitForAsync(() => preview.RenderTransform == null && Math.Abs(shelf.HorizontalOffset - target) < 1);
            Assert.True(samples.Count(x => x > target + 1 && x < displayed - 1) >= 2);
            Assert.Null(cover.RenderTransform);
            Assert.Equal(1, preview.Opacity);
            Assert.Equal(1, cover.Opacity);
        });

    [Fact]
    public Task MotionDisabledMidFlightCompletesTheLatestSelectionImmediately()
        => WithPageAsync("Fluent11", async (_, page, enable) =>
        {
            var shelf = (ScrollViewer)page.FindName("CandidateScroll");
            var preview = (StackPanel)page.FindName("SelectedPreviewContent");
            var next = (Button)page.FindName("DesktopNextRecommendationButton");
            Invoke(next);
            Invoke(next);
            Assert.NotNull(preview.RenderTransform);
            enable(false);
            Assert.Null(preview.RenderTransform);
            Assert.Null(((Border)page.FindName("DesktopRecommendationCover")).RenderTransform);
            Assert.Equal(Target(page), shelf.HorizontalOffset, 0);
            Invoke((Button)page.FindName("DesktopPreviousRecommendationButton"));
            Assert.Null(preview.RenderTransform);
            Assert.Equal(Target(page), shelf.HorizontalOffset, 0);
            enable(true);
            await page.PendingTags;
            Assert.Null(preview.RenderTransform);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ShelfInputTakesOverAndSelectingACardDoesNotRecenterTheShelf(bool wheel)
        => WithPageAsync("Paper", async (root, page, _) =>
        {
            var outer = Find<ScrollViewer>((Grid)page.FindName("RecommendationsPanel"), _ => true);
            outer.ChangeView(null, outer.ScrollableHeight, null, true);
            root.UpdateLayout();
            var shelf = (ScrollViewer)page.FindName("CandidateScroll");
            var preview = (StackPanel)page.FindName("SelectedPreviewContent");
            var card = Assert.IsType<AnimeCard>(((ItemsRepeater)page.FindName("RecommendationCandidates")).TryGetElement(5));
            var start = shelf.HorizontalOffset;
            Assert.Equal(5 * 136 + 4, card.TransformToVisual(shelf).TransformPoint(default).X + start, 0);
            var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
            var point = card.TransformToVisual(root).TransformPoint(new(40, 40));
            mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)point.X, DeltaY = (int)point.Y }]);
            Invoke((Button)page.FindName("DesktopNextRecommendationButton"));
            mouse.InjectMouseInput([new()
            {
                MouseOptions = wheel ? InjectedInputMouseOptions.Wheel : InjectedInputMouseOptions.LeftDown,
                DeltaY = wheel ? 120 : 0,
            }]);
            await WaitForAsync(() => preview.RenderTransform == null);
            if (wheel)
            {
                await WaitForAsync(() => shelf.HorizontalOffset < start - 100);
                return;
            }
            Assert.Equal(start, shelf.HorizontalOffset);
            mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.LeftUp }]);
            Assert.Equal(6, page.ViewModel.SelectedItem?.Anime.ID);
            Assert.True(Assert.IsType<CompositeTransform>(preview.RenderTransform).TranslateX < 0);
            await WaitForAsync(() => preview.RenderTransform == null);
            Assert.Equal(start, shelf.HorizontalOffset);
            mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.LeftDown },
                new() { MouseOptions = InjectedInputMouseOptions.LeftUp }]);
            Assert.Null(preview.RenderTransform);
        });

    [Fact]
    public Task PagingAndWheelInputReplaceEachOthersPendingTarget()
        => WithPageAsync("Fluent11", async (root, page, enable) =>
        {
            var outer = Find<ScrollViewer>((Grid)page.FindName("RecommendationsPanel"), _ => true);
            outer.ChangeView(null, outer.ScrollableHeight, null, true);
            root.UpdateLayout();
            var shelf = (ScrollViewer)page.FindName("CandidateScroll");
            var mouse = Assert.IsType<InputInjector>(InputInjector.TryCreate(root));
            var point = shelf.TransformToVisual(root).TransformPoint(new(260, 40));
            mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)point.X, DeltaY = (int)point.Y }]);
            var start = shelf.HorizontalOffset;
            mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120 },
                new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = -120 }]);
            await WaitForAsync(() => shelf.HorizontalOffset > start + 1);
            var displayed = shelf.HorizontalOffset;
            var next = (Button)page.FindName("DesktopNextRecommendationButton");
            Invoke(next);
            Invoke(next);
            Assert.Equal(displayed, shelf.HorizontalOffset);
            mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.Wheel, DeltaY = 120 }]);
            enable(false);
            Assert.Equal(displayed - 120, shelf.HorizontalOffset, 0);
            await Task.Delay(300);
            Assert.Equal(displayed - 120, shelf.HorizontalOffset, 0);
            Assert.Equal(10, page.ViewModel.SelectedItem?.Anime.ID);
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task PreviewPagingKeepsOneDecodedCoverUntilTheNewSelectionCanPaint(DesktopVisualStyle visual)
        => DesktopInteractionRenderTests.WithThemeAsync(visual, false, async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await using var first = new DesktopManagedImageLifetimeTests.CachedImage(false, 176, 264);
            await using var second = new DesktopManagedImageLifetimeTests.CachedImage(false, 176, 264);
            var state = State(2);
            state.Snapshot = state.Snapshot! with
            {
                Items = state.Snapshot.Items.Zip(new[] { first, second }, (item, cover) =>
                    item with { Anime = Item(cover.Id) with { CoverURL = cover.Url } }).ToArray(),
            };
            var page = fixture.Recommendation(new Source(), state);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var feature = (Grid)page.FindName("DesktopRecommendationFeature");
                var image = (Image)page.FindName("PreviewCover");
                var original = feature.Children.Count;
                await WaitForAsync(() => image.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 });
                var before = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(feature);
                Assert.True(before > 12_000);
                Invoke((Button)page.FindName("DesktopNextRecommendationButton"));
                Assert.Equal(second.Id, page.ViewModel.SelectedItem?.Anime.ID);
                root.UpdateLayout();
                var after = await DesktopManagedImageLifetimeTests.CachedImage.BluePixelsAsync(feature);
                Assert.True(after > before * .75, $"推荐切换首帧封面 {before} → {after}");
                await WaitForAsync(() => feature.Children.Count == original
                    && image.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 } bitmap
                    && bitmap.UriSource == new Uri(second.Path));
                Invoke((Button)page.FindName("DesktopPreviousRecommendationButton"));
                page.ViewModel.SelectedItem = null;
                Assert.Equal(Visibility.Collapsed, ((Border)page.FindName("PreviewPanel")).Visibility);
                Assert.Equal(original, feature.Children.Count);
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingTags;
                await page.PendingPrefetch;
            }
        });

    [Fact]
    public Task PagingAtTheEndsClampsTheShelfAndClearingTheSelectionHidesTheWholePreview()
        => WithPageAsync("Paper", async (_, page, enable) =>
        {
            var shelf = (ScrollViewer)page.FindName("CandidateScroll");
            var next = (Button)page.FindName("DesktopNextRecommendationButton");
            var previous = (Button)page.FindName("DesktopPreviousRecommendationButton");
            var preview = (StackPanel)page.FindName("SelectedPreviewContent");
            page.ViewModel.SelectedItem = page.ViewModel.Items[1];
            Invoke(previous);
            enable(false);
            Assert.False(previous.IsEnabled);
            Assert.Equal(0, shelf.HorizontalOffset);
            page.ViewModel.SelectedItem = page.ViewModel.Items[^2];
            Invoke(next);
            Assert.False(next.IsEnabled);
            Assert.Equal(shelf.ScrollableWidth, shelf.HorizontalOffset);
            enable(true);
            Invoke(previous);
            Assert.NotNull(preview.RenderTransform);
            page.ViewModel.SelectedItem = null;
            Assert.Null(preview.RenderTransform);
            Assert.Equal(Visibility.Collapsed, preview.Visibility);
            Assert.Equal(Visibility.Collapsed, ((Border)page.FindName("PreviewPanel")).Visibility);
            await page.PendingTags;
        });

    [Fact]
    public Task SectionChangesAndReturnKeepTheVisibleOffsetWithoutReplayingSelection()
        => WithPageAsync("Fluent10", async (root, page, _) =>
        {
            var shelf = (ScrollViewer)page.FindName("CandidateScroll");
            var preview = (StackPanel)page.FindName("SelectedPreviewContent");
            var next = (Button)page.FindName("DesktopNextRecommendationButton");
            var start = shelf.HorizontalOffset;
            Invoke(next);
            await WaitForAsync(() => shelf.HorizontalOffset > start + 1);
            var displayed = shelf.HorizontalOffset;
            var current = Assert.IsType<CompositeTransform>(preview.RenderTransform);
            page.ShowSection("recommendations");
            Assert.Same(current, preview.RenderTransform);
            page.ShowSection("profile");
            Assert.Null(preview.RenderTransform);
            page.ShowSection("recommendations");
            await WaitForAsync(() => ((Grid)page.FindName("SectionBody")).RenderTransform == null);
            Assert.Equal(displayed, shelf.HorizontalOffset, 0);
            Invoke(next);
            Assert.NotNull(preview.RenderTransform);
            await DetachAsync(root, page);
            Assert.Null(preview.RenderTransform);
            await AttachAsync(root, page);
            await page.PendingActivation;
            root.UpdateLayout();
            await WaitForAsync(() => Math.Abs(shelf.HorizontalOffset - displayed) < 1);
            Assert.Null(preview.RenderTransform);
            page.ViewModel.SelectedItem = page.ViewModel.Items[3];
            Assert.Null(preview.RenderTransform);
            Assert.Equal(displayed, shelf.HorizontalOffset, 0);
        });

    [Theory]
    [InlineData("Fluent10", "暂时跳过", false)]
    [InlineData("Fluent11", "暂时跳过", false)]
    [InlineData("Paper", "暂时跳过", true)]
    [InlineData("Fluent10", "不再推荐", true)]
    [InlineData("Fluent11", "不再推荐", false)]
    [InlineData("Paper", "不再推荐", true)]
    [InlineData("Fluent10", "不感兴趣", false)]
    [InlineData("Fluent11", "不感兴趣", true)]
    [InlineData("Paper", "不感兴趣", false)]
    public Task RemovingTheCurrentWorkMovesItsReplacementOnTheSelectionFrame(string style, string action, bool last)
        => WithPageAsync(style, async (root, page, _) =>
        {
            if (last) page.ViewModel.SelectedItem = page.ViewModel.Items[^1];
            var preview = (StackPanel)page.FindName("SelectedPreviewContent");
            var cover = (Border)page.FindName("DesktopRecommendationCover");
            var shelf = (ScrollViewer)page.FindName("CandidateScroll");
            var offset = shelf.HorizontalOffset;
            CompositeTransform? textOnChange = null;
            CompositeTransform? coverOnChange = null;
            page.ViewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(page.ViewModel.SelectedItem)) return;
                textOnChange = preview.RenderTransform as CompositeTransform;
                coverOnChange = cover.RenderTransform as CompositeTransform;
            };
            var button = Find<Button>(page, b => Equals(b.Content, action));
            Invoke(button);
            if (action == "不感兴趣")
            {
                ContentDialog? dialog = null;
                await WaitForAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                    .Select(popup => popup.Child).OfType<ContentDialog>().FirstOrDefault(d => d.IsLoaded)) != null);
                Assert.Null(preview.RenderTransform);
                Invoke(Find<Button>(dialog!, b => b.Name == "PrimaryButton"));
            }
            await page.PendingOperation;
            Assert.Equal(last ? 17 : 9, page.ViewModel.SelectedItem?.Anime.ID);
            Assert.NotNull(textOnChange);
            Assert.NotNull(coverOnChange);
            if (style == "Paper")
            {
                Assert.Equal(last ? -1 : 1, Math.Sign(textOnChange!.TranslateX));
                Assert.Equal(last ? -1 : 1, Math.Sign(coverOnChange!.TranslateX));
            }
            Assert.Equal(offset, shelf.HorizontalOffset);
            if (action == "暂时跳过")
            {
                var moving = preview.RenderTransform;
                Invoke(button);
                Assert.Same(moving, preview.RenderTransform);
            }
            await WaitForAsync(() => preview.RenderTransform == null && cover.RenderTransform == null);
        });

    [Theory]
    [InlineData("select")]
    [InlineData("reselect")]
    [InlineData("section")]
    [InlineData("disable")]
    [InlineData("unload")]
    public Task DelayedRemovalDoesNotReplayAfterTheUserMovesOn(string interruption)
        => WithPageAsync("Paper", async (root, page, enable, fixture) =>
        {
            var preview = (StackPanel)page.FindName("SelectedPreviewContent");
            var gate = (SemaphoreSlim)typeof(RecommendationService)
                .GetField("_personalWriteGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Recommendations)!;
            await gate.WaitAsync();
            try
            {
                Invoke((Button)page.FindName("HideSelectedButton"));
                Assert.False(page.PendingOperation.IsCompleted);
                Assert.Null(preview.RenderTransform);
                if (interruption is "select" or "reselect")
                {
                    Invoke((Button)page.FindName("DesktopNextRecommendationButton"));
                    if (interruption == "reselect") Invoke((Button)page.FindName("DesktopPreviousRecommendationButton"));
                    await WaitForAsync(() => preview.RenderTransform == null);
                }
                else if (interruption == "section")
                {
                    page.ShowSection("profile");
                    page.ShowSection("recommendations");
                }
                else if (interruption == "unload")
                {
                    await DetachAsync(root, page);
                    await AttachAsync(root, page);
                }
                else { enable(false); enable(true); }
            }
            finally { gate.Release(); }
            await page.PendingOperation;
            await page.PendingActivation;
            Assert.DoesNotContain(page.ViewModel.Items, item => item.Anime.ID == 8);
            if (interruption == "select") Assert.Equal(9, page.ViewModel.SelectedItem?.Anime.ID);
            Assert.Null(preview.RenderTransform);
            Assert.Null(((Border)page.FindName("DesktopRecommendationCover")).RenderTransform);
        });

    [Fact]
    public Task FailedRemovalKeepsTheCurrentPreviewStill()
        => WithPageAsync("Fluent11", async (_, page, _, fixture) =>
        {
            using var connection = await fixture.Factory.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_hidden BEFORE INSERT ON recommendation_hidden_anime BEGIN SELECT RAISE(ABORT, 'fixture save rejected'); END";
            await command.ExecuteNonQueryAsync();
            Invoke((Button)page.FindName("HideSelectedButton"));
            await page.PendingOperation;
            Assert.True(page.ViewModel.HasError);
            Assert.Equal(8, page.ViewModel.SelectedItem?.Anime.ID);
            Assert.Null(((StackPanel)page.FindName("SelectedPreviewContent")).RenderTransform);
        });

    [Fact]
    public Task DisabledMotionAndRemovingTheOnlyWorkDoNotAnimate()
        => WithPageAsync("Fluent10", (_, page, enable, _) =>
        {
            var skip = Find<Button>(page, b => Equals(b.Content, "暂时跳过"));
            var preview = (StackPanel)page.FindName("SelectedPreviewContent");
            enable(false);
            Invoke(skip);
            Assert.Single(page.ViewModel.Items);
            Assert.Null(preview.RenderTransform);
            enable(true);
            Invoke(skip);
            Assert.Null(page.ViewModel.SelectedItem);
            Assert.Null(preview.RenderTransform);
            Assert.Equal(Visibility.Collapsed, ((Border)page.FindName("PreviewPanel")).Visibility);
            return Task.CompletedTask;
        }, count: 2);

    private static double Target(RecommendationPage page)
    {
        var shelf = (ScrollViewer)page.FindName("CandidateScroll");
        return page.ViewModel.Items.IndexOf(page.ViewModel.SelectedItem!) * 136 - shelf.ViewportWidth / 2;
    }

    private static Task WithPageAsync(string style, Func<Grid, RecommendationPage, Action<bool>, Task> test)
        => WithPageAsync(style, (root, page, enable, _) => test(root, page, enable));

    private static Task WithPageAsync(string style, Func<Grid, RecommendationPage, Action<bool>, Fixture, Task> test, int count = 18)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style });
            var enabled = true;
            await using var theme = new ThemeService(store, null, () => enabled);
            await theme.InitializeThemeAsync(root);
            var state = State(count);
            if (count == 18)
            {
                state.SelectedAnimeId = 8;
                state.VerticalOffset = 486;
            }
            var initialOffset = state.VerticalOffset;
            var page = fixture.Recommendation(new Source(), state);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                var shelf = (ScrollViewer)page.FindName("CandidateScroll");
                await WaitForAsync(() => Math.Abs(shelf.HorizontalOffset - initialOffset) < 1);
                Assert.Null(((StackPanel)page.FindName("SelectedPreviewContent")).RenderTransform);
                await test(root, page, value => { enabled = value; theme.RefreshSystemMotionPreference(); }, fixture);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; await page.PendingPrefetch; }
        });
}
