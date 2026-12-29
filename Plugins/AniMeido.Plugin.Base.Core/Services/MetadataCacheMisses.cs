namespace AniMeido.Plugin.Base.Services;

/// <summary>同一缓存键只有一个请求可以补缺。排队者保留自己的取消权，不共享前一个请求的异常。</summary>
internal sealed class MetadataCacheMisses
{
    private readonly Dictionary<string, Entry> _entries = [];

    internal async ValueTask<IDisposable> EnterAsync(string key, CancellationToken token)
    {
        Entry entry;
        lock (_entries)
        {
            if (!_entries.TryGetValue(key, out entry!))
                _entries.Add(key, entry = new Entry());
            entry.Users++;
        }

        try
        {
            await entry.Gate.WaitAsync(token).ConfigureAwait(false);
            return new Lease(this, key, entry);
        }
        catch
        {
            // 排队期间取消，只归还引用，不释放另一个请求持有的许可。
            Leave(key, entry);
            throw;
        }
    }

    private void Leave(string key, Entry entry)
    {
        lock (_entries)
        {
            if (--entry.Users != 0) return;
            _entries.Remove(key);
            entry.Gate.Dispose();
        }
    }

    private sealed class Entry
    {
        internal SemaphoreSlim Gate { get; } = new(1, 1);
        internal int Users { get; set; }
    }

    private sealed class Lease(MetadataCacheMisses owner, string key, Entry entry) : IDisposable
    {
        private MetadataCacheMisses? _owner = owner;

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _owner, null);
            if (current is null) return;
            entry.Gate.Release();
            current.Leave(key, entry);
        }
    }
}
