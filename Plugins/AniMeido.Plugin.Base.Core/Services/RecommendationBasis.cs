using AniMeido.Plugin.Base.Models;
using CandidateRound = AniMeido.Plugin.Base.Services.RecommendationCandidateProvider.CandidateRound;

namespace AniMeido.Plugin.Base.Services;

/// <summary>换批时用同一组推荐依据判断能否沿用旧轮次，并生成与实际候选来源一致的快照。</summary>
internal sealed class RecommendationBasis
{
    internal IReadOnlyList<RecommendationFeatureProfile> Profile { get; }
    internal TasteRanking Ranking { get; }
    private RecommendationOverview Overview { get; }

    internal RecommendationBasis(IReadOnlyList<RecommendationFeatureProfile> profile, PersonalTasteModel taste)
    {
        Profile = profile;
        Ranking = taste.Ranking;
        var completion = taste.Completion;
        Overview = new(completion.Total, completion.Liked,
            completion.Labeled - completion.Liked - completion.Disliked, completion.Disliked,
            taste.Labels, taste.UsableLabels, Ranking.HasCombinations);
    }

    internal bool CanPersonalize => Profile.Any(item => item.IsActiveForRecommendation ||
        (Ranking.HasCombinations && item.HasPositiveExample));

    internal bool Matches(RecommendationSnapshot previous)
        => SameProfile(previous.RoundProfile)
            && previous.Overview == Overview
            && (!previous.IsPersonalized || TasteBasis.SameSignals(previous.RoundTaste, Ranking.SnapshotBasis));

    internal RecommendationSnapshot CreateSnapshot(
        DateTimeOffset generatedAt, IReadOnlyList<RecommendationItem> items, CandidateRound? round)
        => new(RecommendationSnapshot.CurrentSchemaVersion, generatedAt, round is not null, items,
            Profile.Count == 0 ? null : Profile,
            round?.HasMoreAfterConsuming(items.Select(item => item.Anime.ID)) == true)
        {
            // 个性化来源耗尽时仍保留偏好说明，但热门结果不能沿用个性化标记与续页数据。
            Overview = round is null ? Overview with { UsesCombinations = false } : Overview,
            RoundTaste = round?.Taste?.SnapshotBasis,
        };

    private bool SameProfile(IReadOnlyList<RecommendationFeatureProfile>? previous)
    {
        if (previous is null) return Profile.Count == 0;
        if (previous.Count != Profile.Count) return false;
        for (int i = 0; i < previous.Count; i++)
        {
            var a = previous[i];
            var b = Profile[i];
            if (a.Feature != b.Feature || a.InferredScore != b.InferredScore || a.RatingSupport != b.RatingSupport ||
                a.Adjustment != b.Adjustment || a.IsSavedTag != b.IsSavedTag ||
                !a.Evidence.SequenceEqual(b.Evidence))
                return false;
        }
        return true;
    }
}
