using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

internal sealed class RecommendationScorer
{
    private readonly TasteRanking? _taste;

    private RecommendationScorer(TasteRanking? taste) => _taste = taste;

    // 热门回退也用单项权重处理“减少”。没有个人历史的推荐页仍用个性化计分，不能退回这条基线。
    internal static RecommendationScorer FeatureBaseline { get; } = new(null);
    internal static RecommendationScorer Personalized(TasteRanking taste) => new(taste);

    internal const int RecentTarget = 14;
    internal const int ClassicTarget = 6;
    internal const int DiscoveryTarget = 4;
    private const double SavedTagWeight = 2.5;
    private const double NeutralQuality = 7;
    private const double MaximumCorrection = 0.75;
    private const double DiversityGap = 0.2;

    public static IReadOnlyList<RecommendationFeatureProfile> BuildProfile(
        IReadOnlyList<RecommendationSeed> seeds,
        IReadOnlyDictionary<int, IReadOnlyList<RecommendationFeature>>
            featuresByAnime,
        IReadOnlyList<RecommendationFeaturePreference> preferences,
        IReadOnlyList<string>? savedTags = null)
    {
        var scores = new Dictionary<
            (RecommendationFeatureKind Kind, string Key),
            FeatureAccumulator>(FeatureKeyComparer.Instance);
        foreach (var seed in seeds)
        {
            if (!featuresByAnime.TryGetValue(seed.AnimeId, out var features))
            {
                continue;
            }

            foreach (var group in features.DistinctBy(feature => (feature.Kind, feature.Key),
                FeatureKeyComparer.Instance).GroupBy(feature => feature.Kind))
            {
                var divisor = Math.Sqrt(group.Count());
                foreach (var feature in group)
                {
                    var key = (feature.Kind, feature.Key);
                    if (!scores.TryGetValue(key, out var accumulator))
                    {
                        accumulator = new FeatureAccumulator(feature);
                        scores.Add(key, accumulator);
                    }

                    foreach (var signal in seed.Signals is { Count: > 0 }
                        ? seed.Signals
                        : [new RecommendationSignal(
                            RecommendationEvidenceSource.Unknown, seed.Weight)])
                    {
                        var normalized = signal.Weight / divisor;
                        accumulator.Score += normalized;
                        accumulator.Evidence.Add(new RecommendationEvidence(
                            seed.AnimeId, seed.Title, normalized, signal.Source));
                    }
                }
            }
        }

        var savedFeatures = (savedTags ?? [])
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(RecommendationFeature.FromTag)
            .DistinctBy(tag => tag.Key);
        foreach (var feature in savedFeatures)
        {
            var key = (feature.Kind, feature.Key);
            if (!scores.TryGetValue(key, out var accumulator))
            {
                accumulator = new FeatureAccumulator(feature);
                scores.Add(key, accumulator);
            }

            accumulator.Score += SavedTagWeight;
            accumulator.IsSavedTag = true;
        }

        var preferenceMap = preferences.ToDictionary(
            item => (item.Kind, item.Key),
            item => item,
            FeatureKeyComparer.Instance);
        foreach (var preference in preferences)
        {
            var key = (preference.Kind, preference.Key);
            if (!scores.ContainsKey(key))
            {
                scores.Add(
                    key,
                    new FeatureAccumulator(new RecommendationFeature(
                        preference.Kind,
                        preference.Key,
                        preference.DisplayName)));
            }
        }

        return scores.Values
            .Select(accumulator =>
            {
                preferenceMap.TryGetValue(
                    (accumulator.Feature.Kind, accumulator.Feature.Key),
                    out var preference);
                return new RecommendationFeatureProfile(
                    accumulator.Feature,
                    Math.Abs(accumulator.Score) < 1e-12 ? 0 : accumulator.Score,
                    preference?.Adjustment,
                    SelectEvidence(accumulator.Evidence),
                    accumulator.IsSavedTag)
                {
                    RatingSupport = accumulator.Evidence.Where(e => e.Source == RecommendationEvidenceSource.PersonalRating
                        && e.Contribution > 0).Sum(e => e.Contribution),
                };
            })
            .OrderByDescending(item => Math.Abs(item.EffectiveScore))
            .ThenBy(item => item.Feature.DisplayName, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<RecommendationEvidence> SelectEvidence(
        IReadOnlyList<RecommendationEvidence> evidence)
    {
        // 一个作品先合并贡献，再选择与净方向一致的行为作为例证。
        var works = evidence.GroupBy(item => item.AnimeId).Select(group =>
        {
            var total = group.Sum(item => item.Contribution);
            var source = group.OrderByDescending(item => Math.Sign(item.Contribution) == Math.Sign(total))
                .ThenByDescending(item => Math.Abs(item.Contribution)).ThenBy(item => item.Source).First();
            return source with { Contribution = total };
        }).Where(item => item.Contribution != 0).ToArray();
        var selected = works.Where(item => item.Contribution > 0)
            .OrderByDescending(item => item.Source == RecommendationEvidenceSource.ExplicitAttitude)
            .ThenByDescending(item => item.Contribution).Take(1)
            .Concat(works.Where(item => item.Contribution < 0)
                .OrderByDescending(item => item.Source == RecommendationEvidenceSource.ExplicitAttitude)
                .ThenBy(item => item.Contribution).Take(1))
            .DistinctBy(item => item.AnimeId)
            .ToList();
        selected.AddRange(works
            .Where(item => selected.All(chosen => chosen.AnimeId != item.AnimeId))
            .GroupBy(item => item.AnimeId)
            .Select(group => group.OrderByDescending(item => Math.Abs(item.Contribution)).First())
            .OrderByDescending(item => Math.Abs(item.Contribution))
            .Take(3 - selected.Count));
        return selected.ToArray();
    }

    internal IReadOnlyList<RecommendationItem> RankPage(
        IReadOnlyList<RecommendationFeatureProfile> profile,
        IReadOnlyList<RecommendationCandidate> candidates,
        DateOnly today,
        IReadOnlySet<int>? completed = null,
        IReadOnlySet<int>? previous = null)
        => SelectPage(ScoreCandidates(profile, candidates, today, requirePositiveMatch: true, completed, previous));

    // 不要求正向命中，也不分配年代、探索或系列名额。用于热门回退和同池排序对照。
    internal IReadOnlyList<RecommendationItem> TopByScore(
        IReadOnlyList<RecommendationFeatureProfile> profile,
        IReadOnlyList<RecommendationCandidate> candidates,
        DateOnly today)
        => ScoreCandidates(profile, candidates, today, requirePositiveMatch: false, completed: null, previous: null)
            .OrderByDescending(item => item.Order).ThenBy(item => item.Item.Anime.ID)
            .Take(RecentTarget + ClassicTarget).Select(item => item.Item).ToArray();

    private List<ScoredCandidate> ScoreCandidates(
        IReadOnlyList<RecommendationFeatureProfile> profile,
        IReadOnlyList<RecommendationCandidate> candidates,
        DateOnly today,
        bool requirePositiveMatch,
        IReadOnlySet<int>? completed,
        IReadOnlySet<int>? previous)
    {
        var taste = _taste;
        var profileMap = profile.ToDictionary(
            item => (item.Feature.Kind, item.Feature.Key),
            item => item,
            FeatureKeyComparer.Instance);
        var recentBoundary = today.AddYears(-3);
        var scored = new List<ScoredCandidate>();
        var candidateSet = candidates.DistinctBy(item => item.Anime.ID).ToArray();
        var series = RecommendationSeries.GroupIds(candidateSet.SelectMany(c =>
            c.PrequelIds.Select(id => (c.Anime.ID, id))));
        var pool = taste?.PredictPool(candidateSet) ?? candidateSet.Select(c => (c, default(TastePrediction)));
        foreach (var (candidate, prediction) in pool)
        {
            var contributions = candidate.Features
                .DistinctBy(feature => (feature.Kind, feature.Key), FeatureKeyComparer.Instance)
                .Select(feature =>
                {
                    profileMap.TryGetValue(
                        (feature.Kind, feature.Key),
                        out var match);
                    return (Feature: feature, Profile: match);
                })
                .Where(item => item.Profile is not null)
                .Select(item => new FeatureContribution(
                    item.Feature,
                    item.Profile!,
                    item.Profile!.EffectiveScore))
                .ToArray();
            var positives = contributions
                .Where(item => item.Score > 0
                    && item.Profile.IsActiveForRecommendation)
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.Feature.Kind)
                .ThenBy(item => item.Feature.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var direction = taste?.HasCombinations == true ? prediction.Direction : 0;
            var pair = direction > 0 ? taste!.Example(candidate.Features) : null;
            if (requirePositiveMatch && positives.Length == 0 && pair is null)
            {
                continue;
            }

            var reductions = contributions
                .Where(item => item.Score < 0)
                .OrderBy(item => item.Score)
                .ThenBy(item => item.Feature.Kind)
                .ThenBy(item => item.Feature.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var selectedPositives = positives.Take(3).ToArray();
            var selectedReductions = reductions.Where(item => item.Profile.Adjustment == RecommendationAdjustment.Reduce)
                .Concat(reductions.Where(item => item.Profile.Adjustment != RecommendationAdjustment.Reduce).Take(2))
                .ToArray();
            var featureScore = selectedPositives.Sum(item => item.Score)
                + selectedReductions.Sum(item => item.Score);
            // Reward corroborating preferences without counting a fourth match
            // or scaling the same weights a second time.
            var corroborationBonus = Math.Max(0, selectedPositives.Length - 1) * 0.1;
            var evidenceScore = featureScore + corroborationBonus;
            var score = taste is null
                ? evidenceScore + (candidate.Anime.Score.GetValueOrDefault(5) - 5) * 0.25
                : PersonalizedScore(candidate.Anime.Score, prediction, direction, taste);
            // 没有历史时手动选择也有效。单项打分只解释参与打分的三项和手动偏好。
            bool reduced = reductions.Any(item => item.Profile.Adjustment == RecommendationAdjustment.Reduce);
            bool liked = positives.Any(item => item.Profile.Adjustment == RecommendationAdjustment.Like);
            int control = reduced ? -1 : liked ? 2 :
                taste is not null && positives.Any(item => item.Profile.IsSavedTag) ? 1 : 0;
            var reasons = (taste is null && !liked ? selectedPositives : positives)
                .OrderByDescending(item => item.Profile.ExplicitPriority)
                .Take(2)
                .Select(item => CreateReason(item, isReduction: false))
                .ToList();
            if (pair is { } match)
            {
                var reason = new RecommendationReason(match.First, prediction.Delta, false,
                    $"你喜欢的作品里也有“{match.First.DisplayName}＋{match.Second.DisplayName}”这个组合");
                if (control > 0) reasons.Add(reason);
                else reasons.Insert(0, reason);
            }
            if (selectedReductions.OrderByDescending(x => x.Profile.Adjustment == RecommendationAdjustment.Reduce)
                .FirstOrDefault() is { } reduction)
            {
                reasons.Add(CreateReason(reduction, isReduction: true));
            }

            var isRecent = RecommendationCandidate.IsRecentSince(candidate.Anime, recentBoundary, candidate.PartialDateEnd);
            // 前作只影响入门顺序，不推断用户好恶。已看完任一直接前作的续篇按原顺序竞争。
            var needsPrequel = completed is not null && candidate.PrequelIds.Length > 0
                && !completed.Overlaps(candidate.PrequelIds);
            scored.Add(new ScoredCandidate(
                new RecommendationItem(
                    candidate.Anime,
                    score,
                    reasons,
                    requirePositiveMatch,
                    isRecent),
                pair is { } tags ? $"pair:{tags.First.Key}+{tags.Second.Key}" : selectedPositives.Length > 0
                    ? $"{selectedPositives[0].Feature.Kind}:{selectedPositives[0].Feature.Key.ToUpperInvariant()}" : "popular",
                candidate.Features.Where(feature => feature.Kind == RecommendationFeatureKind.Studio)
                    .Select(feature => feature.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                control, taste is null ? null : evidenceScore, needsPrequel,
                needsPrequel && previous?.Overlaps(candidate.PrequelIds) == true,
                series.GetValueOrDefault(candidate.Anime.ID, candidate.Anime.ID),
                candidate.RatingCount, candidate.IsDiscovery && !reduced && direction >= 0 && evidenceScore > 0));
        }

        return scored;
    }

    private static IReadOnlyList<RecommendationItem> SelectPage(List<ScoredCandidate> scored)
    {
        // 先用正分候选完成一批；只有不足时才让非正分候选补位。
        var recent = scored.Where(item => item.Item.IsRecent && item.Primary)
            .OrderByDescending(item => item.Order)
            .ThenBy(item => item.Item.Anime.ID)
            .ToList();
        var classic = scored.Where(item => !item.Item.IsRecent && item.Primary)
            .OrderByDescending(item => item.Order)
            .ThenBy(item => item.Item.Anime.ID)
            .ToList();
        // 三个阶段属于同一批推荐，共用计数，避免切到经典或补足名额时重新堆叠相同依据。
        var counts = new SelectionCounts();
        var selected = TakeDiverse(recent, RecentTarget - 1, counts);
        selected.AddRange(TakeExplore(recent, 1, counts));
        selected.AddRange(TakeDiverse(classic, ClassicTarget - 1, counts));
        selected.AddRange(TakeExplore(classic, 1, counts));
        if (selected.Count < RecentTarget + ClassicTarget)
        {
            var selectedIds = selected.Select(item => item.Item.Anime.ID).ToHashSet();
            selected.AddRange(
                TakeDiverse(
                    recent.Concat(classic)
                        .Where(item => !selectedIds.Contains(item.Item.Anime.ID))
                        .OrderByDescending(item => item.Order).ThenBy(item => item.Item.Anime.ID)
                        .ToList(),
                    RecentTarget + ClassicTarget - selected.Count, counts));
        }

        if (selected.Count < RecentTarget + ClassicTarget)
            selected.AddRange(TakeDiverse(scored.Where(item => !item.Primary)
                .OrderByDescending(item => item.Order).ThenBy(item => item.Item.Anime.ID).ToList(),
                RecentTarget + ClassicTarget - selected.Count, counts));

        MergeForDisplay(selected);
        AddDiscoveries(selected, scored);
        SpaceSeries(selected, scored);
        return selected.Select(item => item.Item).ToArray();
    }

    // 重复的续篇优先让位。独占一个位置的系列只在后半页、同分段有更方便入门的选择时才让位。
    private static void SpaceSeries(List<ScoredCandidate> page, List<ScoredCandidate> scored)
    {
        if (page.Count == scored.Count) return;
        var represented = page.Select(c => c.Series).ToHashSet();
        var alternatives = scored.Where(c => !c.NeedsPrequel && !represented.Contains(c.Series))
            .OrderByDescending(c => c.Order).ThenBy(c => c.Item.Anime.ID).ToArray();
        for (int index = page.Count - 1; index > 0; index--)
        {
            var current = page[index];
            if (!current.NeedsPrequel) continue;
            var repeated = page.FindIndex(c => c.Series == current.Series) != index;
            if (!repeated && (index < page.Count / 2 || current.IsDiscovery || current.RatingCount == 0)) continue;
            var next = alternatives.FirstOrDefault(c => !represented.Contains(c.Series)
                && c.Item.IsRecent == current.Item.IsRecent && c.Tier == current.Tier
                && (c.RatingCount > 0 || current.RatingCount == 0)
                && (repeated
                    ? c.RatingCount <= current.RatingCount && current.Item.Score - c.Item.Score <= MaximumCorrection
                    : Math.Round(current.Priority - c.Priority, 12) <= DiversityGap));
            if (next is null) continue;
            // 新作在同档同年代末尾补位，不抢走前排，也不打乱两路的穿插。
            int slot = index;
            for (int i = index + 1; i < page.Count; i++)
            {
                if (page[i].Tier != current.Tier || page[i].Item.IsRecent != current.Item.IsRecent) continue;
                page[slot] = page[i];
                slot = i;
            }
            page[slot] = next;
            represented.Add(next.Series);
        }
    }

    private static void AddDiscoveries(List<ScoredCandidate> page, List<ScoredCandidate> scored)
    {
        if (page.Count < RecentTarget + ClassicTarget || !scored.Any(c => c.IsDiscovery)) return;
        var displayed = page.Select(c => c.Item.Anime.ID).ToHashSet();
        var options = scored.Where(c => c.IsDiscovery && !displayed.Contains(c.Item.Anime.ID))
            .OrderByDescending(c => c.Order).ThenBy(c => c.Item.Anime.ID).ToList();
        // 榜单里相对冷门的作品可能仍比本页更热门。只在后半页同年代、同等或更高优先级里替换。
        int remaining = DiscoveryTarget;
        for (int i = page.Count - 1; i >= page.Count / 2 && remaining > 0 && options.Count > 0; i--)
        {
            var current = page[i];
            if (current.IsDiscovery)
            {
                remaining--;
                continue;
            }
            // 不能在最后的探索步骤把已经错开的另一季又放回本页。
            var index = options.FindIndex(c => c.CanReplace(current) &&
                !page.Any(shown => shown.Series == c.Series && shown.Item.Anime.ID != current.Item.Anime.ID));
            if (index < 0) continue;
            page[i] = options[index];
            options.RemoveAt(index);
            remaining--;
        }
    }

    internal static double CorrectQuality(double? quality, double adjustment)
    {
        double prior = quality is > 0 and <= 10 ? quality.Value : NeutralQuality;
        return Math.Round(prior + Math.Clamp(adjustment, -MaximumCorrection, MaximumCorrection), 12);
    }

    // 自动推断只在公共分附近调整；手动喜好、收藏和减少单独分档，不受修正上限限制。
    private static double PersonalizedScore(double? quality, TastePrediction prediction, int direction, TasteRanking taste)
    {
        double affinity = direction != 0 ? prediction.Delta : taste.UseFamiliarity ? 0.5 * prediction.Familiarity : 0;
        return CorrectQuality(quality, prediction.RatingLift + affinity + 0.15 * prediction.Interest);
    }

    private static List<ScoredCandidate> MergeForDisplay(List<ScoredCandidate> selected)
    {
        var classic = new Queue<ScoredCandidate>(selected.Where(item => !item.Item.IsRecent));
        if (classic.Count == 0 || classic.Count == selected.Count) return selected;
        var recent = new Queue<ScoredCandidate>(selected.Where(item => item.Item.IsRecent));
        var classicShown = 0;
        for (int i = 0; i < selected.Count; i++)
        {
            // 只比较队首，保留各组的多样性和探索位。同分时按已展示的位置分配经典名额。
            var classicDue = classicShown < (i + 1) * ClassicTarget / (RecentTarget + ClassicTarget);
            if (!recent.TryPeek(out var r) || (classic.TryPeek(out var c) &&
                (c.Order.CompareTo(r.Order) > 0 || (c.Order == r.Order && classicDue))))
            {
                selected[i] = classic.Dequeue();
                classicShown++;
            }
            else
                selected[i] = recent.Dequeue();
        }
        return selected;
    }

    private static List<ScoredCandidate> TakeExplore(
        List<ScoredCandidate> source, int count, SelectionCounts counts)
    {
        // 探索优先从正向候选里换口味；“减少”仍是降权，候选不足时保留可补足的作品。
        var selected = source.OrderByDescending(item => item.Tier)
            .ThenBy(item => !counts.IsNewSeries(item))
            .ThenBy(item => !counts.CanTake(item))
            .ThenByDescending(item => item.Order)
            .ThenBy(item => item.Item.Anime.ID)
            .Take(count).ToArray();
        foreach (var item in selected)
        {
            source.Remove(item);
            counts.Add(item);
        }
        return selected.ToList();
    }

    private static List<ScoredCandidate> TakeDiverse(
        List<ScoredCandidate> source,
        int count,
        SelectionCounts counts)
    {
        var result = new List<ScoredCandidate>(count);
        while (result.Count < count && source.Count > 0)
        {
            var best = source[0];
            // 正常位置只在近分候选中换口味。每路另有一个不受分差限制的探索位。
            bool Alternative(ScoredCandidate item) => item.Tier == best.Tier &&
                (best.EvidenceScore is null || best.Priority - item.Priority <= DiversityGap) && counts.IsNewSeries(item);
            var index = source.FindIndex(item => Alternative(item) && counts.CanTake(item));
            // 窄题材里所有候选都可能出自同一个入口，此时仍可优先展示不同系列。
            if (index < 0 && !counts.IsNewSeries(best)) index = source.FindIndex(Alternative);
            if (index < 0) index = 0;

            var selected = source[index];
            source.RemoveAt(index);
            result.Add(selected);
            counts.Add(selected);
        }

        return result;
    }

    private static RecommendationReason CreateReason(
        FeatureContribution contribution,
        bool isReduction)
    {
        var featureLabel = contribution.Feature.KindText;
        var name = contribution.Feature.DisplayName;
        string text;
        if (isReduction)
        {
            // 这项证据降低的是特征权重，未必直接扣减这部作品的排序分。
            var counterexample = contribution.Profile.Evidence.FirstOrDefault(e =>
                e.Contribution < 0 && !string.IsNullOrWhiteSpace(e.Title));
            text = counterexample switch
            {
                _ when contribution.Profile.Adjustment == RecommendationAdjustment.Reduce =>
                    $"你选择了减少推荐{featureLabel}“{name}”",
                { Source: RecommendationEvidenceSource.ExplicitAttitude } =>
                    $"你不喜欢的《{counterexample.Title}》也有{featureLabel}“{name}”",
                { Source: RecommendationEvidenceSource.PersonalRating } =>
                    $"你对《{counterexample.Title}》的评分降低了{featureLabel}“{name}”的偏好权重",
                _ => $"{featureLabel}“{name}”在你的偏好中权重较低",
            };
        }
        else if (contribution.Profile.Adjustment
            == RecommendationAdjustment.Like)
        {
            text = $"你把{featureLabel}“{name}”设为了喜欢";
        }
        else if (contribution.Profile.IsSavedTag)
        {
            text = $"你收藏了标签“{name}”";
        }
        else if (contribution.Profile.Evidence
            .Where(item => item.Contribution > 0)
            .OrderByDescending(item => item.Contribution)
            .FirstOrDefault() is { } evidence)
        {
            var shared = contribution.Feature.Kind switch
            {
                RecommendationFeatureKind.Studio => $"都是 {name} 制作",
                RecommendationFeatureKind.VoiceActor => $"都有 {name} 配音",
                _ => $"都有{featureLabel}“{name}”",
            };
            text = $"和你{evidence.Action}的《{evidence.Title}》{shared}";
        }
        else
        {
            text = $"你偏好的{featureLabel}“{name}”";
        }

        return new RecommendationReason(
            contribution.Feature,
            contribution.Score,
            isReduction,
            text);
    }

    private sealed class FeatureAccumulator(RecommendationFeature feature)
    {
        public RecommendationFeature Feature { get; } = feature;

        public double Score { get; set; }

        public List<RecommendationEvidence> Evidence { get; } = [];

        public bool IsSavedTag { get; set; }
    }

    private sealed record FeatureContribution(
        RecommendationFeature Feature,
        RecommendationFeatureProfile Profile,
        double Score);

    private sealed record ScoredCandidate(
        RecommendationItem Item,
        string PrimaryFeatureKey,
        IReadOnlyList<string> StudioKeys,
        int Control,
        double? EvidenceScore,
        bool NeedsPrequel,
        bool FollowsPreviousPage,
        int Series,
        long RatingCount,
        bool IsDiscovery)
    {
        public bool Primary => Control > 0 || (Control == 0 && Item.Score > 0);
        public (bool, int) Tier => (Primary, Control);
        public double Priority => NeedsPrequel ? Math.Round(Item.Score - DiversityGap, 12) : Item.Score;
        public ((bool, int), double, double) Order => (Tier, Priority, EvidenceScore ?? 0);

        public bool CanReplace(ScoredCandidate current)
        {
            if ((FollowsPreviousPage && !current.FollowsPreviousPage)
                || Item.IsRecent != current.Item.IsRecent || Tier.CompareTo(current.Tier) < 0
                || !RecommendationTagPage.IsQuieter(RatingCount, current.RatingCount)) return false;
            // 差距超过同分段时，不能让口碑和偏好证据都更弱的候选只凭冷门胜出。
            var gap = Math.Max(current.Item.Score - Item.Score, current.Priority - Priority);
            return gap <= DiversityGap || (gap <= MaximumCorrection && EvidenceScore >= current.EvidenceScore);
        }
    }

    private sealed class SelectionCounts
    {
        private readonly Dictionary<string, int> _features = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _studios = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _series = [];

        public bool IsNewSeries(ScoredCandidate item)
            => !item.FollowsPreviousPage && !_series.Contains(item.Series);

        public bool CanTake(ScoredCandidate item)
            => _features.GetValueOrDefault(item.PrimaryFeatureKey) < 3
                && item.StudioKeys.All(studio => _studios.GetValueOrDefault(studio) < 4);

        public void Add(ScoredCandidate item)
        {
            _series.Add(item.Series);
            _features[item.PrimaryFeatureKey] = _features.GetValueOrDefault(item.PrimaryFeatureKey) + 1;
            foreach (var studio in item.StudioKeys) _studios[studio] = _studios.GetValueOrDefault(studio) + 1;
        }
    }

    private sealed class FeatureKeyComparer :
        IEqualityComparer<(RecommendationFeatureKind Kind, string Key)>
    {
        public static FeatureKeyComparer Instance { get; } = new();

        public bool Equals(
            (RecommendationFeatureKind Kind, string Key) x,
            (RecommendationFeatureKind Kind, string Key) y)
            => x.Kind == y.Kind
                && string.Equals(x.Key, y.Key, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(
            (RecommendationFeatureKind Kind, string Key) obj)
            => HashCode.Combine(
                obj.Kind,
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Key));
    }
}
