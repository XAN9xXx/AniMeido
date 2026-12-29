using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

/// <summary>一部作品在同一轮内的补全进度。空结果是成功；失败可重试，取消不占用次数。</summary>
internal sealed class CandidateEnrichment
{
    private const int AttemptLimit = 2;
    private readonly Dictionary<RecommendationFeatureKind, FeatureRead> _categories = new();
    private bool _detailCompleted;
    private int _detailAttempts;

    internal RecommendationCandidate? Detail { get; private set; }
    internal List<(string Category, string Code)> TagCodes { get; private set; } = [];
    internal IReadOnlyDictionary<RecommendationFeatureKind, FeatureRead> Categories => _categories;
    internal IEnumerable<RecommendationFeature> Features => _categories.Values.SelectMany(category => category.Features ?? []);

    internal bool NeedsDetail => !_detailCompleted && _detailAttempts < AttemptLimit;
    internal bool NeedsVocabulary => !_detailCompleted
        || _categories.GetValueOrDefault(RecommendationFeatureKind.Tag) is { CanRetry: true };

    internal void RecordDetail(RecommendationCandidate? detail, List<(string Category, string Code)> tagCodes)
    {
        Detail = detail;
        TagCodes = tagCodes;
        _detailCompleted = true;
        _detailAttempts++;
    }

    internal void RecordDetailFailure() => _detailAttempts++;

    internal bool NeedsFeatures(RecommendationFeatureKind kind)
        => !_categories.TryGetValue(kind, out var previous) || previous.CanRetry;

    internal void RecordFeatures(RecommendationFeatureKind kind, IReadOnlyList<RecommendationFeature>? features)
    {
        var previous = _categories.GetValueOrDefault(kind);
        _categories[kind] = new(features, (previous?.Attempts ?? 0) + 1);
    }

    internal bool HasAll(IEnumerable<RecommendationFeatureKind> kinds)
        => kinds.All(kind => _categories[kind].Features is not null);

    internal CandidateResolution Resolve(CandidateSource source, IReadOnlyList<RecommendationFeatureKind> negativeKinds,
        IReadOnlySet<int> excluded)
    {
        if (Detail is not { Anime: { ID: > 0 } anime } detail)
            return NeedsDetail ? CandidateResolution.Retry : CandidateResolution.Discard;

        // “减少”必须核实；正向人物入口则只等到重试耗尽，不能用来源替代详情证据。
        if (!HasAll(negativeKinds))
            return negativeKinds.Any(kind => _categories[kind].Exhausted)
                ? CandidateResolution.Discard : CandidateResolution.Retry;
        if (excluded.Contains(anime.ID)) return CandidateResolution.Discard;
        if (source.SourceFeatures.Any(f => f.Kind != RecommendationFeatureKind.Tag && _categories[f.Kind].CanRetry))
            return CandidateResolution.Retry;

        // 旧 ID 检索到的标签不一定属于合并后的作品。跨身份时只用新详情确认的特征。
        bool sameWork = anime.ID == source.Anime.ID;
        var features = Features.Concat(source.SourceFeatures.Where(f => sameWork && f.Kind == RecommendationFeatureKind.Tag))
            .DistinctBy(f => (f.Kind, f.Key)).ToArray();
        return new(detail with
        {
            Features = features,
            IsDiscovery = source.DiscoverySupport > 0 && sameWork && anime.Score >= RecommendationTagPage.MinimumQuality,
        });
    }

    internal sealed record FeatureRead(IReadOnlyList<RecommendationFeature>? Features, int Attempts)
    {
        internal bool CanRetry => Features is null && Attempts < AttemptLimit;
        internal bool Exhausted => Features is null && Attempts >= AttemptLimit;
    }
}

internal readonly record struct CandidateResolution(RecommendationCandidate? Item, bool Exhausted = false)
{
    internal static CandidateResolution Retry => default;
    internal static CandidateResolution Discard => new(null, Exhausted: true);
}
