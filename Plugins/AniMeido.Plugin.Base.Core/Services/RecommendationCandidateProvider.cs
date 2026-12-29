using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace AniMeido.Plugin.Base.Services;

public sealed class RecommendationCandidateProvider : IAsyncDisposable
{
    private const int EnrichedCandidateCount = 30;
    private static readonly IReadOnlyList<RecommendationFeatureKind> AllKinds = Enum.GetValues<RecommendationFeatureKind>();
    private readonly RecommendationCatalog _catalog;
    private readonly ILogger<RecommendationCandidateProvider> _logger;
    private readonly ServiceOperationLifetime _lifetime = new();

    public RecommendationCandidateProvider(
        IAnimeDataSource dataSource,
        ILogger<RecommendationCandidateProvider> logger)
    {
        _catalog = new RecommendationCatalog(dataSource, logger);
        _logger = logger;
    }

    internal HashSet<int> ExpandKnownExcludedIds(IEnumerable<int> ids) => _catalog.ExpandKnownExcludedIds(ids);
    internal int KnownId(int id) => _catalog.KnownId(id);

    internal async Task<IReadOnlyDictionary<int, IReadOnlyList<RecommendationFeature>>> GetFeaturesAsync(
        IReadOnlyList<RecommendationSeed> seeds, CancellationToken cancellationToken)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await _catalog.GetFeaturesAsync(seeds, request.Token);
    }

    internal async Task<IReadOnlyDictionary<int, RecommendationReference>> ReadReferencesAsync(
        IReadOnlyList<RecommendationSeed> ordered, IEnumerable<int> localIds, CancellationToken cancellationToken)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await _catalog.ReadReferencesAsync(ordered, localIds, request.Token);
    }

    internal async Task<IReadOnlyList<RecommendationSeed>> ResolveTitlesAsync(
        IReadOnlyList<RecommendationSeed> seeds, CancellationToken cancellationToken)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await _catalog.ResolveTitlesAsync(seeds, request.Token);
    }

    internal async Task<RecommendationPreview> GetPreviewAsync(int animeId, CancellationToken cancellationToken)
    {
        using var request = _lifetime.Begin(cancellationToken);
        return await _catalog.GetPreviewAsync(animeId, request.Token);
    }

    internal async Task<IReadOnlyList<RecommendationCandidate>> GetNextWindowAsync(
        CandidateRound round,
        int count,
        CancellationToken cancellationToken)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        var tagSource = _catalog.OpenTagWindow(cancellationToken);
        var selected = await SelectWindowAsync(round, count, tagSource, cancellationToken);
        var vocabulary = selected.Any(c => !round.Enriched.TryGetValue(c.Anime.ID, out var prior) || prior.NeedsVocabulary)
            ? await _catalog.TryReadVocabularyAsync(tagSource, cancellationToken) : null;
        var enriched = new ConcurrentBag<(int SourceId, RecommendationCandidate Item)>();
        var exhausted = new ConcurrentBag<int>();
        await Parallel.ForEachAsync(selected,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 },
            async (candidate, token) =>
            {
                var state = round.EnrichmentFor(candidate.Anime.ID);
                await _catalog.EnrichAsync(candidate.Anime.ID, state, AllKinds,
                    includeDetail: true, token, vocabulary);
                var result = state.Resolve(candidate, round.NegativeKinds, round.ExcludedIds);
                if (result.Item is { } item) enriched.Add((candidate.Anime.ID, item));
                else if (result.Exhausted) exhausted.Add(candidate.Anime.ID);
            });
        round.Exclude(ExpandKnownExcludedIds(round.ExcludedIds.Concat(exhausted)));
        round.TrimEnrichment(selected);
        // 探索资格只来自正式 ID。多个旧 ID 合并时也要固定顺序，不能由并发请求的完成顺序决定底稿。
        return enriched.Where(hit => !round.ExcludedIds.Contains(hit.Item.Anime.ID))
            .OrderBy(hit => hit.Item.Anime.ID)
            .ThenByDescending(hit => hit.SourceId == hit.Item.Anime.ID)
            .ThenBy(hit => hit.SourceId)
            .GroupBy(hit => hit.Item.Anime.ID, hit => hit.Item)
            .Select(group => group.First() with
            {
                Features = group.SelectMany(item => item.Features).DistinctBy(feature => (feature.Kind, feature.Key)).ToArray(),
                // 其他详情可能刚确认过 ID 合并。复用未上屏的候选时，也需用最新的前作 ID。
                PrequelIds = group.SelectMany(item => item.PrequelIds).Select(KnownId)
                    .Where(id => id != group.Key).Distinct().ToArray(),
            }).ToArray();
    }

    private async Task<CandidateSource[]> SelectWindowAsync(CandidateRound round, int count,
        IRecommendationTagSource? tagSource, CancellationToken cancellationToken)
    {
        // 本次失败的来源留到下一次请求，补页预算只用来找新作品。
        var failed = new ConcurrentDictionary<CandidateCursor, byte>();
        // 首次先读取每个入口，不能由来源顺序决定哪些偏好有机会出现。
        if (!round.InitialFetchComplete)
        {
            await FetchCursorsAsync(round, round.Cursors, tagSource, failed, cancellationToken);
            round.InitialFetchComplete = true;
        }

        var pageBudget = 8;
        while (round.Pending.Count < count && pageBudget > 0)
        {
            var cursors = round.Cursors.Where(cursor => !cursor.Exhausted && !failed.ContainsKey(cursor))
                .Take(Math.Min(4, pageBudget)).ToArray();
            if (cursors.Length == 0) break;
            pageBudget -= cursors.Length;
            await FetchCursorsAsync(round, cursors, tagSource, failed, cancellationToken);
            round.Rotate(cursors);
        }

        var selected = CandidateNominations.Select(round, Math.Min(count, EnrichedCandidateCount));
        if (selected.Length == 0 && !failed.IsEmpty)
            throw new HttpRequestException("推荐的作品没能加载出来，请重试。");
        return selected;
    }

    private async Task FetchCursorsAsync(CandidateRound round,
        IReadOnlyList<CandidateCursor> cursors, IRecommendationTagSource? tagSource,
        ConcurrentDictionary<CandidateCursor, byte> failed, CancellationToken cancellationToken)
    {
        var groups = tagSource is null ? cursors.Select(c => new[] { c })
            : cursors.GroupBy(c => c.Source.Feature).Select(g => g.ToArray());
        await Parallel.ForEachAsync(groups,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 },
            async (group, token) =>
            {
                var cursor = group[0];
                try
                {
                    if (cursor.Source.Feature.Kind == RecommendationFeatureKind.Tag)
                    {
                        var ranges = group.Select(c => new RecommendationTagRange(c.Offset, c.From, c.To)).ToArray();
                        var pages = await _catalog.ReadTagPagesAsync(tagSource, cursor.Source.Feature.DisplayName,
                            ranges, id => round.AlreadyRead(id, cursor.Source.Feature), token);
                        for (int i = 0; i < group.Length; i++)
                        {
                            var page = pages[i];
                            var range = group[i];
                            foreach (var item in page.Results)
                                round.Add(item, range.Source, page.Discoveries?.Contains(item.ID) == true,
                                    page.Summaries?.GetValueOrDefault(item.ID));
                            range.Advance(page.NextOffset, page.Total);
                        }
                    }
                    else if (int.TryParse(cursor.Source.Feature.Key, out var personId))
                    {
                        var works = await _catalog.GetWorksAsync(cursor.Source.Feature.Kind, personId, token);
                        foreach (var work in works)
                            round.Add(new Anime(work.ID, work.Title, null, [], work.AirDate,
                                work.CoverURL, string.Empty, work.AirDate?.Year ?? 0, work.AirDate?.Month ?? 0,
                                Score: work.Score), cursor.Source);
                        cursor.Complete();
                    }
                    else cursor.Complete();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    foreach (var range in group) failed.TryAdd(range, 0);
                    if (!token.IsCancellationRequested && ex is not MetadataServiceException { IsRateLimited: true })
                        _logger.LogWarning(ex, "Recommendation source {Kind}:{Key} failed.",
                            cursor.Source.Feature.Kind, cursor.Source.Feature.Key);
                }
            });
    }

    internal async Task<IReadOnlyList<RecommendationItem>> GetPopularAsync(
        IReadOnlySet<int> excludedIds,
        CancellationToken cancellationToken,
        IReadOnlyList<RecommendationFeatureProfile>? profile = null)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        var (year, season) = SeasonHelper.GetCurrentSeason();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var negativeProfile = (profile ?? []).Where(item => item.EffectiveScore < 0).ToArray();
        var kinds = negativeProfile.Select(item => item.Feature.Kind).Distinct().ToArray();
        IReadOnlyList<RecommendationItem> RankSeason(IReadOnlyList<RecommendationCandidate> items) =>
            RecommendationScorer.FeatureBaseline.TopByScore(negativeProfile, items, today)
                .Select(item => item with { Reasons = item.Reasons.Prepend(PopularReason()).ToArray() }).ToArray();

        // 先核对整季标签。即使还要核对人物，也不让已知要减少的题材用光详情名额。
        var combinedDetails = _catalog.SupportsCombinedDetails;
        List<MetadataVocab>? vocabulary = null;
        HashSet<int>? reduced = null;
        IEnumerable<Anime> anime;
        if (combinedDetails && kinds.Contains(RecommendationFeatureKind.Tag))
        {
            var (seasonItems, tagsByCode) = await _catalog.GetTaggedSeasonAsync(year, season, cancellationToken);
            vocabulary = tagsByCode;
            if (kinds.Length == 1)
                return RankSeason(seasonItems.Where(c => !excludedIds.Contains(c.Anime.ID)).ToArray());
            var tags = RecommendationSources.ReducedTagKeys(negativeProfile);
            reduced = seasonItems.Where(c => c.Features.Any(f => tags.Contains(f.Key)))
                .Select(c => c.Anime.ID).ToHashSet();
            anime = seasonItems.Select(c => c.Anime);
        }
        else
        {
            anime = await _catalog.GetSeasonAsync(year, season, cancellationToken);
        }
        var ordered = anime
            .Where(item => !excludedIds.Contains(item.ID))
            .OrderBy(item => reduced?.Contains(item.ID) == true)
            .ThenByDescending(item => item.Score ?? 0)
            .ThenBy(item => item.ID).ToArray();
        if (negativeProfile.Length > 0)
        {
            var candidates = new ConcurrentBag<RecommendationCandidate>();
            await Parallel.ForEachAsync(ordered.Take(EnrichedCandidateCount),
                new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 },
                async (item, token) =>
                {
                    var state = new CandidateEnrichment();
                    await _catalog.EnrichAsync(item.ID, state, kinds, combinedDetails, token, vocabulary);
                    if (combinedDetails && state.Detail?.Anime.ID != item.ID) return;
                    if (state.HasAll(kinds))
                        candidates.Add(new(item, state.Features.ToArray()));
                });
            return RankSeason(candidates.ToArray());
        }
        return ordered.Take(20)
            .Select(item => new RecommendationItem(
                item,
                item.Score ?? 0,
                [PopularReason()],
                false,
                RecommendationCandidate.IsRecentSince(item, today.AddYears(-3))))
            .ToArray();
    }

    private static RecommendationReason PopularReason() => new(
        new(RecommendationFeatureKind.Tag, "popular", "本季热门"), 0, false, "本季推荐");

    public ValueTask DisposeAsync() => _lifetime.StopAsync(_catalog.Dispose);
}
