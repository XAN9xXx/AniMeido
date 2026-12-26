using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

public sealed partial class RecommendationService
{
    private async Task<(IReadOnlyList<RecommendationFeatureProfile> Profile, PersonalTasteModel Taste)> BuildProfileAsync(
        IReadOnlyList<(int AnimeId, AnimeTrackingStatus Status, string UpdatedAt)> tracking,
        IReadOnlyList<(int AnimeId, string TitleSnapshot, double PersonalRating)> rated,
        PreferenceSnapshot choices, IReadOnlyList<RecommendationFeaturePreference> preferences,
        IReadOnlyList<string> savedTags, DateTimeOffset now, CancellationToken ct)
    {
        var facts = new Dictionary<int, WorkFacts>();
        WorkFacts Get(int id)
        {
            if (!facts.TryGetValue(id, out var row))
                facts.Add(id, row = new(id, choices.Works.GetValueOrDefault(id)));
            return row;
        }

        foreach (var item in tracking)
            Get(item.AnimeId).Status = item.Status;
        foreach (var item in rated)
        {
            var row = Get(item.AnimeId);
            row.Rating = item.PersonalRating;
            row.Title = item.TitleSnapshot;
        }
        foreach (var id in choices.Works.Keys) Get(id);
        foreach (var item in await _history.GetHistoryAsync(100, ct))
        {
            var time = new DateTimeOffset(item.LastViewed);
            // 候选来源按整天换权重，避免每秒都被当作用户改了偏好。排序仍使用实际间隔。
            var weight = PersonalTasteModel.TimeWeight(Math.Floor((now - time).TotalDays));
            if (weight <= 0) continue;
            var row = Get(item.AnimeId);
            row.LastViewed = time;
            // 浏览次数不是多部独立作品。旧浏览仍可参与近期量计算，但不占远端查询名额。
            if (weight >= 0.1)
                row.Observe(item.Title, RecommendationEvidenceSource.Browsing, 0.5 * weight);
        }
        foreach (var plan in await _actionCenter.GetPlansAsync(includeArchived: false, ct))
            Get(plan.AnimeId).Observe(plan.TitleSnapshot, RecommendationEvidenceSource.CatchUpPlan,
                ((int)plan.Priority + 1) * 0.125);
        foreach (var id in await GetCompletedAnimeIdsAsync(ct))
            Get(id).Observe(null, RecommendationEvidenceSource.EpisodeProgress, 0.5);

        var works = MergeIdentities(facts.Values);
        var inputs = works.Select(w => w.Observation()).ToArray();
        var completion = PersonalTasteModel.EstimateCompletion(inputs, choices.Habits.Completion);
        var ordered = SelectReferences(works, choices.Habits, completion.ReferenceWeight,
            PersonalTasteModel.RatingPositions(inputs));
        // 明确无感、未过查询门槛的浏览等仍可能在本机有资料，不另占联网名额。
        var localIds = inputs.Where(r => r.AnimeId > 0 && PersonalTasteModel.CanLearn(r)
            && (r.Preference.Attitude.HasValue || r.Rating.HasValue || r.LastViewed.HasValue
                || r.Status == AnimeTrackingStatus.Completed)).Select(r => r.AnimeId);
        var references = await _candidates.ReadReferencesAsync(ordered, localIds, ct);
        // 详情可能刚刚确认旧 ID 的去向。要先合并事实，再计票、分组和挑选推荐依据。
        works = MergeIdentities(works);
        var byId = references.OrderByDescending(x => x.Key == x.Value.AnimeId)
            .Select(x => (Id: _candidates.KnownId(x.Value.AnimeId), x.Value))
            .DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.Value);
        var series = RecommendationSeries.GroupIds(byId.Values.SelectMany(work => work.RelatedIds.Select(
            id => (_candidates.KnownId(work.AnimeId), _candidates.KnownId(id)))));
        foreach (var work in works)
        {
            if (series.TryGetValue(work.Id, out var group)) work.SeriesId = group;
            if (!byId.TryGetValue(work.Id, out var reference)) continue;
            if (string.IsNullOrWhiteSpace(work.Title)) work.Title = reference.Title;
            work.PublicScore = reference.PublicScore;
            work.PremiereYear = reference.PremiereYear;
            work.Features = reference.Features.Where(f => f.Kind != RecommendationFeatureKind.Tag
                || PersonalTasteModel.IsContent(f)).ToArray();
        }
        ct.ThrowIfCancellationRequested();
        var taste = new PersonalTasteModel(works.Select(w => w.Observation()), now, choices.Habits);
        var seeds = new List<RecommendationSeed>();
        var features = new Dictionary<int, IReadOnlyList<RecommendationFeature>>();
        foreach (var group in works.Where(w => w.Features.Count != 0).GroupBy(w => w.Observation().Group))
        {
            // 明确态度优先于同系列的未评价续季。无感占一份分母，但不贡献正负分。
            var eligible = group.Where(w => PersonalTasteModel.CanLearn(w.Observation())).ToArray();
            var direct = eligible.Where(w => w.Preference.Attitude.HasValue).ToArray();
            var selected = (direct.Length == 0 ? eligible : direct)
                .Select(w => (Work: w, Seed: w.Seed(choices.Habits, taste.Completion.ReferenceWeight, taste.Positions)))
                .Where(x => x.Seed is not null).ToArray();
            foreach (var (work, item) in selected)
            {
                var seed = item!;
                var weight = seed.Weight / Math.Max(direct.Length, selected.Length);
                var signal = seed.Signals![0] with { Weight = weight };
                seeds.Add(seed with { Weight = weight, Signals = [signal] });
                features[seed.AnimeId] = work.Features;
            }
        }
        return (RecommendationScorer.BuildProfile(seeds, features, preferences, savedTags), taste);
    }

    private static RecommendationSeed[] SelectReferences(WorkFacts[] works, PreferenceHabits habits,
        double completionWeight, IReadOnlyDictionary<double, double> positions)
    {
        var signals = works.Where(w => w.Id > 0).Select(w => w.Seed(habits, completionWeight, positions))
            .OfType<RecommendationSeed>()
            .OrderByDescending(s => s.Signals![0].Source == RecommendationEvidenceSource.ExplicitAttitude)
            .ThenByDescending(s => Math.Abs(s.Weight)).ToArray();
        // 先给正反例、当前兴趣各留少量位置，再按原有优先级填满。同分保留原始读取顺序。
        var direct = signals.Where(s => s.Signals![0].Source == RecommendationEvidenceSource.ExplicitAttitude).ToArray();
        var neutral = direct.Length < 2 ? [] : works.Where(w => w.Id > 0 &&
                w.Preference.Attitude == WorkAttitude.Neutral && PersonalTasteModel.CanLearn(w.Observation()))
            .Select(w => new RecommendationSeed(w.Id, w.Title ?? "", 0)).ToArray();
        return direct.Where(s => s.Weight > 0).Take(4)
            .Concat(direct.Where(s => s.Weight < 0).Take(4))
            .Concat(neutral.Take(3))
            .Concat(signals.Where(s => s.Weight > 0).Take(3))
            .Concat(signals.Where(s => s.Weight < 0).Take(3))
            .Concat(signals.Where(s => s.Signals![0].Source is RecommendationEvidenceSource.Browsing
                or RecommendationEvidenceSource.CatchUpPlan or RecommendationEvidenceSource.Watching
                or RecommendationEvidenceSource.Following or RecommendationEvidenceSource.PlanToWatch).Take(3))
            .Concat(signals).Concat(neutral).DistinctBy(s => s.AnimeId).ToArray();
    }

    private WorkFacts[] MergeIdentities(IEnumerable<WorkFacts> rows)
    {
        var result = new List<WorkFacts>();
        foreach (var group in rows.GroupBy(w => _candidates.KnownId(w.Id)))
        {
            var row = group.FirstOrDefault(w => w.Id == group.Key) ?? group.First();
            row.Id = group.Key;
            foreach (var other in group)
            {
                if (row == other) continue;
                row.Preference = new(row.Preference.Attitude ?? other.Preference.Attitude,
                    row.Preference.ExcludeFromLearning || other.Preference.ExcludeFromLearning);
                if (row.Status == AnimeTrackingStatus.None || other.Status == AnimeTrackingStatus.Blocked
                    || (other.Status == AnimeTrackingStatus.NotInterested && row.Status != AnimeTrackingStatus.Blocked))
                    row.Status = other.Status;
                row.Rating ??= other.Rating;
                row.Title ??= other.Title;
                if (row.LastViewed is null || other.LastViewed > row.LastViewed) row.LastViewed = other.LastViewed;
                if (other.Activity is { } a) row.Observe(null, a.Source, a.Weight);
            }
            result.Add(row);
        }
        return result.ToArray();
    }

    private sealed class WorkFacts(int id, WorkPreference preference)
    {
        internal int Id { get; set; } = id;
        internal string? Title { get; set; }
        internal AnimeTrackingStatus Status { get; set; }
        internal WorkPreference Preference { get; set; } = preference;
        internal double? Rating { get; set; }
        internal double? PublicScore { get; set; }
        internal int? PremiereYear { get; set; }
        internal DateTimeOffset? LastViewed { get; set; }
        internal int? SeriesId { get; set; }
        internal IReadOnlyList<RecommendationFeature> Features { get; set; } = [];
        internal RecommendationSignal? Activity { get; private set; }

        internal void Observe(string? title, RecommendationEvidenceSource source, double weight)
        {
            if (!string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(Title)) Title = title;
            if (Activity is null || weight > Activity.Weight) Activity = new(source, weight);
        }

        internal TasteObservation Observation() => new(Id, Features, Preference, Status, Rating, SeriesId, LastViewed,
            PublicScore, PremiereYear);

        internal RecommendationSeed? Seed(PreferenceHabits habits, double completionWeight,
            IReadOnlyDictionary<double, double> positions)
        {
            var evaluation = WorkPreferenceEvaluator.Evaluate(Status, Rating, habits, Preference, Activity, completionWeight, positions);
            return evaluation.Signal is { } signal ? new(Id, Title ?? "", signal.Weight, [signal]) : null;
        }
    }
}
