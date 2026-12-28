using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace AniMeido.Plugin.Base.Services;

/// <summary>推荐的资料读取边界。公共资料与通用来源共用并发预算，但批量读取、身份合并和词表仅由前者提供。</summary>
internal sealed class RecommendationCatalog : IDisposable
{
    private readonly IAnimeDataSource _dataSource;
    private readonly MetadataDataSource? _metadata;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _networkGate = new(4);

    internal RecommendationCatalog(IAnimeDataSource source, ILogger logger)
    {
        // 发现使用公共作品身份；个人记录适配器会为旧记录保留原 ID。
        _metadata = PersonalAnimeDataSource.GetMetadataSource(source);
        _dataSource = _metadata ?? source;
        _logger = logger;
    }

    internal bool SupportsCombinedDetails => _metadata is not null;

    internal IRecommendationTagSource? OpenTagWindow(CancellationToken ct)
        => _metadata is null ? _dataSource as IRecommendationTagSource
            : new MetadataDataSource.RecommendationWindow(_metadata, ct);

    internal async Task<List<MetadataVocab>?> TryReadVocabularyAsync(IRecommendationTagSource? source, CancellationToken ct)
    {
        if (source is not MetadataDataSource.RecommendationWindow window) return null;
        try
        {
            return await WithNetworkGateAsync(_ => window.Vocabulary, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 词表暂不可用时仍可取详情和人物，标签按分类重试。
            LogEnrichmentFailure(ex, ct);
            return null;
        }
    }

    internal Task<RecommendationTagPage[]> ReadTagPagesAsync(IRecommendationTagSource? source, string tag,
        RecommendationTagRange[] ranges, Func<int, bool> excluded, CancellationToken ct)
        => WithNetworkGateAsync(token => source is null
            ? ReadSingleTagPageAsync(tag, ranges[0], token)
            : source.ReadTagPagesAsync(tag, ranges, excluded, token), ct);

    private async Task<RecommendationTagPage[]> ReadSingleTagPageAsync(
        string tag, RecommendationTagRange range, CancellationToken ct)
    {
        var (items, total) = await _dataSource.SearchByTagAsync(tag, range.Offset, "rank", ct, range.From, range.To);
        return [new(items, total, range.Offset + items.Count)];
    }

    internal Task<List<PersonWork>> GetWorksAsync(RecommendationFeatureKind kind, int id, CancellationToken ct)
        => WithNetworkGateAsync(token => kind == RecommendationFeatureKind.Studio && _metadata is not null
            ? _metadata.GetStudioWorksAsync(id, token)
            : _dataSource.GetPersonWorksAsync(id, token), ct);

    internal Task<List<Anime>> GetSeasonAsync(int year, Season season, CancellationToken ct)
        => WithNetworkGateAsync(token => _dataSource.GetAnimeBySeasonAsync(year, season, token), ct);

    internal async Task<(RecommendationCandidate[] Items, List<MetadataVocab> Vocabulary)> GetTaggedSeasonAsync(
        int year, Season season, CancellationToken ct)
    {
        var source = _metadata ?? throw new InvalidOperationException("当前来源不提供分季标签。");
        var vocabulary = await WithNetworkGateAsync(token => source.TagVocabAsync(token), ct);
        var items = await WithNetworkGateAsync(token => source.GetSeasonWithTagsAsync(year, season, vocabulary, token), ct);
        return (items, vocabulary);
    }

    internal async Task<IReadOnlyDictionary<
        int,
        IReadOnlyList<RecommendationFeature>>> GetFeaturesAsync(
            IReadOnlyList<RecommendationSeed> seeds,
            CancellationToken cancellationToken)
    {
        var result = new ConcurrentDictionary<
            int,
            IReadOnlyList<RecommendationFeature>>();
        await Parallel.ForEachAsync(
            seeds,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = 4,
            },
            async (seed, token) =>
            {
                result[seed.AnimeId] = await GetAnimeFeaturesAsync(
                    seed.AnimeId,
                    token);
            });
        return result;
    }

    internal HashSet<int> ExpandKnownExcludedIds(IEnumerable<int> ids)
        => _metadata?.ExpandKnownMergedIds(ids) ?? ids.ToHashSet();

    internal int KnownId(int id) => _metadata?.KnownRecommendationId(id) ?? id;

    internal async Task<IReadOnlyDictionary<int, RecommendationReference>> ReadReferencesAsync(
        IReadOnlyList<RecommendationSeed> ordered, IEnumerable<int> localIds, CancellationToken cancellationToken)
    {
        const int budget = 30;
        var token = cancellationToken;
        if (_metadata is not { } metadata)
        {
            var seeds = await ResolveTitlesAsync(ordered.Take(budget).ToArray(), token);
            var features = await GetFeaturesAsync(seeds, token);
            return seeds.ToDictionary(s => s.AnimeId, s => new RecommendationReference(
                s.AnimeId, s.Title, features[s.AnimeId], []));
        }

        var ids = ordered.Select(seed => seed.AnimeId).Union(localIds).ToArray();
        if (ids.Length == 0) return new Dictionary<int, RecommendationReference>();
        IReadOnlyDictionary<string, string> vocabulary;
        try { vocabulary = await WithNetworkGateAsync(metadata.GetContentVocabularyAsync, token); }
        catch (Exception ex) when (ex is HttpRequestException or MetadataServiceException or System.Text.Json.JsonException)
        {
            LogEnrichmentFailure(ex, token);
            vocabulary = new Dictionary<string, string>();
        }
        var withPeople = ordered.Where(s => s.Weight != 0).Take(budget).Select(s => s.AnimeId).ToHashSet();
        var cached = await metadata.ReadCachedReferencesAsync(ids, withPeople, vocabulary, token);
        var missing = ordered.Where(s => !cached.ContainsKey(s.AnimeId)).Take(budget);
        var fetched = new ConcurrentDictionary<int, RecommendationReference>();
        await Parallel.ForEachAsync(missing,
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 },
            async (seed, ct) =>
            {
                try
                {
                    var item = await WithNetworkGateAsync(t => metadata.FetchReferenceAsync(seed.AnimeId,
                        withPeople.Contains(seed.AnimeId), vocabulary, t), ct);
                    if (item is not null) fetched[seed.AnimeId] = item;
                }
                catch (Exception ex) when (ex is HttpRequestException or MetadataServiceException or System.Text.Json.JsonException)
                {
                    LogEnrichmentFailure(ex, ct);
                }
            });
        foreach (var (id, item) in fetched) cached[id] = item;
        return cached;
    }

    internal async Task<IReadOnlyList<RecommendationSeed>> ResolveTitlesAsync(
        IReadOnlyList<RecommendationSeed> seeds,
        CancellationToken cancellationToken)
    {
        var result = new ConcurrentDictionary<int, RecommendationSeed>();
        await Parallel.ForEachAsync(
            seeds,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = 4,
            },
            async (seed, token) =>
            {
                if (!string.IsNullOrWhiteSpace(seed.Title))
                {
                    result[seed.AnimeId] = seed;
                    return;
                }

                var detail = await TryGetDetailAsync(seed.AnimeId, token);
                result[seed.AnimeId] = seed with
                {
                    Title = detail?.Title ?? AnimeTitleFallback.Untitled,
                };
            });
        return seeds.Select(seed => result[seed.AnimeId]).ToArray();
    }

    internal sealed class CandidateEnrichment
    {
        internal RecommendationCandidate? Detail { get; set; }
        internal bool DetailCompleted { get; set; }
        internal int DetailAttempts { get; set; }
        internal List<(string Category, string Code)> TagCodes { get; set; } = [];
        internal bool NeedsVocabulary => !DetailCompleted ||
            Categories.GetValueOrDefault(RecommendationFeatureKind.Tag) is { Features: null, Attempts: < 2 };
        internal Dictionary<RecommendationFeatureKind, FeatureRead> Categories { get; } = new();
    }

    internal sealed record FeatureRead(IReadOnlyList<RecommendationFeature>? Features, int Attempts);

    internal async Task EnrichAsync(int animeId, CandidateEnrichment state,
        IReadOnlyList<RecommendationFeatureKind> kinds, bool includeDetail, CancellationToken token,
        List<MetadataVocab>? vocabulary = null)
    {
        if (includeDetail && !state.DetailCompleted && state.DetailAttempts < 2)
        {
            try
            {
                if (_metadata is { } metadata)
                    (state.Detail, state.TagCodes) = await WithNetworkGateAsync(
                        ct => metadata.GetRecommendationDetailAsync(animeId, ct), token);
                else
                    state.Detail = await WithNetworkGateAsync(ct => _dataSource.GetAnimeDetailAsync(animeId, ct), token) is { } anime
                        ? new(anime, []) : null;
                state.DetailCompleted = true;
                state.DetailAttempts++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                state.DetailAttempts++;
                LogEnrichmentFailure(ex, token);
            }
        }
        // 自有资料服务在同一份详情里给出三类特征。重试词表时只重新翻译标签，不再读取作品详情。
        if (includeDetail && state.Detail is null && _metadata is not null) return;
        // 各类别保留成功空集合；只有失败类别下一次读取时重试一次。
        foreach (var kind in kinds)
        {
            state.Categories.TryGetValue(kind, out var previous);
            if (previous?.Features is not null || previous?.Attempts >= 2) continue;
            IReadOnlyList<RecommendationFeature>? features;
            try
            {
                features = kind switch
                {
                    RecommendationFeatureKind.Tag when includeDetail && _metadata is not null =>
                        vocabulary is null ? null : MetadataDataSource.RecommendationTags(state.TagCodes, vocabulary),
                    _ when includeDetail && _metadata is not null =>
                        state.Detail!.Features.Where(f => f.Kind == kind).ToArray(),
                    RecommendationFeatureKind.Tag => (await WithNetworkGateAsync(ct => _dataSource.GetTagsAsync(animeId, ct), token))
                        .Select(tag => new RecommendationFeature(kind, RecommendationCandidateProvider.NormalizeTag(tag.Name), tag.Name.Trim())).ToArray(),
                    RecommendationFeatureKind.Studio => (await WithNetworkGateAsync(ct => _dataSource.GetStudioAsync(animeId, ct), token))
                        .Select(studio => new RecommendationFeature(kind, studio.ID.ToString(System.Globalization.CultureInfo.InvariantCulture), studio.Name)).ToArray(),
                    RecommendationFeatureKind.VoiceActor => (await WithNetworkGateAsync(ct => _dataSource.GetCVsAsync(animeId, ct), token))
                        .Select(actor => new RecommendationFeature(kind, actor.VoiceActorId.ToString(System.Globalization.CultureInfo.InvariantCulture), actor.Name)).ToArray(),
                    _ => throw new ArgumentOutOfRangeException(nameof(kinds)),
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                features = null;
                LogEnrichmentFailure(ex, token);
            }
            state.Categories[kind] = new(features, (previous?.Attempts ?? 0) + 1);
        }
    }

    private void LogEnrichmentFailure(Exception exception, CancellationToken token)
    {
        if (!token.IsCancellationRequested && exception is not MetadataServiceException { IsRateLimited: true })
            _logger.LogWarning(exception, "Recommendation enrichment failed; retaining category state for the next request.");
    }

    internal async Task<RecommendationPreview> GetPreviewAsync(
        int animeId, CancellationToken cancellationToken)
    {
        // Unlike ranking enrichment, the editor must distinguish failure from an empty tag set.
        if (_metadata is { } metadata)
            return await WithNetworkGateAsync(ct => metadata.GetRecommendationPreviewAsync(animeId, ct), cancellationToken);
        var tags = await WithNetworkGateAsync(
            ct => _dataSource.GetTagsAsync(animeId, ct), cancellationToken);
        return new(tags.Where(tag => !string.IsNullOrWhiteSpace(tag.Name))
            .Select(tag => new RecommendationFeature(RecommendationFeatureKind.Tag,
                RecommendationCandidateProvider.NormalizeTag(tag.Name), tag.Name.Trim()))
            .DistinctBy(tag => tag.Key).ToArray(), []);
    }

    private async Task<IReadOnlyList<RecommendationFeature>>
        GetAnimeFeaturesAsync(
            int animeId,
            CancellationToken cancellationToken)
    {
        var tagsTask = TryGetAsync(
            ct => _dataSource.GetTagsAsync(animeId, ct),
            cancellationToken);
        var studiosTask = TryGetAsync(
            ct => _dataSource.GetStudioAsync(animeId, ct),
            cancellationToken);
        var actorsTask = TryGetAsync(
            ct => _dataSource.GetCVsAsync(animeId, ct),
            cancellationToken);
        await Task.WhenAll(tagsTask, studiosTask, actorsTask);
        return tagsTask.Result
            .Select(tag => new RecommendationFeature(
                RecommendationFeatureKind.Tag,
                RecommendationCandidateProvider.NormalizeTag(tag.Name),
                tag.Name.Trim()))
            .Concat(studiosTask.Result.Select(studio =>
                new RecommendationFeature(
                    RecommendationFeatureKind.Studio,
                    studio.ID.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    studio.Name)))
            .Concat(actorsTask.Result.Select(actor =>
                new RecommendationFeature(
                    RecommendationFeatureKind.VoiceActor,
                    actor.VoiceActorId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    actor.Name)))
            .DistinctBy(item => (item.Kind, item.Key))
            .ToArray();
    }

    private async Task<IReadOnlyList<T>> TryGetAsync<T>(
        Func<CancellationToken, Task<List<T>>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return await WithNetworkGateAsync(operation, cancellationToken);
        }
#pragma warning disable CA1031 // Missing one feature category is an expected partial remote failure.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                _logger.LogWarning(ex, "Recommendation feature enrichment failed; continuing with available features.");
            return [];
        }
#pragma warning restore CA1031
    }

    private async Task<Anime?> TryGetDetailAsync(
        int animeId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await WithNetworkGateAsync(
                ct => _dataSource.GetAnimeDetailAsync(animeId, ct),
                cancellationToken);
        }
#pragma warning disable CA1031 // A placeholder candidate can survive a failed detail enrichment.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                _logger.LogWarning(ex,
                    "Recommendation detail enrichment failed for {AnimeId}; retaining the candidate.", animeId);
            return null;
        }
#pragma warning restore CA1031
    }

    private async Task<T> WithNetworkGateAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        await _networkGate.WaitAsync(cancellationToken);
        try
        {
            return await operation(cancellationToken);
        }
        finally
        {
            _networkGate.Release();
        }
    }

    public void Dispose() => _networkGate.Dispose();
}
