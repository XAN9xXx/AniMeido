using System.Globalization;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Plugin.Base.ViewModels;

/// <summary>“我的番剧”的排序方式。</summary>
public enum MineSortKey
{
    RecentlyMarked,
    Title,
    Score,
}

/// <summary>“我的番剧”列表里的一行：作品、状态、标记时间与自己的评分。</summary>
public sealed record MineEntry(
    Anime Anime,
    AnimeTrackingStatus Status,
    DateTimeOffset? MarkedAt,
    double? MyRating,
    string MarkedText)
{
    public bool IsPending { get; init; }
    public bool CanOpen => !IsPending;
    public Anime? DisplayAnime => IsPending ? null : Anime;

    public string StatusLabel => TrackingStatusSection.LabelFor(Status);

    public string MetaText => IsPending ? "" : Describe(Anime);

    public bool HasMyRating => MyRating is not null;

    public string MyRatingText => MyRating is { } rating
        ? $"我的评分 {rating.ToString("0.#", CultureInfo.InvariantCulture)}"
        : "";

    /// <summary>开播日期、形态与综合评分，缺失的部分省略或写明。</summary>
    private static string Describe(Anime anime)
    {
        if (PersonalAnimeDataSource.IsUnavailable(anime)) return "资料不可用";
        var parts = new List<string>
        {
            anime.AirDate is { } date
                ? date.ToString("yyyy/M/d", CultureInfo.InvariantCulture)
                : "开播日期未定",
        };
        if (anime.MediaFormat != AnimeMediaFormat.Unknown)
            parts.Add(AnimeReleaseClassifier.GetMediaFormatFilterText(anime.MediaFormat));
        parts.Add(anime.Score is double score && score > 0
            ? $"评分 {score.ToString("0.0", CultureInfo.InvariantCulture)}"
            : "暂无评分");
        return string.Join(" · ", parts);
    }
}

/// <summary>根据本地标记、评分和作品资料组装并排列列表行。</summary>
public static class MineBrowse
{
    /// <summary>tracking 表的时间来自写入或导入，格式不一；解析不了时返回 null。</summary>
    public static DateTimeOffset? ParseMarkedAt(string? raw)
        => DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var value)
            ? value
            : null;

    /// <summary>“标记于今天／昨天／3 天前／2 周前／5 个月前／1 年前”。</summary>
    public static string MarkedText(DateOnly? markedDay, DateOnly today)
    {
        if (markedDay is not { } day)
            return "";

        var days = today.DayNumber - day.DayNumber;
        return days switch
        {
            <= 0 => "标记于今天",
            1 => "标记于昨天",
            < 7 => $"标记于 {days} 天前",
            < 30 => $"标记于 {days / 7} 周前",
            < 365 => $"标记于 {days / 30} 个月前",
            _ => $"标记于 {days / 365} 年前",
        };
    }

    /// <summary>
    /// 组装列表行。仅在按标记时间分批展示时保留未就绪的位置，完成后不保留空行。
    /// </summary>
    public static IReadOnlyList<MineEntry> BuildEntries(
        IEnumerable<(int AnimeId, AnimeTrackingStatus Status, DateTimeOffset? MarkedAt)> rows,
        IReadOnlyDictionary<int, Anime> animeById,
        IReadOnlyDictionary<int, double> myRatings,
        DateOnly today,
        bool keepSlots = false)
        => rows
            .Where(row => keepSlots || animeById.ContainsKey(row.AnimeId))
            .Select(row => !animeById.TryGetValue(row.AnimeId, out var anime)
                ? new MineEntry(new Anime(row.AnimeId, "", null, [], null, null, "", 0, 0),
                    row.Status, row.MarkedAt, null, "") { IsPending = true }
                : new MineEntry(
                    anime,
                    row.Status,
                    row.MarkedAt,
                    myRatings.TryGetValue(row.AnimeId, out var rating) ? rating : null,
                    MarkedText(
                        row.MarkedAt is { } at ? DateOnly.FromDateTime(at.LocalDateTime) : null,
                        today)))
            .ToList();

    /// <summary>最近标记在前；标题按中英拼音混排，同标题按 ID 升序；评分从高到低。缺时间或评分的排在最后，同值保持原顺序。</summary>
    public static IReadOnlyList<MineEntry> Sort(IEnumerable<MineEntry> entries, MineSortKey key)
        => (key switch
        {
            MineSortKey.Title => entries
                .OrderBy(entry => entry.Anime.Title, TitleSortComparer.Instance)
                .ThenBy(entry => entry.Anime.ID),
            MineSortKey.Score => entries.OrderByDescending(entry => entry.Anime.Score is > 0 ? entry.Anime.Score : null),
            _ => entries.OrderByDescending(entry => entry.MarkedAt),
        }).ToList();
}
