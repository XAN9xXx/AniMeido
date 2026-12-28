using System.Text;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class FeedbackAttachmentTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("AniMeido-feedback-");

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public async Task PreviewDecodesTheLogButKeepsTheSelectedBytesAndOnlyTheFileName(string format)
    {
        const string message = "合成日志\t第一行\r\n\u001b[31m第二行";
        var encoding = format switch
        {
            "utf-16le" => Encoding.Unicode,
            "utf-16be" => Encoding.BigEndianUnicode,
            "utf-8-bom" => Encoding.UTF8,
            _ => new UTF8Encoding(false),
        };
        byte[] data = [.. encoding.GetPreamble(), .. encoding.GetBytes(message)];

        var file = await SelectAsync("trace.log.1", data, log: true);

        Assert.Equal("trace.log.1", file.Name);
        Assert.Equal(data, file.Data);
        Assert.Equal(message, file.ReadLog());
    }

    [Fact]
    public async Task LogSizeLimitCountsEncodedBytesNotCharacters()
    {
        var data = Encoding.UTF8.GetBytes(new string('界', 21845) + "\n");
        var accepted = await SelectAsync("limit.log", data, log: true);
        Assert.Equal(64 * 1024, accepted.Data.Length);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SelectAsync("over.log", [.. data, 10], log: true));
    }

    [Theory]
    [InlineData("empty.log", "")]
    [InlineData("text.log", "a\0b")]
    [InlineData("photo.PNG", "ordinary text")]
    public async Task EmptyLogsBinaryDataAndPicturesAreNotOfferedAsText(string name, string text)
        => await Assert.ThrowsAsync<InvalidDataException>(() =>
            SelectAsync(name, Encoding.UTF8.GetBytes(text), log: true));

    [Fact]
    public async Task InvalidEncodingIsNotSilentlyReplacedInThePreview()
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            SelectAsync("broken.log", [0xC3, 0x28], log: true));
        Assert.IsType<DecoderFallbackException>(error.InnerException);
    }

    [Fact]
    public async Task ScreenshotSelectionRequiresAMatchingFormatAndRespectsTheSizeLimit()
    {
        var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==");
        var image = await SelectAsync("capture.GIF", gif, log: false);
        Assert.Equal(gif, image.Data);

        await Assert.ThrowsAsync<InvalidDataException>(() => SelectAsync("renamed.png", gif, log: false));
        await Assert.ThrowsAsync<InvalidDataException>(() => SelectAsync("audio.webp", "RIFF1234WAVE"u8.ToArray(), log: false));
        var oversized = new byte[2 * 1024 * 1024 + 1];
        gif.CopyTo(oversized, 0);
        await Assert.ThrowsAsync<InvalidDataException>(() => SelectAsync("large.gif", oversized, log: false));
    }

    private async Task<FeedbackAttachment> SelectAsync(string name, byte[] contents, bool log)
    {
        var path = Path.Combine(_root.FullName, name);
        await File.WriteAllBytesAsync(path, contents);
        return await FeedbackAttachment.ReadAsync(path, log);
    }
}
