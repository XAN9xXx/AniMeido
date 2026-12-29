using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Reflection;
using Xunit;

namespace AniMeido.Desktop.Tests;

// Uno 卸载后可能保留占位尺寸和 Source。像素是否还在要看实际解码表面，不能靠 PixelWidth 判断。
internal static class UnoImageProbe
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static object Data(BitmapSource source)
        => typeof(ImageSource).GetField("_imageData", Flags)!.GetValue(source)!;

    internal static object? Surface(BitmapSource source)
    {
        var data = Data(source);
        return data.GetType().GetProperty("CompositionSurface", Flags)!.GetValue(data);
    }

    internal static object? Surface(Image image)
        => image.Source is BitmapSource source ? Surface(source) : null;

    internal static long SurfaceBytes(object? surface)
        => surface is null ? 0 : (long)surface.GetType().GetProperty("DecodedByteCount", Flags)!.GetValue(surface)!;

    internal static long DecodedBytes(BitmapSource source) => SurfaceBytes(Surface(source));

    internal static int Subscribers(BitmapSource source)
    {
        var list = typeof(ImageSource).GetField("_subscriptions", Flags)!.GetValue(source)!;
        return (int)list.GetType().GetProperty("Count", Flags)!.GetValue(list)!;
    }

    internal static string Describe(BitmapSource source)
    {
        var data = Data(source);
        var shared = data.GetType().GetProperty("IsShared", Flags)!.GetValue(data);
        var pending = typeof(ImageSource).GetField("_pendingRelease", Flags)!.GetValue(source);
        return $"shared={shared}; subscriptions={Subscribers(source)}; pendingRelease={pending is not null}";
    }

    internal static int RootSubscriptions(XamlRoot root, Image? image = null)
        => (typeof(XamlRoot).GetField("Changed", Flags)!.GetValue(root) as Delegate)?.GetInvocationList().Count(handler =>
            handler.Target is { } target && target.GetType().DeclaringType == typeof(ManagedImageLoader)
                && (image is null || ReferenceEquals(target.GetType().GetField("_image", Flags)!.GetValue(target), image))) ?? 0;

    internal static async Task<BitmapImage> WaitForBitmapAsync(Image image, int? decodeWidth = null)
    {
        await UnoVisualEvidence.WaitForLoadAsync(() => image.Source is BitmapImage { PixelWidth: > 0 } bitmap
            && bitmap.UriSource != ImageCacheHelper.PlaceholderUri
            && (decodeWidth is null || bitmap.DecodePixelWidth == decodeWidth)
            && DecodedBytes(bitmap) > 0);
        return Assert.IsType<BitmapImage>(image.Source);
    }
}

// 只弱引用被观察的对象，避免测试本身延长图片寿命。多个来源可能共享同一块像素。
internal sealed class DecodedImageTrace
{
    private readonly List<WeakReference<BitmapSource>> _sources = [];
    private readonly List<WeakReference<object>> _surfaces = [];
    internal int SeenSurfaces => _surfaces.Count;

    internal void Observe(IEnumerable<Image> images)
    {
        foreach (var image in images)
        {
            var source = Assert.IsAssignableFrom<BitmapSource>(image.Source);
            _sources.Add(new(source));
            var surface = UnoImageProbe.Surface(source);
            Assert.NotNull(surface);
            if (!_surfaces.Any(reference => reference.TryGetTarget(out var known) && ReferenceEquals(known, surface)))
                _surfaces.Add(new(surface));
        }
    }

    internal (int Count, long Bytes, long SourceBytes, int Subscriptions) Sample()
    {
        long bytes = 0, sourceBytes = 0;
        int count = 0, subscriptions = 0;
        foreach (var reference in _surfaces)
        {
            if (!reference.TryGetTarget(out var surface)) continue;
            var size = UnoImageProbe.SurfaceBytes(surface);
            if (size <= 0) continue;
            ++count;
            bytes += size;
        }
        foreach (var reference in _sources)
        {
            if (!reference.TryGetTarget(out var source)) continue;
            sourceBytes += UnoImageProbe.DecodedBytes(source);
            subscriptions += UnoImageProbe.Subscribers(source);
        }
        return (count, bytes, sourceBytes, subscriptions);
    }
}
