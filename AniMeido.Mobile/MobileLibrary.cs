using System.Text.Json;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Mobile;

internal sealed class MobileLibrary(SqliteConnectionFactory db)
{
    internal SqliteConnectionFactory Database => db;
    internal CacheService Cache { get; } = new(db);
    internal ArchiveService Archive { get; } = new(db);
    internal TrackingService Tracking { get; } = new(db);

    internal static async Task<MobileLibrary> OpenAsync(IAppDataPaths paths)
    {
        var factory = new SqliteConnectionFactory(paths);
        using var conn = await factory.OpenAsync();
        var version = await PersonalDatabaseSchema.GetSchemaVersionAsync(conn);
        if (version != PersonalDatabaseSchema.CurrentVersion)
        {
            if (version > PersonalDatabaseSchema.CurrentVersion)
                throw new InvalidOperationException("请使用新版 AniMeido 打开此数据库。");
            await PersonalDatabaseSchema.CreateInitialBusinessTablesBeforeConfigAsync(conn);
            using var command = conn.CreateCommand();
            command.CommandText = "CREATE TABLE IF NOT EXISTS config(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)";
            await command.ExecuteNonQueryAsync();
            await PersonalDatabaseSchema.CreateInitialBusinessTablesAfterConfigAsync(conn);
            await PersonalDatabaseSchema.RunMigrationsAsync(conn);
            await PersonalDatabaseSchema.UpgradeEmptyDatabaseAsync(conn);
            if (await PersonalDatabaseSchema.GetSchemaVersionAsync(conn) != PersonalDatabaseSchema.CurrentVersion)
                throw new InvalidOperationException("暂时无法打开本机番剧库。");
        }
        return new MobileLibrary(factory);
    }

    // 标记以 tracking 为准；留下展示快照，断网重开书架也不必逐部查询。
    internal async Task MarkAsync(Anime work, AnimeTrackingStatus status)
    {
        var key = $"mobile:shelf:{work.ID}";
        if (status == AnimeTrackingStatus.None)
        {
            await Tracking.RemoveStatusAsync(work.ID);
            return;
        }
        await Cache.SetCacheAsync(key, JsonSerializer.Serialize(work), TimeSpan.FromDays(3650));
        await Tracking.SetStatusAsync(work.ID, status);
    }

    internal async Task<List<(Anime Work, AnimeTrackingStatus Status)>> ReadAsync(CancellationToken ct, MetadataDataSource? catalog = null)
    {
        List<(Anime, AnimeTrackingStatus)> shelf = [];
        Dictionary<int, int> missing = [];
        foreach (var (id, status, _) in await Tracking.GetAllTrackingAsync())
        {
            ct.ThrowIfCancellationRequested();
            var json = await Cache.GetCacheAllowExpiredAsync($"mobile:shelf:{id}");
            var work = json is null ? null : JsonSerializer.Deserialize<Anime>(json);
            if (work == null) missing[id] = shelf.Count;
            shelf.Add((work ?? new(id, $"作品 {id}", null, [], null, null, "", 0, 0), status));
        }
        if (catalog != null && missing.Count != 0)
        {
            try
            {
                foreach (var work in await catalog.GetWorkSummariesAsync(missing.Keys, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    int index = missing[work.ID];
                    shelf[index] = (work, shelf[index].Item2);
                    await Cache.SetCacheAsync($"mobile:shelf:{work.ID}", JsonSerializer.Serialize(work), TimeSpan.FromDays(3650));
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException
                or AniMeido.Plugin.Base.Exceptions.MetadataServiceException or OperationCanceledException)
            {
                // 资料暂不可读时仍允许离线打开书架和修改标记。
            }
        }
        return shelf;
    }

    internal static List<(DateOnly Date, Anime Work)> Schedule(IEnumerable<Anime> season, IReadOnlySet<int> tracking, DateOnly today)
    {
        var weekday = ((int)today.DayOfWeek + 6) % 7 + 1;
        return season.Where(w => tracking.Contains(w.ID) && w.Weekday is >= 1 and <= 7)
            .Select(w => (Date: today.AddDays((w.Weekday!.Value - weekday + 7) % 7), Work: w))
            .Where(p => p.Work.AirDate is null || p.Work.AirDate <= p.Date)
            .OrderBy(p => p.Date).ThenBy(p => p.Work.Title, StringComparer.CurrentCulture).ToList();
    }
}
