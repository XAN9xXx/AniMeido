using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;
using System.Text.Json;

namespace AniMeido.Tests;

public class RecommendationLoadMoreTests : DbTestBase
{
    private const string SnapshotKey = "recommendations:metadata:snapshot:v1";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public async Task CompleteQueryDoesNotRequireTheCallingUiContext(bool loadMore)
    {
        await RunProductionMigrationAsync();
        await new SavedTagService(DbFactory).SaveTagAsync("科幻");
        await using var fixture = new RecommendationFixture(DbFactory, new PagedSource());
        var gate = (SemaphoreSlim)typeof(RecommendationService)
            .GetField("_refreshGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Service)!;
        var ui = new PausedUiContext();
        Task operation;
        await gate.WaitAsync();
        try
        {
            operation = ui.Start<Task>(() => loadMore
                ? fixture.Service.LoadMoreAsync(InitialSnapshot(), new HashSet<int>())
                : fixture.Service.RefreshAsync());
        }
        finally
        {
            gate.Release();
        }

        try
        {
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, ui.PostCount);
        }
        finally
        {
            ui.Resume();
            await Task.WhenAny(operation).WaitAsync(TimeSpan.FromSeconds(5));
            await operation.ConfigureAwait(
                ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    [Fact]
    public async Task LegacyBangumiSnapshot_IsNotReadAsPublicIds()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new RecommendationFixture(DbFactory, new PagedSource());
        await fixture.Cache.SetCacheAsync("recommendations:snapshot:v1",
            JsonSerializer.Serialize(InitialSnapshot(), JsonOptions), TimeSpan.FromDays(90));

        Assert.Null(await fixture.Service.GetCachedSnapshotAsync(allowExpired: true));
        Assert.NotNull(await fixture.Cache.GetCacheAsync("recommendations:snapshot:v1"));
    }

    [Fact]
    public async Task LoadMore_PersistsShownItemsAndExcludesThemAfterRestart()
    {
        await RunProductionMigrationAsync();
        var source = new PagedSource();
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var first = InitialSnapshot();
        await fixture.Cache.SetCacheAsync(SnapshotKey,
            JsonSerializer.Serialize(first, JsonOptions), TimeSpan.FromDays(90));

        var next = await fixture.Service.LoadMoreAsync(first, new HashSet<int>());

        Assert.Equal(20, next.Items.Count);
        Assert.Equal(21, next.Snapshot.Items.Count);
        Assert.Equal(first.GeneratedAt, next.Snapshot.GeneratedAt);
        await using var resumed = new RecommendationFixture(DbFactory, new PagedSource());
        var restored = await resumed.Service.GetCachedSnapshotAsync(allowExpired: false);
        Assert.NotNull(restored);
        Assert.Equal(next.Snapshot.Items.Select(item => item.Anime.ID),
            restored.Items.Select(item => item.Anime.ID));

        var later = await resumed.Service.LoadMoreAsync(restored, new HashSet<int>());
        Assert.DoesNotContain(later.Items,
            item => restored.Items.Any(shown => shown.Anime.ID == item.Anime.ID));
    }

    [Fact]
    public async Task OldPageCanKeepBrowsingWithoutOverwritingANewerCachedRound()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new RecommendationFixture(DbFactory, new PagedSource());
        var oldPage = InitialSnapshot();
        var newer = oldPage with { GeneratedAt = oldPage.GeneratedAt.AddSeconds(1), HasMore = false };
        await fixture.Cache.SetCacheAsync(SnapshotKey,
            JsonSerializer.Serialize(newer, JsonOptions), TimeSpan.FromDays(90));

        var page = await fixture.Service.LoadMoreAsync(oldPage, new HashSet<int>());

        Assert.NotEmpty(page.Items);
        var cached = await fixture.Service.GetCachedSnapshotAsync(allowExpired: true);
        Assert.NotNull(cached);
        Assert.Equal(newer.GeneratedAt, cached.GeneratedAt);
        Assert.False(cached.HasMore);
        Assert.Single(cached.Items);
    }

    [Fact]
    public async Task RefreshDuringLoadMore_ReleasesLoadingState()
    {
        await RunProductionMigrationAsync();
        var source = new PagedSource(blockDetails: true);
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var vm = fixture.Open(new RecommendationBrowseState
        {
            Snapshot = InitialSnapshot(),
        });
        await vm.LoadAsync();

        var loading = vm.LoadMoreAsync();
        await source.DetailStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var refreshing = vm.RefreshAsync();
        Assert.False(vm.IsLoadingMore);
        source.ReleaseDetails.TrySetResult();
        await Task.WhenAll(loading, refreshing).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsLoadingMore);
        Assert.False(vm.IsRefreshing);
    }

    [Fact]
    public async Task InvalidatedRound_LoadMoreDoesNotRestoreRemovedCache()
    {
        await RunProductionMigrationAsync();
        await using var fixture = new RecommendationFixture(DbFactory, new PagedSource());
        var snapshot = InitialSnapshot();
        await fixture.Cache.SetCacheAsync(SnapshotKey,
            JsonSerializer.Serialize(snapshot, JsonOptions), TimeSpan.FromDays(90));
        await fixture.Service.SetFeaturePreferenceAsync(snapshot.RoundProfile![0].Feature,
            RecommendationAdjustment.Like);

        var page = await fixture.Service.LoadMoreAsync(snapshot, new HashSet<int>());

        Assert.NotEmpty(page.Items);
        Assert.Null(await fixture.Service.GetCachedSnapshotAsync(allowExpired: true));
    }

    [Fact]
    public async Task HideDuringLoadMore_DoesNotWaitForRemoteRequestOrRestoreCache()
    {
        await RunProductionMigrationAsync();
        var source = new PagedSource(blockDetails: true);
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var snapshot = InitialSnapshot();
        await fixture.Cache.SetCacheAsync(SnapshotKey,
            JsonSerializer.Serialize(snapshot, JsonOptions), TimeSpan.FromDays(90));
        var loading = fixture.Service.LoadMoreAsync(snapshot, new HashSet<int>());
        await source.DetailStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            await fixture.Service.HideAnimeAsync(2, "作品2").WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            source.ReleaseDetails.TrySetResult();
        }

        var result = await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEmpty(result.Items);
        Assert.DoesNotContain(result.Items, item => item.Anime.ID == 2);
        Assert.Null(await fixture.Service.GetCachedSnapshotAsync(allowExpired: true));

        var later = await fixture.Service.LoadMoreAsync(result.Snapshot, new HashSet<int>());
        Assert.NotEmpty(later.Items);
        Assert.DoesNotContain(later.Items, item => result.Snapshot.Items.Any(
            shown => shown.Anime.ID == item.Anime.ID));
    }

    [Fact]
    public async Task HideDuringAutomaticRefresh_DoesNotShowARefreshError()
    {
        await RunProductionMigrationAsync();
        await new SavedTagService(DbFactory).SaveTagAsync("科幻");
        var source = new PagedSource(blockDetails: true);
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var browse = new RecommendationBrowseState
        {
            Snapshot = InitialSnapshot() with
            {
                GeneratedAt = DateTimeOffset.UtcNow.AddDays(-2),
            },
        };
        var vm = fixture.Open(browse);
        var loading = vm.LoadAsync();
        await source.DetailStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            await vm.HideAsync(browse.Snapshot.Items[0]).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            source.ReleaseDetails.TrySetResult();
        }

        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.HasError);
        Assert.Empty(vm.Items);
        Assert.Equal("已从推荐中隐藏，可在“已隐藏”中恢复。", vm.Message);
        Assert.Contains("已保留上次结果", vm.RefreshNotice);
    }

    [Fact]
    public async Task FollowDuringManualRefresh_ReportsUnappliedResultWithoutReplacingItems()
    {
        await RunProductionMigrationAsync();
        await new SavedTagService(DbFactory).SaveTagAsync("科幻");
        var source = new PagedSource(blockDetails: true);
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var snapshot = InitialSnapshot();
        var vm = fixture.Open(new RecommendationBrowseState
        {
            Snapshot = snapshot,
        });
        await vm.LoadAsync();
        var refreshing = vm.RefreshAsync(preferNewBatch: true);
        await source.DetailStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            await vm.ToggleFollowingAsync(snapshot.Items[0], CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            source.ReleaseDetails.TrySetResult();
        }

        Assert.False(await refreshing.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(vm.HasError);
        Assert.Equal(snapshot.Items.Select(item => item.Anime.ID),
            vm.Items.Select(item => item.Anime.ID));
        Assert.Contains("已关注", vm.Message);
        Assert.Contains("已保留上次结果", vm.RefreshNotice);

        await vm.SetPreferenceAsync(snapshot.RoundProfile![0].Feature,
            RecommendationAdjustment.Like);
        Assert.Equal("偏好已保存，刷新推荐后生效。", vm.Message);
        Assert.Contains("已保留上次结果", vm.RefreshNotice);
    }

    [Fact]
    public async Task ServiceShutdownWaitsForActualQueryAndCancelsQueuedRefresh()
    {
        await RunProductionMigrationAsync();
        var source = new PagedSource(blockDetails: true, delayCancellation: true);
        await using var fixture = new RecommendationFixture(DbFactory, source);
        var loading = fixture.Service.LoadMoreAsync(InitialSnapshot(), new HashSet<int>());
        Task? queued = null;

        try
        {
            await source.DetailStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queued = fixture.Service.RefreshAsync();
            var stopping = fixture.Service.DisposeAsync().AsTask();
            await source.RequestCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(stopping.IsCompleted);
            Assert.Same(stopping, fixture.Service.DisposeAsync().AsTask());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => fixture.Service.RefreshAsync());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(TimeSpan.FromSeconds(5)));
            source.ReleaseDetails.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading.WaitAsync(TimeSpan.FromSeconds(5)));
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            source.ReleaseDetails.TrySetResult();
            var finished = Task.WhenAll(loading, queued ?? Task.CompletedTask);
            await Task.WhenAny(finished).WaitAsync(TimeSpan.FromSeconds(5));
            await finished
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    [Fact]
    public async Task CandidateShutdownWaitsForNetworkQueriesAndCancelsGateWaiters()
    {
        var source = new PagedSource(delayCancellation: true, blockTags: true);
        await using var candidates = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        var queries = Enumerable.Range(1, 5)
            .Select(id => candidates.GetPreviewAsync(id, CancellationToken.None)).ToArray();

        try
        {
            await source.DetailStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var stopping = candidates.DisposeAsync().AsTask();
            await source.RequestCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(stopping.IsCompleted);
            Assert.Same(stopping, candidates.DisposeAsync().AsTask());
            await Assert.ThrowsAsync<ObjectDisposedException>(() =>
                candidates.GetPreviewAsync(6, CancellationToken.None));
            source.ReleaseDetails.TrySetResult();
            foreach (var query in queries)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.WaitAsync(TimeSpan.FromSeconds(5)));
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            source.ReleaseDetails.TrySetResult();
            Task completed = Task.WhenAll(queries);
            await Task.WhenAny(completed).WaitAsync(TimeSpan.FromSeconds(5));
            await completed.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private static RecommendationSnapshot InitialSnapshot()
    {
        var feature = new RecommendationFeature(
            RecommendationFeatureKind.Tag, "科幻", "科幻");
        var profile = new RecommendationFeatureProfile(feature, 2.5, null, [],
            IsSavedTag: true);
        var anime = PagedSource.Anime(1);
        return new RecommendationSnapshot(
            RecommendationSnapshot.CurrentSchemaVersion,
            DateTimeOffset.UtcNow,
            true,
            [new RecommendationItem(anime, 2.5, [], true, true)],
            [profile],
            HasMore: true);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private sealed class PagedSource(
        bool blockDetails = false,
        bool delayCancellation = false,
        bool blockTags = false) : IAnimeDataSource
    {
        public TaskCompletionSource DetailStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseDetails { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource RequestCancelled { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public static Anime Anime(int id) => new(id, $"作品{id}", null, [],
            new DateOnly(2026, 1, 1), null, string.Empty, 2026, 1, Score: 8);

        public async Task<Anime?> GetAnimeDetailAsync(int id, CancellationToken ct)
        {
            DetailStarted.TrySetResult();
            if (blockDetails)
                await WaitForReleaseAsync(ct);
            return Anime(id);
        }

        private async Task WaitForReleaseAsync(CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() => RequestCancelled.TrySetResult());
            await ReleaseDetails.Task.WaitAsync(delayCancellation ? CancellationToken.None : cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }

        public Task<(List<Anime> Results, int Total)> SearchByTagAsync(string tag,
            int offset, string sort, CancellationToken ct,
            string? airDateFrom = null, string? airDateTo = null)
        {
            if (airDateFrom is null)
                return Task.FromResult((new List<Anime>(), 0));
            var items = Enumerable.Range(offset + 1, Math.Min(20, 45 - offset))
                .Select(Anime).ToList();
            return Task.FromResult((items, 45));
        }

        public async Task<List<Tag>> GetTagsAsync(int id, CancellationToken ct)
        {
            if (blockTags)
            {
                DetailStarted.TrySetResult();
                await WaitForReleaseAsync(ct);
            }
            return [];
        }
        public Task<List<Studio>> GetStudioAsync(int id, CancellationToken ct)
            => Task.FromResult(new List<Studio>());
        public Task<List<VoiceActor>> GetCVsAsync(int id, CancellationToken ct)
            => Task.FromResult(new List<VoiceActor>());
        public Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season,
            CancellationToken ct) => Task.FromResult(new List<Anime>());
        public Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct)
            => throw new NotSupportedException();
        public Task<List<CharacterRole>> GetCharacterRolesAsync(int id,
            CancellationToken ct) => throw new NotSupportedException();
        public Task<List<PersonWork>> GetPersonWorksAsync(int id,
            CancellationToken ct) => throw new NotSupportedException();
        public Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(
            string keyword, int offset, CancellationToken ct)
            => throw new NotSupportedException();
    }
}
