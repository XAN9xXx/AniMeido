namespace AniMeido.Plugin.Base.Models;

/// <param name="RecordCounts">按表名统计的记录数，只含非零项。</param>
public sealed record PendingReviewItem(int AnimeId, int? LegacyBangumiId, string Title, string Reason,
    int? MergedInto, string? MergedIntoTitle, string? KeptAt, IReadOnlyDictionary<string, int> RecordCounts)
{
    internal PendingReviewRecords Records => new(RecordCounts);

    /// <summary>番剧资料已经指明要合并到哪部作品，可以跳过选择直接确认。</summary>
    public bool HasKnownTarget => Reason == "merged_conflict" && MergedInto is not null;

    /// <summary>迁移时撞上的那部作品没有登记，只能从用户自己记录过的作品里选。</summary>
    public bool PicksFromOwnRecords => Reason == "conflict";

    public Uri? BangumiUri => LegacyBangumiId is { } id ? new Uri($"https://bgm.tv/subject/{id}") : null;
    public bool HasBangumiUri => LegacyBangumiId is not null;
}

// 浏览与隐藏推荐不属于用户主动留下的作品记录。
internal readonly struct PendingReviewRecords(IReadOnlyDictionary<string, int> counts)
{
    internal bool HasTracking => Count("tracking", "tracking_events") > 0;
    internal bool HasProgress => Count("anime_progress", "episode_progress", "watch_sessions", "manual_watch_events") > 0;
    internal bool HasPlan => Count("anime_plans", "plan_reminders") > 0;
    internal bool HasArchive => Count("anime_archives") > 0;
    internal int Entries => Count("archive_entries");
    internal int Screenshots => Count("screenshots");
    internal bool HasTags => Count("anime_personal_tags") > 0;
    internal bool HasWorkPreferences => Count("work_preferences") > 0;

    private int Count(params ReadOnlySpan<string> tables)
    {
        var total = 0;
        foreach (var table in tables)
            total = checked(total + counts.GetValueOrDefault(table));
        return total;
    }
}

public sealed record LocalAnimeTarget(int AnimeId, string Title)
{
    public override string ToString() => Title;
}

internal sealed record IdRemapEntry(long Seq, int From, int To, string At);
internal sealed record RemapTableChange(string Table, int Moved, int Discarded);
internal sealed record PersonalIdRemapResult(int From, int To, IReadOnlyList<RemapTableChange> Changes);
