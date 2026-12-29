using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.Models;

public enum AnimePlanPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Critical = 3,
}

public enum PlanReminderKind
{
    RelativeToTargetDate = 0,
    Absolute = 1,
}

public enum PlanReminderState
{
    Pending = 0,
    Handled = 1,
    Cancelled = 2,
}

public sealed record AnimePlan(
    int AnimeId,
    string TitleSnapshot,
    AnimePlanPriority Priority,
    DateOnly? TargetStartDate,
    int SortOrder,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? ArchivedAt);

public sealed record PlanReminder(
    string ReminderId,
    int AnimeId,
    PlanReminderKind Kind,
    int? RelativeDays,
    TimeOnly? TimeOfDay,
    DateTimeOffset? AbsoluteAt,
    DateTimeOffset ScheduledFor,
    PlanReminderState State,
    DateTimeOffset? CatchUpSentAt,
    DateTimeOffset? HandledAt)
{
    internal static int GetRelativeDayOffset(double daysBefore)
    {
        if (!double.IsFinite(daysBefore)
            || daysBefore < 0
            || daysBefore > 365
            || daysBefore != Math.Truncate(daysBefore))
        {
            throw new InvalidOperationException(
                "提前天数必须是 0 到 365 之间的整数。");
        }

        return -(int)daysBefore;
    }

    internal static PlanReminder Absolute(int animeId, DateTimeOffset delivery)
        => new(Guid.NewGuid().ToString("N"), animeId, PlanReminderKind.Absolute,
            null, null, delivery, delivery, PlanReminderState.Pending, null, null);

    internal static PlanReminder Relative(AnimePlan plan, int relativeDays, TimeOnly timeOfDay)
    {
        if (plan.TargetStartDate is not { } target)
            throw new InvalidOperationException("相对提醒需要先设置目标日期。");

        return new(Guid.NewGuid().ToString("N"), plan.AnimeId, PlanReminderKind.RelativeToTargetDate,
            relativeDays, timeOfDay, null, DeliveryTime(target, relativeDays, timeOfDay),
            PlanReminderState.Pending, null, null);
    }

    // 目标日期被清空或原相对时间不完整时，不能继续沿用旧通知。
    internal PlanReminder? ForTargetDate(DateOnly? target)
    {
        if (Kind != PlanReminderKind.RelativeToTargetDate) return this;
        if (target is null || RelativeDays is null || TimeOfDay is null) return null;

        var delivery = DeliveryTime(target.Value, RelativeDays.Value, TimeOfDay.Value);
        // 相对提醒按整秒保存。只改优先级或排序时保留已补发记录。
        return delivery.ToUnixTimeSeconds() == ScheduledFor.ToUnixTimeSeconds()
            ? this
            : this with { ScheduledFor = delivery, CatchUpSentAt = null };
    }

    private static DateTimeOffset DeliveryTime(DateOnly target, int relativeDays, TimeOnly time)
    {
        var local = target.AddDays(relativeDays).ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }
}

public sealed record AnimeProgressSnapshot(
    int AnimeId,
    int CurrentEpisode,
    double PositionSeconds,
    double DurationSeconds,
    DateTimeOffset LastWatchedAt);

public sealed record EpisodeProgress(
    int AnimeId,
    int EpisodeNumber,
    double PositionSeconds,
    double DurationSeconds,
    bool IsCompleted,
    DateTimeOffset LastWatchedAt);

public sealed record WatchSession(
    string EventId,
    int AnimeId,
    int EpisodeNumber,
    double PositionSeconds,
    double DurationSeconds,
    bool IsCompleted,
    DateTimeOffset ObservedAt);

public sealed record ActionCenterItem(
    Anime Anime,
    AnimeTrackingStatus? TrackingStatus,
    AnimePlan? Plan,
    AnimeProgressSnapshot? Progress,
    bool IsOverdue);
