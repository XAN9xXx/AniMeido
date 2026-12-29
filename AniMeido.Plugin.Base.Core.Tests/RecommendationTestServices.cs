using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

internal static class RecommendationTestServices
{
    internal static RecommendationService CreateService(SqliteConnectionFactory factory,
        RecommendationCandidateProvider candidates, CacheService? cache = null) => new(
        factory, new TrackingService(factory), new SavedTagService(factory),
        new ArchiveService(factory), new BrowseHistoryService(factory),
        new ActionCenterService(factory), cache ?? new CacheService(factory), candidates);

    internal static async Task WaitForPauseAsync(Task operation, Func<bool> paused,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(paused))] string? condition = null)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!paused() && !operation.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(10);
        if (operation.IsCompleted) await operation;
        Assert.False(operation.IsCompleted, $"Operation completed before {condition}");
        Assert.True(paused(), $"Timed out waiting for {condition}");
    }

    internal static RecommendationCandidateProvider CreateCandidates()
        => new(new NoNetworkSource(), NullLogger<RecommendationCandidateProvider>.Instance);

    private sealed class NoNetworkSource : StrictAnimeDataSource
    {
        public override Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
            => throw new NotSupportedException("Personal data operations must not request candidates.");
    }
}
