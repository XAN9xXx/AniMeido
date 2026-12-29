namespace AniMeido.Plugin.Base.Services;

/// <summary>按最近访问顺序淘汰，条目数和字符串字节数同时受限。离线可用的旧值不算正常命中。</summary>
internal sealed class HotCache(TimeSpan retention)
{
    private const int MaxEntries = 512;
    private const long MaxBytes = 8 * 1024 * 1024;
    private readonly object _sync = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _order = new();
    private long _bytes;

    private readonly record struct Entry(string Key, string Data, DateTime ExpiresAt)
    {
        internal long Bytes => ((long)Key.Length + Data.Length) * sizeof(char);
    }

    internal bool Contains(string key)
    {
        lock (_sync) return _entries.ContainsKey(key);
    }

    internal string? Read(string key, bool allowExpired)
    {
        lock (_sync)
        {
            if (!_entries.TryGetValue(key, out var node)) return null;
            var now = DateTime.UtcNow;
            if (node.Value.ExpiresAt <= now - retention)
            {
                Forget(node);
                return null;
            }
            if (!allowExpired && node.Value.ExpiresAt <= now) return null;
            _order.Remove(node);
            _order.AddLast(node);
            return node.Value.Data;
        }
    }

    internal void Store(string key, string data, DateTime expiresAt)
    {
        var entry = new Entry(key, data, expiresAt);
        lock (_sync)
        {
            // 超大值只存到 SQLite，但也要让同键的旧值失效。
            if (_entries.TryGetValue(key, out var previous)) Forget(previous);
            if (entry.Bytes > MaxBytes) return;

            while (_order.First is { } oldest &&
                (_order.Count >= MaxEntries || _bytes + entry.Bytes > MaxBytes))
                Forget(oldest);
            _entries.Add(key, _order.AddLast(entry));
            _bytes += entry.Bytes;
        }
    }

    internal void Remove(string key, string? observedData)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var node) &&
                (observedData is null || string.Equals(node.Value.Data, observedData, StringComparison.Ordinal)))
                Forget(node);
        }
    }

    internal void Trim(DateTime cutoff)
    {
        lock (_sync)
        {
            for (var node = _order.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.ExpiresAt <= cutoff) Forget(node);
                node = next;
            }
        }
    }

    internal void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            _order.Clear();
            _bytes = 0;
        }
    }

    private void Forget(LinkedListNode<Entry> node)
    {
        _entries.Remove(node.Value.Key);
        _order.Remove(node);
        _bytes -= node.Value.Bytes;
    }
}
