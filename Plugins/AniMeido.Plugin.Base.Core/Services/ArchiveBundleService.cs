using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

public sealed class ArchiveBundleService
{
    private const int BundleSchemaVersion = 2;
    private const int RollbackRetryBudgetMilliseconds = 2000;
    private const int RollbackRetryDelayMilliseconds = 100;
    private const int RollbackMaxAttempts = 21;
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
            var bundleScreenshots = snapshot.Screenshots
                .Where(item => item.FileExists)
                .Select(item => new BundleScreenshot(
                    item, $"screenshots/{item.ScreenshotId}.png", snapshot.Tags.GetValueOrDefault(item.ScreenshotId) ?? []))
                .ToArray();
            var metadata = new ArchiveBundleMetadata(
                BundleSchemaVersion,
                DateTimeOffset.UtcNow,
                bundleScreenshots);
            var baseJson = snapshot.DataJson;
            var metadataJson = JsonSerializer.Serialize(
                metadata,
                JsonOptions);
            var hashes = new SortedDictionary<string, string>(
                StringComparer.Ordinal);

            await using (var file = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None))
            {
                using var archive = new ZipArchive(
                    file,
                    ZipArchiveMode.Create,
                    leaveOpen: true);
                hashes["data.json"] = await WriteTextEntryAsync(
                    archive,
                    "data.json",
                    baseJson,
                    cancellationToken);
                hashes["screenshots.json"] = await WriteTextEntryAsync(
                    archive,
                    "screenshots.json",
                    metadataJson,
                    cancellationToken);
                foreach (var screenshot in metadata.Screenshots)
                {
                    var entry = archive.CreateEntry(
                        screenshot.ArchivePath,
                        CompressionLevel.Optimal);
                    using var hash = SHA256.Create();
                    await using var input = File.OpenRead(screenshot.Metadata.FilePath);
                    await using var output = entry.Open();
                    await using var hashingOutput = new CryptoStream(output, hash, CryptoStreamMode.Write, leaveOpen: true);
                    await input.CopyToAsync(hashingOutput, cancellationToken);
                    await hashingOutput.FlushFinalBlockAsync(cancellationToken);
                    hashes[screenshot.ArchivePath] = Convert.ToHexString(hash.Hash!);
                }

                var manifest = string.Join(
                    '\n',
                    hashes.Select(pair =>
                        $"{pair.Value}  {pair.Key}")) + "\n";
                _ = await WriteTextEntryAsync(
                    archive,
                    "sha256.txt",
                    manifest,
                    cancellationToken);
            }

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

    // 独占资格覆盖备份、导入和恢复；回滚失败保留备份并停止后续修改。
    public async Task<int> ImportAsync(
        string bundlePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bundlePath);
        using var archive = ZipFile.OpenRead(bundlePath);
        ValidateEntryPaths(archive);
        var hashes = await ReadAndValidateManifestAsync(
            archive,
            cancellationToken);
        var dataJson = await ReadTextEntryAsync(
            archive,
            "data.json",
            cancellationToken);
        var metadataJson = await ReadTextEntryAsync(
            archive,
            "screenshots.json",
            cancellationToken);
        var metadata = JsonSerializer.Deserialize<ArchiveBundleMetadata>(
            metadataJson,
            JsonOptions)
            ?? throw new InvalidDataException("截图元数据无效。");
        if (metadata.SchemaVersion is not (1 or BundleSchemaVersion))
        {
            throw new InvalidDataException("不支持此完整档案版本。");
        }
        ValidateBundleMetadata(metadata);

        using var operation = _archive.Access.BeginExclusive();
        await operation.WaitForDrainAsync(cancellationToken);

        var preview = ExportService.Preview(dataJson)
            ?? throw new InvalidDataException("基础 JSON 数据无效。");
        if ((metadata.SchemaVersion == 1) != (preview.SchemaVersion <= 5))
            throw new InvalidDataException("完整档案与基础 JSON 的 ID 空间版本不一致。");
        var prepared = await _export.PrepareImportAsync(dataJson, metadata.Screenshots.Select(s => s.Metadata), cancellationToken);
        var legacyIds = (prepared.Data.LegacyAnimeRefs ?? []).Select(r => r.LocalId).ToHashSet();
        if (metadata.SchemaVersion == BundleSchemaVersion
            && metadata.Screenshots.Any(s => s.Metadata.AnimeId is < 0 and var id && !legacyIds.Contains(id)))
            throw new InvalidDataException("截图的负数作品 ID 缺少旧条目引用登记。");
        metadata = metadata with { Screenshots = metadata.Screenshots.Select(s => s with
        {
            Metadata = s.Metadata.AnimeId is > 0 and var id && prepared.WorkIds.TryGetValue(id, out var publicId)
                ? s.Metadata with { AnimeId = publicId } : s.Metadata,
        }).ToList() };
        dataJson = JsonSerializer.Serialize(prepared.Data, JsonOptions);
        var pictureRoot = _pictureRoot ?? (await _archive.GetScreenshotSettingsAsync(cancellationToken)).RootDirectory;
        var existing = (await _archive.GetScreenshotsAsync(
            cancellationToken: cancellationToken)).ToDictionary(
                item => item.ScreenshotId,
                StringComparer.Ordinal);
        foreach (var item in metadata.Screenshots)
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

        var backupPath = await _backup.BackupAsync();
        var copiedFiles = new List<string>();
        try
        {
            await _export.ImportAsync(dataJson);
            var imported = new List<AnimeScreenshot>();
            foreach (var item in metadata.Screenshots)
            {
                if (existing.TryGetValue(
                        item.Metadata.ScreenshotId,
                        out var local)
                    && local.FileExists)
                {
                    continue;
                }

                var localTime = item.Metadata.CapturedAt.ToLocalTime();
                var directory = Path.Combine(
                    pictureRoot,
                    localTime.ToString("yyyy"),
                    localTime.ToString("MM"));
                Directory.CreateDirectory(directory);
                var path = Path.Combine(
                    directory,
                    $"{item.Metadata.ScreenshotId}.png");
                var temporaryPath = path + ".tmp";
                var entry = GetRequiredEntry(archive, item.ArchivePath);
                try
                {
                    await using (var input = entry.Open())
                    await using (var output = new FileStream(
                        temporaryPath,
                        FileMode.Create,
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

                copiedFiles.Add(path);
                imported.Add(item.Metadata with
                {
                    FilePath = path,
                    FileExists = true,
                });
            }

            await _archive.ImportScreenshotsAsync(
                imported,
                cancellationToken);
            foreach (var item in metadata.Screenshots)
            {
                await _archive.AddScreenshotTagsAsync(
                    [item.Metadata.ScreenshotId],
                    item.Tags,
                    cancellationToken);
            }
            return imported.Count;
        }
        catch (Exception importException)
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
            try
            {
                await RetryRollbackAsync(backupPath);
            }
            catch (Exception rollbackException)
            {
                operation.MarkRecoveryFailed();
                _logger.LogError(rollbackException, "Archive bundle import rollback failed for {BackupPath}.", backupPath);
                throw new ArchiveBundleRollbackException(backupPath, importException, rollbackException);
            }
            throw;
        }
    }

    private async Task RetryRollbackAsync(string backupPath)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // 用户取消也必须执行回滚；不复用已经取消的导入 token。
                await _backup.RestoreAsync(backupPath, CancellationToken.None);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or SqliteException { SqliteErrorCode: 5 or 6 or 10 or 14 })
            {
                var remaining = RollbackRetryBudgetMilliseconds - elapsed.ElapsedMilliseconds;
                if (attempt == RollbackMaxAttempts || remaining <= 0)
                {
                    throw;
                }
                await Task.Delay((int)Math.Min(RollbackRetryDelayMilliseconds, remaining));
            }
        }
    }

    private static async Task<string> WriteTextEntryAsync(
        ZipArchive archive,
        string path,
        string text,
        CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await stream.WriteAsync(bytes, cancellationToken);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static async Task<string> ReadTextEntryAsync(
        ZipArchive archive,
        string path,
        CancellationToken cancellationToken)
    {
        var entry = GetRequiredEntry(archive, path);
        await using var stream = entry.Open();
        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private static async Task<IReadOnlyDictionary<string, string>>
        ReadAndValidateManifestAsync(
            ZipArchive archive,
            CancellationToken cancellationToken)
    {
        var manifest = await ReadTextEntryAsync(
            archive,
            "sha256.txt",
            cancellationToken);
        var hashes = new Dictionary<string, string>(
            StringComparer.Ordinal);
        foreach (var line in manifest.Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf("  ", StringComparison.Ordinal);
            if (separator != 64)
            {
                throw new InvalidDataException("SHA-256 清单格式无效。");
            }

            var hash = line[..separator];
            var path = line[(separator + 2)..];
            if (!hash.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("SHA-256 清单格式无效。");
            }

            if (!hashes.TryAdd(path, hash))
            {
                throw new InvalidDataException(
                    $"SHA-256 清单包含重复路径：{path}");
            }
        }

        foreach (var requiredPath in new[] { "data.json", "screenshots.json" })
        {
            if (!hashes.ContainsKey(requiredPath))
            {
                throw new InvalidDataException(
                    $"SHA-256 清单缺少 {requiredPath}。");
            }
        }

        var archivedPaths = archive.Entries
            .Where(entry => !string.Equals(
                entry.FullName,
                "sha256.txt",
                StringComparison.Ordinal))
            .Select(entry => entry.FullName)
            .ToHashSet(StringComparer.Ordinal);
        if (!archivedPaths.SetEquals(hashes.Keys))
        {
            throw new InvalidDataException(
                "SHA-256 清单与 ZIP 文件列表不一致。");
        }

        foreach (var pair in hashes)
        {
            var entry = GetRequiredEntry(archive, pair.Key);
            await using var stream = entry.Open();
            var actual = Convert.ToHexString(
                await SHA256.HashDataAsync(stream, cancellationToken));
            if (!string.Equals(
                actual,
                pair.Value,
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"档案文件 {pair.Key} 已损坏。");
            }
        }

        return hashes;
    }

    private static void ValidateEntryPaths(ZipArchive archive)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            if (path.StartsWith("/", StringComparison.Ordinal)
                || Path.IsPathRooted(path)
                || path.Split('/').Any(part => part == ".."))
            {
                throw new InvalidDataException(
                    $"ZIP 包含不安全路径：{entry.FullName}");
            }

            if (!paths.Add(entry.FullName))
            {
                throw new InvalidDataException(
                    $"ZIP 包含重复路径：{entry.FullName}");
            }
        }
    }

    private static void ValidateBundleMetadata(
        ArchiveBundleMetadata metadata)
    {
        if (metadata.Screenshots is null || metadata.Screenshots.Any(s => s?.Metadata is null
            || s.Tags is null || s.Tags.Any(t => t is null)))
            throw new InvalidDataException("截图记录不完整。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var archivePaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in metadata.Screenshots)
        {
            var id = item.Metadata.ScreenshotId;
            if (string.IsNullOrWhiteSpace(id)
                || id is "." or ".."
                || !string.Equals(
                    id,
                    Path.GetFileName(id),
                    StringComparison.Ordinal)
                || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new InvalidDataException("截图元数据包含不安全 ID。");
            }

            if (!ids.Add(id))
            {
                throw new InvalidDataException("截图元数据包含重复 ID。");
            }

            var expectedPath = $"screenshots/{id}.png";
            if (!string.Equals(
                    item.ArchivePath,
                    expectedPath,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"截图 {id} 的归档路径无效。");
            }

            if (!archivePaths.Add(item.ArchivePath))
            {
                throw new InvalidDataException("截图元数据包含重复归档路径。");
            }

            if (item.Metadata.Sha256?.Length != 64
                || !item.Metadata.Sha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException(
                    $"截图 {id} 的 SHA-256 无效。");
            }
        }
    }

    private static ZipArchiveEntry GetRequiredEntry(
        ZipArchive archive,
        string path)
        => archive.GetEntry(path)
            ?? throw new InvalidDataException($"ZIP 缺少 {path}。");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // 档案包只保存原始字段，不读取可重算的展示属性。
        IgnoreReadOnlyProperties = true,
        WriteIndented = true,
    };

    private sealed record ArchiveBundleMetadata(
        int SchemaVersion,
        DateTimeOffset ExportedAt,
        IReadOnlyList<BundleScreenshot> Screenshots);

    private sealed record BundleScreenshot(
        AnimeScreenshot Metadata,
        string ArchivePath,
        IReadOnlyList<string> Tags);
}
