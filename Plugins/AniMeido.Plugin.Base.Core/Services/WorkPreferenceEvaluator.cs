using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

/// <summary>整体态度与用于推荐的证据相互独立。没有明确好恶仍可能有兴趣。</summary>
internal readonly record struct WorkEvaluation(WorkAttitude? Attitude, RecommendationSignal? Signal);

internal static class WorkPreferenceEvaluator
{
    internal static double CompletionWeight(IEnumerable<int> completedIds, IReadOnlyDictionary<int, WorkPreference> works)
        => PersonalTasteModel.EstimateCompletion(completedIds.Select(id =>
            new TasteObservation(id, [], works.GetValueOrDefault(id), AnimeTrackingStatus.Completed)),
            CompletionHabit.Reference).ReferenceWeight;

    internal static WorkEvaluation Evaluate(AnimeTrackingStatus status, double? rating,
        PreferenceHabits habits, WorkPreference work, RecommendationSignal? activity = null,
        double completionWeight = 2, IReadOnlyDictionary<double, double>? positions = null)
    {
        var result = Interpret(status, rating, habits, work.Attitude, activity, completionWeight, positions);
        // 排除与推荐意愿限制的是迁移到其他作品的信号，不改写本人的态度。
        return work.ExcludeFromLearning || status is AnimeTrackingStatus.Blocked or AnimeTrackingStatus.NotInterested
            ? result with { Signal = null }
            : result;
    }

    private static WorkEvaluation Interpret(AnimeTrackingStatus status, double? rating,
        PreferenceHabits habits, WorkAttitude? explicitAttitude, RecommendationSignal? activity,
        double completionWeight, IReadOnlyDictionary<double, double>? positions)
    {
        if (explicitAttitude is { } attitude)
            return new(attitude, attitude == WorkAttitude.Neutral ? null
                : new(RecommendationEvidenceSource.ExplicitAttitude, 3 * (int)attitude));

        if (rating is { } score)
        {
            if (habits.LikeFrom is { } like && score >= like)
                return new(WorkAttitude.Like, new(RecommendationEvidenceSource.PersonalRating,
                    Math.Min(4, 2 + score - like)));
            if (habits.DislikeThrough is { } dislike && score <= dislike)
                return new(WorkAttitude.Dislike, new(RecommendationEvidenceSource.PersonalRating,
                    Math.Max(-3, -2 + score - dislike)));

            if (habits.LikeFrom.HasValue || habits.DislikeThrough.HasValue)
                return default;
            // 候选入口优先按本人评分的相对位置取材。还没有不同分数可比较时才沿用原有入口。
            // 两种情况都不生成三态标签；相对位置为零也不回退到看完。
            var weight = positions is { Count: > 1 } && positions.TryGetValue(score, out var position)
                ? 3 * position
                : Math.Clamp(score - 5.5, -3, 4);
            return Math.Abs(weight) <= 1e-12 ? default :
                new(null, new(RecommendationEvidenceSource.PersonalRating, weight));
        }

        if (status == AnimeTrackingStatus.Completed)
            return habits.Completion switch
            {
                CompletionHabit.UsuallyLike => new(WorkAttitude.Like, new(RecommendationEvidenceSource.Completed, 3)),
                CompletionHabit.Ignore => default,
                _ when completionWeight <= 0 => default,
                _ => new(null, new(RecommendationEvidenceSource.Completed, completionWeight)),
            };

        // 弃坑不说明原因。没有明确评价时，也不让此前的浏览和计划继续加分。
        return status switch
        {
            AnimeTrackingStatus.Dropped => default,
            AnimeTrackingStatus.Watching => new(null, new(RecommendationEvidenceSource.Watching, 1.5)),
            AnimeTrackingStatus.Following => new(null, new(RecommendationEvidenceSource.Following, 1)),
            AnimeTrackingStatus.PlanToWatch => new(null, new(RecommendationEvidenceSource.PlanToWatch, 0.5)),
            _ => new(null, activity),
        };
    }
}
