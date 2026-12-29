using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Plugin.Base.ViewModels;

internal enum CalendarCatalogState { Pending, Loaded, Failed, NoSchedule }

/// <summary>一次筛选同时产生八格的统计和列表。筛选时跨天匹配，不再突出某一天或显示个人标记点阵。</summary>
internal sealed class CalendarProjection
{
    private struct DaySummary
    {
        public int Total;
        public int Matches;
        public List<CalendarDot>? Dots;
    }

    private readonly DaySummary[] _days = new DaySummary[CalendarDay.OtherKey + 1];
    private readonly List<CalendarEntry> _visible = [];
    private readonly CalendarCatalogState _catalog;
    private readonly bool _filtering;
    private readonly bool _showingOthers;

    internal int MineCount { get; }
    internal string Title { get; }
    internal string Caption { get; }
    internal string EmptyText { get; }

    internal CalendarProjection(SeasonCalendar calendar, CalendarCatalogState catalog,
        int selectedWeekday, string searchText, bool mineOnly)
    {
        _catalog = catalog;
        var query = searchText.Trim();
        _filtering = mineOnly || query.Length > 0;
        _showingOthers = !_filtering && selectedWeekday == CalendarDay.OtherKey;
        var dayMine = 0;
        foreach (var entry in calendar.Entries)
        {
            var day = entry.DayKey;
            ref var summary = ref _days[day];
            summary.Total++;
            if (entry.IsMine)
            {
                MineCount++;
                if (!_filtering)
                    (summary.Dots ??= []).Add(new CalendarDot(entry.Status == AnimeTrackingStatus.Following));
            }

            if ((mineOnly && !entry.IsMine) ||
                (query.Length > 0 && !entry.Anime.Title.Contains(query, StringComparison.OrdinalIgnoreCase)))
                continue;

            summary.Matches++;
            if (!_filtering && day != selectedWeekday)
                continue;

            _visible.Add(entry);
            if (entry.IsMine) dayMine++;
        }

        if (_filtering)
        {
            Title = $"找到 {_visible.Count} 部";
            Caption = "点击上方某天，清空搜索并跳到那一天";
            EmptyText = "没有符合条件的番剧";
        }
        else if (_showingOthers)
        {
            Title = $"其他 · {_visible.Count} 部";
            Caption = catalog == CalendarCatalogState.Failed
                ? "加载失败，点击上方“其他”重试"
                : dayMine > 0
                    ? $"你标记的 {dayMine} 部排在前面 · 按上映日期排列"
                    : "网络动画、剧场版、OVA 等 · 按上映日期排列";
            EmptyText = catalog switch
            {
                CalendarCatalogState.NoSchedule => "本季放送表还没有数据，暂时无法整理其他作品",
                CalendarCatalogState.Failed => "本季作品形态与补充目录没有加载出来",
                CalendarCatalogState.Pending => "正在确认作品形态并加载本季其他作品…",
                _ => "本季没有其他作品",
            };
        }
        else
        {
            Title = $"{AnimeListPresentation.GetWeekdayName(selectedWeekday)} · {_visible.Count} 部";
            Caption = dayMine > 0 ? $"你标记的 {dayMine} 部排在前面" : "";
            EmptyText = catalog == CalendarCatalogState.Pending && calendar.HasUnknownFormats
                ? "正在确认本季 TV 动画的放送排期…"
                : "这一天没有已确认的 TV 动画排期";
        }
    }

    internal string CountText(int day)
    {
        if (day == CalendarDay.OtherKey)
        {
            if (_catalog is CalendarCatalogState.NoSchedule or CalendarCatalogState.Failed) return "–";
            if (_catalog == CalendarCatalogState.Pending) return "…";
        }
        return BuildDayCountText(_days[day].Matches, _days[day].Total, _filtering);
    }

    internal IReadOnlyList<CalendarDot> Dots(int day) => _days[day].Dots ?? [];

    internal IReadOnlyList<CalendarEntry> Ordered(CalendarSort sort)
        => _showingOthers ? OrderOthers(_visible) : Order(_visible, sort);

    /// <summary>“其他”已标记的（追番中、关注中）优先；各组按上映或发售日期从早到晚排列，没有日期的放在组末。</summary>
    internal static IReadOnlyList<CalendarEntry> OrderOthers(
        IEnumerable<CalendarEntry> entries)
        => entries
            .OrderByDescending(entry => entry.IsMine)
            .ThenBy(entry => entry.Anime.AirDate ?? DateOnly.MaxValue)
            .ThenBy(entry => entry.Anime.Title, TitleSortComparer.Instance)
            .ThenBy(entry => entry.Anime.ID)
            .ToList();

    /// <summary>你标记的（追番中、关注中）排在前面，其余按所选方式排序。</summary>
    internal static IReadOnlyList<CalendarEntry> Order(
        IEnumerable<CalendarEntry> entries,
        CalendarSort sort)
    {
        var mineFirst = entries.OrderByDescending(entry => entry.IsMine);
        return (sort switch
        {
            CalendarSort.AirDate => mineFirst
                .ThenBy(entry => entry.Anime.AirDate ?? DateOnly.MaxValue),
            CalendarSort.Title => mineFirst
                .ThenBy(entry => entry.Anime.Title, TitleSortComparer.Instance)
                .ThenBy(entry => entry.Anime.ID),
            _ => mineFirst
                .ThenByDescending(entry => entry.Anime.Score ?? double.MinValue),
        }).ToList();
    }

    internal static string BuildDayCountText(int matched, int total, bool filtering)
        => filtering ? $"{matched} / {total} 部" : $"{total} 部";
}
