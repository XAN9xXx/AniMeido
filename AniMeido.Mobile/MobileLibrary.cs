using System.Text.Json;
using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Models;

namespace AniMeido.Mobile;

internal sealed record MobilePlan(int Id, string Title, AnimePlanPriority Priority, DateOnly? Date);

internal sealed partial class MobileLibrary
{
    private readonly IAppDataPaths _paths;
    internal SqliteConnectionFactory Database { get; }
    internal CacheService Cache { get; }
    internal ActionCenterService Plans { get; }
    internal ArchiveService Archive { get; }
    internal ArchiveQueryService ArchiveQueries { get; }
    internal TrackingService Tracking { get; }

    private MobileLibrary(SqliteConnectionFactory db, IAppDataPaths paths)
    {
        _paths = paths;
        Database = db;
        Cache = new(db);
        Plans = new(db);
        Archive = new(db);
        ArchiveQueries = new(Archive);
        Tracking = new(db);
    }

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
        return new MobileLibrary(factory, paths);
    }

    // 标记以 tracking 为准；留下展示快照，断网重开书架也不必逐部查询。
    internal async Task MarkAsync(Anime work, AnimeTrackingStatus status)
    {
        var key = SnapshotKey(work.ID);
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
        var tracking = await Tracking.GetAllTrackingAsync().ConfigureAwait(false);
        var snapshots = await Cache.GetCachesAllowExpiredAsync(
            tracking.Select(row => SnapshotKey(row.AnimeId)), ct).ConfigureAwait(false);
        foreach (var (id, status, _) in tracking)
        {
            ct.ThrowIfCancellationRequested();
            var work = ReadSnapshot(snapshots, id);
            if (work == null)
            {
                missing?.Add(id);
                work = new(id, $"作品 {id}", null, [], null, null, "", 0, 0);
            }
            shelf.Add((work, status));
        }
        return shelf;
    }

    private static string SnapshotKey(int id) => $"mobile:shelf:{id}";

    private static Anime? ReadSnapshot(IReadOnlyDictionary<string, string> snapshots, int id)
    {
        if (!snapshots.TryGetValue(SnapshotKey(id), out var json)) return null;
        try
        {
            var work = JsonSerializer.Deserialize<Anime>(json);
            return work?.ID == id && !string.IsNullOrWhiteSpace(work.Title) ? work : null;
        }
        catch (JsonException) { return null; } // 资料可重新读取，不能挡住个人记录。
    }

    internal async Task<List<MobilePlan>> ReadPlansAsync(CancellationToken ct)
    {
        var ids = await Tracking.GetAnimeIdsByStatusAsync(AnimeTrackingStatus.PlanToWatch).ConfigureAwait(false);
        if (ids.Count == 0) return [];
        var plans = (await Plans.GetPlansAsync(includeArchived: true, ct).ConfigureAwait(false)).ToDictionary(p => p.AnimeId);
        var snapshots = await Cache.GetCachesAllowExpiredAsync(
            ids.Where(id => !plans.ContainsKey(id)).Select(SnapshotKey), ct).ConfigureAwait(false);
        List<MobilePlan> rows = [];
        foreach (int id in ids)
        {
            ct.ThrowIfCancellationRequested();
            if (plans.TryGetValue(id, out var plan))
            {
                if (plan.ArchivedAt == null) rows.Add(new(id, plan.TitleSnapshot, plan.Priority, plan.TargetStartDate));
            }
            else
            {
                var title = ReadSnapshot(snapshots, id)?.Title ?? $"作品 {id}";
                rows.Add(new(id, title, AnimePlanPriority.Normal, null));
            }
        }
        return rows.OrderByDescending(p => p.Priority).ThenBy(p => p.Date ?? DateOnly.MaxValue)
            .ThenBy(p => p.Title, StringComparer.CurrentCulture).ToList();
    }

    internal async Task SavePlanAsync(int id, string title, AnimePlanPriority priority, DateOnly? date)
    {
        if (await Tracking.GetStatusAsync(id) != AnimeTrackingStatus.PlanToWatch)
            throw new InvalidOperationException("这部作品已不在补番列表。");
        var existing = await Plans.GetPlanAsync(id);
        await Plans.UpsertPlanAsync(id, title, priority, date, existing?.SortOrder ?? 0);
    }

    internal async Task AddLocalReminderAsync(int id, DateTimeOffset when, Action<PlanReminder> schedule)
    {
        if (when <= DateTimeOffset.Now) throw new InvalidOperationException("请选择未来的提醒时间。");
        if (await Plans.GetPlanAsync(id) is not { ArchivedAt: null } ||
            await Tracking.GetStatusAsync(id) != AnimeTrackingStatus.PlanToWatch)
            throw new InvalidOperationException("这部作品已不在补番列表。");
        var reminder = new PlanReminder(Guid.NewGuid().ToString("N"), id, PlanReminderKind.Absolute, null, null,
            when, when, PlanReminderState.Pending, null, null);
        await Plans.AddReminderAsync(reminder);
        try { schedule(reminder); }
        catch { await Plans.CancelReminderAsync(reminder.ReminderId); throw; }
    }

    internal async Task<List<Anime>> LoadMissingAsync(List<int> ids, MetadataDataSource catalog, CancellationToken ct)
    {
        var works = await catalog.GetWorkSummariesAsync(ids, ct);
        foreach (var work in works)
        {
            ct.ThrowIfCancellationRequested();
            await Cache.SetCacheAsync(SnapshotKey(work.ID), JsonSerializer.Serialize(work), TimeSpan.FromDays(3650));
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
