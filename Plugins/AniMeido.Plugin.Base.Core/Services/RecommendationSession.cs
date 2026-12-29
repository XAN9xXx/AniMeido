using AniMeido.Plugin.Base.Models;
using CandidateRound = AniMeido.Plugin.Base.Services.RecommendationCandidateProvider.CandidateRound;

namespace AniMeido.Plugin.Base.Services;

/// <summary>
/// 推荐服务在刷新锁内使用。远端游标可以提前推进，但只有正式提交的结果能取代页面传回的旧快照。
/// </summary>
internal sealed class RecommendationSession
{
    private RecommendationSnapshot? _committed;
    private (DateTimeOffset GeneratedAt, CandidateRound Round)? _active;

    internal RecommendationSnapshot Restore(RecommendationSnapshot supplied)
        => _committed is { } committed && SameGeneration(committed, supplied) ? committed : supplied;

    internal void RememberFiltered(RecommendationSnapshot filtered)
    {
        if (_committed is null || SameGeneration(_committed, filtered))
            _committed = filtered;
    }

    internal CandidateRound? FindRound(RecommendationSnapshot snapshot)
        => _active is { } active && active.GeneratedAt == snapshot.GeneratedAt ? active.Round : null;

    internal CandidateRound StartBatch(
        RecommendationSnapshot? previous, RecommendationBasis basis,
        RecommendationCandidateProvider candidates, HashSet<int> excluded, DateOnly today)
    {
        // 同一天、同一口味下，换一批和下拉共用游标。只排除上一屏会让第三批又回到第一批。
        if (previous is { IsPersonalized: true, HasMore: true }
            && FindRound(previous) is { HasMore: true } active && active.Today == today)
        {
            active.Exclude(excluded);
            return active;
        }
        return candidates.CreateRound(basis.Profile, excluded, today, basis.Ranking);
    }

    internal CandidateRound Resume(
        RecommendationSnapshot snapshot,
        RecommendationCandidateProvider candidates,
        HashSet<int> excluded,
        TimeZoneInfo localTimeZone)
    {
        var round = FindRound(snapshot);
        if (round is null)
        {
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(snapshot.GeneratedAt, localTimeZone).DateTime);
            round = candidates.CreateRound(snapshot.RoundProfile ?? [], excluded, date,
                new TasteRanking(snapshot.RoundTaste ?? new([], 0)));
            _active = (snapshot.GeneratedAt, round);
        }
        round.Exclude(excluded);
        return round;
    }

    internal void Commit(RecommendationSnapshot snapshot, CandidateRound? round)
    {
        // 缓存提交后同步消费候选；离页只影响是否展示，不应导致下一次重复消费。
        round?.Consume(snapshot.Items.Select(item => item.Anime.ID));
        _active = round is null ? null : (snapshot.GeneratedAt, round);
        _committed = snapshot;
    }

    private static bool SameGeneration(RecommendationSnapshot left, RecommendationSnapshot right)
        => left.GeneratedAt == right.GeneratedAt && left.SchemaVersion == right.SchemaVersion;
}
