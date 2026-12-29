using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

public partial class RecommendationPreferenceViewModelTests : DbTestBase
{
    [Fact]
    public async Task SeasonalFallbackIsNotAnEditableTagWhenPreviewFails()
    {
        await RunProductionMigrationAsync();
        var source = new NoNetworkSource { Tags = () => Task.FromException<List<Tag>>(new HttpRequestException()) };
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var vm = fixture.Open(CreateState());
        var seasonal = new RecommendationFeature(RecommendationFeatureKind.Tag, "popular", "本季热门");
        var reduced = new RecommendationFeature(RecommendationFeatureKind.Tag, "冒险", "冒险");
        vm.SelectedItem = Item(1) with
        {
            Reasons = [new(seasonal, 0, false, "本季推荐"), new(reduced, -6, true, "减少冒险")],
        };
        await vm.LoadSelectedTagsAsync();
        Assert.NotNull(vm.TagError);
        Assert.Equal(reduced, Assert.Single(vm.SelectedTags).Feature);
    }

    [Fact]
    public async Task PreviewUsesOnlyNamedDirectPrequelsFromTheTagRequestAndClearsThemOnSelection()
    {
        await RunProductionMigrationAsync();
        var handler = new PreviewHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(DbFactory));
        await using var fixture = new RecommendationFixture(DbFactory, metadata);
        var vm = fixture.Open(CreateState());
        vm.SelectedItem = Item(1);
        Assert.Equal(Item(1).Metadata, vm.PreviewMetadata);
        await vm.LoadSelectedTagsAsync();
        Assert.Equal(Item(1).Metadata + " · 前作《第一部》", vm.PreviewMetadata);
        Assert.Equal("日常", Assert.Single(vm.SelectedTags).Name);
        vm.SelectedItem = Item(2);
        Assert.Equal(Item(2).Metadata, vm.PreviewMetadata);
        await vm.LoadSelectedTagsAsync();
        Assert.Equal(Item(2).Metadata, vm.PreviewMetadata);
        vm.SelectedItem = Item(1);
        await vm.LoadSelectedTagsAsync();
        Assert.EndsWith("前作《第一部》", vm.PreviewMetadata);
        Assert.Equal([1, 2], handler.Requested);
    }

    [Fact]
    public async Task LatePreviewCannotOverwriteTheNewTitlesPrequels()
    {
        await RunProductionMigrationAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new PreviewHandler(async id =>
        {
            if (id != 1) return;
            started.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.animeido.com:38443") };
        var metadata = new MetadataDataSource(NullLogger<MetadataDataSource>.Instance, client, new CacheService(DbFactory));
        await using var fixture = new RecommendationFixture(DbFactory, metadata);
        var vm = fixture.Open(CreateState());
        vm.SelectedItem = Item(1);
        var slow = vm.LoadSelectedTagsAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.SelectedItem = Item(7);
        try
        {
            await vm.LoadSelectedTagsAsync();
            Assert.Equal(Item(7).Metadata + " · 前作《第一部》等 2 部", vm.PreviewMetadata);
        }
        finally
        {
            release.SetResult();
            await slow;
        }
        Assert.Equal(Item(7).Metadata + " · 前作《第一部》等 2 部", vm.PreviewMetadata);
        Assert.Equal([1, 7], handler.Requested);
        Assert.False(vm.IsLoadingTags);
        Assert.Null(vm.TagError);
    }

    private sealed class PreviewHandler(Func<int, Task>? beforeWork = null) : HttpMessageHandler
    {
        internal List<int> Requested { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            object payload = new { };
            if (request.Method != HttpMethod.Head)
            {
                if (request.RequestUri!.AbsolutePath == "/v1/vocab")
                    payload = new { items = new[] { new { category = "tag", code = "sol", nameZh = "日常" } } };
                else
                {
                    int id = int.Parse(request.RequestUri.Segments[^1]);
                    Requested.Add(id);
                    if (beforeWork is not null) await beforeWork(id);
                    object[] links = [
                        new { id = 3, title = " 第一部 ", relation = "prequel" },
                        new { id = 3, title = "第一部", relation = "prequel" },
                        new { id = 4, title = "续作", relation = "sequel" },
                        new { id = 5, title = "番外", relation = "side-story" },
                        new { id, title = "自己", relation = "prequel" },
                        new { id = 6, title = " ", relation = "prequel" },
                    ];
                    if (id == 7) links = [.. links, new { id = 8, title = "另一部", relation = "prequel" }];
                    payload = new { data = new { id, tags = new[] { "sol" }, relatedWorks = id == 2 ? [] : links } };
                }
            }
            var reply = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(payload)),
            };
            reply.Headers.Add("X-Data-Version", "20261221.1");
            return reply;
        }
    }

    [Fact]
    public async Task PreviewPrioritizesKnownReasonsAndReusesTheCatalogWithoutFreezingPreferences()
    {
        await RunProductionMigrationAsync();
        var calls = 0;
        var source = new NoNetworkSource
        {
            Tags = () =>
            {
                calls++;
                return Task.FromResult<List<Tag>>([new("B"), new("Z"), new("A"), new(" z ")]);
            },
        };
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var vm = fixture.Open(CreateState());
        var feature = new RecommendationFeature(RecommendationFeatureKind.Tag, "Z", "Z");
        var reason = new RecommendationReason(feature, 6, false, "喜欢 Z");
        await vm.SetPreferenceAsync(feature, RecommendationAdjustment.Like);
        vm.SelectedItem = Item(1) with { IsPersonalized = true, Reasons = [reason, reason] };
        Assert.Equal(RecommendationAdjustment.Like, Assert.Single(vm.SelectedTags).Adjustment);

        await vm.LoadSelectedTagsAsync();
        Assert.Equal(["Z", "A", "B"], vm.SelectedTags.Select(tag => tag.Name));
        Assert.Equal(RecommendationAdjustment.Like, vm.SelectedTags[0].Adjustment);
        await fixture.Service.SetFeaturePreferenceAsync(feature, RecommendationAdjustment.Reduce, CancellationToken.None);
        await vm.LoadSelectedTagsAsync();

        Assert.Equal(1, calls);
        Assert.Equal(RecommendationAdjustment.Reduce, vm.SelectedTags[0].Adjustment);
        Assert.Equal("标签 · 共 3 个 · 手动设置 1 个", vm.TagSummary);
    }

    [Fact]
    public async Task SuspendedPreviewCannotEvictOrReportOverANewerSuccessfulRequestForTheSameTitle()
    {
        await RunProductionMigrationAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<List<Tag>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        var source = new NoNetworkSource
        {
            Tags = () =>
            {
                if (++requests != 1) return Task.FromResult<List<Tag>>([new("旅行")]);
                started.SetResult();
                return delayed.Task;
            },
        };
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var logger = new RecordingLogger();
        var vm = fixture.Open(CreateState(), logger);
        vm.SelectedItem = Item(1);
        var budget = TimeSpan.FromSeconds(10);
        var stale = vm.LoadSelectedTagsAsync();
        try
        {
            await started.Task.WaitAsync(budget);
            vm.Suspend();
            await vm.LoadSelectedTagsAsync().WaitAsync(budget);
            Assert.Equal("旅行", Assert.Single(vm.SelectedTags).Name);
        }
        finally
        {
            delayed.SetException(new HttpRequestException("late failure"));
            await stale.WaitAsync(budget);
        }

        Assert.Null(vm.TagError);
        Assert.Empty(logger.Entries);
        await vm.LoadSelectedTagsAsync();
        Assert.Equal(2, requests);
        Assert.Equal("旅行", Assert.Single(vm.SelectedTags).Name);
    }

    [Fact]
    public async Task TagTimeout_RetryStartsANewRequest()
    {
        await RunProductionMigrationAsync();
        var attempts = 0;
        var source = new NoNetworkSource
        {
            Tags = () => ++attempts == 1
                ? Task.FromException<List<Tag>>(new TaskCanceledException("Request timed out"))
                : Task.FromResult(new List<Tag>()),
        };
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var vm = fixture.Open(CreateState());
        await vm.LoadAsync();

        await vm.LoadSelectedTagsAsync();
        Assert.NotNull(vm.TagError);
        Assert.False(vm.IsLoadingTags);
        await vm.LoadSelectedTagsAsync();

        Assert.Equal(2, attempts);
        Assert.Null(vm.TagError);
        Assert.False(vm.IsLoadingTags);
    }

    [Fact]
    public async Task FreshRound_IsReusedWithoutRegenerating()
    {
        var source = new NoNetworkSource { Popular = () => Task.FromResult(new List<Anime>()) };
        var state = await LoadRestoredRoundAsync(source, TimeSpan.Zero);

        // StartRound clears the round-local exclusions, so a retained skip proves
        // the restored round was reused rather than regenerated.
        Assert.Contains(1, state.SkippedIds);
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task StaleRound_IsRegenerated()
    {
        var source = new NoNetworkSource { Popular = () => Task.FromResult(new List<Anime>()) };
        var state = await LoadRestoredRoundAsync(source, TimeSpan.FromHours(25));

        Assert.Empty(state.SkippedIds);
    }

    [Fact]
    public async Task StaleRound_SurvivesAFailedRegeneration()
    {
        var source = new NoNetworkSource { Popular = () => throw new HttpRequestException("offline") };
        var state = await LoadRestoredRoundAsync(source, TimeSpan.FromHours(25), vm =>
        {
            // The restored round must stay on screen when regeneration fails.
            Assert.True(vm.HasError);
            Assert.Equal(2, Assert.Single(vm.Items).Anime.ID);
        });

        Assert.Contains(1, state.SkippedIds);
    }

    private async Task<RecommendationBrowseState> LoadRestoredRoundAsync(
        NoNetworkSource source, TimeSpan age, Action<RecommendationViewModel>? assert = null)
    {
        await RunProductionMigrationAsync();
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var state = CreateState(age);
        state.SkippedIds.Add(1);
        var vm = fixture.Open(state);

        await vm.LoadAsync();

        assert?.Invoke(vm);
        return state;
    }

    [Fact]
    public async Task TrackingLabelSurvivesReselectionAndChangingAnotherTitleDoesNotReplaceIt()
    {
        await RunProductionMigrationAsync();
        await new TrackingService(DbFactory).SetStatusAsync(1, AnimeTrackingStatus.Watching);
        var source = new NoNetworkSource { Tags = () => Task.FromResult<List<Tag>>([]) };
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var vm = fixture.Open(CreateState());
        vm.SelectedItem = Item(1);

        await vm.LoadSelectedTagsAsync();
        Assert.Equal("已有标记", vm.FollowLabel);
        await vm.ToggleFollowingAsync(Item(2), CancellationToken.None);
        Assert.Equal("已有标记", vm.FollowLabel);
        vm.SelectedItem = Item(2);
        Assert.Equal("已关注", vm.FollowLabel);
        vm.SelectedItem = Item(1);
        Assert.Equal("已有标记", vm.FollowLabel);
        vm.SelectedItem = null;
        Assert.Equal("+ 关注", vm.FollowLabel);
    }

    [Fact]
    public async Task FollowingClick_TogglesAndKeepsCurrentRecommendation()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new RecommendationFixture(DbFactory, new NoNetworkSource());
        var vm = fixture.Open(CreateState());
        await vm.LoadAsync();
        var item = vm.Items[0];

        await vm.ToggleFollowingAsync(item, CancellationToken.None);
        Assert.Equal("已关注", vm.Message);
        await vm.ToggleFollowingAsync(item, CancellationToken.None);

        Assert.Equal("已取消关注", vm.Message);
        Assert.Equal("+ 关注", vm.FollowLabel);
        Assert.False(vm.BrowseState.TrackingLabels.ContainsKey(item.Anime.ID));
        Assert.Empty(vm.SavingFollowingIds);
        Assert.Null(await new TrackingService(DbFactory).GetStatusAsync(item.Anime.ID));
        Assert.Contains(item, vm.Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ColdVisitLoadsTheCachedRoundAndUsesManualPreferencesOnlyWhenThereIsNoProfile(bool hasProfile)
    {
        await RunProductionMigrationAsync();
        var source = new NoNetworkSource();
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var manual = RecommendationFeature.FromTag("手动标签");
        await fixture.Service.SetFeaturePreferenceAsync(manual, RecommendationAdjustment.Like);
        var recorded = new RecommendationFeatureProfile(RecommendationFeature.FromTag("已有证据"), 8, null,
            [new RecommendationEvidence(9, "看过的作品", 8)]);
        var saved = new RecommendationSnapshot(RecommendationSnapshot.CurrentSchemaVersion,
            DateTimeOffset.UtcNow, true, [Item(1)], hasProfile ? [recorded] : []);
        using var store = new RecommendationSnapshotStore(new CacheService(DbFactory));
        Assert.True(await store.TryCommitAsync(saved, store.CaptureVersion(), default));
        var browse = new RecommendationBrowseState();
        var vm = fixture.Open(browse);

        await vm.LoadAsync();

        Assert.False(vm.HasError, vm.Message);
        Assert.Equal(1, Assert.Single(vm.Items).Anime.ID);
        Assert.Equal(hasProfile ? recorded.Feature : manual, Assert.Single(vm.Profile).Feature);
        Assert.False(vm.IsColdStart);
        Assert.Equal(vm.Profile, browse.Profile);
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task ClearingAnAdjustmentKeepsTheEvidenceAndSavedTagsInTheirOriginalOrder()
    {
        await RunProductionMigrationAsync();
        var source = new NoNetworkSource();
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var recorded = new RecommendationFeatureProfile(RecommendationFeature.FromTag("推断"), 4, null,
            [new RecommendationEvidence(7, "作品", 4)]);
        var saved = new RecommendationFeatureProfile(RecommendationFeature.FromTag("收藏"), 0, null, [], IsSavedTag: true);
        var manual = RecommendationFeature.FromTag("手动");
        var state = CreateState();
        state.Profile = [recorded, saved];
        var vm = fixture.Open(state);
        await vm.LoadAsync();

        foreach (var feature in new[] { recorded.Feature, saved.Feature, manual })
        {
            await vm.SetPreferenceAsync(feature, RecommendationAdjustment.Reduce);
            Assert.Equal(RecommendationAdjustment.Reduce, vm.Profile.Single(p => p.Feature == feature).Adjustment);
            await vm.SetPreferenceAsync(feature, null);
        }

        Assert.Equal([recorded, saved], vm.Profile);
        Assert.Equal(vm.Profile, state.Profile);
        Assert.Equal(0, source.UnexpectedCalls);
        Assert.Equal(7, Assert.Single(vm.Profile[0].Evidence).AnimeId);
    }

    [Fact]
    public async Task SkippingIsTemporaryButNotInterestedWritesTheTrackingStatus()
    {
        await RunProductionMigrationAsync();
        var source = new NoNetworkSource();
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var state = CreateState();
        var vm = fixture.Open(state);
        await vm.LoadAsync();

        vm.Skip(vm.SelectedItem!);
        Assert.Equal(2, vm.SelectedItem!.Anime.ID);
        await vm.MarkNotInterestedAsync(vm.SelectedItem);

        Assert.Empty(vm.Items);
        Assert.Null(vm.SelectedItem);
        Assert.Null(await fixture.Service.GetTrackingStatusAsync(1));
        Assert.Equal(AnimeTrackingStatus.NotInterested, await fixture.Service.GetTrackingStatusAsync(2));
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task SavePreference_PersistsWithoutReplacingListOrSelection()
    {
        await RunProductionMigrationAsync();
        var source = new NoNetworkSource();
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var state = CreateState();
        var vm = fixture.Open(state);
        await vm.LoadAsync();
        var items = vm.Items;
        var selected = vm.SelectedItem;
        var feature = new RecommendationFeature(RecommendationFeatureKind.Tag, "旅行", "旅行");

        await vm.SetPreferenceAsync(feature, RecommendationAdjustment.Like);

        Assert.Same(items, vm.Items);
        Assert.Same(selected, vm.SelectedItem);
        Assert.True(state.HasPendingPreferences);
        Assert.Equal(0, source.UnexpectedCalls);
        Assert.Equal(RecommendationAdjustment.Like, Assert.Single(await fixture.Service.GetFeaturePreferencesAsync()).Adjustment);

        await vm.SetPreferenceAsync(feature, null);
        Assert.Empty(await fixture.Service.GetFeaturePreferencesAsync());
        Assert.Same(items, vm.Items);
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task SaveTag_FailureRetainsOriginalStateAndReenablesEditor()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new RecommendationFixture(DbFactory, new NoNetworkSource());
        var vm = fixture.Open(CreateState());
        var tag = new RecommendationTagPreference(
            new RecommendationFeature(RecommendationFeatureKind.Tag, "旅行", "旅行"), null);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            vm.SaveTagAsync(tag, RecommendationAdjustment.Like, cancellation.Token));

        Assert.Null(tag.Adjustment);
        Assert.True(tag.CanEdit);
        Assert.False(vm.BrowseState.HasPendingPreferences);
    }

    [Fact]
    public async Task ReturnVisit_RestoresSelectionSectionAndTemporarySkipWithoutNetwork()
    {
        await RunProductionMigrationAsync();
        var source = new NoNetworkSource();
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var state = CreateState();
        state.SelectedAnimeId = 2;
        state.SkippedIds.Add(1);
        state.Section = RecommendationSection.Profile;
        state.HorizontalOffset = 120;
        var vm = fixture.Open(state);

        await vm.LoadAsync();

        Assert.Equal(2, vm.SelectedItem?.Anime.ID);
        Assert.Single(vm.Items);
        Assert.Equal(RecommendationSection.Profile, state.Section);
        Assert.Equal(120, state.HorizontalOffset);
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task SuspendingAnExpiredRoundKeepsThePublishedProfileAndReturningRetriesTheRefresh()
    {
        await RunProductionMigrationAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new NoNetworkSource
        {
            Popular = () =>
            {
                started.TrySetResult();
                return release.Task;
            },
        };
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var state = CreateState(TimeSpan.FromHours(25));
        state.Profile = [new(RecommendationFeature.FromTag("旅行"), 2, null, [])];
        state.SkippedIds.Add(1);
        var savedProfile = state.Profile;
        var vm = fixture.Open(state);
        using var visit = new CancellationTokenSource();
        var loading = vm.LoadAsync(visit.Token);
        try
        {
            await started.Task.WaitAsync(ActionBudget);
            Assert.True(vm.IsBusy);
            Assert.True(vm.IsRefreshing);
            visit.Cancel();
            vm.Suspend();

            Assert.False(vm.IsBusy);
            Assert.False(vm.IsRefreshing);
            Assert.Same(savedProfile, state.Profile);
            Assert.Equal(2, Assert.Single(vm.Items).Anime.ID);
        }
        finally
        {
            release.SetResult([]);
            await loading.WaitAsync(ActionBudget);
        }

        Assert.Same(savedProfile, state.Profile);
        Assert.Contains(1, state.SkippedIds);
        await vm.LoadAsync().WaitAsync(ActionBudget);
        Assert.Empty(state.SkippedIds);
        Assert.Empty(vm.Items);
        Assert.False(vm.HasError);
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task SavingAPreviewTagNotifiesTheDirectionAndEachChoiceWithoutReselectingTheTitle()
    {
        await RunProductionMigrationAsync();
        var source = new NoNetworkSource { Tags = () => Task.FromResult<List<Tag>>([new("旅行")]) };
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var vm = fixture.Open(CreateState());
        vm.SelectedItem = Item(1);
        await vm.LoadSelectedTagsAsync();
        var tag = Assert.Single(vm.SelectedTags);
        var changes = new List<string?>();
        tag.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        Assert.True(tag.IsUnset);

        await vm.SaveTagAsync(tag, RecommendationAdjustment.Reduce, CancellationToken.None);

        Assert.Same(tag, Assert.Single(vm.SelectedTags));
        Assert.True(tag.IsReduced);
        Assert.False(tag.IsUnset);
        Assert.False(tag.IsLiked);
        Assert.Equal("减少推荐", tag.DirectionText);
        Assert.True(tag.CanEdit);
        Assert.Contains(nameof(tag.IsReduced), changes);
        Assert.Contains(nameof(tag.IsLiked), changes);
        Assert.Contains(nameof(tag.IsUnset), changes);
        Assert.Contains(nameof(tag.DirectionText), changes);
        Assert.Equal(0, source.UnexpectedCalls);
    }

    [Fact]
    public async Task InvalidPreferences_AreDisplayedButNotUsedToGenerateProfile()
    {
        await RunProductionMigrationAsync();
        using (var connection = await DbFactory.OpenAsync())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO recommendation_feature_preferences VALUES(1,'legacy:bangumi:9','旧制作方',1,'2026-10-19',1);
                INSERT INTO saved_tags VALUES('未知标签',1);
                """;
            await command.ExecuteNonQueryAsync();
        }
        var source = new NoNetworkSource { Popular = () => Task.FromResult(new List<Anime>()) };
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var vm = fixture.Open(new RecommendationBrowseState());
        Assert.True(await vm.RefreshAsync());
        Assert.Empty(fixture.Service.LastProfile);
        var invalid = Assert.Single(vm.Profile);
        Assert.Equal("legacy:bangumi:9", invalid.Feature.Key); Assert.Contains("已失效", invalid.Feature.DisplayName);
        Assert.Equal(RecommendationAdjustment.Like, invalid.Adjustment);
        await vm.SetPreferenceAsync(invalid.Feature, null);
        Assert.Empty(await fixture.Service.GetFeaturePreferencesAsync());
    }

    private static RecommendationBrowseState CreateState(TimeSpan? age = null) => new()
    {
        Snapshot = new RecommendationSnapshot(RecommendationSnapshot.CurrentSchemaVersion,
            DateTimeOffset.UtcNow - (age ?? TimeSpan.Zero), false, [Item(1), Item(2)]),
    };

    private static RecommendationItem Item(int id) => new(
        new Anime(id, $"作品{id}", null, [], null, null, "", 2026, 1), 1, [], false, true);

    // 只允许当前用例显式提供的查询，不连接真实资料服务。
    private sealed class NoNetworkSource : StrictAnimeDataSource
    {
        public Func<Task<List<Tag>>>? Tags { get; init; }
        public Func<Task<List<Anime>>>? Popular { get; init; }
        public override Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
            => Popular?.Invoke() ?? base.GetAnimeBySeasonAsync(year, season, ct);
        public override Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct)
            => Tags?.Invoke() ?? base.GetTagsAsync(animeID, ct);
    }
}
