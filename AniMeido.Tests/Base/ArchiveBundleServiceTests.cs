using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AniMeido.Tests;

public sealed class ArchiveBundleServiceTests : DbTestBase
{
    private string BundlePath => Path.Combine(Paths.RootDirectory, "archive.zip");
    private string Pictures => Path.Combine(Paths.RootDirectory, "imported");

    private ArchiveBundleService CreateService() => new(
        new ExportService(DbFactory), new ArchiveService(DbFactory), new BackupService(DbFactory, Paths),
        NullLogger<ArchiveBundleService>.Instance, Pictures);

    [Fact]
    public async Task Export_IncludesScreenshotBytesAndTagsWithMatchingManifest()
    {
        await RunProductionMigrationAsync();
        var screenshot = await SeedScreenshotAsync();
        await CreateService().ExportAsync(BundlePath);

        using var zip = ZipFile.OpenRead(BundlePath);
        await using var image = zip.GetEntry("screenshots/image.png")!.Open();
        using var copy = new MemoryStream();
        await image.CopyToAsync(copy);
        Assert.Equal(ImageBytes, copy.ToArray());
        using var manifest = new StreamReader(zip.GetEntry("sha256.txt")!.Open());
        Assert.Contains(screenshot.Sha256 + "  screenshots/image.png", await manifest.ReadToEndAsync());
        using var metadata = JsonDocument.Parse(zip.GetEntry("screenshots.json")!.Open());
        Assert.Equal("tag", metadata.RootElement.GetProperty("screenshots")[0].GetProperty("tags")[0].GetString());
        var snapshot = await new ExportService(DbFactory).ExportBundleSnapshotAsync(CancellationToken.None);
        Assert.Equal("image", Assert.Single(snapshot.Screenshots).ScreenshotId);
        Assert.Equal(["tag"], snapshot.Tags["image"]);
    }

    [Fact]
    public async Task Import_ReusesMatchingOriginalAndMergesTagsWithoutReplacingLocalNotes()
    {
        await RunProductionMigrationAsync();
        var screenshot = await SeedScreenshotAsync();
        var service = CreateService();
        await service.ExportAsync(BundlePath);
        var archive = new ArchiveService(DbFactory);
        await archive.RemoveScreenshotTagAsync("image", "tag");
        await archive.AddScreenshotTagsAsync(["image"], ["local"]);
        await archive.UpdateScreenshotMetadataAsync("image", null, null, 3, "本机备注");

        Assert.Equal(0, await service.ImportAsync(BundlePath));

        var retained = Assert.Single(await archive.GetScreenshotsAsync());
        Assert.Equal(screenshot.FilePath, retained.FilePath);
        Assert.Equal("本机备注", retained.ContextNote);
        Assert.Equal(3, retained.EpisodeNumber);
        Assert.Equal(["local", "tag"], (await archive.GetScreenshotTagsAsync("image")).Order());
        Assert.False(Directory.Exists(Pictures));
    }

    [Fact]
    public async Task Import_RejectsConflictingLocalOriginalBeforeMakingABackup()
    {
        await RunProductionMigrationAsync();
        var original = await SeedScreenshotAsync();
        await CreateService().ExportAsync(BundlePath);
        var archive = new ArchiveService(DbFactory);
        await archive.DeleteScreenshotRecordAsync("image");
        var local = original with { Sha256 = new string('F', 64), ContextNote = "本机原图" };
        await archive.InsertScreenshotAsync(local);

        await AssertRejectedAsync("与本地记录冲突");
        Assert.Equal("本机原图", Assert.Single(await archive.GetScreenshotsAsync()).ContextNote);
    }

    [Theory]
    [InlineData("short  data.json", "清单格式无效")]
    [InlineData("{nonHex}  data.json", "清单格式无效")]
    [InlineData("{hash}  data.json\n{hash}  data.json", "重复路径")]
    [InlineData("{hash}  data.json", "缺少 screenshots.json")]
    [InlineData("{hash}  data.json\n{hash}  screenshots.json\n{hash}  absent", "文件列表不一致")]
    [InlineData("{hash}  data.json\n{hash}  screenshots.json", "data.json 已损坏")]
    public async Task Import_RejectsMalformedOrInconsistentManifest(string manifest, string error)
    {
        await RunProductionMigrationAsync();
        WriteBundle("{}", "{}", manifest
            .Replace("{hash}", new string('A', 64), StringComparison.Ordinal)
            .Replace("{nonHex}", new string('Z', 64), StringComparison.Ordinal));
        await AssertRejectedAsync(error);
    }

    [Theory]
    [InlineData("data.json", "ZIP 包含重复路径")]
    [InlineData("../outside", "ZIP 包含不安全路径")]
    public async Task Import_RejectsAmbiguousZipEntriesBeforeReadingTheManifest(string path, string error)
    {
        await RunProductionMigrationAsync();
        using (var zip = ZipFile.Open(BundlePath, ZipArchiveMode.Create))
        {
            WriteEntry(zip, "data.json", "{}");
            WriteEntry(zip, path, "{}");
        }
        await AssertRejectedAsync(error);
    }

    [Theory]
    [InlineData(3, "不支持此完整档案版本")]
    [InlineData(1, "ID 空间版本不一致")]
    public async Task Import_RejectsUnsupportedOrMismatchedSchema(int schemaVersion, string error)
    {
        await RunProductionMigrationAsync();
        await WriteMetadataAsync(schemaVersion, []);
        await AssertRejectedAsync(error);
    }

    [Theory]
    [InlineData("../outside", "screenshots/../outside.png", "不安全 ID")]
    [InlineData("image", "screenshots/other.png", "归档路径无效")]
    [InlineData("image", "screenshots/image.png", "哈希清单不一致")]
    public async Task Import_RequiresAnUnambiguousScreenshotEntry(string id, string path, string error)
    {
        await RunProductionMigrationAsync();
        await WriteMetadataAsync(2, [Shot(id, path)]);
        await AssertRejectedAsync(error);
    }

    [Fact]
    public async Task Import_RejectsDuplicateScreenshotIds()
    {
        await RunProductionMigrationAsync();
        await WriteMetadataAsync(2, [Shot(), Shot()]);
        await AssertRejectedAsync("重复 ID");
    }

    [Fact]
    public async Task Import_RejectsIncompleteScreenshotRecords()
    {
        await RunProductionMigrationAsync();
        await WriteMetadataAsync(2, [new { tags = Array.Empty<string>() }]);
        await AssertRejectedAsync("截图记录不完整");
    }

    [Fact]
    public async Task Import_RejectsInvalidScreenshotDigest()
    {
        await RunProductionMigrationAsync();
        await WriteMetadataAsync(2, [Shot(digest: "invalid")]);
        await AssertRejectedAsync("SHA-256 无效");
    }

    [Fact]
    public async Task Import_RejectsUnregisteredLegacyScreenshotIds()
    {
        await RunProductionMigrationAsync();
        await WriteMetadataAsync(2, [Shot(animeId: -2)]);
        await AssertRejectedAsync("缺少旧条目引用登记");
    }

    private static readonly byte[] ImageBytes = [1, 2, 3, 4, 5, 6];

    private async Task<AnimeScreenshot> SeedScreenshotAsync()
    {
        var path = Path.Combine(Paths.RootDirectory, "image.png");
        await File.WriteAllBytesAsync(path, ImageBytes);
        var screenshot = new AnimeScreenshot(
            "image", path, Convert.ToHexString(SHA256.HashData(ImageBytes)), DateTimeOffset.UtcNow,
            "window", "process", 1, 1, null, null, null, null, "note", true);
        var archive = new ArchiveService(DbFactory);
        await archive.InsertScreenshotAsync(screenshot);
        await archive.AddScreenshotTagsAsync(["image"], ["tag"]);
        return screenshot;
    }

    private async Task AssertRejectedAsync(string error)
    {
        // 建库迁移本身可能已经生成备份。只检查这次被拒绝的导入没有生成或替换备份。
        var before = Backups();
        var archive = new ArchiveService(DbFactory);
        var records = await archive.GetScreenshotsAsync();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => CreateService().ImportAsync(BundlePath));
        Assert.Contains(error, exception.Message);
        Assert.False(Directory.Exists(Pictures));
        Assert.Equal(before, Backups());
        Assert.Equal(records, await archive.GetScreenshotsAsync());

        (string File, DateTime Written)[] Backups() => Directory.Exists(Paths.BackupDirectory)
            ? Directory.EnumerateFiles(Paths.BackupDirectory, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(path => (path, File.GetLastWriteTimeUtc(path)))
                .ToArray()
            : [];
    }

    private static object Shot(string id = "image", string path = "screenshots/image.png", string? digest = null, int? animeId = null)
        => new
        {
            metadata = new { screenshotId = id, sha256 = digest ?? new string('A', 64), animeId },
            archivePath = path,
            tags = Array.Empty<string>(),
        };

    private async Task WriteMetadataAsync(int schemaVersion, object[] screenshots)
    {
        var data = await new ExportService(DbFactory).ExportAsync();
        var metadata = JsonSerializer.Serialize(new { schemaVersion, exportedAt = DateTimeOffset.UtcNow, screenshots });
        WriteBundle(data, metadata, $"{Hash(data)}  data.json\n{Hash(metadata)}  screenshots.json\n");
    }

    private void WriteBundle(string data, string metadata, string manifest)
    {
        using var zip = ZipFile.Open(BundlePath, ZipArchiveMode.Create);
        WriteEntry(zip, "data.json", data);
        WriteEntry(zip, "screenshots.json", metadata);
        WriteEntry(zip, "sha256.txt", manifest);
    }

    private static void WriteEntry(
        ZipArchive archive,
        string path,
        string content)
    {
        var entry = archive.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private static string Hash(string content)
        => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(content)));
}
