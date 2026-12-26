using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

/// <summary>从本轮的匿名题材权重计算候选。首屏、翻页与重启恢复共用同一套计算。</summary>
internal sealed class TasteRanking
{
    private const double Smoothing = 0.5;
    private const double PriorGroups = 2;
    private const double MinimumMass = 1;
    private const double MinimumChange = 0.05;
    private const double Epsilon = 1e-12;
    private readonly Dictionary<string, double> _weights;
    private readonly double _unseenWeight;
    private readonly Series[] _series;
    private readonly TasteVector _counts;
    private readonly int _groups;

    internal TasteBasis Basis { get; }
    internal TasteBasis? SnapshotBasis => Basis.Groups.Length == 0 && Basis.RatingEffects is null
        && Basis.PremiereEffects is null ? null : Basis;
    internal TasteVector? Baseline { get; }
    private bool? _hasCombinations;
    private bool CanCompare => _groups >= 4 && _counts.Like >= 1 && _counts.Like < _groups - Epsilon;
    internal bool HasCombinations => _hasCombinations ??= CanCompare && BeatsSimplerModels();
    // 冷启动保留相似作品这条线索；一旦对照不利，不能换成普通相似度再次把它顶上去。
    internal bool UseFamiliarity => !CanCompare || HasCombinations;

    internal TasteRanking(TasteBasis basis)
    {
        Basis = basis;
        // 留组检验会重复建表。每个题材在一个系列里最多算一次，跨系列复用去重集合。
        var frequencies = new Dictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in basis.Groups)
        {
            seen.Clear();
            foreach (var point in group)
                if (point.Positive + point.Neutral + point.Negative > 0)
                    seen.UnionWith(point.Tags);
            if (seen.Count == 0) continue;
            _groups++;
            foreach (var tag in seen) frequencies[tag] = frequencies.GetValueOrDefault(tag) + 1;
        }
        _unseenWeight = Math.Log(_groups + 1);
        _weights = frequencies.ToDictionary(p => p.Key, p => Math.Log((_groups + 1d) / (p.Value + 1d)));
        _series = new Series[basis.Groups.Length];
        for (int i = 0; i < basis.Groups.Length; i++)
        {
            var group = basis.Groups[i];
            var items = new Point[group.Length];
            TasteVector total = default;
            for (int j = 0; j < group.Length; j++)
            {
                var point = group[j];
                double weight = 0;
                foreach (var tag in point.Tags) weight += Weight(tag);
                items[j] = new(point, weight, new(point.Positive, point.Neutral, point.Negative));
                total += items[j].Label;
            }
            _series[i] = new(items, total);
            _counts += total;
        }
        Baseline = PersonalTasteModel.Smooth(_counts, _groups);
    }

    internal double PremiereLift(Anime anime) =>
        Basis.PremiereEffects?.GetValueOrDefault(anime.AirDate?.Year ?? anime.SeasonYear) ?? 0;

    internal IEnumerable<(RecommendationCandidate Candidate, TastePrediction Prediction)> PredictPool(
        IEnumerable<RecommendationCandidate> candidates)
    {
        // 每个候选都会覆盖本轮全部参照。缓冲区只在同一次排序内复用，不跨线程共享。
        var references = new Reference[_groups];
        foreach (var candidate in candidates)
        {
            var prediction = Predict(candidate.Features, references);
            yield return (candidate, prediction with { RatingLift = prediction.RatingLift + PremiereLift(candidate.Anime) });
        }
    }

    // 理由中的两个标签必须在同一部明确喜欢的参照上共同出现。
    internal (RecommendationFeature First, RecommendationFeature Second)? Example(
        IReadOnlyList<RecommendationFeature> features)
    {
        var content = features.Where(PersonalTasteModel.IsContent)
            .DistinctBy(PersonalTasteModel.ContentKey).ToDictionary(PersonalTasteModel.ContentKey);
        if (content.Count < 2) return null;
        int best = 0;
        string[]? shared = null;
        foreach (var group in Basis.Groups)
        {
            foreach (var point in group)
            {
                if (point.Positive <= 0 || point.Tags.Length < 2) continue;
                int count = point.Tags.Count(content.ContainsKey);
                if (count <= best || count < 2) continue;
                best = count;
                shared = point.Tags.Where(content.ContainsKey).OrderByDescending(Weight).Take(2).ToArray();
            }
        }
        return shared is null ? null : (content[shared[0]], content[shared[1]]);
    }

    private double Weight(string tag) => _weights.GetValueOrDefault(tag, _unseenWeight);

    internal TastePrediction Predict(IReadOnlyList<RecommendationFeature> features) =>
        Predict(features, new Reference[_groups]);

    private TastePrediction Predict(IReadOnlyList<RecommendationFeature> features, Reference[] references) =>
        Predict(PersonalTasteModel.Content(features), references);

    private TastePrediction Predict(HashSet<string> query, Reference[] references)
    {
        if (query.Count == 0) return new(Baseline, Baseline, 0, 0, 0, 0, 0, 0);
        var lift = PersonalTasteModel.TagLift(query, Basis.RatingEffects);
        var queryWeight = query.Sum(Weight);
        int index = 0;
        double mass = 0, squared = 0, signed = 0, support = 0, inferred = 0, recent = 0;
        TasteVector local = default;
        foreach (var series in _series)
        {
            TasteVector votes = default;
            double recentMax = 0;
            foreach (var point in series.Items)
            {
                var item = point.Data;
                int common = 0;
                double overlap = 0;
                foreach (var tag in item.Tags)
                {
                    if (!query.Contains(tag)) continue;
                    common++;
                    overlap += Weight(tag);
                }
                if (common == 0) continue;
                if (overlap > 0)
                {
                    var k = overlap / (queryWeight + point.Weight - overlap);
                    votes += point.Label * (k * k);
                }

                double similarity = (double)common / (query.Count + item.Tags.Length - common);
                similarity *= similarity;
                recentMax = Math.Max(recentMax, similarity * item.Recent);
                inferred += similarity * item.Inferred;
                signed += similarity * item.Signed;
                support += similarity * item.Support;
            }
            recent += recentMax;
            if (series.Label == default) continue;
            var amount = votes.Like + votes.Neutral + votes.Dislike;
            references[index++] = new(series.Label, votes, amount);
            mass += amount;
            squared += amount * amount;
            local += votes;
        }

        inferred = Math.Min(1, inferred);
        var familiarity = (signed + inferred * Basis.Hint) / (PriorGroups + support + inferred);
        var interest = recent / (1 + recent);
        if (mass <= Epsilon || Baseline is not { } baseline)
            return new(Baseline, Baseline, 0, 0, 0, 0, familiarity, interest, lift);

        var shift = Shift(local, mass);
        var (reliable, direction) = CheckStability(shift, local, mass, references);
        var raw = baseline + shift;
        return new(raw, reliable ? raw : baseline, mass, mass * mass / squared,
            shift.Net, direction, familiarity, interest, lift);
    }

    private TasteVector Shift(TasteVector local, double mass) =>
        (local * _groups - _counts * mass) * (1 / ((_groups + 3 * Smoothing) * (PriorGroups + mass)));

    private (bool Reliable, int Direction) CheckStability(
        TasteVector shift, TasteVector local, double mass, Reference[] references)
    {
        bool reliable = mass >= MinimumMass &&
            Math.Abs(shift.Like) + Math.Abs(shift.Neutral) + Math.Abs(shift.Dislike) >= MinimumChange;
        int direction = Math.Abs(shift.Net) >= MinimumChange ? Math.Sign(shift.Net) : 0;
        // 固定题材权重逐组扣除。只需要方向，因此略去始终为正的归一化分母。
        foreach (var r in references)
        {
            if (!reliable) break;
            double remaining = mass - r.Mass;
            var without = (local - r.Votes) * (_groups - 1) - (_counts - r.Label) * remaining;
            reliable = remaining > Epsilon && shift.Dot(without) > Epsilon;
            if (without.Net * direction <= Epsilon) direction = 0;
        }
        return (reliable, reliable ? direction : 0);
    }

    // 把完整系列留在训练之外。每轮最多重建八次词频、基准和相似度，不对每个候选重新学习。
    private bool BeatsSimplerModels()
    {
        var groups = Basis.Groups.Where(g => g.Any(p => p.Positive + p.Neutral + p.Negative > 0)).ToArray();
        int sample = Math.Min(groups.Length, 32);
        int folds = Math.Min(sample, 8);
        // 大库按固定种子抽组，避免等步长恰好踩在连载或导入批次的同一位置。
        var indices = Enumerable.Range(0, groups.Length).ToArray();
        if (groups.Length > sample) new Random(0).Shuffle(indices);
        double baseline = 0, single = 0, raw = 0, guarded = 0;
        double promoted = 0, disliked = 0, totalDisliked = 0;
        var alternatives = new List<(double Shift, double Weight, double Dislike)>();
        for (int fold = 0; fold < folds; fold++)
        {
            var held = new HashSet<int>();
            for (int i = fold; i < sample; i += folds)
                held.Add(indices[i]);
            var training = new TasteRanking(new(groups.Where((_, i) => !held.Contains(i)).ToArray(), 0));
            var prior = training.Baseline!.Value;
            var singles = training.SingleTags();
            var buffer = new Reference[training._groups];
            foreach (var index in held)
            {
                foreach (var target in groups[index])
                {
                    var count = target.Positive + target.Neutral + target.Negative;
                    if (count <= 0) continue;
                    // 聚合的标签向量总质量为组内权重。即使某组有十季，误差也只占一组。
                    var truth = new TasteVector(target.Positive, target.Neutral, target.Negative);
                    double Loss(TasteVector p) => count * (1 + p.Dot(p)) - 2 * truth.Dot(p);
                    var predicted = training.Predict(target.Tags.ToHashSet(StringComparer.Ordinal), buffer);
                    TasteVector sum = default;
                    foreach (var tag in target.Tags) sum += singles.GetValueOrDefault(tag, prior);
                    var simple = sum * (1d / target.Tags.Length);
                    baseline += Loss(prior);
                    single += Loss(simple);
                    raw += Loss(predicted.Raw!.Value);
                    guarded += Loss(predicted.Estimate!.Value);
                    alternatives.Add((Math.Round(simple.Net - prior.Net, 12), count, target.Negative));
                    totalDisliked += target.Negative;
                    if (predicted.Direction > 0)
                    {
                        promoted += count;
                        disliked += target.Negative;
                    }
                }
            }
        }
        double best = Math.Min(baseline, single);
        if (raw + Epsilon >= best || guarded > best + Epsilon) return false;
        // 同样多的正向提升里，不能比随机挑选或单标签排序多挑出明确不喜欢的作品。
        // 小样本留出后可能没有一次稳定提升，此时只放开查询，每部仍须单独通过稳定性检验。
        if (disliked <= Epsilon) return true;
        if (disliked > promoted * totalDisliked / sample + Epsilon) return false;
        double singleDisliked = 0, remaining = promoted;
        foreach (var tier in alternatives.GroupBy(t => t.Shift).OrderByDescending(g => g.Key))
        {
            // 截断线上的同分组按占比分摊，不用作品 ID 决定谁输谁赢。
            var weight = tier.Sum(item => item.Weight);
            singleDisliked += tier.Sum(item => item.Dislike) * Math.Min(1, remaining / weight);
            remaining -= weight;
            if (remaining <= Epsilon) break;
        }
        return disliked <= singleDisliked + Epsilon;
    }

    private Dictionary<string, TasteVector> SingleTags()
    {
        var totals = new Dictionary<string, TasteVector>(StringComparer.Ordinal);
        foreach (var group in _series)
            foreach (var point in group.Items)
                foreach (var tag in point.Data.Tags)
                    totals[tag] = totals.GetValueOrDefault(tag) + point.Label;
        return totals.ToDictionary(pair => pair.Key, pair =>
        {
            var v = pair.Value;
            return Baseline!.Value + Shift(v, v.Like + v.Neutral + v.Dislike);
        });
    }

    private readonly record struct Reference(TasteVector Label, TasteVector Votes, double Mass);
    private readonly record struct Point(TastePoint Data, double Weight, TasteVector Label);
    private readonly record struct Series(Point[] Items, TasteVector Label);
}
