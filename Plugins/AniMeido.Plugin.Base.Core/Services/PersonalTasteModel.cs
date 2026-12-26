using System.Text;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

/// <summary>按作品归并后的事实。系列只接受已确认的关系；无关系时保留单部。</summary>
internal sealed record TasteObservation(
    int AnimeId,
    IReadOnlyList<RecommendationFeature> Features,
    WorkPreference Preference = default,
    AnimeTrackingStatus Status = AnimeTrackingStatus.None,
    double? Rating = null,
    int? SeriesId = null,
    DateTimeOffset? LastViewed = null,
    double? PublicScore = null,
    int? PremiereYear = null)
{
    internal (bool Series, int Id) Group => (SeriesId.HasValue, SeriesId ?? AnimeId);
}

internal readonly record struct TasteVector(double Like, double Neutral, double Dislike)
{
    internal double Net => Like - Dislike;

    internal static TasteVector From(WorkAttitude attitude) => attitude switch
    {
        WorkAttitude.Like => new(1, 0, 0),
        WorkAttitude.Neutral => new(0, 1, 0),
        WorkAttitude.Dislike => new(0, 0, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(attitude)),
    };

    public static TasteVector operator +(TasteVector a, TasteVector b) =>
        new(a.Like + b.Like, a.Neutral + b.Neutral, a.Dislike + b.Dislike);

    public static TasteVector operator -(TasteVector a, TasteVector b) =>
        new(a.Like - b.Like, a.Neutral - b.Neutral, a.Dislike - b.Dislike);

    public static TasteVector operator *(TasteVector a, double scale) =>
        new(a.Like * scale, a.Neutral * scale, a.Dislike * scale);

    internal double Dot(TasteVector b) => Like * b.Like + Neutral * b.Neutral + Dislike * b.Dislike;
}

internal sealed record CompletionEstimate(int Total, int Labeled, int Groups,
    TasteVector? Distribution, double Hint, (double Min, double Max)? LikeRange, int Liked, int Disliked)
{
    // 旧候选入口在没有表态时仍可从看完的作品找相似作。已有反馈时只向正向净票收缩。
    // 单独的发现权重，不参与三态估计，也不作为另一份评价。
    internal double ReferenceWeight => Groups == 0 ? 2 : Hint <= 0 ? 0
        : (8 + 3 * Hint * (Groups + 1.5)) / (4 + Groups);
}

internal readonly record struct TastePrediction(
    TasteVector? Raw, TasteVector? Estimate, double Mass, double EffectiveGroups,
    double Delta, int Direction, double Familiarity, double Interest, double RatingLift = 0);

/// <summary>只对给定的历史与候选计算。明确态度用于三态估计，行为只影响发现顺序。</summary>
internal sealed class PersonalTasteModel
{
    private const double Smoothing = 0.5;
    private const double HalfLifeDays = 14;
    private const double RatingPriorSupport = 16;
    private const double Epsilon = 1e-12;

    internal CompletionEstimate Completion { get; }
    internal TasteVector? Baseline => Ranking.Baseline;
    internal int Labels { get; }
    internal int UsableLabels { get; }
    internal IReadOnlyDictionary<double, double> Positions { get; }
    internal Dictionary<int, double>? RatingYearEffects { get; }
    internal TasteRanking Ranking { get; }

    internal PersonalTasteModel(IEnumerable<TasteObservation> history, DateTimeOffset now, PreferenceHabits habits = default)
    {
        habits.Validate();
        var works = history.ToDictionary(r => r.AnimeId).Values;
        var rows = works.Where(CanLearn).ToArray();
        Completion = EstimateCompletion(rows, habits.Completion);
        Labels = rows.Count(r => r.Preference.Attitude.HasValue);
        Positions = RatingPositions(rows);
        var groups = new List<TastePoint[]>();
        var ratings = new List<RatedPoint>();
        var watchedYears = new List<int>();
        var savedYears = new List<int>();
        bool automaticScale = !habits.LikeFrom.HasValue && !habits.DislikeThrough.HasValue;
        foreach (var series in rows.OrderBy(r => r.AnimeId).GroupBy(r => r.Group))
        {
            bool direct = series.Any(r => r.Preference.Attitude.HasValue);
            RecordPremiere(series, direct, habits, watchedYears, savedYears);
            var tagged = series.Select(r => (Work: r, Tags: Content(r.Features)))
                .Where(x => x.Tags.Count > 0).ToArray();
            if (tagged.Length == 0) continue;
            UsableLabels += tagged.Count(x => x.Work.Preference.Attitude.HasValue);
            // 同系列表态优先，包括无感。只有未设分界、没有表态的系列才按评分差学习。
            var paired = automaticScale && !direct
                ? tagged.Where(x => x.Work.Rating.HasValue && x.Work.PublicScore is > 0 and <= 10).ToArray()
                : [];
            foreach (var (work, tags) in paired)
                ratings.Add(new(tags, work.Rating!.Value, work.PublicScore!.Value, 1d / paired.Length, work.PremiereYear));

            // 评分差和相似票二选一；浏览时效始终单算。
            var entries = tagged.Select(x => new Entry(x.Tags,
                paired.Length > 0 || (direct && !x.Work.Preference.Attitude.HasValue)
                    ? default : DiscoveryVote(x.Work, habits, Positions),
                Recency(x.Work, now, habits))).ToArray();
            var points = Combine(entries);
            if (points.Length > 0) groups.Add(points);
        }
        var effects = RatingEffects(ratings);
        RatingYearEffects = effects is null ? null : PremiereEffects(ratings, effects);
        Ranking = new TasteRanking(new(groups.ToArray(), Completion.Hint, effects,
            WithPremiereInterest(RatingYearEffects, watchedYears, savedYears)));
    }

    // 同系列只取一部。明确表态和评分优先，不能让未评价的续集绕过无感或低分。
    private void RecordPremiere(IEnumerable<TasteObservation> series, bool direct, PreferenceHabits habits,
        List<int> watched, List<int> saved)
    {
        var rated = !direct && series.Any(r => r.Rating.HasValue);
        int? primary = null, follow = null;
        foreach (var r in series)
        {
            if (r.PremiereYear is not (>= 1 and <= 9999) || (direct && !r.Preference.Attitude.HasValue)
                || (rated && !r.Rating.HasValue)) continue;
            var signal = WorkPreferenceEvaluator.Evaluate(r.Status, r.Rating, habits, r.Preference,
                completionWeight: Completion.ReferenceWeight, positions: Positions).Signal;
            if (signal is not { Weight: > 0 }) continue;
            var year = r.PremiereYear.Value;
            if (signal.Source is RecommendationEvidenceSource.PersonalRating
                or RecommendationEvidenceSource.ExplicitAttitude or RecommendationEvidenceSource.Completed)
                primary = Math.Min(primary ?? year, year);
            else if (signal.Source == RecommendationEvidenceSource.Following)
                follow = Math.Min(follow ?? year, year);
        }
        if (primary.HasValue) watched.Add(primary.Value);
        else if (follow.HasValue) saved.Add(follow.Value);
    }

    // 关注只说明对这一时期的作品感兴趣。两路各需三个系列，影响限于发现顺序，不参与好恶估计。
    private static Dictionary<int, double>? WithPremiereInterest(
        Dictionary<int, double>? ratings, List<int> watched, List<int> saved)
    {
        if (watched.Count < 3 && saved.Count < 3) return ratings;
        var years = ratings is null ? [] : new Dictionary<int, double>(ratings);
        Add(watched, 0.30);
        Add(saved, 0.20);
        return years;

        void Add(List<int> examples, double limit)
        {
            if (examples.Count < 3) return;
            foreach (var (year, count) in examples.CountBy(y => y))
            {
                var weight = limit * count / (examples.Count + 4);
                for (int y = Math.Max(1, year - 9); y <= Math.Min(9999, year + 9); y++)
                    years[y] = years.GetValueOrDefault(y) + weight * Math.Exp(-Math.Abs(year - y) / 3d);
            }
        }
    }

    private static Dictionary<string, double>? RatingEffects(List<RatedPoint> ratings)
    {
        // 只有一组，或用户总给同一分数，都不足以判断某一类作品更合口味。
        var mass = ratings.Sum(r => r.Weight);
        if (mass < 2 - Epsilon || ratings.All(r => r.Rating == ratings[0].Rating)) return null;
        var offset = ratings.Sum(r => r.Weight * (r.Rating - r.PublicScore)) / mass;
        var terms = new Dictionary<string, (double Sum, double Support)>(StringComparer.Ordinal);
        foreach (var row in ratings)
        {
            // 每部的题材向量长度为一。分子累计特征 × 残差，分母累计特征平方。
            double value = row.Weight * (row.Rating - row.PublicScore - offset) / Math.Sqrt(row.Tags.Count);
            double support = row.Weight / row.Tags.Count;
            foreach (var tag in row.Tags)
            {
                var (sum, count) = terms.GetValueOrDefault(tag);
                terms[tag] = (sum + value, count + support);
            }
        }
        return terms.ToDictionary(p => p.Key, p => p.Value.Sum / (RatingPriorSupport + p.Value.Support), StringComparer.Ordinal);
    }

    internal static double TagLift(HashSet<string> tags, Dictionary<string, double>? effects)
    {
        if (effects is null || tags.Count == 0) return 0;
        double lift = 0;
        foreach (var tag in tags) lift += effects.GetValueOrDefault(tag);
        return lift / Math.Sqrt(tags.Count);
    }

    private static Dictionary<int, double>? PremiereEffects(List<RatedPoint> ratings, Dictionary<string, double> tags)
    {
        // 学的是首播年代，不是观看时间。先扣掉题材已解释的部分，再在有年份的样本中居中。
        var dated = ratings.Where(r => r.PremiereYear is >= 1 and <= 9999).ToArray();
        var mass = dated.Sum(r => r.Weight);
        if (mass < 2 - Epsilon || dated.All(r => r.Rating == dated[0].Rating)
            || dated.All(r => r.PremiereYear == dated[0].PremiereYear)) return null;

        var years = new Dictionary<int, (double Sum, double Weight)>();
        double sum = 0;
        foreach (var r in dated)
        {
            var year = r.PremiereYear!.Value;
            var delta = r.Weight * (r.Rating - r.PublicScore - TagLift(r.Tags, tags));
            var prior = years.GetValueOrDefault(year);
            years[year] = (prior.Sum + delta, prior.Weight + r.Weight);
            sum += delta;
        }

        // 首播年相距五年给半权，相距十年不外推。只缓存每个候选年份的修正，翻页时直接查表。
        const int span = 10;
        var nearby = new Dictionary<int, (double Sum, double Weight)>();
        foreach (var (year, value) in years)
        {
            var centered = value.Sum - value.Weight * (sum / mass);
            for (var y = Math.Max(1, year - span + 1); y <= Math.Min(9999, year + span - 1); y++)
            {
                var weight = 1d - (double)Math.Abs(year - y) / span;
                var prior = nearby.GetValueOrDefault(y);
                nearby[y] = (prior.Sum + weight * centered, prior.Weight + weight * value.Weight);
            }
        }
        return nearby.ToDictionary(p => p.Key, p => p.Value.Sum / (RatingPriorSupport + p.Value.Weight));
    }

    private static TastePoint[] Combine(Entry[] entries)
    {
        // 同一系列只向最强的来源分配一票。近期兴趣只取最大值，不跟着季数累加。
        var best = entries.Max(i => i.Vote.Source);
        var voters = entries.Count(i => i.Vote.Source == best);
        var points = new List<TastePoint>();
        foreach (var group in entries.GroupBy(i => i.Tags, HashSet<string>.CreateSetComparer()))
        {
            double recent = 0, support = 0, signed = 0, inferred = 0;
            TasteVector label = default;
            foreach (var item in group)
            {
                recent = Math.Max(recent, item.Recency);
                if (item.Vote.Source != best || best == Source.None) continue;
                if (best == Source.Habit)
                {
                    inferred += 1d / voters;
                    continue;
                }
                support += 1d / voters;
                signed += item.Vote.Value / voters;
                if (best == Source.Explicit)
                    label += TasteVector.From((WorkAttitude)(int)item.Vote.Value) * (1d / voters);
            }
            if (support + inferred + recent > Epsilon)
                points.Add(new(group.Key.Order(StringComparer.Ordinal).ToArray(), label.Like, label.Neutral,
                    label.Dislike, support, signed, inferred, recent));
        }
        return points.ToArray();
    }

    internal static TasteVector? Smooth(TasteVector counts, int groups) => groups == 0 ? null :
        (counts + new TasteVector(Smoothing, Smoothing, Smoothing)) * (1 / (groups + 3 * Smoothing));

    internal static bool CanLearn(TasteObservation r) =>
        !r.Preference.ExcludeFromLearning && r.Status is not (AnimeTrackingStatus.Blocked or AnimeTrackingStatus.NotInterested);

    internal static CompletionEstimate EstimateCompletion(IEnumerable<TasteObservation> rows, CompletionHabit habit)
    {
        var completed = rows.Where(r => r.Status == AnimeTrackingStatus.Completed && CanLearn(r)).ToArray();
        var labeled = completed.Where(r => r.Preference.Attitude.HasValue).ToArray();
        var groups = labeled.GroupBy(r => r.Group).ToArray();
        TasteVector counts = default;
        foreach (var group in groups)
        {
            var weight = 1d / group.Count();
            foreach (var r in group)
                counts += TasteVector.From(r.Preference.Attitude!.Value) * weight;
        }

        var distribution = Smooth(counts, groups.Length);
        double hint = habit switch
        {
            CompletionHabit.UsuallyLike => 1,
            CompletionHabit.Ignore => 0,
            _ => Math.Max(0, distribution?.Net ?? 0),
        };
        // 可能范围按实际作品数计算，不是对系列加权比例的置信区间。
        int liked = labeled.Count(r => r.Preference.Attitude == WorkAttitude.Like);
        int disliked = labeled.Count(r => r.Preference.Attitude == WorkAttitude.Dislike);
        return new(completed.Length, labeled.Length, groups.Length, distribution, hint, completed.Length == 0 ? null :
            ((double)liked / completed.Length, (double)(liked + completed.Length - labeled.Length) / completed.Length),
            liked, disliked);
    }

    internal static IReadOnlyDictionary<double, double> RatingPositions(IEnumerable<TasteObservation> rows)
    {
        var groups = rows.Where(r => r.Rating.HasValue && CanLearn(r)).GroupBy(r => r.Group).ToArray();
        var histogram = new Dictionary<double, double>();
        foreach (var group in groups)
        {
            var weight = 1d / group.Count();
            foreach (var r in group)
            {
                var score = r.Rating!.Value;
                histogram[score] = histogram.GetValueOrDefault(score) + weight;
            }
        }
        return histogram.Keys.ToDictionary(score => score,
            score => histogram.Sum(pair => Math.Sign(score - pair.Key) * pair.Value) / groups.Length);
    }

    private Vote DiscoveryVote(TasteObservation work, PreferenceHabits habits, IReadOnlyDictionary<double, double> positions)
    {
        if (work.Preference.Attitude is { } attitude)
            return new(Source.Explicit, (int)attitude);
        if (work.Rating is { } rating)
        {
            if (rating >= habits.LikeFrom) return new(Source.Score, 1);
            if (rating <= habits.DislikeThrough) return new(Source.Score, -1);
            if (habits.LikeFrom.HasValue || habits.DislikeThrough.HasValue) return default;
            var position = positions[rating];
            return Math.Abs(position) > Epsilon ? new(Source.Score, position) : default;
        }
        return work.Status == AnimeTrackingStatus.Completed && Completion.Hint > Epsilon
            ? new(Source.Habit, Completion.Hint) : default;
    }

    private static double Recency(TasteObservation work, DateTimeOffset now, PreferenceHabits habits)
    {
        if (work.LastViewed is not { } time || time > now
            || work.Status is AnimeTrackingStatus.Dropped or AnimeTrackingStatus.NotInterested
            || work.Preference.Attitude is WorkAttitude.Neutral or WorkAttitude.Dislike
            || (work.Preference.Attitude is null && work.Rating <= habits.DislikeThrough))
            return 0;
        return TimeWeight((now - time).TotalDays);
    }

    internal static double TimeWeight(double ageDays) =>
        ageDays < 0 ? 0 : Math.Pow(2, -ageDays / HalfLifeDays);

    internal static bool IsContent(RecommendationFeature feature) =>
        feature.Kind == RecommendationFeatureKind.Tag && !feature.IsAttribute &&
        ContentKey(feature) is not ("" or "日本" or "中国" or "TV" or "剧场版" or "OVA" or "ONA" or "漫画改" or "漫改" or "小说改" or "原创");

    internal static string ContentKey(RecommendationFeature feature) =>
        feature.DisplayName.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    internal static HashSet<string> Content(IReadOnlyList<RecommendationFeature> features)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var feature in features)
            if (IsContent(feature)) result.Add(ContentKey(feature));
        return result;
    }

    internal TastePrediction Predict(IReadOnlyList<RecommendationFeature> features) => Ranking.Predict(features);

    private enum Source { None, Habit, Score, Explicit }
    private readonly record struct Vote(Source Source, double Value);
    private readonly record struct RatedPoint(HashSet<string> Tags, double Rating, double PublicScore, double Weight,
        int? PremiereYear);
    private sealed record Entry(HashSet<string> Tags, Vote Vote, double Recency);
}
