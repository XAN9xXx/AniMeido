using System.Collections;
using AniMeido.Contracts.Models;

namespace AniMeido.Mobile;

// 保存服务端顺序和去重索引。只允许追加、按已有编号补全资料，或整批清空。
internal sealed class PosterItems : IReadOnlyList<Anime>
{
    private readonly List<Anime> _items = [];
    private readonly HashSet<int> _ids = [];

    public int Count => _items.Count;
    public Anime this[int index] => _items[index];
    public IEnumerator<Anime> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal static PosterItems ForDiscovery(IEnumerable<Anime> source, IReadOnlyDictionary<int, AnimeTrackingStatus> marks)
    {
        var items = new PosterItems();
        items.Append(source.Where(work => marks.GetValueOrDefault(work.ID) != AnimeTrackingStatus.Blocked));
        return items;
    }

    internal void Append(IEnumerable<Anime> page)
    {
        foreach (var work in page)
            if (_ids.Add(work.ID)) _items.Add(work);
    }

    internal void Clear()
    {
        _ids.Clear();
        _items.Clear();
    }

    internal void ReplaceKnown(IReadOnlyDictionary<int, Anime> replacements) => ReplaceKnown(_items, replacements);

    internal static void ReplaceKnown(List<Anime> items, IReadOnlyDictionary<int, Anime> replacements, Action<int>? changed = null)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (!replacements.TryGetValue(items[i].ID, out var work)) continue;
            items[i] = work;
            changed?.Invoke(i);
        }
    }

    internal PosterItems FilterByStatus(AnimeTrackingStatus? status, IReadOnlyDictionary<int, AnimeTrackingStatus> marks, string query = "")
    {
        var text = query.Trim();
        if (status == null && text.Length == 0) return this;
        var filtered = new PosterItems();
        filtered.Append(_items.Where(w => (status == null || marks.TryGetValue(w.ID, out var mark) && mark == status)
            && (text.Length == 0 || w.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                || w.AlternateTitles?.Any(t => t.Contains(text, StringComparison.OrdinalIgnoreCase)) == true)));
        return filtered;
    }
}

// 由 RecyclerView.Adapter 直接实现。每次先改可见数据，再发对应通知。
internal interface IPosterUpdates
{
    void NotifyDataSetChanged();
    void NotifyItemRemoved(int position);
    void NotifyItemInserted(int position);
    void NotifyItemRangeInserted(int start, int count);
    void NotifyItemChanged(int position);
}

internal sealed class PosterRows
{
    private readonly List<Anime> _items = [];
    private bool _more;

    internal int ItemCount => _items.Count + (_more ? 1 : 0);
    internal int? FooterIndex => _more ? _items.Count : null;
    internal Anime this[int index] => _items[index];

    internal void Display(PosterItems items, bool more, bool append, IPosterUpdates updates)
    {
        // 翻页会按最新屏蔽状态过滤全部命中，旧行仍是前缀时才能按数量追加。
        if (!append || !items.Take(_items.Count).SequenceEqual(_items))
        {
            _items.Clear();
            _items.AddRange(items);
            _more = more;
            updates.NotifyDataSetChanged();
            return;
        }

        // 分页追加时保留已经显示的卡片，先取下原页脚，最后再决定是否放回。
        int old = _items.Count;
        if (_more)
        {
            _more = false;
            updates.NotifyItemRemoved(old);
        }
        for (int i = old; i < items.Count; i++) _items.Add(items[i]);
        if (items.Count > old) updates.NotifyItemRangeInserted(old, items.Count - old);
        _more = more;
        if (_more) updates.NotifyItemInserted(items.Count);
    }

    internal void UpdateShelfRows(IReadOnlyDictionary<int, Anime> replacements, IPosterUpdates updates)
        => PosterItems.ReplaceKnown(_items, replacements, updates.NotifyItemChanged);

    internal void RefreshMark(int id, IPosterUpdates updates)
    {
        var index = _items.FindIndex(w => w.ID == id);
        if (index >= 0) updates.NotifyItemChanged(index);
    }
}
