using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AniMeido.Plugin.Base.Services;

public sealed class DeviceSyncPreview
{
    internal DeviceSyncPreview(string space, string historyFile, long revision, SyncLibrary local,
        int localOnlyCount, IReadOnlyList<SyncDifference> rows)
    {
        Space = space;
        HistoryFile = historyFile;
        Revision = revision;
        Local = local;
        LocalOnlyCount = localOnlyCount;
        Rows = rows;
    }
    internal string Space { get; }
    internal string HistoryFile { get; }
    internal long Revision { get; }
    internal SyncLibrary Local { get; }
    public int LocalOnlyCount { get; }
    public IReadOnlyList<SyncDifference> Rows { get; }

    public void ValidateHabitChoices(Dictionary<(int, SyncField), bool> choices)
        => DeviceSync.ResolveHabits(Local.Profile.Habits, Rows, choices);
}

public static class DeviceSyncClient
{
    private const int MaxEntries = 10000;
    private sealed record RemoteSnapshot(string Space, long? Revision, Dictionary<int, SyncWork>? Works,
        int? Protocol, RemoteProfile? Profile);
    private sealed record RemoteProfile(RemoteHabits? Habits, IReadOnlyDictionary<int, WorkPreference>? Works);

    // 分界可以明确清空，但缺字段说明快照不完整，不能用默认值覆盖本机选择。
    private sealed record RemoteHabits(
        [property: JsonRequired] CompletionHabit Completion,
        [property: JsonRequired] double? LikeFrom,
        [property: JsonRequired] double? DislikeThrough);

    public static async Task<DeviceSyncPreview> PreviewAsync(HttpClient paired, SqliteConnectionFactory db,
        string privateHistoryDirectory, CancellationToken ct = default)
    {
        RemoteSnapshot remote;
        try
        {
            remote = await paired.GetFromJsonAsync<RemoteSnapshot>("state?protocol=2", ct)
                ?? throw new InvalidDataException("无法读取同步空间，请重试。");
        }
        catch (JsonException ex) { throw new InvalidDataException("同步记录不完整。", ex); }
        if (remote.Protocol != 2)
            throw new InvalidOperationException("同步服务与应用版本不匹配。请先升级同步服务或应用，再同步个人偏好。");
        if (!Guid.TryParseExact(remote.Space, "N", out var id) || remote.Revision is null or < 0 ||
            remote.Works is null || remote.Profile?.Works is null || remote.Profile.Habits is not { } habits)
            throw new InvalidDataException("同步空间无效。");
        var server = new SyncLibrary(remote.Works,
            new(new(habits.Completion, habits.LikeFrom, habits.DislikeThrough), remote.Profile.Works));
        Validate(server);
        var (local, localOnlyCount) = await DeviceSync.ReadSnapshotAsync(db, ct);
        string prefix = Path.Combine(privateHistoryDirectory, id.ToString("N"));
        string file = prefix + ".v2.json";
        var baseline = await ReadBaselineAsync(file, prefix + ".json", ct);
        Validate(baseline);
        return new(remote.Space, file, remote.Revision.Value, local, localOnlyCount, DeviceSync.PreviewLibrary(baseline, local, server));
    }

    private static async Task<SyncLibrary> ReadBaselineAsync(string file, string oldFile, CancellationToken ct)
    {
        // 首次升级沿用旧版标记和评分的三方比较基线；不能把本机删除误判为远端新增。
        var baseline = await ReadAsync<SyncLibrary>(file);
        if (baseline != null) return baseline;
        return new(await ReadAsync<Dictionary<int, SyncWork>>(oldFile) ?? [], new(default, new Dictionary<int, WorkPreference>()));

        async Task<T?> ReadAsync<T>(string path) where T : class
        {
            try
            {
                using var input = File.OpenRead(path);
                return await JsonSerializer.DeserializeAsync<T>(input, cancellationToken: ct)
                    ?? throw new InvalidDataException("同步记录无法读取。");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        }
    }

    private static void Validate(SyncLibrary state)
    {
        if (state.Works is null || state.Profile?.Works is null)
            throw new InvalidDataException("同步记录不完整。");
        state.Profile.Habits.Validate();
        foreach (var (id, work) in state.Works)
        {
            if (id <= 0 || work == default || work.Mark is < 1 or > 7)
                throw new InvalidDataException("同步作品数据无效。");
            ArchiveService.ValidateRating(work.Rating);
        }
        foreach (var (id, preference) in state.Profile.Works)
        {
            if (id <= 0 || preference == default)
                throw new InvalidDataException("同步偏好无效。");
            preference.Validate();
        }
    }

    // 只在两边都完成后更新私有目录内的基线。断线或冲突重新预览，不自动重发。
    public static async Task<Dictionary<int, SyncWork>> ConfirmAsync(HttpClient paired, SqliteConnectionFactory db,
        DeviceSyncPreview preview, Dictionary<(int, SyncField), bool> useRemote, CancellationToken ct = default,
        TrackingService? tracking = null)
    {
        // 退出与独占导入要等整次确认完成；网络往返期间不持有数据库连接或事务。
        using var operation = db.Access.BeginWrite();
        var resolved = DeviceSync.ResolveLibrary(preview.Local, preview.Rows, useRemote);
        if (resolved.Works.Count > MaxEntries || resolved.Profile.Works.Count > MaxEntries)
            throw new InvalidOperationException($"合并后的记录超出同步容量。标记和评分合计、作品偏好各最多同步 {MaxEntries} 部。");
        Validate(resolved);
        var (current, _) = await DeviceSync.ReadSnapshotAsync(db, ct);
        preview.Local.CheckUnchanged(current);
        using var response = await paired.PostAsJsonAsync("state",
            new { preview.Space, preview.Revision, resolved.Works, protocol = 2, resolved.Profile }, ct);
        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            throw new InvalidOperationException("同步内容超过服务端单次上传的 1 MiB 容量上限，本机记录未修改。");
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new InvalidOperationException("另一台设备已更新数据，请重新预览。");
        response.EnsureSuccessStatusCode();
        await DeviceSync.ApplyLibraryAsync(db, preview.Local, resolved, ct);
        if (tracking is not null)
        {
            // Windows 通知独立于数据库排期，只在本机事务提交后撤销。
            const int plan = (int)AnimeTrackingStatus.PlanToWatch;
            foreach (var (id, work) in current.Works)
                if (work.Mark == plan && resolved.Works.GetValueOrDefault(id).Mark != plan)
                    await tracking.CancelPlanNotificationsAsync(id);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(preview.HistoryFile)!);
        var temporary = preview.HistoryFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(output, resolved, cancellationToken: ct);
            File.Move(temporary, preview.HistoryFile, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return resolved.Works;
    }
}
