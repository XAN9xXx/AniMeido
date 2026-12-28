using System.Text;

namespace AniMeido.Plugin.Base.Services;

internal sealed record FeedbackAttachment(string Name, byte[] Data)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly UnicodeEncoding Utf16Le = new(false, true, true), Utf16Be = new(true, true, true);
    internal static IReadOnlyList<string> ImageExtensions { get; } = [".png", ".jpg", ".jpeg", ".jfif", ".webp", ".gif", ".bmp", ".tif", ".tiff"];

    internal string ReadLog()
    {
        ReadOnlySpan<byte> bytes = Data;
        if (bytes.StartsWith(Utf16Le.Preamble)) return Utf16Le.GetString(bytes[2..]);
        if (bytes.StartsWith(Utf16Be.Preamble)) return Utf16Be.GetString(bytes[2..]);
        return Utf8.GetString(bytes.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf]) ? bytes[3..] : bytes);
    }

    private static bool IsImage(string ext, ReadOnlySpan<byte> data) => ext switch
    {
        ".png" => data.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]),
        ".jpg" or ".jpeg" or ".jfif" => data.StartsWith((ReadOnlySpan<byte>)[255, 216, 255]),
        ".gif" => data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8),
        ".webp" => data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8),
        ".bmp" => data.StartsWith("BM"u8),
        ".tif" or ".tiff" => data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8),
        _ => false
    };

    internal static async Task<FeedbackAttachment> ReadAsync(string path, bool log)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (log && ImageExtensions.Contains(ext))
            throw new InvalidDataException("请选择文本日志。");
        await using var stream = File.OpenRead(path);
        var limit = log ? 64 * 1024 : 2 * 1024 * 1024;
        if (stream.Length == 0 || stream.Length > limit)
            throw new InvalidDataException(log ? "请选择非空且不超过 64 KiB 的日志。" : "请选择非空且不超过 2 MiB 的截图。");
        var data = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(data);
        var file = new FeedbackAttachment(Path.GetFileName(path), data);
        if (log)
        {
            try
            {
                if (file.ReadLog().Any(c => c < ' ' && c is not ('\r' or '\n' or '\t' or '\x1b')))
                    throw new InvalidDataException("请选择文本日志。");
            }
            catch (DecoderFallbackException e) { throw new InvalidDataException("日志需使用 UTF-8 或带字节序标记的 UTF-16 编码。", e); }
        }
        else if (!IsImage(ext, data))
            throw new InvalidDataException("文件内容与所选图片格式不符。");
        return file;
    }
}

internal sealed record FeedbackSubmission(Guid RequestId, string Category, string Description, FeedbackAttachment[] Attachments)
{
    internal static FeedbackSubmission Review(FeedbackSubmission? previous, string category, string description,
        FeedbackAttachment? image, FeedbackAttachment? log)
    {
        var files = new[] { image, log }.OfType<FeedbackAttachment>().ToArray();
        // 返回修改但没有更改内容时，保留原请求编号，回执丢失也不会重收一份。
        if (previous is not null && previous.Category == category && previous.Description == description
            && previous.Attachments.SequenceEqual(files))
            return previous;

        return new(Guid.NewGuid(), category, description, files);
    }
}
