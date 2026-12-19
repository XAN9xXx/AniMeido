using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.App.Services;
using AniMeido.Plugin.Base;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopSearchPageTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task ParticipantCardsWrapWithCaptionsBelowArtAndCompactMissingArt(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Dark" });
            await using var theme = new ThemeService(settings);
            await theme.InitializeThemeAsync(root);
            using var art = new DesktopManagedImageLifetimeTests.CachedImage(true, 96, 64);
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                ((ComboBox)page.FindName("SearchKind")).SelectedIndex = 1;
                page.Participants.Items.Add(new(1, "有图", "", art.Url));
                page.Participants.Items.Add(new(2, "无图", "", null));
                var host = (Grid)page.FindName("ParticipantHost");
                Button? Card(int id) => Children<Button>(host).FirstOrDefault(b => b.Tag is ParticipantNameResult p && p.Id == id);
                Image Avatar(Button card) => Children<Image>(card).Single(i => i.Name == "ParticipantAvatar");
                double Top(FrameworkElement e) => e.TransformToVisual(host).TransformPoint(default).Y;
                double Left(FrameworkElement e) => e.TransformToVisual(host).TransformPoint(default).X;
                await UnoVisualEvidence.WaitForAsync(() => Card(2) is not null && Card(1) is { } card && Avatar(card).ActualWidth > 0);
                var portrait = Card(1)!;
                var plain = Card(2)!;
                foreach (var button in new[] { portrait, plain })
                {
                    Assert.Contains(Children<FontIcon>(button), icon => icon.Glyph == "\uE76C" && icon.ActualWidth > 0);
                    Assert.True(button.UseSystemFocusVisuals);
                }
                var image = Avatar(portrait);
                var bitmap = Assert.IsType<Microsoft.UI.Xaml.Media.Imaging.BitmapImage>(image.Source);
                Assert.Equal(new Uri(art.Path), bitmap.UriSource);
                Assert.True(Top(Children<TextBlock>(portrait).Single(b => b.Text == "有图")) >= Top(image) + image.ActualHeight);
                Assert.True(portrait.ActualHeight > portrait.ActualWidth);
                Assert.True(Left(plain) >= Left(portrait) + portrait.ActualWidth);
                Assert.True(plain.ActualHeight < portrait.ActualHeight / 2);
                Assert.Equal(0, Avatar(plain).ActualWidth);
                host.Width = portrait.ActualWidth + 25;
                await UnoVisualEvidence.WaitForAsync(() => Card(1) is { } first && Card(2) is { } second && Top(second) >= Top(first) + first.ActualHeight);
            }
            finally { await DetachAsync(root, page); }
        });

    [Theory]
    [InlineData(DesktopVisualStyle.Fluent10)]
    [InlineData(DesktopVisualStyle.Fluent11)]
    [InlineData(DesktopVisualStyle.Paper)]
    public Task SearchFormAndLandingHaveVisibleWidthAndTheButtonSubmits(DesktopVisualStyle visual)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var queries = new List<string>();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Search = (query, _, _) => { queries.Add(query); return Task.FromResult((new List<Anime> { Item(1, "合成作品") }, 1, 1)); },
            });
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = visual.ToString(), ThemeSetting = "Dark", FontStyle = "Serif" });
            await using var theme = new ThemeService(settings);
            await theme.InitializeThemeAsync(root);
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                await Task.Delay(30);
                var box = (AutoSuggestBox)page.FindName("SearchBox");
                Assert.True(box.ActualWidth > 200, $"搜索框宽度为 {box.ActualWidth}");
                Assert.True(Assert.Single(Children<TextBox>(box)).ActualWidth > 200);
                Assert.True(((FrameworkElement)((ScrollViewer)page.FindName("LandingScroll")).Content).ActualWidth > 200);
                var scope = (ComboBox)page.FindName("SearchKind");
                Assert.Equal("人物与制作方", ((ComboBoxItem)scope.Items[1]).Content);
                Assert.Equal(0, scope.SelectedIndex);
                scope.SelectedIndex = 1;
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ParticipantHost")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((Grid)page.FindName("WorkHost")).Visibility);
                await page.SearchAsync("人物");
                Assert.Empty(queries);
                scope.SelectedIndex = 0;
                box.Text = "合成作品";
                DesktopTodayRecommendationPageTests.Invoke(Children<Button>(page).Single(button => button.Content as string == "搜索"));
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (page.ViewModel.Results.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(10);
                Assert.Equal("合成作品", Assert.Single(queries));
                Assert.Equal(1, Assert.Single(page.ViewModel.Results).Anime.ID);
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("SearchResultsLayout")).Visibility);
                var grid = (GridView)page.FindName("ResultGrid");
                await UnoVisualEvidence.WaitForAsync(() => grid.ContainerFromIndex(0) is GridViewItem item
                    && Children<AnimeCard>(item).Any());
                var container = (GridViewItem)grid.ContainerFromIndex(0);
                var card = Assert.Single(Children<AnimeCard>(container));
                Assert.True(card.IsTabStop);
                foreach (var state in new[] { "PointerOver", "Pressed" })
                {
                    VisualStateManager.GoToState(container, state, false);
                    root.UpdateLayout();
                    for (var parent = VisualTreeHelper.GetParent(card); parent != null; parent = VisualTreeHelper.GetParent(parent))
                    {
                        var background = parent switch
                        {
                            Border border => border.Background,
                            Panel panel => panel.Background,
                            ContentPresenter presenter => presenter.Background,
                            Control control => control.Background,
                            _ => null,
                        };
                        Assert.True(background is null or SolidColorBrush { Color.A: 0 },
                            $"{state}: {parent.GetType().Name} 不应在卡片外绘制背景");
                        if (parent == container) break;
                    }
                }
            }
            finally { await DetachAsync(root, page); await page.PendingActivation; }
        });

    [Fact]
    public Task SearchMovesBetweenLandingAndResultsWithoutReplayingForAnotherQuery()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            { Search = (_, _, _) => Task.FromResult((new List<Anime> { Item(1, "作品") }, 1, 1)) });
            Application.Current.Resources["DesktopMotionEnabled"] = true;
            Application.Current.Resources["DesktopSectionMotionStyle"] = "Paper";
            var page = fixture.SearchPage();
            try
            {
                await AttachAsync(root, page); await page.PendingActivation;
                var box = (AutoSuggestBox)page.FindName("SearchBox");
                var results = (Grid)page.FindName("SearchResultsLayout");
                box.Text = "第一部";
                var query = page.SearchAsync(box.Text);
                Assert.IsType<CompositeTransform>(results.RenderTransform);
                await query;
                await UnoVisualEvidence.WaitForAsync(() => results.RenderTransform is null);
                await page.SearchAsync("第二部");
                Assert.Null(results.RenderTransform);
                box.Text = "";
                await UnoVisualEvidence.WaitForAsync(() => ((ScrollViewer)page.FindName("LandingScroll")).RenderTransform is CompositeTransform { TranslateX: < 0 });
                Assert.Null(box.RenderTransform);
            }
            finally { await DetachAsync(root, page); }
        });

    [Fact]
    public Task ClearingTheActualSearchBoxRejectsTheLateReplyAndKeepsTheRecentQuery()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var reply = NewCompletion<(List<Anime>, int, int)>();
            var entered = NewCompletion();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Search = (_, _, _) => { entered.TrySetResult(); return reply.Task; },
            });
            var page = fixture.SearchPage();
            Task search = Task.CompletedTask;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var box = (AutoSuggestBox)page.FindName("SearchBox");
                box.Text = "合成作品";
                search = page.SearchAsync(box.Text);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                box.Text = string.Empty;
                await Task.Delay(30); // Uno 在调度队列中发布 TextChanged。
                Assert.True(page.ViewModel.IsLanding);
                reply.TrySetResult(([Item(1, "迟到作品")], 1, 1));
                await search;
                Assert.True(page.ViewModel.IsLanding);
                Assert.Empty(page.ViewModel.Results);
                Assert.Contains("合成作品", page.ViewModel.RecentSearches);
                Assert.False(page.ViewModel.IsError);
            }
            finally
            {
                reply.TrySetResult(([], 0, 0));
                await search;
                await DetachAsync(root, page);
                await page.PendingActivation;
            }
        });

    [Fact]
    public Task SearchResultTemplateKeepsItsTypedAnimeAndMatchedName()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var page = fixture.SearchPage();
            var entry = new PastSeasonEntry(Item(7, "作品标题"), AnimeTrackingStatus.Following) { MatchedName = "匹配到的别名" };
            var presenter = new ContentPresenter
            {
                Content = entry, DataContext = entry,
                ContentTemplate = (DataTemplate)page.Resources["ResultCardTemplate"],
            };
            root.Children.Add(presenter);
            await Task.Delay(50);
            root.UpdateLayout();
            var card = Assert.Single(Children<AnimeCard>(presenter));
            Assert.Same(entry.Anime, card.Anime);
            Assert.Equal("作品标题", ((TextBlock)card.FindName("TitleText")).Text);
            Assert.Contains(Children<TextBlock>(presenter), text => text.Text == entry.MatchedName && text.ActualHeight > 0);
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task TagPublishesItsFirstResultsOnlyOnceAcrossAReturn()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var reply = NewCompletion<List<Anime>>();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var page = fixture.TagPage(fixture.TagViewModel((_, _, _, _) => reply.Task));
            var ready = 0;
            page.LoadSurface.Ready += (_, _) => ++ready;
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Null(page.LoadSurface.ReadyTarget);
                var loading = page.OnNavigatedToAsync("科幻");
                Assert.Null(page.LoadSurface.ReadyTarget);
                reply.SetResult([Item(1, "首批作品")]);
                await loading;
                Assert.Same(page.FindName("ResultGrid"), page.LoadSurface.ReadyTarget);
                await page.PendingFavorite;
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
                Assert.Equal(1, ready);
            }
            finally
            {
                reply.TrySetResult([]);
                await page.PendingActivation;
                await DetachAsync(root, page);
                await page.PendingFavorite;
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public Task PersonRevealsReadableRowsBeforeTheLastWorkAndSettlesEmptyOrFailedResults(bool fail)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var last = NewCompletion<Anime?>();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Works = (id, _) => id == 1
                    ? Task.FromResult(Enumerable.Range(1, 5).Select(i => new PersonWork(i, $"作品 {i}", "配音")).ToList())
                    : fail ? Task.FromException<List<PersonWork>>(new IOException("合成错误")) : Task.FromResult(new List<PersonWork>()),
                Detail = (id, _) => id == 5 ? last.Task : Task.FromResult<Anime?>(Item(id, $"作品 {id}")),
            });
            var page = fixture.PersonPage();
            try
            {
                await AttachAsync(root, page);
                var loading = page.OnNavigatedToAsync((1, "首批人物"));
                var overlay = (Grid)page.FindName("LoadingOverlay");
                await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(page.LoadSurface.ReadyTarget, page.FindName("ResultScroller"))
                    && overlay.Visibility == Visibility.Collapsed);
                Assert.NotEmpty(page.ViewModel.Results);
                Assert.False(loading.IsCompleted);
                last.SetResult(Item(5, "末项"));
                await loading;

                await page.OnNavigatedToAsync((2, "另一位人物"));
                await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(page.FindName("ResultCount"), page.LoadSurface.ReadyTarget)
                    && overlay.Visibility == Visibility.Collapsed);
                Assert.Empty(page.ViewModel.Results);
                Assert.False(((ProgressRing)page.FindName("LoadingRing")).IsActive);
                Assert.False(string.IsNullOrWhiteSpace(((TextBlock)page.FindName("ResultCount")).Text));
            }
            finally
            {
                last.TrySetResult(null);
                await page.PendingActivation;
                await DetachAsync(root, page);
            }
        });

    [Fact]
    public Task TagReturnKeepsTheSelectedYearsSortAndPage()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var queries = 0;
            var vm = fixture.TagViewModel((_, _, _, _) =>
            {
                ++queries;
                return Task.FromResult(Enumerable.Range(1, 25).Select(id => Item(id, $"作品 {id}")).ToList());
            });
            var page = fixture.TagPage(vm);
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("科幻");
                await page.PendingFavorite;
                ((ComboBox)page.FindName("SortSelector")).SelectedIndex = 1;
                vm.NextPage();
                Assert.Equal(20, vm.CurrentOffset);
                await DetachAsync(root, page);
                await page.OnNavigatedToAsync("科幻");
                await AttachAsync(root, page);
                await Task.WhenAll(page.PendingActivation, page.PendingFavorite);
                Assert.Equal(1, queries);
                Assert.Equal(20, vm.CurrentOffset);
                Assert.Equal(1, ((ComboBox)page.FindName("SortSelector")).SelectedIndex);
                Assert.Equal("2 / 2", ((TextBlock)page.FindName("PageInfo")).Text);
                Assert.False(((ProgressRing)page.FindName("LoadingRing")).IsActive);
            }
            finally { await DetachAsync(root, page); await Task.WhenAll(page.PendingActivation, page.PendingFavorite); }
        });

    [Fact]
    public Task TagFavoriteWaitsForTheActualWriteAndRejectsARepeatedClick()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            var page = fixture.TagPage(fixture.TagViewModel((_, _, _, _) => Task.FromResult(new List<Anime>())));
            Task writing = Task.CompletedTask;
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync("科幻");
                await page.PendingFavorite;
                using var connection = await fixture.Factory.OpenAsync();
                using var transaction = connection.BeginTransaction();
                var button = (Button)page.FindName("FavoriteTagButton");
                writing = page.ToggleFavoriteAsync();
                Assert.Same(writing, page.ToggleFavoriteAsync());
                Assert.False(button.IsEnabled);
                Assert.Equal("收藏标签", button.Content);
                transaction.Rollback();
                await writing.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(await fixture.SavedTags.IsTagSavedAsync("科幻"));
                Assert.Equal("已收藏", button.Content);
                Assert.True(button.IsEnabled);

                using var command = connection.CreateCommand();
                command.CommandText = "DROP TABLE saved_tags";
                await command.ExecuteNonQueryAsync();
                await page.ToggleFavoriteAsync();
                Assert.Equal("已收藏", button.Content);
                Assert.Equal("收藏未能更改，请重试。", ((TextBlock)page.FindName("FavoriteMessage")).Text);
                Assert.True(button.IsEnabled);
            }
            finally { await writing; await DetachAsync(root, page); }
        });

    [Fact]
    public Task SwitchingPersonRejectsTheOldReplyAndRendersTheNewYearGroup()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var oldReply = NewCompletion<List<PersonWork>>();
            var entered = NewCompletion();
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource
            {
                Works = (id, _) =>
                {
                    if (id == 1) { entered.TrySetResult(); return oldReply.Task; }
                    return Task.FromResult(new List<PersonWork> { new(7, "作品 7", "配音", AirDate: new DateOnly(2026, 7, 1)) });
                },
            });
            var page = fixture.PersonPage();
            Task old = Task.CompletedTask;
            try
            {
                await AttachAsync(root, page);
                old = page.OnNavigatedToAsync((1, "旧人物"));
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await page.OnNavigatedToAsync((2, "新人物"));
                oldReply.TrySetResult([new(1, "旧作品", "配音")]);
                await old;
                await Task.Delay(50);
                root.UpdateLayout();
                Assert.Equal("声优作品：新人物", ((TextBlock)page.FindName("TitleBlock")).Text);
                Assert.Equal(7, Assert.Single(page.ViewModel.Results).ID);
                var card = Assert.Single(Children<AnimeCard>(page));
                Assert.Equal(7, card.Anime!.ID);
                Assert.Equal(card.Anime.Title, ((TextBlock)card.FindName("TitleText")).Text);
                Assert.Contains(Children<TextBlock>(page), text => text.Text == "2026");
                Assert.Contains(Children<TextBlock>(page), text => text.Text == "配音");
            }
            finally { oldReply.TrySetResult([]); await old; await DetachAsync(root, page); await page.PendingActivation; }
        });

    [Fact]
    public Task ParticipantAlbumsRemainReadableWithoutWorkCardsAndDisappearInVoiceOnlyView()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await SearchFixture.CreateAsync(new SearchSource());
            using var client = new HttpClient(new ParticipantResponses());
            var source = MetadataDataSource.Create(client, new CacheService(fixture.Factory), NullLogger<MetadataDataSource>.Instance);
            var page = fixture.PersonPage(source);
            try
            {
                await AttachAsync(root, page);
                await page.OnNavigatedToAsync(new ParticipantNameResult(7, "音乐人", "", null));
                Assert.Equal("合成专辑", Assert.Single(page.ViewModel.Albums).DisplayTitle);
                var scroller = (ScrollViewer)page.FindName("ResultScroller");
                await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(scroller, page.LoadSurface.ReadyTarget) &&
                    Children<TextBlock>(scroller).Any(t => t.Text == "合成专辑" && t.ActualHeight > 0));
                foreach (var label in new[] { "参与专辑", "作曲、编曲", "2026-11-25" })
                    Assert.Contains(Children<TextBlock>(scroller), t => t.Text == label && t.ActualHeight > 0);

                await page.OnNavigatedToAsync((7, "音乐人"));
                await UnoVisualEvidence.WaitForAsync(() => ReferenceEquals(page.FindName("ResultCount"), page.LoadSurface.ReadyTarget));
                Assert.Empty(page.ViewModel.Albums);
                Assert.Equal("声优作品：音乐人", ((TextBlock)page.FindName("TitleBlock")).Text);
            }
            finally { await DetachAsync(root, page); await page.PendingActivation; }
        });

    private sealed class ParticipantResponses : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath switch
            {
                "/v1/participants/7/albums" => """{"total":1,"items":[{"id":9,"title":"合成专辑","releaseDate":"2026-11-25","roles":["作曲","编曲"]}]}""",
                "/v1/participants/7/works" => """{"total":0,"items":[]}""",
                _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath),
            };
            var response = new HttpResponseMessage { Content = new StringContent(body) };
            response.Headers.Add("X-Data-Version", "fixture-v1");
            return Task.FromResult(response);
        }
    }

    [Fact]
    public void PersonRowsKeepEveryWorkAndUseSnapshotDatesOnlyForMissingDates()
    {
        var anime = new[] { Item(1, "一"), Item(2, "二"), Item(3, "三") with { AirDate = null }, Item(4, "四") with { AirDate = null } };
        var rows = DesktopPersonRow.Create(anime,
            [new(1, "一", "原作", AirDate: new DateOnly(2000, 1, 1)), new(3, "三", "配音", AirDate: new DateOnly(2025, 1, 1))], 1);
        Assert.Equal(new string?[] { "2026", null, "2025", "日期未知" }, rows.Select(row => row.YearLabel));
        Assert.Equal(new[] { 1, 2, 3, 4 }, rows.SelectMany(row => row.Works).Select(work => work.Anime.ID));
        Assert.Equal("原作", rows[0].Works[0].Role);
        Assert.Equal("配音", rows[2].Works[0].Role);
    }

    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<T> NewCompletion<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Anime Item(int id, string title) => new(id, title, null, [], new DateOnly(2026, 7, 1), null,
        "合成详情", 2026, 7, Score: 8, MediaFormat: AnimeMediaFormat.Television);

    private static async Task AttachAsync(Grid root, Page page)
    {
        var ready = NewCompletion();
        void Loaded(object sender, RoutedEventArgs args) => ready.TrySetResult();
        page.Loaded += Loaded;
        try { root.Children.Add(page); await ready.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { page.Loaded -= Loaded; }
    }
    private static async Task DetachAsync(Grid root, Page page)
    {
        if (!root.Children.Contains(page)) return;
        var ready = NewCompletion();
        void Unloaded(object sender, RoutedEventArgs args) => ready.TrySetResult();
        page.Unloaded += Unloaded;
        try { root.Children.Remove(page); await ready.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { page.Unloaded -= Unloaded; }
    }
    private static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T value) yield return value;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); ++index)
            foreach (var child in Children<T>(VisualTreeHelper.GetChild(root, index))) yield return child;
    }

    private sealed class SearchFixture : IAppDataPaths, IAsyncDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("AniMeido-search-ui-").FullName;
        private ServiceProvider _services = null!;
        internal SqliteConnectionFactory Factory { get; }
        internal SavedTagService SavedTags => _services.GetRequiredService<SavedTagService>();
        private SearchFixture() => Factory = new(this);
        public string DatabasePath => Path.Combine(_directory, "personal.db");
        public string BackupDirectory => Path.Combine(_directory, "backups");
        public string LogDirectory => Path.Combine(_directory, "logs");

        internal static async Task<SearchFixture> CreateAsync(SearchSource source)
        {
            var fixture = new SearchFixture();
            using var connection = await fixture.Factory.OpenAsync();
            await PersonalDatabaseSchema.CreateInitialBusinessTablesBeforeConfigAsync(connection);
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE config(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)";
            await command.ExecuteNonQueryAsync();
            await PersonalDatabaseSchema.CreateInitialBusinessTablesAfterConfigAsync(connection);
            await PersonalDatabaseSchema.RunMigrationsAsync(connection);
            await PersonalDatabaseSchema.UpgradeEmptyDatabaseAsync(connection);
            var services = new ServiceCollection();
            services.AddLogging();
            await new BasePlugin().InitializeAsync(services);
            services.AddSingleton(fixture.Factory);
            services.AddSingleton<IAnimeDataSource>(source);
            fixture._services = services.BuildServiceProvider();
            return fixture;
        }
        internal GlobalSearchPage SearchPage() => new(_services.GetRequiredService<DragDropService>(),
            _services.GetRequiredService<IAnimeDataSource>(), _services.GetRequiredService<TrackingService>(),
            _services.GetRequiredService<PersonalFeatureStateStore>(), _services.GetRequiredService<LocalSearchService>(),
            SavedTags, new Navigator(), NullLogger<GlobalSearchPage>.Instance);
        internal TagSearchResultsViewModel TagViewModel(Func<string, int, int, CancellationToken, Task<List<Anime>>> load)
            => new(load, _services.GetRequiredService<TrackingService>().GetBlockedAnimeIdsAsync, NullLogger.Instance);
        internal TagSearchResultPage TagPage(TagSearchResultsViewModel vm)
            => new(vm, _services.GetRequiredService<DragDropService>(), SavedTags, new Navigator(), NullLogger<TagSearchResultPage>.Instance);
        internal PersonSearchResultPage PersonPage(IAnimeDataSource? source = null) => new(source ?? _services.GetRequiredService<IAnimeDataSource>(),
            _services.GetRequiredService<TrackingService>(), _services.GetRequiredService<DragDropService>(),
            new Navigator(), NullLogger<PersonSearchResultPage>.Instance);
        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await Factory.StopAsync();
            using var connection = Factory.CreateConnection();
            SqliteConnection.ClearPool(connection);
            Directory.Delete(_directory, recursive: true);
        }
    }
    private sealed class Navigator : IPluginNavigator
    {
        public void Navigate(Type pageType, object? parameter = null) { }
    }
    private sealed class SearchSource : IAnimeDataSource
    {
        internal Func<string, int, CancellationToken, Task<(List<Anime>, int, int)>> Search { get; init; }
            = (_, _, _) => Task.FromResult((new List<Anime>(), 0, 0));
        internal Func<int, CancellationToken, Task<List<PersonWork>>> Works { get; init; }
            = (_, _) => Task.FromResult(new List<PersonWork>());
        public Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(string keyword, int offset, CancellationToken ct) => Search(keyword, offset, ct);
        public Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct) => Works(personId, ct);
        internal Func<int, CancellationToken, Task<Anime?>> Detail { get; init; }
            = (id, _) => Task.FromResult<Anime?>(Item(id, $"作品 {id}"));
        public Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct) => Detail(animeID, ct);
        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct) => throw new NotSupportedException();
        public Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag, int offset, string sort, CancellationToken ct,
            string? airDateFrom = null, string? airDateTo = null) => throw new NotSupportedException();
    }
}
