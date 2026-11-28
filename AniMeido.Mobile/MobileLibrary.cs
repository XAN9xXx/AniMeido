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

    internal async Task<List<(Anime Work, AnimeTrackingStatus Status)>> ReadAsync(CancellationToken ct, List<int>? missing = null)
    {
        List<(Anime, AnimeTrackingStatus)> shelf = [];
        foreach (var (id, status, _) in await Tracking.GetAllTrackingAsync())
        {
            ct.ThrowIfCancellationRequested();
            var json = await Cache.GetCacheAllowExpiredAsync($"mobile:shelf:{id}");
            Anime? work = null;
            if (json != null)
            {
                try { work = JsonSerializer.Deserialize<Anime>(json); }
                catch (JsonException) { /* 展示缓存可重取，不能挡住本地标记。 */ }
            }
            if (work?.ID != id || string.IsNullOrWhiteSpace(work.Title))
            {
                missing?.Add(id);
                work = new(id, $"作品 {id}", null, [], null, null, "", 0, 0);
            }
            shelf.Add((work, status));
        }
        return shelf;
    }

    internal async Task<List<Anime>> LoadMissingAsync(List<int> ids, MetadataDataSource catalog, CancellationToken ct)
    {
        var works = await catalog.GetWorkSummariesAsync(ids, ct);
        foreach (var work in works)
        {
            ct.ThrowIfCancellationRequested();
            await Cache.SetCacheAsync($"mobile:shelf:{work.ID}", JsonSerializer.Serialize(work), TimeSpan.FromDays(3650));
        }
        return works;
    }

    internal static IEnumerable<Anime> CalendarDay(IEnumerable<Anime> season, DateOnly date, IReadOnlySet<int>? only = null)
    {
        int weekday = ((int)date.DayOfWeek + 6) % 7 + 1;
        return season.Where(w => w.Weekday == weekday && (w.AirDate is null || w.AirDate <= date)
            && (only == null || only.Contains(w.ID))).OrderBy(w => w.Title, StringComparer.CurrentCulture);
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
