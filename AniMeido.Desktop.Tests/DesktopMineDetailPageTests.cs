using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Data.Sqlite;
using System.Reflection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopMineDetailPageTests
{
    [Theory]
    [InlineData(720)]
    [InlineData(1140)]
    public Task MusicIsLastBelowTheCastAndDisappearsWhenTheNextWorkHasNone(int width)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var local = Environment.GetEnvironmentVariable("ANIMEIDO_TEST_MUSIC_API");
            var client = local == null ? new HttpClient(new MusicResponses()) { BaseAddress = new Uri("http://localhost") }
                : new HttpClient { BaseAddress = new Uri(local) };
            Assert.True(client.BaseAddress!.IsLoopback);
            var page = fixture.Details(new Source(), client);
            page.Width = width;
            await page.OnNavigatedToAsync(15634);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                root.UpdateLayout();
                var music = Assert.IsType<StackPanel>(page.FindName("MusicSection"));
                Assert.Equal(Visibility.Visible, music.Visibility);
                var cast = (StackPanel)page.FindName("CharacterSection");
                var parent = Assert.IsType<StackPanel>(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(music));
                Assert.Same(cast, parent.Children.First());
                Assert.Same(music, parent.Children.Last());
                var labels = UnoVisualEvidence.Descendants(music).OfType<TextBlock>().Select(x => x.Text).ToList();
                Assert.Contains("勇者", labels);
                Assert.True(labels.IndexOf("片头曲") >= 0 && labels.IndexOf("片头曲") < labels.IndexOf("片尾曲")
                    && labels.IndexOf("片尾曲") < labels.IndexOf("原声带"));
                if (local is null)
                {
                    var controls = UnoVisualEvidence.Descendants(music).ToArray();
                    var expander = Assert.Single(controls.OfType<Expander>(), e => e.Visibility == Visibility.Visible);
                    Assert.False(expander.IsExpanded);
                    expander.StartBringIntoView();
                    expander.IsExpanded = true;
                    await UnoVisualEvidence.WaitForAsync(() =>
                    {
                        root.UpdateLayout();
                        return UnoVisualEvidence.Descendants(expander).OfType<TextBlock>().Any(t => t.Text.Contains("Blue whistle"));
                    });
                    expander.IsExpanded = false;
                    Assert.False(expander.IsExpanded);
                    var link = Assert.Single(controls.OfType<HyperlinkButton>());
                    Assert.Equal("在 Spotify 收听", link.Content);
                    Assert.Equal("https://open.spotify.com/album/4jNxD5LWmUuwF72qG8Ekfx", link.NavigateUri.AbsoluteUri);
                }
                var scroll = (ScrollViewer)page.FindName("ContentScrollViewer");
                scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                await UnoVisualEvidence.CaptureAsync(page, "detail-music", $"music-{width}");
                await page.OnNavigatedToAsync(1);
                Assert.Equal(Visibility.Collapsed, music.Visibility);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    private sealed class MusicResponses : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath.EndsWith("/15634", StringComparison.Ordinal)
                ? """{"data":{"id":15634,"musicReleases":[{"relation":"opening","title":"勇者","releaseDate":"2023-12"},{"relation":"ending","title":"Anytime Anywhere"},{"relation":"soundtrack","title":"原声专辑","tracks":[{"title":"Blue whistle","disc":1,"position":2}],"listenLinks":[{"platform":"spotify","url":"https://open.spotify.com/album/4jNxD5LWmUuwF72qG8Ekfx"},{"platform":"spotify","url":"https://example.org/not-music"}]}]}}"""
                : """{"data":{"id":1}}""";
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };
            response.Headers.Add("X-Data-Version", "fixture-v1");
            return Task.FromResult(response);
        }
    }

    [Fact]
    public Task MineMovesTheSelectedStatusOrTagsAfterItsRead()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            Application.Current.Resources["DesktopSectionMotionStyle"] = "Paper";
            var page = fixture.Mine(new Source());
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var host = (Grid)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent((Grid)page.FindName("TagsPanel"));
                Invoke((Button)page.FindName("TagsNavButton")); await page.PendingRead;
                var t = Assert.IsType<Microsoft.UI.Xaml.Media.CompositeTransform>(host.RenderTransform);
                Assert.True(t.TranslateX > 0);
                Invoke((Button)page.FindName("TagsNavButton")); await page.PendingRead;
                Assert.Same(t, host.RenderTransform);
                var status = Find<Button>(page, b => b.Tag is TrackingStatusSection);
                Invoke(status); await page.PendingRead;
                Assert.True(((Microsoft.UI.Xaml.Media.CompositeTransform)host.RenderTransform).TranslateX < 0);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(AniMeido.App.Services.DesktopVisualStyle.Fluent10)]
    [InlineData(AniMeido.App.Services.DesktopVisualStyle.Fluent11)]
    [InlineData(AniMeido.App.Services.DesktopVisualStyle.Paper)]
    public Task TagFavoritesUseStateFeedbackWithoutAContextPopupAndKeepKeyboardAccess(AniMeido.App.Services.DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new AniMeido.App.Services.DesktopSettingsStore(fixture);
            await store.SaveAsync(new AniMeido.App.Services.DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Dark" });
            await using var theme = new AniMeido.App.Services.ThemeService(store);
            await theme.InitializeThemeAsync(root);
            var page = fixture.Details(new Source { Tags = (_, _) => Task.FromResult(new List<Tag> { new("旅行") }) });
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var tags = (Panel)page.FindName("TagContainer");
                var button = Find<Button>(tags, item => item.Tag as string == "旅行");
                Assert.Null(button.ContextFlyout);
                Assert.True(button.IsTabStop);
                Assert.Equal(Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden, button.KeyboardAcceleratorPlacementMode);
                Assert.Equal(2, button.KeyboardAccelerators.Count);
                Assert.All(button.KeyboardAccelerators, shortcut => Assert.Same(button, shortcut.ScopeOwner));
                root.UpdateLayout(); await Task.Delay(20);
                Assert.True(button.Focus(FocusState.Keyboard));
                await page.ToggleSavedTagAsync("旅行");
                root.UpdateLayout(); await Task.Delay(20);
                Assert.Same(button, Find<Button>(tags, item => item.Tag as string == "旅行"));
                Assert.Equal(FocusState.Keyboard, button.FocusState);
                Assert.Equal("已收藏", Microsoft.UI.Xaml.Automation.AutomationProperties.GetItemStatus(button));
                Assert.Same(Application.Current.Resources["DesktopButtonStyle"], button.Style);
                Assert.Same(Application.Current.Resources["DesktopSelectedBrush"], button.Background);
                Assert.Same(Application.Current.Resources["DesktopAccentBrush"], button.BorderBrush);
                Invoke(button);
                Assert.Equal(typeof(TagSearchResultPage), fixture.Navigation.Page);
                Assert.Equal("旅行", fixture.Navigation.Parameter);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task DetailReleasesItsReadingSurfaceBeforeSupplementaryDataFinishes()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var main = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cast = new TaskCompletionSource<List<CharacterRole>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Details(new Source { Detail = (_, _) => main.Task, Characters = (_, _) => cast.Task });
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page);
                var overlay = (Grid)page.FindName("LoadingOverlay");
                var body = (ScrollViewer)page.FindName("ContentScrollViewer");
                var tracking = (Button)page.FindName("DesktopTrackingButton");
                await UnoVisualEvidence.WaitForAsync(() => overlay.Visibility == Visibility.Visible);
                main.SetResult(Item(1));
                await UnoVisualEvidence.WaitForAsync(() => body.Visibility == Visibility.Visible);
                Assert.False(overlay.Visibility == Visibility.Visible && overlay.IsHitTestVisible);
                Assert.False(tracking.IsEnabled);
                Assert.False(page.PendingActivation.IsCompleted);
                cast.SetResult([]);
                await page.PendingActivation;
                Assert.True(tracking.IsEnabled);
            }
            finally
            {
                main.TrySetResult(null); cast.TrySetResult([]);
                await DetachAsync(root, page); await page.PendingActivation; await page.PendingOperation;
            }
        });

    [Fact]
    public Task DetailsDeferNavigationUntilAttached()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source();
            var page = fixture.Details(source);
            await page.OnNavigatedToAsync(1);
            Assert.Equal(0, source.DetailCalls);
            Assert.Null(page.ViewModel.AnimeDetail);
        });

    [Fact]
    public Task DetailsDiscardOldWorkAndTagsWhenNavigationChangesDuringARead()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var delayed = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new Source { Detail = (id, _) => id == 1 ? delayed.Task : Task.FromResult<Anime?>(Item(id)) };
            var page = fixture.Details(source);
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page);
                var previous = page.PendingActivation;
                await page.OnNavigatedToAsync(2);
                delayed.SetResult(Item(1));
                await previous;
                Assert.Equal(2, page.ViewModel.AnimeDetail?.ID);
                Assert.Equal(Visibility.Collapsed, ((Button)page.FindName("OnlinePlayButton")).Visibility);
                Assert.False(page.ViewModel.IsLoading);
                Assert.True(page.ViewModel.HasRatingData);
                Assert.Equal(2, page.ViewModel.RatingRows.Count);
            }
            finally { delayed.TrySetResult(null); await DetachAsync(root, page); await page.PendingActivation; await page.PendingOperation; }
        });

    [Fact]
    public Task DetachedDetailReloadsCurrentWorkAfterTheOldRequestFinishes()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var delayed = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var source = new Source { Detail = (id, _) => ++calls == 1 ? delayed.Task : Task.FromResult<Anime?>(Item(id) with { Title = "返回后的资料" }) };
            var page = fixture.Details(source);
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page);
                var previous = page.PendingActivation;
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await page.PendingActivation;
                delayed.SetResult(Item(1) with { Title = "离页前的旧资料" });
                await previous;
                Assert.Equal("返回后的资料", page.ViewModel.AnimeDetail?.Title);
                Assert.False(page.ViewModel.IsLoading);
            }
            finally { delayed.TrySetResult(null); await DetachAsync(root, page); await page.PendingActivation; await page.PendingOperation; }
        });

    [Fact]
    public Task MineKeepsSingleAndBatchChangesInOneQueueAndReturnsAfterBothCommit()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var tracking = new TrackingService(fixture.Factory);
            await tracking.SetStatusAsync(1, AnimeTrackingStatus.Watching);
            await tracking.SetStatusAsync(2, AnimeTrackingStatus.Watching);
            var page = fixture.Mine(new Source());
            await AttachAsync(root, page);
            await page.PendingActivation;
            var entries = page.ViewModel.Entries.ToArray();
            Assert.Equal(2, entries.Length);
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                _ = page.ChangeEntriesAsync([entries[0]], AnimeTrackingStatus.PlanToWatch);
                _ = page.ChangeEntriesAsync(entries, AnimeTrackingStatus.Completed);
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingOperation;
                await page.PendingActivation;
                Assert.Equal(AnimeTrackingStatus.Completed, await tracking.GetStatusAsync(1));
                Assert.Equal(AnimeTrackingStatus.Completed, await tracking.GetStatusAsync(2));
                Assert.Empty(page.ViewModel.Entries);
            }
            finally { await DetachAsync(root, page); await page.PendingRead; }
        });

    [Fact]
    public Task SavedTagSelectionAndRemovalHaveIndependentKeyboardTargets()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var saved = new SavedTagService(fixture.Factory);
            await saved.SaveTagAsync("科幻");
            await saved.SaveTagAsync("旅行");
            var page = fixture.Mine(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Invoke((Button)page.FindName("TagsNavButton"));
                await page.PendingRead;
                root.UpdateLayout();
                var target = page.ViewModel.TagList.First(tag => !tag.IsSelected).TagName;
                bool CanSelect(Button button) => Equals(button.Tag, target) && button.Content is string;
                await UnoVisualEvidence.WaitForAsync(() => UnoVisualEvidence.Descendants(page).OfType<Button>().Any(CanSelect));
                var select = Find<Button>(page, CanSelect);
                Assert.True(select.Focus(FocusState.Keyboard));
                var keyboard = new DesktopTestMouse(root);
                keyboard.Key(Windows.System.VirtualKey.Space);
                await page.PendingRead;
                Assert.Equal(target, page.ViewModel.SelectedTag);
                Assert.True(await saved.IsTagSavedAsync(target));
                var other = page.ViewModel.TagList.Single(tag => tag.TagName != target).TagName;
                root.UpdateLayout();
                var remove = Find<Button>(page, button => Equals(button.Tag, other) && button.Content is FontIcon);
                Assert.True(remove.Focus(FocusState.Keyboard));
                keyboard.Key(Windows.System.VirtualKey.Enter);
                await page.PendingOperation;
                Assert.False(await saved.IsTagSavedAsync(other));
                Assert.Equal(target, page.ViewModel.SelectedTag);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task MineBatchSelectionAndSavedTagNavigationUseTheirActualSurfaces()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new TrackingService(fixture.Factory).SetStatusAsync(1, AnimeTrackingStatus.Watching);
            await new SavedTagService(fixture.Factory).SaveTagAsync("科幻");
            var page = fixture.Mine(new Source());
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                Assert.Equal(Visibility.Visible, ((GridView)page.FindName("MineGrid")).Visibility);
                page.SetBatchMode(true);
                var list = (ListView)page.FindName("MineList");
                list.SelectedItems.Add(Assert.Single(page.ViewModel.Entries));
                Assert.Equal(ListViewSelectionMode.Multiple, list.SelectionMode);
                Assert.True(((Button)page.FindName("BatchRemoveButton")).IsEnabled);
                Invoke((Button)page.FindName("TagsNavButton"));
                await page.PendingRead;
                Assert.Equal(MineView.Tags, page.ViewModel.View);
                Assert.Equal(Visibility.Collapsed, ((Border)page.FindName("BatchBar")).Visibility);
                Assert.Empty(list.SelectedItems);
                Assert.Equal("科幻", Assert.Single(page.ViewModel.TagList).TagName);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task PersonalArchiveCommitsRatingNoteAndTagsAfterConfirmedSaveAndLeave()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1); await AttachAsync(root, page); await page.PendingActivation;
            var edit = (Button)page.FindName("PersonalArchiveButton");
            Invoke(edit);
            var dialog = await DialogAsync(page);
            var fields = Assert.IsType<StackPanel>(dialog.Content);
            fields.Children.OfType<NumberBox>().Single().Value = 8.5;
            fields.Children.OfType<TextBox>().First().Text = "科幻，旅行";
            fields.Children.OfType<TextBox>().Last().Text = "一起走过的故事";
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await Task.Delay(20);
                Assert.False(page.PendingOperation.IsCompleted);
                Assert.False(edit.IsEnabled);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingOperation; await page.PendingActivation;
                var archive = new ArchiveService(fixture.Factory);
                var saved = await archive.GetArchiveAsync(1);
                Assert.Equal(8.5, saved!.PersonalRating);
                Assert.Equal("一起走过的故事", saved.SummaryNote);
                Assert.Equal(new[] { "旅行", "科幻" }.Order(), (await archive.GetAnimeTagsAsync(1)).Order());
                Assert.True(((Button)page.FindName("PersonalArchiveButton")).IsEnabled);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task ATagFailureRollsBackTheWholePersonalArchiveEdit()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            await archive.SaveArchiveWithTagsAsync(1, "作品1", 6, "原笔记", ["原标签"]);
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1); await AttachAsync(root, page); await page.PendingActivation;
            using (var connection = await fixture.Factory.OpenAsync())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "CREATE TRIGGER reject_tag BEFORE INSERT ON anime_personal_tags BEGIN SELECT RAISE(ABORT, 'fixture tag failure'); END";
                await command.ExecuteNonQueryAsync();
            }
            try
            {
                Invoke((Button)page.FindName("PersonalArchiveButton"));
                var dialog = await DialogAsync(page);
                var fields = Assert.IsType<StackPanel>(dialog.Content);
                fields.Children.OfType<NumberBox>().Single().Value = 9;
                fields.Children.OfType<TextBox>().First().Text = "新标签";
                fields.Children.OfType<TextBox>().Last().Text = "新笔记";
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await page.PendingOperation;
                var saved = await archive.GetArchiveAsync(1);
                Assert.Equal(6, saved!.PersonalRating);
                Assert.Equal("原笔记", saved.SummaryNote);
                Assert.Equal("原标签", Assert.Single(await archive.GetAnimeTagsAsync(1)));
                Assert.True(((InfoBar)page.FindName("ErrorInfoBar")).IsOpen);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task CharacterCardsRemainHorizontalAndUseTheSelectedActorsNavigation()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source { Characters = (_, _) => Task.FromResult(Enumerable.Range(1, 20)
                .Select(id => new CharacterRole(id, $"角色{id}", null, null, [new VoiceActor(100 + id, $"配音{id}", null)])).ToList()) };
            var page = fixture.Details(source);
            await page.OnNavigatedToAsync(1);
            try
            {
                await AttachAsync(root, page); await page.PendingActivation; root.UpdateLayout();
                var cards = (ItemsRepeater)page.FindName("CharacterPanel");
                Assert.Equal(Orientation.Horizontal, Assert.IsType<StackLayout>(cards.Layout).Orientation);
                Invoke(Assert.IsType<Button>(cards.TryGetElement(0)));
                Assert.Equal(typeof(PersonSearchResultPage), fixture.Navigation.Page);
                Assert.Equal((101, "配音1"), fixture.Navigation.Parameter);
                Assert.Equal(Visibility.Visible, ((StackPanel)page.FindName("CharacterSection")).Visibility);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task SavingASavedTagSurvivesLeaveAndRepeatedInputKeepsOneMutation()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Details(new Source { Tags = (_, _) => Task.FromResult(new List<Tag> { new("旅行") }) });
            await page.OnNavigatedToAsync(1); await AttachAsync(root, page); await page.PendingActivation;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                _ = page.ToggleSavedTagAsync("旅行");
                await page.ToggleSavedTagAsync("旅行");
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page); await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation;
                Assert.True(await new SavedTagService(fixture.Factory).IsTagSavedAsync("旅行"));
                Assert.Single(((StackPanel)page.FindName("TagContainer")).Children);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task ATrackingSaveCannotChangeTheNextWorksStatus()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1); await AttachAsync(root, page); await page.PendingActivation;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                _ = page.ChangeTrackingAsync(AnimeTrackingStatus.Completed);
                _ = page.OnNavigatedToAsync(2);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingActivation;
                Assert.Equal(AnimeTrackingStatus.Completed, await new TrackingService(fixture.Factory).GetStatusAsync(1));
                Assert.Equal(2, page.ViewModel.AnimeDetail?.ID);
                Assert.Equal(AnimeTrackingStatus.None, page.ViewModel.CurrentStatus);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task MineRejectsLateDetailsFromItsPreviousVisit()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new TrackingService(fixture.Factory).SetStatusAsync(1, AnimeTrackingStatus.Watching);
            var delayed = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var source = new Source { Detail = (id, _) => ++calls == 1 ? delayed.Task : Task.FromResult<Anime?>(Item(id) with { Title = "当前作品" }) };
            var page = fixture.Mine(source);
            try
            {
                await AttachAsync(root, page);
                while (source.DetailCalls == 0) await Task.Delay(10);
                var previous = page.PendingActivation;
                await DetachAsync(root, page); await AttachAsync(root, page); await page.PendingActivation;
                delayed.SetResult(Item(1) with { Title = "旧作品" });
                await previous;
                Assert.Equal("当前作品", Assert.Single(page.ViewModel.Entries).Anime.Title);
                Assert.False(page.ViewModel.IsLoading);
            }
            finally { delayed.TrySetResult(null); await DetachAsync(root, page); await page.PendingActivation; }
        });

    private static async Task<ContentDialog> DialogAsync(AnimeDetailPage page)
    {
        var field = typeof(AnimeDetailPage).GetField("_dialog", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (field.GetValue(page) is null && DateTime.UtcNow < deadline) await Task.Delay(10);
        var dialog = Assert.IsType<ContentDialog>(field.GetValue(page));
        await Task.Delay(20);
        return dialog;
    }
}
