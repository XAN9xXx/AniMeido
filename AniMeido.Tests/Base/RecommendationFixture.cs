using AniMeido.Contracts;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Tests;

internal sealed class RecommendationFixture : IAsyncDisposable
{
    private readonly RecommendationCandidateProvider _candidates;

    internal RecommendationFixture(SqliteConnectionFactory database, IAnimeDataSource source)
    {
        Cache = new CacheService(database);
        _candidates = new RecommendationCandidateProvider(source, NullLogger<RecommendationCandidateProvider>.Instance);
        Service = new RecommendationService(database, new TrackingService(database), new SavedTagService(database),
            new ArchiveService(database), new BrowseHistoryService(database), new ActionCenterService(database),
            Cache, _candidates);
    }

    internal CacheService Cache { get; }
    internal RecommendationService Service { get; }

    internal RecommendationViewModel Open(RecommendationBrowseState state, ILogger? logger = null) =>
        new(Service, state, logger ?? NullLogger.Instance);

    public async ValueTask DisposeAsync()
    {
        try { await Service.DisposeAsync(); }
        finally { await _candidates.DisposeAsync(); }
    }
}
