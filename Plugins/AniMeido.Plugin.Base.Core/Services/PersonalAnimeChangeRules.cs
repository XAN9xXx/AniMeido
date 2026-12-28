using AniMeido.Contracts.Models;
using AniMeido.Contracts.PersonalAnime;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

internal static class PersonalAnimeChangeRules
{
    // 来源权限和批量上限对整次确认生效。单项载荷必须留到逐项执行时校验，避免一项失败阻断其余写入。
    public static void ValidateBatch(PersonalAnimeChangeSet changeSet)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        ArgumentException.ThrowIfNullOrWhiteSpace(changeSet.SourceId);
        if (changeSet.Changes.Count is 0 or > 50)
            throw new ArgumentException("一次确认必须包含 1–50 项变更。", nameof(changeSet));

        if (string.Equals(changeSet.SourceId, "AniMeido.Plugin.AI", StringComparison.Ordinal)
            && changeSet.Changes.Any(change => change.TrackingStatus == AnimeTrackingStatus.Completed))
        {
            throw new ArgumentException("AI 插件不得把整部动画标记为已完成。", nameof(changeSet));
        }
    }

    public static void ValidateItem(PersonalAnimeChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentException.ThrowIfNullOrWhiteSpace(change.ChangeId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(change.AnimeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(change.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(change.Reason);
        if (!Enum.IsDefined(change.Kind))
        {
            throw new ArgumentException("变更类型无效。", nameof(change));
        }

        if (change.ChangeId.Length > 100
            || change.Title.Length > 500
            || change.Reason.Length > 2_000)
        {
            throw new ArgumentException("变更标识、标题或理由过长。");
        }

        switch (change.Kind)
        {
            case PersonalAnimeChangeKind.SetTrackingStatus
                when change.TrackingStatus is null
                    || !Enum.IsDefined(change.TrackingStatus.Value):
                throw new ArgumentException("追番状态变更缺少目标状态。");
            case PersonalAnimeChangeKind.UpsertPlan
                when change.PlanPriority is null or < 0 or > 3:
                throw new ArgumentException("计划优先级必须位于 0–3。",
                    nameof(change));
            case PersonalAnimeChangeKind.ReplaceArchiveSummary
                or PersonalAnimeChangeKind.AppendArchiveEntry
                when string.IsNullOrWhiteSpace(change.Text)
                    || change.Text.Length > 20_000:
                throw new ArgumentException("档案文本为空或超过 20000 字符。");
            case PersonalAnimeChangeKind.SetPersonalRating
                when change.Rating is double rating && !PersonalRatingScale.IsHalfPoint(rating):
                throw new ArgumentException("个人评分只能是 0.5–10 的半分。");
        }

        if (change.EpisodeNumber is <= 0)
        {
            throw new ArgumentException("集数必须大于零。");
        }
    }
}
