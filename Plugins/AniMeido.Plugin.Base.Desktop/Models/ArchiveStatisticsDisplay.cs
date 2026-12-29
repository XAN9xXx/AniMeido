namespace AniMeido.Plugin.Base.Models;

internal sealed class ArchiveStatisticsDisplay(ArchiveStatistics statistics)
{
    internal string ArchiveCount => $"{statistics.ArchiveCount} 部";
    internal string RatedCount => $"{statistics.RatedCount} 部";
    internal string EntryCount => $"{statistics.EntryCount} 条";
    internal string ScreenshotCount => $"{statistics.ScreenshotCount} 张";
    internal string CompletedCount => $"{statistics.CompletedEpisodeCount} 集";
    internal string StatusChanges => $"{statistics.TrackingChangeCount} 次";
    internal string WatchDuration => FormatDuration(Math.Max(0, statistics.EstimatedWatchMinutes));

    internal string StatisticsStart => statistics.RecordingStartedAt is { } start
        ? $"统计起点 {start.ToLocalTime():yyyy/MM/dd}" : "尚无记录";
    internal string ReviewStart => statistics.RecordingStartedAt is { } start
        ? $"记录起点：{start.ToLocalTime():yyyy/MM/dd}" : "记录起点：暂无";

    // 年度内的评分和建档日期可不同；进度条不能超出范围，也不截断原始计数。
    internal double Coverage => statistics.ArchiveCount > 0
        ? Math.Clamp(statistics.RatedCount * 100d / statistics.ArchiveCount, 0, 100)
        : 0;
    internal string CoverageCounts => $"{statistics.RatedCount} / {statistics.ArchiveCount} 部";
    internal string UnratedCount => $"{Math.Max(0, statistics.ArchiveCount - statistics.RatedCount)} 部未评分";

    internal static string FormatDuration(int minutes) => $"{minutes / 60} 小时 {minutes % 60} 分钟";

    internal static string YearState(int year, DateTime localNow) => year.CompareTo(localNow.Year) switch
    {
        < 0 => "这一年已结束",
        > 0 => "这一年尚未开始",
        _ => $"截至 {localNow:M月d日} · 本年度尚未结束",
    };
}
