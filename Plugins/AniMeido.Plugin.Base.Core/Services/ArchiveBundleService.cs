using AniMeido.Plugin.Base.Models;
using Microsoft.Extensions.Logging;
using System.IO.Compression;

namespace AniMeido.Plugin.Base.Services;

public sealed class ArchiveBundleService
{
    private readonly string? _pictureRoot;
    private readonly ExportService _export;
    private readonly ArchiveService _archive;
    private readonly BackupService _backup;
    private readonly ILogger<ArchiveBundleService> _logger;

    public ArchiveBundleService(
        ExportService export,
        ArchiveService archive,
        BackupService backup,
        ILogger<ArchiveBundleService> logger,
        string? pictureRoot = null)
    {
        _export = export;
        _archive = archive;
        _backup = backup;
        _logger = logger;
        _pictureRoot = pictureRoot;
    }

    public async Task ExportAsync(
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var temporaryPath = destinationPath + $".{Guid.NewGuid():N}.tmp";

        try
        {
            // 让导入/恢复等待完整导出结束；普通读取不被串入全局队列。
            using var operation = _archive.Access.BeginWrite();
            var snapshot = await _export.ExportBundleSnapshotAsync(cancellationToken);
            await ArchiveBundleFormat.WriteAsync(snapshot, temporaryPath, cancellationToken);
            File.Move(temporaryPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    // 先复制文件，再用同一事务合并个人记录和截图。不能用整库备份覆盖其他实例的写入。
    public async Task<int> ImportAsync(
        string bundlePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bundlePath);
        using var archive = ZipFile.OpenRead(bundlePath);
        var (dataJson, metadata, hashes) = await ArchiveBundleFormat.ReadAsync(archive, cancellationToken);

        using var operation = _archive.Access.BeginExclusive();
        await operation.WaitForDrainAsync(cancellationToken);

        var preview = ExportService.Preview(dataJson)
            ?? throw new InvalidDataException("基础 JSON 数据无效。");
        if ((metadata.SchemaVersion == 1) != (preview.SchemaVersion <= 5))
            throw new InvalidDataException("完整档案与基础 JSON 的 ID 空间版本不一致。");
        var prepared = await _export.PrepareImportAsync(
            dataJson, metadata.Screenshots.Select(item => item.Metadata), cancellationToken);
        var screenshots = ResolveScreenshotIds(metadata, prepared);
        var pictureRoot = _pictureRoot ?? (await _archive.GetScreenshotSettingsAsync(cancellationToken)).RootDirectory;
        var existing = (await _archive.GetScreenshotsAsync(cancellationToken: cancellationToken))
            .ToDictionary(item => item.ScreenshotId, StringComparer.Ordinal);
        ValidateScreenshots(screenshots, hashes, existing);

        await _backup.BackupAsync();
        var copiedFiles = new List<string>();
        try
        {
            var imported = new List<AnimeScreenshot>();
            foreach (var item in screenshots)
            {
                if (existing.TryGetValue(item.Metadata.ScreenshotId, out var local) && local.FileExists)
                    continue;

                var path = await CopyScreenshotAsync(archive, item, pictureRoot, cancellationToken);
                copiedFiles.Add(path);
                imported.Add(item.Metadata with
                {
                    FilePath = path,
                    FileExists = true,
                });
            }

            await _export.ImportPreparedAsync(prepared.Data, async (connection, transaction) =>
            {
                await ArchiveScreenshotStore.ImportScreenshotsAsync(
                    connection, transaction, imported, cancellationToken);
                foreach (var item in screenshots)
                {
                    await ArchiveScreenshotStore.AddScreenshotTagsAsync(
                        connection, transaction, [item.Metadata.ScreenshotId],
                        ArchiveScreenshotStore.NormalizeTags(item.Tags), cancellationToken);
                }
            }, cancellationToken);
            return imported.Count;
        }
        catch
        {
            foreach (var path in copiedFiles)
            {
                try
                {
                    File.Delete(path);
                }
#pragma warning disable CA1031 // Every copied file must be attempted even if one cleanup fails.
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete imported screenshot {Path}; continuing rollback.", path);
                }
#pragma warning restore CA1031
            }
            throw;
        }
    }

    private static IReadOnlyList<ArchiveBundleFormat.BundleScreenshot> ResolveScreenshotIds(
        ArchiveBundleFormat.ArchiveBundleMetadata metadata, ExportService.PreparedImport prepared)
    {
        var legacyIds = (prepared.Data.LegacyAnimeRefs ?? []).Select(r => r.LocalId).ToHashSet();
        if (metadata.SchemaVersion == ArchiveBundleFormat.CurrentVersion
            && metadata.Screenshots.Any(s => s.Metadata.AnimeId is < 0 and var id && !legacyIds.Contains(id)))
            throw new InvalidDataException("截图的负数作品 ID 缺少旧条目引用登记。");

        return metadata.Screenshots.Select(item =>
            item.Metadata.AnimeId is > 0 and var id && prepared.WorkIds.TryGetValue(id, out var publicId)
                ? item with { Metadata = item.Metadata with { AnimeId = publicId } }
                : item).ToArray();
    }

    private static void ValidateScreenshots(
        IReadOnlyList<ArchiveBundleFormat.BundleScreenshot> screenshots,
        IReadOnlyDictionary<string, string> hashes,
        IReadOnlyDictionary<string, AnimeScreenshot> existing)
    {
        foreach (var item in screenshots)
        {
            if (!hashes.TryGetValue(item.ArchivePath, out var hash)
                || !string.Equals(
                    hash,
                    item.Metadata.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"截图 {item.Metadata.ScreenshotId} 的哈希清单不一致。");
            }

            if (existing.TryGetValue(
                    item.Metadata.ScreenshotId,
                    out var local)
                && !string.Equals(
                    local.Sha256,
                    item.Metadata.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"截图 {item.Metadata.ScreenshotId} 与本地记录冲突。");
            }
        }
    }

    private static async Task<string> CopyScreenshotAsync(
        ZipArchive archive, ArchiveBundleFormat.BundleScreenshot item, string pictureRoot, CancellationToken cancellationToken)
    {
        var localTime = item.Metadata.CapturedAt.ToLocalTime();
        var directory = Path.Combine(
            pictureRoot,
            localTime.ToString("yyyy"),
            localTime.ToString("MM"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(
            directory,
            $"{item.Metadata.ScreenshotId}.png");
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        var entry = ArchiveBundleFormat.GetRequiredEntry(archive, item.ArchivePath);
        try
        {
            await using (var input = entry.Open())
            await using (var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                await input.CopyToAsync(
                    output,
                    cancellationToken);
            }

            File.Move(temporaryPath, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }

        return path;
    }
}
