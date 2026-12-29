using System.Security.Cryptography;
using System.Text;

namespace AniMeido.Plugin.Base.Services;

internal readonly record struct ImageCacheKey(string Category, string Value)
{
    public static ImageCacheKey Cover(int animeId) => new("cover", animeId.ToString());

    public static ImageCacheKey Avatar(string url) => new("avatar", NormalizeUrl(url));

    private static string NormalizeUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url.Trim();

        return uri.GetComponents(
            UriComponents.SchemeAndServer | UriComponents.PathAndQuery,
            UriFormat.UriEscaped);
    }
}

internal sealed class ImageFileCache
{
    internal const long MaxImageBytes = 5 * 1024 * 1024;
    private readonly string _root;

    internal ImageFileCache(string root)
    {
        _root = root;
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "avatars"));
    }

    internal string GetLocalPath(ImageCacheKey key) => key.Category switch
    {
        "cover" => Path.Combine(_root, $"{key.Value}.jpg"),
        "avatar" => Path.Combine(
            _root,
            "avatars",
            $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.Value)))}.img"),
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    internal bool HasLocalCache(ImageCacheKey key)
    {
        var path = GetLocalPath(key);
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    internal void Remove(ImageCacheKey key) => TryDelete(GetLocalPath(key));

    internal void Clear()
    {
        foreach (var path in EnumerateCacheFiles())
            TryDelete(path);
    }

    internal (int Count, double SizeMB) GetCacheStats()
    {
        long bytes = 0;
        int count = 0;
        foreach (var path in EnumerateCacheFiles())
        {
            try
            {
                bytes += new FileInfo(path).Length;
                count++;
            }
            catch (IOException)
            {
            }
        }
        return (count, bytes / 1024d / 1024d);
    }

    internal async Task EvictIfNeededAsync(long maxBytes)
    {
        var files = EnumerateCacheFiles()
            .Select(path => new FileInfo(path))
            .Where(info => info.Exists)
            .OrderBy(info => info.LastWriteTimeUtc)
            .ToArray();
        var totalBytes = files.Sum(info => info.Length);
        if (totalBytes <= maxBytes)
            return;

        var targetBytes = (long)(maxBytes * 0.8);
        foreach (var info in files)
        {
            if (totalBytes <= targetBytes)
                break;
            try
            {
                File.Delete(info.FullName);
                totalBytes -= info.Length;
            }
            catch (IOException)
            {
            }
            await Task.Yield();
        }
    }

    private IEnumerable<string> EnumerateCacheFiles()
    {
        if (!Directory.Exists(_root))
            return [];
        return Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetFileName(path).Contains(".tmp.", StringComparison.Ordinal));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    internal PendingWrite BeginWrite(ImageCacheKey key)
    {
        var path = GetLocalPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new PendingWrite(path);
    }

    // 写完并关闭临时文件后，协调器还要检查是否已经清空过缓存。未发布的文件一律回收。
    internal sealed class PendingWrite(string path) : IDisposable
    {
        private const int BufferSize = 81920;
        private readonly string _temporaryPath = $"{path}.tmp.{Guid.NewGuid():N}";

        internal async Task<bool> CopyFromAsync(Stream source, CancellationToken cancellationToken)
        {
            await using var destination = new FileStream(
                _temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[BufferSize];
            long totalRead = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                totalRead += read;
                if (totalRead > MaxImageBytes)
                    return false;
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            return totalRead > 0;
        }

        internal void Publish() => File.Move(_temporaryPath, path, overwrite: true);

        public void Dispose() => TryDelete(_temporaryPath);
    }
}
