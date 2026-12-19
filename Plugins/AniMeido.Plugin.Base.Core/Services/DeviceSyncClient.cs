using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

public sealed class DeviceSyncPreview
{
    internal DeviceSyncPreview(string space, string historyFile, long revision, Dictionary<int, SyncWork> local,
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
    internal Dictionary<int, SyncWork> Local { get; }
    public int LocalOnlyCount { get; }
    public IReadOnlyList<SyncDifference> Rows { get; }
}

public static class DeviceSyncClient
{
    private sealed record Snapshot(string Space, long Revision, Dictionary<int, SyncWork> Works);

    public static async Task<DeviceSyncPreview> PreviewAsync(HttpClient paired, SqliteConnectionFactory db,
        string privateHistoryDirectory, CancellationToken ct = default)
    {
        var remote = await paired.GetFromJsonAsync<Snapshot>("state", ct)
            ?? throw new InvalidDataException("无法读取同步空间，请重试。");
        var (local, localOnlyCount) = await DeviceSync.ReadSnapshotAsync(db, ct);
        if (!Guid.TryParseExact(remote.Space, "N", out var id)) throw new InvalidDataException("同步空间无效。");
        string file = Path.Combine(privateHistoryDirectory, id.ToString("N") + ".json");
        Dictionary<int, SyncWork> baseline;
        try
        {
            using var input = File.OpenRead(file);
            baseline = await JsonSerializer.DeserializeAsync<Dictionary<int, SyncWork>>(input, cancellationToken: ct)
                ?? throw new InvalidDataException("同步记录无法读取。");
        }
        catch (FileNotFoundException) { baseline = []; }
        catch (DirectoryNotFoundException) { baseline = []; }
        return new(remote.Space, file, remote.Revision, local, localOnlyCount, DeviceSync.Preview(baseline, local, remote.Works));
    }

    // 只在两边都完成后更新私有目录内的基线。断线或冲突重新预览，不自动重发。
    public static async Task<Dictionary<int, SyncWork>> ConfirmAsync(HttpClient paired, SqliteConnectionFactory db,
        DeviceSyncPreview preview, Dictionary<(int, SyncField), bool> useRemote, CancellationToken ct = default)
    {
        var resolved = DeviceSync.Resolve(preview.Local, preview.Rows, useRemote);
        var current = await DeviceSync.ReadAsync(db, ct);
        if (current.Count != preview.Local.Count || preview.Local.Any(p => !current.TryGetValue(p.Key, out var v) || v != p.Value))
            throw new InvalidOperationException("本机数据已变化，请重新预览。");
        using var response = await paired.PostAsJsonAsync("state", new Snapshot(preview.Space, preview.Revision, resolved), ct);
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new InvalidOperationException("另一台设备已更新数据，请重新预览。");
        response.EnsureSuccessStatusCode();
        await DeviceSync.ApplyLocalAsync(db, preview.Local, resolved, ct);
        Directory.CreateDirectory(Path.GetDirectoryName(preview.HistoryFile)!);
        var temporary = preview.HistoryFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(output, resolved, cancellationToken: ct);
            File.Move(temporary, preview.HistoryFile, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return resolved;
    }
}
