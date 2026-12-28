using System.Collections.ObjectModel;
using AniMeido.Contracts.Models;

namespace AniMeido.Mobile;

internal static class PosterLayout
{
    // 卡片两侧各留 6 dp，列表两侧再各留 10 dp。
    internal const int ListInset = 10, CardInset = 6;
    internal static int Columns(double listWidth, double fontScale)
    {
        double room = Math.Max(0, listWidth - ListInset * 2);
        double scale = Math.Max(1, fontScale);
        int roomy = (int)(room / (156 * scale + CardInset * 2));
        if (roomy < 2 && room >= 2 * (132 * scale + CardInset * 2)) return 2;
        return Math.Max(1, roomy);
    }

    internal static (double Scale, double X, double Y) FitDetail(double width, double height, double targetWidth, double targetHeight)
    {
        double scale = Math.Min(targetWidth / width, targetHeight / height);
        return (scale, (targetWidth - width * scale) / 2, (targetHeight - height * scale) / 2);
    }

    internal static (double X, double Y, double Width, double Height) ReturnTarget(
        (double X, double Y, double Width, double Height)? live,
        (double X, double Y, double Width, double Height) opening)
        => live is { Width: > 0, Height: > 0 } current ? current : opening;

    internal static int HeightForWidth(int width) => (width * 3 + 1) / 2;
}

internal sealed class PosterItems : ObservableCollection<Anime>
{
    private readonly HashSet<int> _ids = [];

    internal static PosterItems ForDiscovery(IEnumerable<Anime> source, IReadOnlyDictionary<int, AnimeTrackingStatus> marks)
    {
        var items = new PosterItems();
        items.Append(source.Where(work => marks.GetValueOrDefault(work.ID) != AnimeTrackingStatus.Blocked));
        return items;
    }

    internal void Append(IEnumerable<Anime> page)
    {
        foreach (var work in page)
            if (_ids.Add(work.ID)) Add(work);
    }

    internal PosterItems FilterByStatus(AnimeTrackingStatus? status, IReadOnlyDictionary<int, AnimeTrackingStatus> marks, string query = "")
    {
        var text = query.Trim();
        if (status == null && text.Length == 0) return this;
        var filtered = new PosterItems();
        filtered.Append(this.Where(w => (status == null || marks.TryGetValue(w.ID, out var mark) && mark == status)
            && (text.Length == 0 || w.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                || w.AlternateTitles?.Any(t => t.Contains(text, StringComparison.OrdinalIgnoreCase)) == true)));
        return filtered;
    }

    protected override void ClearItems()
    {
        _ids.Clear();
        base.ClearItems();
    }
}
