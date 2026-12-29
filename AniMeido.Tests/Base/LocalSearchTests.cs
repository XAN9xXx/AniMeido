using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;

namespace AniMeido.Tests;

public sealed class LocalSearchTests : DbTestBase
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ConcurrentReadsKeepStatusPriorityAndNewestFirstWithinEachGroup()
    {
        await RunProductionMigrationAsync();
        var tracking = new TrackingService(DbFactory);
        (int Id, AnimeTrackingStatus Status)[] expected =
        [
            (9, AnimeTrackingStatus.Watching),
            (3, AnimeTrackingStatus.Watching),
            (-4, AnimeTrackingStatus.PlanToWatch),
            (15, AnimeTrackingStatus.NotInterested),
            (8, AnimeTrackingStatus.Following),
            (25, AnimeTrackingStatus.Completed),
            (7, AnimeTrackingStatus.Dropped),
        ];
        foreach (var (id, status) in expected.Reverse())
        {
            await tracking.SetStatusWithTimestampAsync(id, status,
                id == 3 ? "2026-01-01T00:00:00Z" : "2026-02-01T00:00:00Z");
        }
        await tracking.SetStatusAsync(2, AnimeTrackingStatus.Blocked);

        var requested = new ConcurrentQueue<int>();
        var first = new TaskCompletionSource<Anime?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reachedLast = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Details((id, token) =>
        {
            requested.Enqueue(id);
            if (id == 9) return first.Task.WaitAsync(token);
            if (id == 7) reachedLast.TrySetResult();
            return Task.FromResult<Anime?>(Item(id));
        });
        var search = new LocalSearchService(tracking, source, NullLogger<LocalSearchService>.Instance)
            .SearchTrackedAsync("  SHOW  ");
        try
        {
            await reachedLast.Task.WaitAsync(Budget);
            Assert.False(search.IsCompleted);
            first.SetResult(Item(9));

            var results = await search.WaitAsync(Budget);

            Assert.Equal(expected, results.Select(item => (item.Anime.ID, item.TrackingStatus)));
            Assert.Equal(expected.Select(item => item.Id).Order(), requested.Order());
        }
        finally
        {
            first.TrySetResult(null);
            await search.WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task MissingAndRateLimitedDetailsLeaveNoGapsOrRepeatedWarnings()
    {
        await RunProductionMigrationAsync();
        var tracking = new TrackingService(DbFactory);
        await tracking.SetStatusAsync(1, AnimeTrackingStatus.Watching);
        await tracking.SetStatusAsync(2, AnimeTrackingStatus.NotInterested);
        await tracking.SetStatusAsync(3, AnimeTrackingStatus.Completed);
        await tracking.SetStatusAsync(4, AnimeTrackingStatus.Dropped);
        var source = new Details((id, _) => id switch
        {
            1 => Task.FromResult<Anime?>(null),
            2 => Task.FromResult<Anime?>(Item(id) with { Title = "无关" }),
            3 => Task.FromException<Anime?>(MetadataServiceException.RateLimited()),
            _ => Task.FromResult<Anime?>(Item(id) with { Title = "命中别名", AlternateTitles = ["Show"] }),
        });
        var logger = new RecordingLogger<LocalSearchService>();

        var service = new LocalSearchService(tracking, source, logger);
        var result = Assert.Single(await service.SearchTrackedAsync("show").WaitAsync(Budget));

        Assert.Equal(4, result.Anime.ID);
        Assert.Equal(AnimeTrackingStatus.Dropped, result.TrackingStatus);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task BlankQuerySkipsBothTrackingAndDetails()
    {
        // 不初始化表，任何追番读取都会失败。
        var source = new Details((_, _) => throw new InvalidOperationException("Unexpected detail read."));
        var service = new LocalSearchService(new TrackingService(DbFactory), source, NullLogger<LocalSearchService>.Instance);

        Assert.Empty(await service.SearchTrackedAsync("   ").WaitAsync(Budget));
    }

    private static Anime Item(int id) => new(id, $"show {id}", null, [], null, null, "", 2026, 1);

    private sealed class Details(Func<int, CancellationToken, Task<Anime?>> get) : StrictAnimeDataSource
    {
        public override Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct) => get(animeID, ct);
    }
}
