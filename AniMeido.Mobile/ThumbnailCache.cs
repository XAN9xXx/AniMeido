namespace AniMeido.Mobile;

// 只在 UI 线程访问；已被逐出的位图仍可能由屏内 ImageView 持有。
internal sealed class ThumbnailCache<T>(int capacity) where T : class
{
    private readonly LinkedList<(string Key, T Value, int Bytes)> _order = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, T Value, int Bytes)>> _index = [];
    private long _used;

    internal T? Get(string key)
    {
        if (!_index.TryGetValue(key, out var n)) return null;
        _order.Remove(n); _order.AddFirst(n);
        return n.Value.Value;
    }

    internal void Put(string key, T value, int bytes)
    {
        if (bytes <= 0 || bytes > capacity) return;
        if (_index.Remove(key, out var old)) { _order.Remove(old); _used -= old.Value.Bytes; }
        _index[key] = _order.AddFirst((key, value, bytes));
        _used += bytes;
        while (_used > capacity && _order.Last is { } n)
        {
            _index.Remove(n.Value.Key); _order.RemoveLast(); _used -= n.Value.Bytes;
        }
    }
}
