using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AniMeido.Plugin.Base.Views;

internal sealed class SeasonGuideProjection
{
    internal IReadOnlyList<SeasonGuideRow> Rows { get; }
    internal SeasonGuideSection[] Sections { get; }
    internal SeasonGuideRow? Featured { get; }
    internal SeasonGuideRow? Selected { get; private set; }

    internal SeasonGuideProjection(IEnumerable<SeasonGuideEntry> works, Func<int, int> pickIndex)
    {
        Rows = works.Select(work => new SeasonGuideRow(work))
            .OrderByDescending(row => row.WishCount).ThenBy(row => row.Anime.ID).ToArray();
        Sections = Rows.GroupBy(row => row.Group)
            .OrderBy(group => group.Key.Order)
            .Select(group => new SeasonGuideSection(group.Key.Label, group.ToArray())).ToArray();

        var count = Rows.Take(10).TakeWhile(row => row.HasWishes).Count();
        if (count > 0)
        {
            Featured = Rows[pickIndex(count)];
            Featured.IsFeatured = true;
        }
        if ((Featured ?? Sections.FirstOrDefault()?.Works[0]) is { } first)
            Select(first);
    }

    internal bool Select(SeasonGuideRow row)
    {
        if (Selected == row) return false;
        if (Selected is not null) Selected.IsSelected = false;
        Selected = row;
        row.IsSelected = true;
        return true;
    }
}

public sealed class SeasonGuideRow : ObservableObject
{
    private AnimeTrackingStatus? _status;
    private bool _busy;
    private bool _selected;

    private static (int Order, string Label) Describe(SeasonGuideOrigin origin) => origin switch
    {
        SeasonGuideOrigin.Original => (0, "原创"),
        SeasonGuideOrigin.Manga => (1, "漫画改编"),
        SeasonGuideOrigin.Novel => (2, "小说改编"),
        SeasonGuideOrigin.Game => (3, "游戏改编"),
        SeasonGuideOrigin.Anime => (4, "动画改编"),
        SeasonGuideOrigin.LiveAction => (5, "真人作品改编"),
        SeasonGuideOrigin.Doujin => (6, "同人作品改编"),
        _ => (7, "类型待补"),
    };

    internal SeasonGuideRow(SeasonGuideEntry entry)
    {
        Anime = entry.Anime;
        var (order, label) = Describe(entry.Origin);
        Group = (entry.Origin, order, label);
        DateLabel = Anime.AirDate is { } day ? $"{day.Month} 月 {day.Day} 日开播"
            : entry.PremiereMonth is { } month ? $"{month} 月开播" : "日期待定";
        var format = entry.FormatCode switch
        {
            "tv" => "电视动画", "web" => "网络动画", "movie" => "剧场版", "ova" => "OVA",
            "motion-comic" => "动态漫画", _ => "其他形式",
        };
        Metadata = $"{label}　{format}　{DateLabel}";
        WishCount = entry.WishCount;
    }

    public Anime Anime { get; }
    public string Metadata { get; }
    public string DateLabel { get; }
    internal (SeasonGuideOrigin Origin, int Order, string Label) Group { get; }
    internal long? WishCount { get; }
    public bool HasWishes => WishCount.HasValue;
    public string Popularity => WishCount is long count ? $"想看合计 {count:N0}" : "";
    public string TileCount => WishCount is long count ? $"{count:N0} 人" : "";
    public bool IsSelected { get => _selected; internal set => SetProperty(ref _selected, value); }
    internal bool IsFeatured { get; set; }
    public string PreviewHeading => IsFeatured ? "本季热门" : "作品预览";
    public bool ShowSummary => !string.IsNullOrWhiteSpace(Anime.Description);
    public bool CanFollow => !_busy && _status is null or AnimeTrackingStatus.None or AnimeTrackingStatus.Following;
    public string FollowLabel => _status switch
    {
        null or AnimeTrackingStatus.None => "关注",
        AnimeTrackingStatus.Following => "取消关注",
        { } status => TrackingActionDescriptor.ActiveLabelFor(status) ?? "已标记",
    };

    internal void SetBusy(bool busy) { _busy = busy; OnPropertyChanged(nameof(CanFollow)); }
    internal void SetStatus(AnimeTrackingStatus? value)
    {
        _status = value;
        OnPropertyChanged(nameof(FollowLabel));
        OnPropertyChanged(nameof(CanFollow));
    }
}

public sealed record SeasonGuideSection(string Category, IReadOnlyList<SeasonGuideRow> Works)
{
    public string Caption => $"{Works.Count} 部  ·  按想看合计排序";
    public string CountLabel => $"共 {Works.Count} 部";
}
