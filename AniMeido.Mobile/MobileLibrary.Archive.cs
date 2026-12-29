using System.Security.Cryptography;
using System.IO.Compression;
using AniMeido.Plugin.Base.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Mobile;

internal sealed partial class MobileLibrary
{
    internal string PictureRoot => Path.Combine(Path.GetDirectoryName(Database.DatabasePath)!, "archive-images");
    internal bool IsPrivatePicture(string path) => Path.IsPathFullyQualified(path)
        && Path.GetFullPath(path).StartsWith(PictureRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
        && Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase);

    internal static async Task CopyLimitedAsync(Stream input, Stream output, long limit)
    {
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await input.ReadAsync(buffer)) != 0)
        {
            if ((total += n) > limit) throw new InvalidDataException("文件过大。");
            await output.WriteAsync(buffer.AsMemory(0, n));
        }
    }

    internal async Task SaveSharedPngAsync(Stream png, int width, int height)
    {
        Directory.CreateDirectory(PictureRoot);
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(PictureRoot, id + ".png");
        try
        {
            string digest;
            await using (var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var hash = SHA256.Create())
            {
                await using var output = new CryptoStream(dest, hash, CryptoStreamMode.Write, true);
                await png.CopyToAsync(output);
                await output.FlushFinalBlockAsync();
                digest = Convert.ToHexString(hash.Hash!);
            }
            await Archive.InsertScreenshotAsync(new(id, path, digest, DateTimeOffset.Now, "", "", width, height,
                null, null, null, null, "", true));
        }
        catch { File.Delete(path); throw; }
    }
    internal const long MaxPortableBytes = 1024L << 20;
    internal sealed record PortableSummary(int Marks, int Archives, int Entries, int Plans, int Reminders, int Images,
        int WorkPreferences, bool HasHabits);

    private ArchiveBundleService PortableBundle() => new(new ExportService(Database), Archive,
        new BackupService(Database, _paths), NullLogger<ArchiveBundleService>.Instance, PictureRoot);

    internal Task ExportPortableAsync(string file) => Task.Run(async () =>
    {
        await PortableBundle().ExportAsync(file);
        // 不交付手机自身无法恢复的备份。
        await PreviewPortableAsync(file);
    });

    internal static Task<PortableSummary> PreviewPortableAsync(string file) => Task.Run(async () =>
    {
        if (new FileInfo(file).Length > MaxPortableBytes) throw new InvalidDataException("备份超过 1 GB。");
        using var zip = ZipFile.OpenRead(file);
        if (zip.Entries.Count > 10003) throw new InvalidDataException("图片过多。");
        long remaining = 2 * MaxPortableBytes;
        foreach (var item in zip.Entries)
        {
            var limit = item.FullName.StartsWith("screenshots/", StringComparison.Ordinal) ? 96L << 20 : 32L << 20;
            if (item.Length > limit || item.Length > remaining) throw new InvalidDataException("解压后的备份过大。");
            remaining -= item.Length;
        }
        var data = zip.GetEntry("data.json");
        if (data == null || zip.GetEntry("screenshots.json") == null || zip.GetEntry("sha256.txt") == null)
            throw new InvalidDataException("请选择 AniMeido 完整档案 ZIP。");
        using var input = data.Open();
        using var buffer = new MemoryStream();
        await CopyLimitedAsync(input, buffer, 32L << 20);
        var model = ExportService.Preview(System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length))
            ?? throw new InvalidDataException("不支持此备份格式。");
        int Rows(string name) => model.P4Tables?.GetValueOrDefault(name)?.Count ?? 0;
        return new PortableSummary(model.Tracking.Count, Rows("anime_archives"), Rows("archive_entries"), Rows("anime_plans"),
            Rows("plan_reminders"), zip.Entries.Count(e => e.FullName.StartsWith("screenshots/", StringComparison.Ordinal)),
            Rows("work_preferences"), Rows("preference_habits") > 0);
    });

    internal async Task RestorePortableAsync(string file)
    {
        await PreviewPortableAsync(file);
        await Task.Run(() => PortableBundle().ImportAsync(file));
    }
}
