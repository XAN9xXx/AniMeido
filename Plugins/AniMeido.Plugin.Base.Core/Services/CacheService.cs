using AniMeido.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Plugin.Base.Services
{
    /// <summary>
    /// 二级缓存服务：内存（热数据）+ SQLite（持久化）。
    /// 内存缓存条目在写入 SQLite 后加入内存，并发读取时优先命中内存，避免 SQLite I/O。
    /// 过期数据不作为有效缓存返回，过期后再保留 30 天供网络失败时降级使用。
    ///
    /// SQLite 操作每次使用独立连接（与 TrackingService 等模式一致），避免单个长期连接上的并发冲突。
    /// </summary>
    public class CacheService
    {
        private static readonly TimeSpan ExpiredRetention = TimeSpan.FromDays(30);

        private readonly SqliteConnectionFactory _dbFactory;
        private readonly ILogger<CacheService> _logger;
        private readonly Action? _clearImages;
        private readonly Func<double>? _getImageSizeKB;
        private readonly SemaphoreSlim _mutationGate = new(1, 1);
        private long _generation;

        private const int MaxHotEntries = 512;
        private const long MaxHotBytes = 8 * 1024 * 1024;
        private readonly object _hotLock = new();
        private readonly Dictionary<string, LinkedListNode<HotEntry>> _memoryCache = new(StringComparer.Ordinal);
        private readonly LinkedList<HotEntry> _hotOrder = new();
        private long _hotBytes;

        private readonly record struct HotEntry(string Key, string Data, DateTime ExpiresAt)
        {
            public long Bytes => ((long)Key.Length + Data.Length) * sizeof(char);
        }

        private void ForgetHot(LinkedListNode<HotEntry> node)
        {
            _memoryCache.Remove(node.Value.Key);
            _hotOrder.Remove(node);
            _hotBytes -= node.Value.Bytes;
        }

        private void RememberHot(string key, string data, DateTime expiresAt)
        {
            var entry = new HotEntry(key, data, expiresAt);
            lock (_hotLock)
            {
                if (_memoryCache.TryGetValue(key, out var previous)) ForgetHot(previous);
                if (entry.Bytes > MaxHotBytes) return;
                while (_hotOrder.First is { } oldest &&
                    (_hotOrder.Count >= MaxHotEntries || _hotBytes + entry.Bytes > MaxHotBytes))
                    ForgetHot(oldest);
                _memoryCache.Add(key, _hotOrder.AddLast(entry));
                _hotBytes += entry.Bytes;
            }
        }

        private string? ReadHot(string key, bool allowExpired)
        {
            lock (_hotLock)
            {
                if (!_memoryCache.TryGetValue(key, out var node)) return null;
                var now = DateTime.UtcNow;
                if (node.Value.ExpiresAt <= now - ExpiredRetention) { ForgetHot(node); return null; }
                if (!allowExpired && node.Value.ExpiresAt <= now) return null;
                _hotOrder.Remove(node);
                _hotOrder.AddLast(node);
                return node.Value.Data;
            }
        }

        public CacheService(
            SqliteConnectionFactory dbFactory,
            Action? clearImages = null,
            Func<double>? getImageSizeKB = null)
            : this(dbFactory, clearImages, getImageSizeKB, NullLogger<CacheService>.Instance)
        {
        }

        internal CacheService(
            SqliteConnectionFactory dbFactory,
            Action? clearImages,
            Func<double>? getImageSizeKB,
            ILogger<CacheService> logger)
        {
            _dbFactory = dbFactory;
            _clearImages = clearImages;
            _getImageSizeKB = getImageSizeKB;
            _logger = logger;
        }

        public async Task SetCacheAsync(string key, string data, TimeSpan expiration)
            => await SetCacheAsync(
                key,
                data,
                expiration,
                CaptureGeneration()).ConfigureAwait(false);

        internal long CaptureGeneration()
            => Interlocked.Read(ref _generation);

        internal async Task SetCacheAsync(
            string key,
            string data,
            TimeSpan expiration,
            long expectedGeneration)
        {
            using var operation = _dbFactory.Access.BeginWrite();
            await _mutationGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (expectedGeneration != CaptureGeneration())
                {
                    return;
                }

                var expiresAt = DateTime.UtcNow.Add(expiration);

                await Task.Run(async () =>
                {
                    using var connection = await _dbFactory.OpenAsync().ConfigureAwait(false);
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        INSERT OR REPLACE INTO cache (CacheKey, Data, ExpiresAt)
                        VALUES (@key, @data, @expiresAt)
                        """;
                    command.Parameters.AddWithValue("@key", key);
                    command.Parameters.AddWithValue("@data", data);
                    command.Parameters.AddWithValue(
                        "@expiresAt",
                        expiresAt.ToString("O"));

                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);

                    // SQLite 写入成功后再写入内存缓存。ClearAllCacheAsync 与本段互斥，
                    // 因而清空操作返回后不会被旧请求重新填充。
                    RememberHot(key, data, expiresAt);
                }).ConfigureAwait(false);
            }
            finally
            {
                _mutationGate.Release();
            }
        }

        public Task<string?> GetCacheAsync(string key)
        {
            if (ReadHot(key, allowExpired: false) is { } data)
                return Task.FromResult<string?>(data);

            return GetFromSqliteAsync(key, onlyValid: true);
        }

        // 画像和个人列表会查许多已有详情。按行投影，不让批量读取挤掉热缓存。
        internal async Task<Dictionary<string, T>> ReadEntriesAsync<T>(IEnumerable<string> keys,
            Func<string, string, T?> project, CancellationToken ct, bool allowExpired = false) where T : class
        {
            ct.ThrowIfCancellationRequested();
            var generation = CaptureGeneration();
            var result = new Dictionary<string, T>(StringComparer.Ordinal);
            await ReadRowsAsync(keys, allowExpired, ct, reader =>
            {
                var key = reader.GetString(0);
                if (project(key, reader.GetString(1)) is { } item) result[key] = item;
            }).ConfigureAwait(false);
            return generation == CaptureGeneration() ? result : [];
        }

        private async Task ReadRowsAsync(IEnumerable<string> keys, bool allowExpired, CancellationToken ct,
            Action<SqliteDataReader> read)
        {
            using var connection = await _dbFactory.OpenAsync(ct).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT CacheKey, Data, ExpiresAt FROM cache
                WHERE CacheKey IN (SELECT value FROM json_each(@keys)) AND ExpiresAt > @cutoff
                """;
            command.Parameters.AddWithValue("@keys", System.Text.Json.JsonSerializer.Serialize(keys));
            command.Parameters.AddWithValue("@cutoff", ReadCutoff(allowExpired));
            using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                read(reader);
            }
        }

        private static string ReadCutoff(bool allowExpired)
            => (allowExpired ? DateTime.UtcNow - ExpiredRetention : DateTime.UtcNow).ToString("O");

        // 按前缀走 CacheKey 索引。外部数据版本用精确的后缀比较，不作为通配符。
        internal async Task<List<string>> FindKeysAsync(string prefix, string suffix, bool allowExpired, CancellationToken ct)
        {
            using var connection = await _dbFactory.OpenAsync(ct).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT CacheKey FROM cache
                WHERE CacheKey GLOB @pattern AND substr(CacheKey, -length(@suffix)) = @suffix AND ExpiresAt > @cutoff
                ORDER BY ExpiresAt DESC
                """;
            command.Parameters.AddWithValue("@pattern", prefix + "*");
            command.Parameters.AddWithValue("@suffix", suffix);
            command.Parameters.AddWithValue("@cutoff", ReadCutoff(allowExpired));
            var keys = new List<string>();
            using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false)) keys.Add(reader.GetString(0));
            return keys;
        }

        /// <summary>
        /// 获取仍在保留期内的缓存数据，即使已过期也可用于网络失败降级。
        /// </summary>
        public async Task<string?> GetCacheAllowExpiredAsync(string key)
        {
            if (ReadHot(key, allowExpired: true) is { } data) return data;

            return await GetFromSqliteAsync(key, onlyValid: false).ConfigureAwait(false);
        }

        /// <summary>仅批量查询未命中的键。过期保留和内存回填与单条离线读取一致。</summary>
        public async Task<Dictionary<string, string>> GetCachesAllowExpiredAsync(IEnumerable<string> keys, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var generation = CaptureGeneration();
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            List<string> cold = [];
            foreach (var key in keys)
            {
                ct.ThrowIfCancellationRequested();
                if (ReadHot(key, allowExpired: true) is { } data) result[key] = data;
                else cold.Add(key);
            }
            if (cold.Count == 0) return result;

            await _mutationGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (generation != CaptureGeneration()) return [];
                await Task.Run(() => ReadRowsAsync(cold, allowExpired: true, ct, reader =>
                {
                    var key = reader.GetString(0);
                    var data = reader.GetString(1);
                    result[key] = data;
                    RememberFromSqlite(key, data, reader.GetString(2));
                }), ct).ConfigureAwait(false);
                return result;
            }
            finally
            {
                _mutationGate.Release();
            }
        }

        public Task RemoveCacheAsync(string key)
            => RemoveCacheCoreAsync(key, observedData: null);

        internal Task RemoveCacheIfMatchesAsync(string key, string observedData)
            => RemoveCacheCoreAsync(key, observedData);

        private async Task RemoveCacheCoreAsync(string key, string? observedData)
        {
            using var operation = _dbFactory.Access.BeginWrite();
            await _mutationGate.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_hotLock)
                {
                    if (_memoryCache.TryGetValue(key, out var node) &&
                        (observedData is null || string.Equals(node.Value.Data, observedData, StringComparison.Ordinal)))
                        ForgetHot(node);
                }

                await Task.Run(async () =>
                {
                    using var connection = await _dbFactory.OpenAsync().ConfigureAwait(false);
                    using var command = connection.CreateCommand();
                    command.CommandText = observedData is null
                        ? "DELETE FROM cache WHERE CacheKey = @key"
                        : "DELETE FROM cache WHERE CacheKey = @key AND Data = @observed";
                    command.Parameters.AddWithValue("@key", key);
                    if (observedData is not null)
                        command.Parameters.AddWithValue("@observed", observedData);
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            finally
            {
                _mutationGate.Release();
            }
        }

        /// <summary>
        /// 清空所有缓存数据（内存 + SQLite + 图片文件）。
        /// </summary>
        public Task ClearAllCacheAsync() => ClearCacheCoreAsync(clearImages: true);

        internal Task ClearMetadataForIdRemapAsync() => ClearCacheCoreAsync(clearImages: false);

        private async Task ClearCacheCoreAsync(bool clearImages)
        {
            using var operation = _dbFactory.Access.BeginWrite();
            await _mutationGate.WaitAsync().ConfigureAwait(false);
            try
            {
                Interlocked.Increment(ref _generation);
                lock (_hotLock)
                {
                    _memoryCache.Clear();
                    _hotOrder.Clear();
                    _hotBytes = 0;
                }

                await Task.Run(async () =>
                {
                    using var connection = await _dbFactory.OpenAsync().ConfigureAwait(false);
                    using var command = connection.CreateCommand();
                    command.CommandText = "DELETE FROM cache";
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);

                    if (clearImages)
                        _clearImages?.Invoke();
                }).ConfigureAwait(false);
            }
            finally
            {
                _mutationGate.Release();
            }
        }

        /// <summary>
        /// 获取当前缓存条目数和预估大小（KB），含内存缓存条目和图片缓存。
        /// </summary>
        public Task<(int count, double sizeKB)> GetCacheStatsAsync()
            => Task.Run(async () =>
            {
                using var connection = await _dbFactory.OpenAsync().ConfigureAwait(false);

                using var countCommand = connection.CreateCommand();
                countCommand.CommandText = "SELECT COUNT(*) FROM cache";
                var count = Convert.ToInt32(await countCommand.ExecuteScalarAsync().ConfigureAwait(false));

                using var sizeCommand = connection.CreateCommand();
                sizeCommand.CommandText = "SELECT COALESCE(SUM(LENGTH(Data)), 0) FROM cache";
                var totalBytes = Convert.ToInt64(await sizeCommand.ExecuteScalarAsync().ConfigureAwait(false));
                var dbSizeKB = totalBytes / 1024.0;

                var totalSizeKB = dbSizeKB + (_getImageSizeKB?.Invoke() ?? 0);

                return (count, totalSizeKB);
            });

        /// <summary>
        /// 清理过期已满 30 天的缓存条目（内存 + SQLite），保留期内仍可离线兜底。
        /// </summary>
        public async Task CleanExpiredAsync()
        {
            try
            {
                using var operation = _dbFactory.Access.BeginWrite();
                await _mutationGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    await Task.Run(async () =>
                    {
                        using var connection = await _dbFactory.OpenAsync().ConfigureAwait(false);
                        using var command = connection.CreateCommand();
                        var retentionCutoff = DateTime.UtcNow.Subtract(ExpiredRetention);
                        command.CommandText = "DELETE FROM cache WHERE ExpiresAt <= @retentionCutoff";
                        command.Parameters.AddWithValue("@retentionCutoff", retentionCutoff.ToString("O"));
                        await command.ExecuteNonQueryAsync().ConfigureAwait(false);

                        // 内存与 SQLite 使用同一截止时间，只移除本次观察到的过期值。
                        lock (_hotLock)
                        {
                            for (var node = _hotOrder.First; node is not null;)
                            {
                                var next = node.Next;
                                if (node.Value.ExpiresAt <= retentionCutoff) ForgetHot(node);
                                node = next;
                            }
                        }
                    }).ConfigureAwait(false);
                }
                finally
                {
                    _mutationGate.Release();
                }
            }
            catch (PersonalDataBusyException)
            {
                // 导入独占期间不清理；下一次维护仍按原保留期处理。
            }
#pragma warning disable CA1031 // 后台缓存清理失败不应影响主流程
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清理过期缓存失败，将在下次维护时重试");
            }
#pragma warning restore CA1031
        }

        private void RememberFromSqlite(string key, string data, string expiration)
        {
            if (DateTime.TryParse(expiration, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                out var expiresAt))
                RememberHot(key, data, expiresAt);
        }

        private async Task<string?> GetFromSqliteAsync(string key, bool onlyValid)
        {
            var expectedGeneration = CaptureGeneration();
            await _mutationGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (expectedGeneration != CaptureGeneration())
                {
                    return null;
                }

                return await Task.Run(async () =>
                {
                    using var connection = await _dbFactory.OpenAsync().ConfigureAwait(false);
                    using var command = connection.CreateCommand();
                    command.CommandText = onlyValid
                        ? """
                            SELECT Data, ExpiresAt FROM cache
                            WHERE CacheKey = @key AND ExpiresAt > @now
                            """
                        : """
                            SELECT Data, ExpiresAt FROM cache
                            WHERE CacheKey = @key AND ExpiresAt > @retentionCutoff
                            ORDER BY ExpiresAt DESC
                            LIMIT 1
                            """;
                    command.Parameters.AddWithValue("@key", key);
                    if (onlyValid)
                        command.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
                    else
                        command.Parameters.AddWithValue("@retentionCutoff",
                            DateTime.UtcNow.Subtract(ExpiredRetention).ToString("O"));

                    using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
                    if (await reader.ReadAsync().ConfigureAwait(false))
                    {
                        var data = reader.GetString(0);
                        RememberFromSqlite(key, data, reader.GetString(1));
                        return data;
                    }
                    return null;
                }).ConfigureAwait(false);
            }
            finally
            {
                _mutationGate.Release();
            }
        }
    }
}

