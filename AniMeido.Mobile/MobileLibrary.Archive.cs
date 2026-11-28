using System.Security.Cryptography;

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
}
