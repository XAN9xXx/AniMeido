using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

/// <summary>只分配本次详情请求的名额，不消费游标，也不决定最终展示顺序。</summary>
internal sealed class CandidateNominations
{
    private readonly CandidateRound _round;
    private readonly int _limit;
    private readonly DateOnly _recentFrom;
    private readonly bool _needsSelection;
    private readonly Dictionary<RecommendationFeature, double>? _boosts;
    private readonly HashSet<int> _selected = [];

    private CandidateNominations(CandidateRound round, int limit)
    {
        _round = round;
        _limit = limit;
        _recentFrom = round.Today.AddYears(-3);
        _needsSelection = round.Pending.Count > limit;
        if (_needsSelection && round.Taste.Basis.RatingEffects is { } effects)
        {
            _boosts = [];
            foreach (var source in round.Sources)
                if (source.IsActiveForRecommendation && TasteTags.Key(source.Feature) is { } key)
                    _boosts.Add(source.Feature, effects.GetValueOrDefault(key));
        }
    }

    internal static CandidateSource[] Select(CandidateRound round, int limit)
        => limit <= 0 ? [] : new CandidateNominations(round, limit).SelectWindow();

    private CandidateSource[] SelectWindow()
    {
        var ranked = RankPending();
        if (ranked.Length <= _limit) return ranked;

        // 摘要里的“减少”优先于喜欢、收藏和探索。其余候选不够才补位，正式打分仍以详情为准。
        var eligible = _round.ReducedTags.Count == 0 ? ranked
            : ranked.Where(c => c.Summary?.Tags.Any(t => _round.ReducedTags.Contains(t.Key)) != true).ToArray();
        if (eligible.Length <= _limit)
            return eligible.Concat(ranked.ExceptBy(eligible.Select(c => c.Anime.ID), c => c.Anime.ID)
                .Take(_limit - eligible.Length)).ToArray();

        ReserveSourcesAndEras(eligible);
        Fill(eligible, _limit - RecommendationScorer.DiscoveryTarget);
        FillDiscoveries(eligible);
        Fill(eligible, _limit);
        return eligible.Where(c => _selected.Contains(c.Anime.ID)).ToArray();
    }

    private CandidateSource[] RankPending()
    {
        var pending = _round.Pending.Values;
        var deferred = _needsSelection ? FindUnconfirmedMatches(_round, pending) : null;
        var interest = RecentInterestLifts(pending.Where(IsRecent));
        return pending.Where(c => !_round.ExcludedIds.Contains(c.Anime.ID))
            .OrderBy(c => deferred?.Contains(c.Anime.ID) == true)
            .ThenByDescending(c => RecommendationScorer.CorrectQuality(c.Anime.Score,
                NominationLift(c) + interest.GetValueOrDefault(c.Anime.ID)))
            .ThenByDescending(c => Math.Round(c.SourceScore, 12))
            .ThenBy(c => c.Anime.ID).ToArray();
    }

    private bool IsRecent(CandidateSource candidate)
        => RecommendationCandidate.IsRecentSince(candidate.Anime, _recentFrom);

    private double NominationLift(CandidateSource candidate)
    {
        // 只用最强一项正向题材修正争取候选名额，避免同一作品因命中多个入口反复加分。
        const double maxTagLift = 0.25;
        double best = 0;
        if (_boosts is not null)
        {
            foreach (var feature in candidate.SourceFeatures)
                best = Math.Max(best, _boosts.GetValueOrDefault(feature));
        }
        return _round.Taste.PremiereLift(candidate.Anime) + Math.Min(best, maxTagLift);
    }

    private void ReserveSourcesAndEras(CandidateSource[] ranked)
    {
        int recentCount = ranked.Count(IsRecent);
        // 给两个年代留出与待选池占比相称的机会，最多保留到本批展示目标，不强塞低分作。
        int Reserve(int count, int target) => Math.Min(target, (int)Math.Ceiling((double)count * _limit / ranked.Length));
        int recent = Reserve(recentCount, RecommendationScorer.RecentTarget);
        int classic = Reserve(ranked.Length - recentCount, RecommendationScorer.ClassicTarget);

        void Pick(CandidateSource candidate)
        {
            if (!_selected.Add(candidate.Anime.ID)) return;
            if (IsRecent(candidate)) recent--;
            else classic--;
        }

        foreach (var candidate in SourceReservations(ranked))
        {
            Pick(candidate);
            if (_selected.Count == _limit) return;
        }
        foreach (var candidate in ranked)
        {
            if (_selected.Count == _limit || (recent <= 0 && classic <= 0)) break;
            if (IsRecent(candidate) ? recent > 0 : classic > 0) Pick(candidate);
        }
    }

    // 先让各路都有代表，再给手动喜欢和收藏补到三部。同一部作品可以代表多个来源。
    private IEnumerable<CandidateSource> SourceReservations(CandidateSource[] ranked)
    {
        const int manualQuota = 3;
        var reservations = _round.Sources.OrderByDescending(item => item.ExplicitPriority)
            .Select(source => ranked.Where(c => Represents(c, source))
                .Take(source.ExplicitPriority > 0 ? manualQuota : 1).ToArray())
            .ToArray();
        for (int place = 0; place < manualQuota; place++)
            foreach (var hits in reservations)
                if (place < hits.Length) yield return hits[place];
    }

    private static bool Represents(CandidateSource candidate, RecommendationFeatureProfile source)
        => candidate.SourceFeatures.Contains(source.Feature)
            || (source.ExplicitPriority > 0 && source.Feature.Kind == RecommendationFeatureKind.Tag
                && candidate.Summary?.Tags.Any(t => string.Equals(t.Key, source.Feature.Key, StringComparison.OrdinalIgnoreCase)) == true);

    private void FillDiscoveries(CandidateSource[] ranked)
    {
        if (_selected.Count >= _limit) return;
        var discoveries = ranked.Where(c => c.DiscoverySupport > 0 && !_selected.Contains(c.Anime.ID)).ToArray();
        if (discoveries.Length == 0) return;

        // 题材支持最多加 0.25 分；近作按这批探索候选中的占比保留机会。
        var strongest = discoveries.Max(c => c.DiscoverySupport);
        var ordered = discoveries.OrderByDescending(c => RecommendationScorer.CorrectQuality(c.Anime.Score,
            _round.Taste.PremiereLift(c.Anime) + 0.25 * c.DiscoverySupport / strongest))
            .ThenByDescending(c => RecommendationScorer.CorrectQuality(c.Anime.Score, NominationLift(c)))
            .ThenByDescending(c => Math.Round(c.SourceScore, 12)).ThenBy(c => c.Anime.ID).ToArray();
        var recentSlots = (int)Math.Round((double)discoveries.Count(IsRecent)
            * (_limit - _selected.Count) / discoveries.Length);
        Fill(ordered.Where(IsRecent).Take(recentSlots).Concat(ordered), _limit);
    }

    private void Fill(IEnumerable<CandidateSource> pool, int target)
    {
        foreach (var candidate in pool)
        {
            if (_selected.Count >= target) break;
            _selected.Add(candidate.Anime.ID);
        }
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
}
