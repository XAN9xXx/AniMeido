using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Exceptions;
using AniMeido.Plugin.Base.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace AniMeido.Plugin.Base.Services;

public sealed class RecommendationCandidateProvider : IAsyncDisposable
{
    private const int MaximumCandidates = 120;
    private const int EnrichedCandidateCount = 30;
    private readonly IAnimeDataSource _dataSource;
    private readonly ILogger<RecommendationCandidateProvider> _logger;
    private readonly SemaphoreSlim _networkGate = new(4);
    private readonly ServiceOperationLifetime _lifetime = new();

    public RecommendationCandidateProvider(
        IAnimeDataSource dataSource,
        ILogger<RecommendationCandidateProvider> logger)
    {
        // 发现型推荐使用公共作品身份；个人记录适配器为旧记录保留原 ID。
        _dataSource = PersonalAnimeDataSource.GetMetadataSource(dataSource) ?? dataSource;
        _logger = logger;
    }

    internal async Task<IReadOnlyDictionary<
        int,
        IReadOnlyList<RecommendationFeature>>> GetFeaturesAsync(
            IReadOnlyList<RecommendationSeed> seeds,
            CancellationToken cancellationToken)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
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
        => _dataSource is MetadataDataSource metadata ? metadata.ExpandKnownMergedIds(ids) : ids.ToHashSet();

    internal int KnownId(int id) => _dataSource is MetadataDataSource metadata ? metadata.KnownRecommendationId(id) : id;

    internal async Task<IReadOnlyDictionary<int, RecommendationReference>> ReadReferencesAsync(
        IReadOnlyList<RecommendationSeed> ordered, IEnumerable<int> localIds, CancellationToken cancellationToken)
    {
        const int budget = 30;
        using var request = _lifetime.Begin(cancellationToken);
        var token = request.Token;
        if (_dataSource is not MetadataDataSource metadata)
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
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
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

    // A round owns its remote cursors and unshown candidates. It is process-local;
    // the saved snapshot only needs to preserve the items already shown to the user.
    internal CandidateRound CreateRound(
        IReadOnlyList<RecommendationFeatureProfile> profile,
        IReadOnlySet<int> excludedIds,
        DateOnly? today = null,
        TasteRanking? taste = null)
    {
        var sources = profile
            .Where(item => item.IsActiveForRecommendation || (taste?.HasCombinations == true && item.HasPositiveExample))
            .GroupBy(item => item.Feature.Kind)
            .SelectMany(group => group
                .OrderByDescending(GetExplicitPreferencePriority)
                .ThenByDescending(item => taste?.HasCombinations == true && item.HasPositiveExample)
                // 只对已通过正匹配的入口比较支持量，不能用正向评分抵消手动减少。
                .ThenByDescending(item => item.EffectiveScore + item.RatingSupport)
                .ThenBy(item => item.Feature.Key, StringComparer.OrdinalIgnoreCase)
                .Take(group.Key switch
                {
                    RecommendationFeatureKind.Tag => 6,
                    RecommendationFeatureKind.Studio => 3,
                    RecommendationFeatureKind.VoiceActor => 5,
                    _ => 0,
                }))
            .ToArray();
        var roundDate = today ?? DateOnly.FromDateTime(DateTime.Today);
        var recentFrom = roundDate.AddYears(-3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var cursors = sources.SelectMany(source => source.Feature.Kind
            == RecommendationFeatureKind.Tag
                ? new[]
                {
                    new CandidateCursor(source, recentFrom, null),
                    new CandidateCursor(source, null, recentFrom),
                }
                : [new CandidateCursor(source, null, null)]).ToArray();
        return new CandidateRound(sources, cursors, excludedIds, roundDate,
            profile.Where(item => item.EffectiveScore < 0).Select(item => item.Feature.Kind).Distinct().ToArray())
        {
            Taste = taste,
            ReducedTags = ReducedTagKeys(profile),
        };
    }

    private static HashSet<string> ReducedTagKeys(IEnumerable<RecommendationFeatureProfile> profile) =>
        profile.Where(p => p.Feature.Kind == RecommendationFeatureKind.Tag && p.Adjustment == RecommendationAdjustment.Reduce)
            .Select(p => p.Feature.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal async Task<IReadOnlyList<RecommendationCandidate>> GetNextWindowAsync(
        CandidateRound round,
        int count,
        CancellationToken cancellationToken)
    {
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        // 本次失败的来源留到下一次请求，补页预算只用来找新作品。
        var failed = new ConcurrentDictionary<CandidateCursor, byte>();
        IRecommendationTagSource? tagSource = _dataSource is MetadataDataSource metadata
            ? new MetadataDataSource.RecommendationWindow(metadata, cancellationToken)
            : _dataSource as IRecommendationTagSource;
        // Fetch every source's first page before ranking the first window, so
        // source order cannot decide which preference gets represented.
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
            // Rotate the cursors rather than draining the strongest tag first.
            foreach (var cursor in cursors)
            {
                round.Cursors.Remove(cursor);
                round.Cursors.Add(cursor);
            }
        }

        var selected = SelectEnrichmentCandidates(round, Math.Min(count, EnrichedCandidateCount));
        if (selected.Length == 0 && !failed.IsEmpty)
            throw new HttpRequestException("推荐的作品没能加载出来，请重试。");

        // 同一窗口共用词表。词表暂不可用时仍可取详情和人物；标签按原有的分类重试规则处理。
        List<MetadataVocab>? vocabulary = null;
        if (tagSource is MetadataDataSource.RecommendationWindow window &&
            selected.Any(c => !round.Enriched.TryGetValue(c.Anime.ID, out var prior) || prior.NeedsVocabulary))
        {
            try
            {
                vocabulary = await WithNetworkGateAsync(_ => window.Vocabulary, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogEnrichmentFailure(ex, cancellationToken);
            }
        }
        var enriched = new ConcurrentBag<RecommendationCandidate>();
        var exhausted = new ConcurrentBag<int>();
        await Parallel.ForEachAsync(selected,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 },
            async (candidate, token) =>
            {
                var state = round.Enriched.GetOrAdd(candidate.Anime.ID, _ => new CandidateEnrichment());
                await EnrichAsync(candidate.Anime.ID, state, Enum.GetValues<RecommendationFeatureKind>(), true, token, vocabulary);
                if (state.Detail is not { Anime: { ID: > 0 } anime } detail)
                {
                    if (state.DetailCompleted || state.DetailAttempts >= 2) exhausted.Add(candidate.Anime.ID);
                    return;
                }
                if (round.NegativeKinds.Any(kind => state.Categories[kind].Features is null))
                {
                    if (round.NegativeKinds.Any(kind => state.Categories[kind] is { Features: null, Attempts: >= 2 }))
                        exhausted.Add(candidate.Anime.ID);
                    return;
                }
                if (round.ExcludedIds.Contains(anime.ID))
                {
                    exhausted.Add(candidate.Anime.ID);
                    return;
                }
                if (candidate.SourceFeatures.Any(feature => feature.Kind != RecommendationFeatureKind.Tag
                    && state.Categories[feature.Kind] is { Features: null, Attempts: < 2 })) return;
                // 旧 ID 检索到的标签不一定属于合并后的作品。跨身份时只用新详情确认的特征。
                var features = state.Categories.Values.SelectMany(category => category.Features ?? [])
                    .Concat(candidate.SourceFeatures.Where(feature => anime.ID == candidate.Anime.ID
                        && feature.Kind == RecommendationFeatureKind.Tag))
                    .DistinctBy(feature => (feature.Kind, feature.Key)).ToArray();
                enriched.Add(detail with
                {
                    Features = features,
                    IsDiscovery = candidate.DiscoverySupport > 0 && anime.ID == candidate.Anime.ID
                        && anime.Score >= RecommendationTagPage.MinimumQuality,
                });
            });
        round.Exclude(ExpandKnownExcludedIds(round.ExcludedIds.Concat(exhausted)));
        // 缓存只属于当前轮次；已展示项目随 Consume 释放，额外保留最多 120 部。
        var selectedIds = selected.Select(item => item.Anime.ID).ToHashSet();
        foreach (var id in round.Enriched.Keys.Where(id => !selectedIds.Contains(id)).Order()
            .Take(Math.Max(0, round.Enriched.Count - MaximumCandidates)))
            round.Enriched.TryRemove(id, out _);
        return enriched.Where(item => !round.ExcludedIds.Contains(item.Anime.ID))
            .GroupBy(item => item.Anime.ID).OrderBy(group => group.Key)
            .Select(group => group.First() with
            {
                Features = group.SelectMany(item => item.Features).DistinctBy(feature => (feature.Kind, feature.Key)).ToArray(),
                // 其他详情可能刚确认过 ID 合并。复用未上屏的候选时，也需用最新的前作 ID。
                PrequelIds = group.SelectMany(item => item.PrequelIds).Select(KnownId)
                    .Where(id => id != group.Key).Distinct().ToArray(),
            }).ToArray();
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
                        var pages = await WithNetworkGateAsync(ct => ReadTagPagesAsync(group, round, tagSource, ct), token);
                        for (int i = 0; i < group.Length; i++)
                        {
                            var page = pages[i];
                            var range = group[i];
                            foreach (var item in page.Results)
                                round.Add(item, range.Source, page.Discoveries?.Contains(item.ID) == true,
                                    page.Summaries?.GetValueOrDefault(item.ID));
                            range.Exhausted = page.NextOffset <= range.Offset || page.NextOffset >= page.Total;
                            range.Offset = page.NextOffset;
                        }
                    }
                    else if (int.TryParse(cursor.Source.Feature.Key, out var personId))
                    {
                        var works = await WithNetworkGateAsync(
                            ct => cursor.Source.Feature.Kind == RecommendationFeatureKind.Studio && _dataSource is MetadataDataSource metadata
                                ? metadata.GetStudioWorksAsync(personId, ct)
                                : _dataSource.GetPersonWorksAsync(personId, ct), token);
                        foreach (var work in works)
                            round.Add(new Anime(work.ID, work.Title, null, [], work.AirDate,
                                work.CoverURL, string.Empty, work.AirDate?.Year ?? 0, work.AirDate?.Month ?? 0,
                                Score: work.Score), cursor.Source);
                        cursor.Exhausted = true;
                    }
                    else cursor.Exhausted = true;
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

    private async Task<RecommendationTagPage[]> ReadTagPagesAsync(
        CandidateCursor[] group, CandidateRound round, IRecommendationTagSource? source, CancellationToken token)
    {
        var cursor = group[0];
        if (source is not null)
        {
            var ranges = group.Select(c => new RecommendationTagRange(c.Offset, c.From, c.To)).ToArray();
            return await source.ReadTagPagesAsync(cursor.Source.Feature.DisplayName, ranges,
                id => round.AlreadyRead(id, cursor.Source.Feature), token);
        }
        var (items, total) = await _dataSource.SearchByTagAsync(cursor.Source.Feature.DisplayName, cursor.Offset, "rank", token, cursor.From, cursor.To);
        return [new(items, total, cursor.Offset + items.Count)];
    }

    internal sealed class CandidateRound(
        IReadOnlyList<RecommendationFeatureProfile> sources,
        CandidateCursor[] cursors,
        IReadOnlySet<int> excludedIds,
        DateOnly today,
        IReadOnlyList<RecommendationFeatureKind> negativeKinds)
    {
        internal DateOnly Today { get; } = today;
        internal TasteRanking? Taste { get; init; }
        internal required HashSet<string> ReducedTags { get; init; }
        internal IReadOnlyList<RecommendationFeatureKind> NegativeKinds { get; } = negativeKinds;
        internal ConcurrentDictionary<int, CandidateEnrichment> Enriched { get; } = new();
        internal IReadOnlyList<RecommendationFeatureProfile> Sources { get; } = sources;
        internal List<CandidateCursor> Cursors { get; } = [.. cursors];
        internal ConcurrentDictionary<int, CandidateSource> Pending { get; } = new();
        internal HashSet<int> ExcludedIds { get; } = [.. excludedIds];
        private readonly ConcurrentDictionary<(int, RecommendationFeatureKind, string), byte> _seen = new();
        internal bool InitialFetchComplete { get; set; }
        internal bool HasMore => !Pending.IsEmpty || Cursors.Any(cursor => !cursor.Exhausted);

        internal bool HasMoreAfterConsuming(IEnumerable<int> ids)
        {
            var consumed = SourceIds(ids).ToHashSet();
            return Pending.Keys.Any(id => !consumed.Contains(id)) || Cursors.Any(cursor => !cursor.Exhausted);
        }

        private int[] SourceIds(IEnumerable<int> ids)
        {
            var targets = ids.ToHashSet();
            foreach (var id in targets.ToArray())
                if (Enriched.TryGetValue(id, out var state) && state.Detail?.Anime is { } anime) targets.Add(anime.ID);
            return targets.Concat(Enriched.Where(pair => pair.Value.Detail?.Anime is { } anime && targets.Contains(anime.ID))
                .Select(pair => pair.Key)).Distinct().ToArray();
        }

        internal void Exclude(IEnumerable<int> ids)
        {
            foreach (var id in SourceIds(ids))
            {
                ExcludedIds.Add(id);
                Pending.TryRemove(id, out _);
                Enriched.TryRemove(id, out _);
            }
        }

        internal void Consume(IEnumerable<int> ids)
            => Exclude(ids);

        internal bool AlreadyRead(int id, RecommendationFeature feature) =>
            ExcludedIds.Contains(id) || _seen.ContainsKey((id, feature.Kind, feature.Key));

        internal void Add(Anime anime, RecommendationFeatureProfile source, bool discovery = false,
            RecommendationBrief? summary = null)
        {
            if (anime.ID <= 0 || ExcludedIds.Contains(anime.ID)
                || !_seen.TryAdd((anime.ID, source.Feature.Kind, source.Feature.Key), 0)) return;
            // 候选获取只代表值得补全资料。评分阶段再决定它是否真的合适。
            double weight = source.IsActiveForRecommendation ? source.EffectiveScore : 0.5;
            var support = discovery && source.IsActiveForRecommendation ? weight : 0;
            Pending.AddOrUpdate(anime.ID,
                _ => new CandidateSource(anime, weight, [source.Feature], support, summary),
                (_, existing) => new CandidateSource(MergeSummary(existing.Anime, anime, source.Feature.Kind),
                    existing.SourceScore + weight,
                    MergeSourceFeatures(existing.SourceFeatures, source.Feature),
                    existing.DiscoverySupport + support, summary ?? existing.Summary));
        }
    }

    internal sealed class CandidateCursor(
        RecommendationFeatureProfile source, string? from, string? to)
    {
        internal RecommendationFeatureProfile Source { get; } = source;
        internal string? From { get; } = from;
        internal string? To { get; } = to;
        internal int Offset { get; set; }
        internal bool Exhausted { get; set; }
    }

    private static HashSet<int>? FindUnconfirmedMatches(CandidateRound round, IEnumerable<CandidateSource> pending)
    {
        if (round.Sources.All(s => s.IsActiveForRecommendation) || round.Taste is not { HasCombinations: true } taste)
            return null;

        // 分数抵消的标签只负责找组合。没有单项正匹配时，先补全已有组合证据的作品。
        // 摘要只呈现部分题材，其他候选仍留在本轮，最终判断一律读完整特征。
        var singles = round.Sources.Where(s => s.IsActiveForRecommendation).Select(s => s.Feature).ToHashSet();
        var uncertain = pending.Where(c => !c.SourceFeatures.Any(singles.Contains))
            .Select(c => new RecommendationCandidate(c.Anime, c.SourceFeatures));
        var deferred = new HashSet<int>();
        foreach (var (candidate, prediction) in taste.PredictPool(uncertain))
            if (prediction.Direction <= 0 || taste.Example(candidate.Features) is null)
                deferred.Add(candidate.Anime.ID);
        return deferred;
    }

    // 只比较同平台、同热度组的近作。保留的四个探索位另行提名。
    // 用想看数和想看占比的几何平均打破近分平局。分母纳入想看数，避免只有一两票时放大信号。
    private static Dictionary<int, double> RecentInterestLifts(IEnumerable<CandidateSource> recent)
    {
        var groups = from candidate in recent
                     let brief = candidate.Summary
                     where brief is { Platform: not null, Votes: > 0, Wishes: > 0 }
                     let wishes = (double)brief.Wishes.GetValueOrDefault()
                     group (candidate.Anime.ID, Interest: wishes / Math.Sqrt(brief.Votes + wishes))
                     by (brief.Platform, candidate.DiscoverySupport > 0);
        var lifts = new Dictionary<int, double>();
        foreach (var group in groups)
        {
            var entries = group.OrderBy(entry => entry.Interest).ToArray();
            if (entries.Length < 6) continue;
            var median = (entries[(entries.Length - 1) / 2].Interest + entries[entries.Length / 2].Interest) / 2;
            foreach (var entry in entries)
                if (entry.Interest > median)
                    lifts[entry.ID] = 0.1 * Math.Min(1, entry.Interest / median - 1);
        }
        return lifts;
    }

    private static CandidateSource[] SelectEnrichmentCandidates(CandidateRound round, int limit)
    {
        if (limit <= 0) return [];
        var pending = round.Pending.Values;
        var deferred = pending.Count > limit ? FindUnconfirmedMatches(round, pending) : null;
        var boundary = round.Today.AddYears(-3);
        bool IsRecent(CandidateSource c) => RecommendationCandidate.IsRecentSince(c.Anime, boundary);
        var interest = RecentInterestLifts(pending.Where(IsRecent));
        // 只用最强一项正向题材修正争取候选名额，避免同一作品因命中多个入口反复加分。
        const double maxTagLift = 0.25;
        var boosts = pending.Count > limit && round.Taste?.Basis.RatingEffects is { } effects
            ? round.Sources.Where(s => s.IsActiveForRecommendation && PersonalTasteModel.IsContent(s.Feature))
                .ToDictionary(s => s.Feature, s => effects.GetValueOrDefault(PersonalTasteModel.ContentKey(s.Feature)))
            : null;
        double NominationLift(CandidateSource candidate)
        {
            double best = 0;
            if (boosts is not null)
            {
                foreach (var feature in candidate.SourceFeatures)
                    best = Math.Max(best, boosts.GetValueOrDefault(feature));
            }
            return (round.Taste?.PremiereLift(candidate.Anime) ?? 0) + Math.Min(best, maxTagLift);
        }

        var ranked = pending.Where(c => !round.ExcludedIds.Contains(c.Anime.ID))
            .OrderBy(c => deferred?.Contains(c.Anime.ID) == true)
            .ThenByDescending(c => RecommendationScorer.CorrectQuality(c.Anime.Score,
                NominationLift(c) + interest.GetValueOrDefault(c.Anime.ID)))
            .ThenByDescending(c => Math.Round(c.SourceScore, 12))
            .ThenBy(c => c.Anime.ID).ToArray();
        if (ranked.Length <= limit) return ranked;

        // 摘要里的“减少”优先于喜欢、收藏和探索。其余候选不够才补位，正式打分仍以详情为准。
        var eligible = round.ReducedTags.Count == 0 ? ranked
            : ranked.Where(c => c.Summary?.Tags.Any(t => round.ReducedTags.Contains(t.Key)) != true).ToArray();
        if (eligible.Length <= limit)
            return eligible.Concat(ranked.ExceptBy(eligible.Select(c => c.Anime.ID), c => c.Anime.ID)
                .Take(limit - eligible.Length)).ToArray();
        ranked = eligible;

        int recentCount = ranked.Count(IsRecent);
        // 给两个年代留出与待选池占比相称的机会，最多保留到本批展示目标，不强塞低分作。
        int Reserve(int count, int target) => Math.Min(target, (int)Math.Ceiling((double)count * limit / ranked.Length));
        int recent = Reserve(recentCount, RecommendationScorer.RecentTarget);
        int classic = Reserve(ranked.Length - recentCount, RecommendationScorer.ClassicTarget);
        var selected = new HashSet<int>();
        void Pick(CandidateSource candidate)
        {
            if (!selected.Add(candidate.Anime.ID)) return;
            if (IsRecent(candidate)) recent--;
            else classic--;
        }

        // 先让各路都有代表，再给手动喜欢和收藏补到三部。同一部作品可以代表多个来源。
        const int manualQuota = 3;
        var reservations = round.Sources.OrderByDescending(GetExplicitPreferencePriority)
            .Select(source => ranked.Where(c => c.SourceFeatures.Contains(source.Feature)
                    || (GetExplicitPreferencePriority(source) > 0 && source.Feature.Kind == RecommendationFeatureKind.Tag
                        && c.Summary?.Tags.Any(t => string.Equals(t.Key, source.Feature.Key, StringComparison.OrdinalIgnoreCase)) == true))
                .Take(GetExplicitPreferencePriority(source) > 0 ? manualQuota : 1).ToArray())
            .ToArray();
        for (int place = 0; place < manualQuota && selected.Count < limit; place++)
        {
            foreach (var hits in reservations)
            {
                if (place < hits.Length) Pick(hits[place]);
                if (selected.Count == limit) break;
            }
        }
        foreach (var candidate in ranked)
        {
            if (selected.Count == limit || (recent <= 0 && classic <= 0)) break;
            if (IsRecent(candidate) ? recent > 0 : classic > 0) Pick(candidate);
        }
        // 仍只补全 30 部。先保留常规候选和各来源、年代的名额，再用剩余位置试探。
        void Fill(IEnumerable<CandidateSource> pool, int target)
        {
            foreach (var candidate in pool)
            {
                if (selected.Count >= target) break;
                selected.Add(candidate.Anime.ID);
            }
        }
        Fill(ranked, limit - RecommendationScorer.DiscoveryTarget);
        var discoveries = ranked.Where(c => c.DiscoverySupport > 0 && !selected.Contains(c.Anime.ID)).ToArray();
        if (discoveries.Length > 0 && selected.Count < limit)
        {
            // 题材支持最多加 0.25 分；近作按这批探索候选中的占比保留机会。
            var strongest = discoveries.Max(c => c.DiscoverySupport);
            var ordered = discoveries.OrderByDescending(c => RecommendationScorer.CorrectQuality(c.Anime.Score,
                (round.Taste?.PremiereLift(c.Anime) ?? 0) + 0.25 * c.DiscoverySupport / strongest))
                .ThenByDescending(c => RecommendationScorer.CorrectQuality(c.Anime.Score, NominationLift(c)))
                .ThenByDescending(c => Math.Round(c.SourceScore, 12)).ThenBy(c => c.Anime.ID).ToArray();
            var recentSlots = (int)Math.Round((double)discoveries.Count(IsRecent)
                * (limit - selected.Count) / discoveries.Length);
            Fill(ordered.Where(IsRecent).Take(recentSlots).Concat(ordered), limit);
        }
        Fill(ranked, limit);
        return ranked.Where(c => selected.Contains(c.Anime.ID)).ToArray();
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
            RecommendationScorer.Rank(negativeProfile, items, today, requirePositiveMatch: false)
                .Select(item => item with { Reasons = item.Reasons.Prepend(PopularReason()).ToArray() }).ToArray();

        // 先核对整季标签。即使还要核对人物，也不让已知要减少的题材用光详情名额。
        var metadata = _dataSource as MetadataDataSource;
        List<MetadataVocab>? vocabulary = null;
        HashSet<int>? reduced = null;
        IEnumerable<Anime> anime;
        if (metadata is not null && kinds.Contains(RecommendationFeatureKind.Tag))
        {
            vocabulary = await WithNetworkGateAsync(ct => metadata.TagVocabAsync(ct), cancellationToken);
            var seasonItems = await WithNetworkGateAsync(
                ct => metadata.GetSeasonWithTagsAsync(year, season, vocabulary, ct), cancellationToken);
            if (kinds.Length == 1)
                return RankSeason(seasonItems.Where(c => !excludedIds.Contains(c.Anime.ID)).ToArray());
            var tags = ReducedTagKeys(negativeProfile);
            reduced = seasonItems.Where(c => c.Features.Any(f => tags.Contains(f.Key)))
                .Select(c => c.Anime.ID).ToHashSet();
            anime = seasonItems.Select(c => c.Anime);
        }
        else
        {
            anime = await WithNetworkGateAsync(
                ct => _dataSource.GetAnimeBySeasonAsync(year, season, ct), cancellationToken);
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
                    await EnrichAsync(item.ID, state, kinds, metadata is not null, token, vocabulary);
                    if (metadata is not null && state.Detail?.Anime.ID != item.ID) return;
                    if (kinds.All(kind => state.Categories[kind].Features is not null))
                        candidates.Add(new(item, state.Categories.Values.SelectMany(category => category.Features ?? []).ToArray()));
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

    private async Task EnrichAsync(int animeId, CandidateEnrichment state,
        IReadOnlyList<RecommendationFeatureKind> kinds, bool includeDetail, CancellationToken token,
        List<MetadataVocab>? vocabulary = null)
    {
        if (includeDetail && !state.DetailCompleted && state.DetailAttempts < 2)
        {
            try
            {
                if (_dataSource is MetadataDataSource metadata)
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
        if (includeDetail && state.Detail is null && _dataSource is MetadataDataSource) return;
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
                    RecommendationFeatureKind.Tag when includeDetail && _dataSource is MetadataDataSource =>
                        vocabulary is null ? null : MetadataDataSource.RecommendationTags(state.TagCodes, vocabulary),
                    _ when includeDetail && _dataSource is MetadataDataSource =>
                        state.Detail!.Features.Where(f => f.Kind == kind).ToArray(),
                    RecommendationFeatureKind.Tag => (await WithNetworkGateAsync(ct => _dataSource.GetTagsAsync(animeId, ct), token))
                        .Select(tag => new RecommendationFeature(kind, NormalizeTag(tag.Name), tag.Name.Trim())).ToArray(),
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
        using var request = _lifetime.Begin(cancellationToken);
        cancellationToken = request.Token;
        // Unlike ranking enrichment, the editor must distinguish failure from an empty tag set.
        if (_dataSource is MetadataDataSource metadata)
            return await WithNetworkGateAsync(ct => metadata.GetRecommendationPreviewAsync(animeId, ct), cancellationToken);
        var tags = await WithNetworkGateAsync(
            ct => _dataSource.GetTagsAsync(animeId, ct), cancellationToken);
        return new(tags.Where(tag => !string.IsNullOrWhiteSpace(tag.Name))
            .Select(tag => new RecommendationFeature(RecommendationFeatureKind.Tag,
                NormalizeTag(tag.Name), tag.Name.Trim()))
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
                NormalizeTag(tag.Name),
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

    private static IReadOnlyList<RecommendationFeature> MergeSourceFeatures(
        IReadOnlyList<RecommendationFeature> existing,
        RecommendationFeature added)
        => existing
            .Append(added)
            .DistinctBy(feature => (feature.Kind, feature.Key))
            .ToArray();

    private static int GetExplicitPreferencePriority(
        RecommendationFeatureProfile profile)
        => profile.Adjustment == RecommendationAdjustment.Like
            ? 2
            : profile.IsSavedTag ? 1 : 0;

    private static Anime MergeSummary(Anime current, Anime incoming, RecommendationFeatureKind kind)
    {
        // 标签摘要来自当前资料版本。人物作品表仍可补上缺失字段，不能让到达顺序丢掉评分或日期。
        var (main, fallback) = kind == RecommendationFeatureKind.Tag ? (incoming, current) : (current, incoming);
        var score = main.Score is > 0 and <= 10 ? main.Score : fallback.Score;
        var date = main.AirDate ?? fallback.AirDate;
        if (score == main.Score && date == main.AirDate) return main;
        return main with { Score = score, AirDate = date };
    }

    internal static string NormalizeTag(string value)
        => value.Trim().Normalize().ToUpperInvariant();

    public ValueTask DisposeAsync() => _lifetime.StopAsync(_networkGate.Dispose);

    internal sealed record CandidateSource(
        Anime Anime,
        double SourceScore,
        IReadOnlyList<RecommendationFeature> SourceFeatures,
        double DiscoverySupport = 0,
        RecommendationBrief? Summary = null);
}
