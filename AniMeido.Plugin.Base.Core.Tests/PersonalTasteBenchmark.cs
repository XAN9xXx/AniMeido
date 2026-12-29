using System.Text.Json;
using System.Text.Json.Serialization;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

/// <summary>
/// 固定候选池的离线评测入口。调用者先按系列抽取一部，分离答案并随机重编号。
/// 只返回排序和模型估计，不接触用户库、资料源或文件系统。
/// </summary>
public static class PersonalTasteBenchmark
{
    private static readonly DateOnly Today = new(2026, 1, 1);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    private sealed record History(int Id, string[] Tags, double? Rating = null,
        WorkAttitude? Attitude = null, bool Completed = true, bool Exclude = false, double? Quality = null);
    private sealed record Candidate(int Id, string[] Tags, double? Quality = null);
    private sealed record Trial(History[] History, Candidate[] Pool, CompletionHabit Habit = CompletionHabit.Reference,
        double? LikeFrom = null, double? DislikeThrough = null);

    /// <summary>每次运行独立拟合。候选只接收编号、题材和外部先验，不能携带该人的评价。</summary>
    public static string Evaluate(string json)
    {
        var trial = JsonSerializer.Deserialize<Trial>(json, Options) ?? throw new JsonException();
        var habits = new PreferenceHabits(trial.Habit, trial.LikeFrom, trial.DislikeThrough);
        var ids = new HashSet<int>();

        RecommendationFeature[] Tags(int id, string[] tags)
        {
            if (id <= 0 || !ids.Add(id))
                throw new ArgumentException("每个系列在历史与候选中合计只能出现一次。");
            var features = tags.Select(tag => new RecommendationFeature(RecommendationFeatureKind.Tag, tag, tag));
            return TasteTags.FirstByKey(features).Values.ToArray();
        }

        var rows = trial.History.Select(item =>
        {
            var preference = new WorkPreference(item.Attitude, item.Exclude);
            preference.Validate();
            ArchiveService.ValidateRating(item.Rating);
            return new TasteObservation(item.Id, Tags(item.Id, item.Tags), preference,
                item.Completed ? AnimeTrackingStatus.Completed : AnimeTrackingStatus.None, item.Rating,
                PublicScore: item.Quality);
        }).ToArray();
        var pool = trial.Pool.Select(c => new RecommendationCandidate(
            new Anime(c.Id, "", null, [], Today, null, "", Today.Year, Today.Month, Score: c.Quality),
            Tags(c.Id, c.Tags))).ToArray();
        var features = rows.ToDictionary(row => row.AnimeId, row => row.Features);
        var model = new PersonalTasteModel(rows, DateTimeOffset.UnixEpoch, habits);
        var seeds = new List<RecommendationSeed>();
        var previous = new List<RecommendationSeed>();
        foreach (var row in rows)
        {
            var signal = WorkPreferenceEvaluator.Evaluate(row.Status, row.Rating, habits, row.Preference,
                completionWeight: model.Completion.ReferenceWeight, positions: model.Positions).Signal;
            if (signal is not null) seeds.Add(new(row.AnimeId, "", signal.Weight, [signal]));

            // v13 的评分 / 已看完入口。在这组实验中没有其他状态、手动特征或浏览。
            double weight = row.Rating is { } score ? Math.Clamp(score - 5.5, -3, 4)
                : row.Status == AnimeTrackingStatus.Completed ? 2 : 0;
            if (weight != 0) previous.Add(new(row.AnimeId, "", weight));
        }

        var legacy = RecommendationScorer.BuildProfile(
            previous.OrderByDescending(s => Math.Abs(s.Weight)).Take(30).ToArray(), features, []);
        var single = RecommendationScorer.BuildProfile(seeds, features, []);
        var baseline = RecommendationScorer.FeatureBaseline;
        var personalized = RecommendationScorer.Personalized(model.Ranking);
        var coldStart = RecommendationScorer.Personalized(TasteRanking.WithoutHistory());
        static int[] Ids(IReadOnlyList<RecommendationItem> items) => items.Select(item => item.Anime.ID).ToArray();

        // v15 只在基准的纯评分场景复算：没有表态、分界、浏览或手动控制时，
        // 旧顺序等价于先比长期相似度，再比较单项分。分块取分避免 20 部的展示上限。
        int[]? PreviousRatingOrder()
        {
            if (habits != default || rows.Any(r => r.Preference != default || r.Rating is null ||
                r.Status != AnimeTrackingStatus.Completed)) return null;
            var old = new PersonalTasteModel(rows.Select(r => r with { PublicScore = null }), DateTimeOffset.UnixEpoch);
            var matches = old.Ranking.PredictPool(pool).ToDictionary(p => p.Candidate.Anime.ID,
                p => Math.Round(p.Prediction.Familiarity, 12));
            return pool.Chunk(20).SelectMany(chunk => baseline.TopByScore(single, chunk, Today))
                .OrderByDescending(item => matches[item.Anime.ID]).ThenByDescending(item => item.Score)
                .ThenBy(item => item.Anime.ID).Select(item => item.Anime.ID).Take(20).ToArray();
        }

        static double[]? Vector(TasteVector? v) => v is { } p ? [p.Like, p.Neutral, p.Dislike] : null;
        var predictions = model.Ranking.PredictPool(pool).Select(item => item.Prediction).ToArray();
        bool enabled = model.Ranking.HasCombinations;
        return JsonSerializer.Serialize(new
        {
            enabled,
            prior = Vector(model.Baseline),
            completion = Vector(model.Completion.Distribution),
            raw = predictions.Select(p => Vector(p.Raw)),
            direction = predictions.Select(p => enabled ? p.Direction : 0),
            legacy = Ids(baseline.TopByScore(legacy, pool, Today)),
            single = Ids(baseline.TopByScore(single, pool, Today)),
            previous = PreviousRatingOrder(),
            current = Ids(personalized.TopByScore(single, pool, Today)),
            legacyPage = Ids(baseline.RankPage(legacy, pool, Today)),
            singlePage = Ids(baseline.RankPage(single, pool, Today)),
            qualityPage = Ids(coldStart.RankPage(single, pool, Today)),
            currentPage = Ids(personalized.RankPage(single, pool, Today)),
        }, Options);
    }
}
