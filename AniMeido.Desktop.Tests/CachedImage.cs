using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Xunit;

namespace AniMeido.Desktop.Tests;

internal sealed class CachedImage : IDisposable, IAsyncDisposable
{
    private static int _nextId = 1_000_000;

    private readonly bool _avatar;
    private readonly int _id = Interlocked.Increment(ref _nextId);
    private readonly string _url = $"https://example.invalid/{Guid.NewGuid():N}.jpg";
    private readonly int _pixelWidth;
    private readonly int _pixelHeight;
    internal int Id => _id;
    internal string Url => _url;
    internal string Path { get; }
    internal CachedImage(bool avatar, int pixelWidth = 1200, int pixelHeight = 1800, bool ready = true)
    {
        _avatar = avatar;
        _pixelWidth = pixelWidth;
        _pixelHeight = pixelHeight;
        Path = avatar ? ImageCacheHelper.GetAvatarLocalPath(_url) : ImageCacheHelper.GetLocalPath(_id);
        if (ready) WriteImage();
    }
    // 只用于交互前的基准帧，不能在过程中重试，否则会漏掉闪白帧。
    internal static async Task<int> WaitForBlueAreaAsync(FrameworkElement target, int threshold, string style)
    {
        var pixels = await BluePixelsAsync(target);
        for (var i = 0; pixels <= threshold && i < 8; ++i)
        {
            await Task.Delay(16);
            pixels = await BluePixelsAsync(target);
        }
        Assert.True(pixels > threshold,
            $"{style} 初始封面面积 {pixels}，应大于 {threshold}，画面 {target.ActualWidth} × {target.ActualHeight}");
        return pixels;
    }

    // 用缓存夹具实际绘出的深蓝色面积检查中间帧。Source 和解码宽度都有值时，画面仍可能是空的。
    internal static async Task<int> BluePixelsAsync(FrameworkElement target)
    {
        using var snapshot = new RenderTargetBitmap();
        await snapshot.RenderAsync(target);
        var pixels = (await snapshot.GetPixelsAsync()).ToArray();
        var count = 0;
        for (var i = 0; i < pixels.Length; i += 4)
            if (pixels[i] - pixels[i + 2] > 70 && pixels[i + 3] > 128) ++count;
        return count;
    }

    internal void WriteImage()
    {
        using var pixels = new SKBitmap(_pixelWidth, _pixelHeight);
        pixels.Erase(SKColors.DarkBlue);
        using var encoded = pixels.Encode(SKEncodedImageFormat.Jpeg, 90);
        using var file = File.Create(Path);
        encoded.SaveTo(file);
    }
    internal void Configure(Image image)
    {
        if (_avatar) ManagedImageLoader.ConfigureAvatar(image, _url, image.Width);
        else ManagedImageLoader.ConfigureCover(image, _id, _url, image.Width);
    }
    public void Dispose() => File.Delete(Path);

    // 有些场景刻意在解码中撤下图片。只在 Windows 读句柄尚未释放时让出 UI 线程，持续占用仍报错。
    public async ValueTask DisposeAsync()
    {
        const int sharingViolation = unchecked((int)0x80070020);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            try { Dispose(); return; }
            catch (IOException error) when (error.HResult == sharingViolation
                && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1))
            {
                await Task.Delay(16);
            }
        }
    }
}
