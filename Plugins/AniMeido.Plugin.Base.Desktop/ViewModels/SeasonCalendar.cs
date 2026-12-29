using AniMeido.Contracts.Models;

namespace AniMeido.Plugin.Base.ViewModels;

internal interface ISeasonEntry
{
    Anime Anime { get; }
    AnimeTrackingStatus Status { get; set; }
    bool IsSavingStatus { get; set; }
    long StatusWriteStamp { get; set; }
}

/// <summary>读取开始前后还在保存的标记都可能比读到的值新。日历和时光机共用同一写入序号。</summary>
internal sealed record SeasonStatusRead(long WriteStamp, IReadOnlySet<int> SavingIds)
{
    /// <returns>仅当这次回读有效且作品已被屏蔽时，才从列表移除。</returns>
    internal bool ApplyAndKeep(ISeasonEntry entry, AnimeTrackingStatus status)
    {
        if (entry.IsSavingStatus || SavingIds.Contains(entry.Anime.ID) || entry.StatusWriteStamp > WriteStamp)
            return true;

        if (status == AnimeTrackingStatus.Blocked)
            return false;

        entry.Status = status;
        return true;
    }
}

/// <summary>保留完整排期和补充目录。屏蔽只影响可见条目，这样解除屏蔽时不必再请求目录。</summary>
internal sealed class SeasonCalendar(TimeProvider timeProvider)
{
    private IReadOnlyList<Anime> _schedule = [];
    private IReadOnlyList<Anime>? _others;

    internal IReadOnlyList<CalendarEntry> Entries { get; private set; } = [];
    internal bool HasSchedule => _schedule.Count != 0;
    internal bool HasUnknownFormats => _schedule.Any(anime => anime.MediaFormat == AnimeMediaFormat.Unknown);

    internal bool HasSupplement => _others is not null;

    internal void ClearSupplement() => _others = null;

    internal void SetSchedule(IEnumerable<Anime> schedule)
    {
        _schedule = schedule.DistinctBy(anime => anime.ID).ToArray();
        ClearSupplement();
    }

    internal void Supplement(IEnumerable<Anime> season)
    {
        // 目录只补形态，不用它覆盖放送表的日期、星期和评分。仅出现在目录的 TV 仍归“其他”。
        var catalog = season.DistinctBy(anime => anime.ID).ToArray();
        var formats = catalog.ToDictionary(anime => anime.ID, anime => anime.MediaFormat);
        _schedule = _schedule.Select(anime => formats.TryGetValue(anime.ID, out var format)
                && format != AnimeMediaFormat.Unknown && format != anime.MediaFormat
                    ? anime with { MediaFormat = format }
                    : anime)
            .ToArray();
        var scheduled = _schedule.Select(anime => anime.ID).ToHashSet();
        _others = catalog.Where(anime => !scheduled.Contains(anime.ID)).ToArray();
    }

    private IEnumerable<(Anime Anime, bool IsOther)> Candidates()
    {
        foreach (var anime in _schedule)
            yield return (anime, anime.MediaFormat != AnimeMediaFormat.Television || anime.Weekday is not (>= 1 and <= 7));
        foreach (var anime in _others ?? [])
            yield return (anime, true);
    }

    // 新的放送表从头建卡片；异步补录和标记回读则保留原对象、保存进度与写入顺序。
    internal bool ApplyStatuses(IReadOnlyDictionary<int, AnimeTrackingStatus> statuses, SeasonStatusRead? read = null)
    {
        var previous = read is null ? null : Entries.ToDictionary(entry => entry.Anime.ID);
        var merged = new List<CalendarEntry>(_schedule.Count + (_others?.Count ?? 0));
        var presentationChanged = false;
        foreach (var (anime, isOther) in Candidates())
        {
            var status = statuses.GetValueOrDefault(anime.ID);
            if (read is not null && previous?.TryGetValue(anime.ID, out var entry) == true)
            {
                if (!read.ApplyAndKeep(entry, status))
                    continue;

                presentationChanged |= entry.UpdateAnime(anime, isOther);
                merged.Add(entry);
            }
            else if (status != AnimeTrackingStatus.Blocked)
            {
                merged.Add(new CalendarEntry(anime, isOther, timeProvider) { Status = status });
            }
        }

        var changed = presentationChanged || !Entries.SequenceEqual(merged);
        Entries = merged;
        return changed;
    }
}
