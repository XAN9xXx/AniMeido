using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using System.Collections.Concurrent;

namespace AniMeido.Plugin.Base.Services;

/// <summary>拥有本轮的游标、候选和补全结果。去重单位是作品与来源的组合。</summary>
internal sealed class CandidateRound
{
    private const int MaximumCandidates = 120;
    private readonly List<CandidateCursor> _cursors;
    private readonly HashSet<int> _excludedIds;
    private readonly ConcurrentDictionary<int, CandidateSource> _pending = new();
    private readonly ConcurrentDictionary<int, CandidateEnrichment> _enriched = new();
    private readonly ConcurrentDictionary<(int, RecommendationFeatureKind, string), byte> _seen = new();

    internal DateOnly Today { get; }
    internal TasteRanking Taste { get; }
    internal IReadOnlySet<string> ReducedTags { get; }
    internal IReadOnlyList<RecommendationFeatureKind> NegativeKinds { get; }
    internal IReadOnlyList<RecommendationFeatureProfile> Sources { get; }
    internal IReadOnlyList<CandidateCursor> Cursors => _cursors;
    internal IReadOnlySet<int> ExcludedIds => _excludedIds;
    internal IReadOnlyDictionary<int, CandidateSource> Pending => _pending;
    internal IReadOnlyDictionary<int, CandidateEnrichment> Enriched => _enriched;
    internal bool InitialFetchComplete { get; set; }

    internal CandidateRound(IReadOnlyList<RecommendationFeatureProfile> profile,
        IReadOnlySet<int> excludedIds, DateOnly today, TasteRanking taste)
    {
        _excludedIds = [.. excludedIds];
        Today = today;
        Taste = taste;
        Sources = RecommendationSources.Select(profile, taste);
        ReducedTags = RecommendationSources.ReducedTagKeys(profile);
        NegativeKinds = profile.Where(item => item.EffectiveScore < 0)
            .Select(item => item.Feature.Kind).Distinct().ToArray();
        var recentFrom = today.AddYears(-3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        _cursors = Sources.SelectMany(source => source.Feature.Kind == RecommendationFeatureKind.Tag
                ? new[]
                {
                    new CandidateCursor(source, recentFrom, null),
                    new CandidateCursor(source, null, recentFrom),
                }
                : [new CandidateCursor(source, null, null)]).ToList();
    }

    // 补页后轮转入口，避免先耗尽最强标签。
    internal void Rotate(IEnumerable<CandidateCursor> cursors)
    {
        foreach (var cursor in cursors)
        {
            _cursors.Remove(cursor);
            _cursors.Add(cursor);
        }
    }

    internal CandidateEnrichment EnrichmentFor(int id)
        => _enriched.GetOrAdd(id, static _ => new CandidateEnrichment());

    internal void TrimEnrichment(IEnumerable<CandidateSource> selected)
    {
        // 已展示项目会在 Consume 时释放，额外保留最多 120 部。
        if (_enriched.Count <= MaximumCandidates) return;
        var selectedIds = selected.Select(item => item.Anime.ID).ToHashSet();
        foreach (var id in _enriched.Keys.Where(id => !selectedIds.Contains(id)).Order()
            .Take(Math.Max(0, _enriched.Count - MaximumCandidates)))
            _enriched.TryRemove(id, out _);
    }

    internal bool HasMore => !_pending.IsEmpty || Cursors.Any(cursor => !cursor.Exhausted);

    internal bool HasMoreAfterConsuming(IEnumerable<int> ids)
    {
        var consumed = SourceIds(ids).ToHashSet();
        return _pending.Keys.Any(id => !consumed.Contains(id)) || Cursors.Any(cursor => !cursor.Exhausted);
    }

    private int[] SourceIds(IEnumerable<int> ids)
    {
        var targets = ids.ToHashSet();
        foreach (var id in targets.ToArray())
            if (_enriched.TryGetValue(id, out var state) && state.Detail?.Anime is { } anime) targets.Add(anime.ID);
        return targets.Concat(_enriched.Where(pair => pair.Value.Detail?.Anime is { } anime && targets.Contains(anime.ID))
            .Select(pair => pair.Key)).Distinct().ToArray();
    }

    internal void Exclude(IEnumerable<int> ids)
    {
        foreach (var id in SourceIds(ids))
        {
            _excludedIds.Add(id);
            _pending.TryRemove(id, out _);
            _enriched.TryRemove(id, out _);
        }
    }

    internal void Consume(IEnumerable<int> ids)
        => Exclude(ids);

    internal bool AlreadyRead(int id, RecommendationFeature feature) =>
        _excludedIds.Contains(id) || _seen.ContainsKey((id, feature.Kind, feature.Key));

    internal void Add(Anime anime, RecommendationFeatureProfile source, bool discovery = false,
        RecommendationBrief? summary = null)
    {
        if (anime.ID <= 0 || _excludedIds.Contains(anime.ID)
            || !_seen.TryAdd((anime.ID, source.Feature.Kind, source.Feature.Key), 0)) return;
        // 候选获取只代表值得补全资料。评分阶段再决定它是否真的合适。
        double weight = source.IsActiveForRecommendation ? source.EffectiveScore : 0.5;
        var support = discovery && source.IsActiveForRecommendation ? weight : 0;
        _pending.AddOrUpdate(anime.ID,
            _ => new CandidateSource(anime, weight, [source.Feature], support, summary),
            (_, existing) => new CandidateSource(MergeSummary(existing.Anime, anime, source.Feature.Kind),
                existing.SourceScore + weight,
                MergeSourceFeatures(existing.SourceFeatures, source.Feature),
                existing.DiscoverySupport + support, summary ?? existing.Summary));
    }

    private static IReadOnlyList<RecommendationFeature> MergeSourceFeatures(
        IReadOnlyList<RecommendationFeature> existing,
        RecommendationFeature added)
        => existing
            .Append(added)
            .DistinctBy(feature => (feature.Kind, feature.Key))
            .ToArray();

    private static Anime MergeSummary(Anime current, Anime incoming, RecommendationFeatureKind kind)
    {
        // 标签摘要来自当前资料版本。人物作品表仍可补上缺失字段，不能让到达顺序丢掉评分或日期。
        var (main, fallback) = kind == RecommendationFeatureKind.Tag ? (incoming, current) : (current, incoming);
        var score = main.Score is > 0 and <= 10 ? main.Score : fallback.Score;
        var date = main.AirDate ?? fallback.AirDate;
        if (score == main.Score && date == main.AirDate) return main;
        return main with { Score = score, AirDate = date };
    }
}

internal sealed class CandidateCursor(RecommendationFeatureProfile source, string? from, string? to)
{
    internal RecommendationFeatureProfile Source { get; } = source;
    internal string? From { get; } = from;
    internal string? To { get; } = to;
    internal int Offset { get; private set; }
    internal bool Exhausted { get; private set; }

    internal void Advance(int nextOffset, int total)
    {
        Exhausted = nextOffset <= Offset || nextOffset >= total;
        Offset = nextOffset;
    }

    internal void Complete() => Exhausted = true;
}

internal sealed record CandidateSource(
    Anime Anime,
    double SourceScore,
    IReadOnlyList<RecommendationFeature> SourceFeatures,
    double DiscoverySupport = 0,
    RecommendationBrief? Summary = null);
