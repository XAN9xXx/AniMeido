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

    internal static RecommendationCandidateProvider CreateCandidates()
        => new(new NoNetworkSource(), NullLogger<RecommendationCandidateProvider>.Instance);

    private sealed class NoNetworkSource : StrictAnimeDataSource
    {
        public override Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
            => throw new NotSupportedException("Personal data operations must not request candidates.");
    }
}
