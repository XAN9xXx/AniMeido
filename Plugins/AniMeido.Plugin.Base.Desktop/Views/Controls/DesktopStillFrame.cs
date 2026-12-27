using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using System.Runtime.InteropServices.WindowsRuntime;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>用已绘制的像素接住界面切换的第一帧。只在内存中持有，移出可视树后调用 Release。</summary>
public sealed class DesktopStillFrame : SKCanvasElement
{
    private readonly SKRect _original;
    private readonly SKPaint _paint = new();
    private SKImage? _image;

    private DesktopStillFrame(SKImage image, SKRect original)
    {
        _image = image;
        _original = original;
        IsHitTestVisible = false;
    }

    public static DesktopStillFrame? Capture(FrameworkElement results, Brush? background = null, Thickness inset = default)
    {
        if (results is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 }
            || !IsSupportedOnCurrentPlatform()) return null;

        // 桌面 Skia 在本次调用内完成离屏绘制。若没有现成的帧，不能阻塞界面等待或事后盖住新结果。
        using var frame = new RenderTargetBitmap();
        var scale = Math.Min(results.XamlRoot?.RasterizationScale ?? 1,
            Math.Sqrt(1_600_000 / (results.ActualWidth * results.ActualHeight)));
        var render = frame.RenderAsync(results, (int)Math.Ceiling(results.ActualWidth * scale), (int)Math.Ceiling(results.ActualHeight * scale));
        if (render.Status != AsyncStatus.Completed || frame.PixelWidth == 0) return null;

        var read = frame.GetPixelsAsync();
        if (read.Status != AsyncStatus.Completed) return null;
        using var pixels = read.GetResults().AsStream();
        using var bitmap = new SKBitmap(frame.PixelWidth, frame.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        pixels.ReadExactly(bitmap.GetPixelSpan());
        // Transparent 的 RGB 仍是白色。先按实际透明度补面板，再用页面底色封住空隙，
        // 让旧内容一起淡出，不提前露出下一页的图文。
        using (var canvas = new SKCanvas(bitmap))
        {
            if (FillBehind(background) < 255)
                FillBehind(Application.Current.Resources["ApplicationPageBackgroundThemeBrush"] as Brush);

            byte FillBehind(Brush? brush)
            {
                if (brush is not SolidColorBrush fill) return 0;
                var color = fill.Color;
                var alpha = (byte)Math.Round(color.A * fill.Opacity);
                if (alpha > 0)
                    canvas.DrawColor(new SKColor(color.R, color.G, color.B, alpha), SKBlendMode.DstOver);
                return alpha;
            }
        }
        bitmap.SetImmutable();
        var image = SKImage.FromBitmap(bitmap);
        var original = SKRect.Create((float)-inset.Left, (float)-inset.Top, (float)results.ActualWidth, (float)results.ActualHeight);
        return image == null ? null : new DesktopStillFrame(image, original);
    }

    public void SetOpacity(double value)
    {
        // SKCanvasElement 的自绘像素不随祖先的 XAML Opacity 变化。
        _paint.Color = SKColors.White.WithAlpha((byte)Math.Round(255 * value));
        Invalidate();
    }

    protected override void RenderOverride(SKCanvas canvas, Size area)
    {
        if (_image == null) return;
        // 换页时可用高度可能改变。只裁剪旧画面，不能把它拉到新尺寸。
        using var saved = new SKAutoCanvasRestore(canvas);
        canvas.ClipRect(new SKRect(0, 0, (float)area.Width, (float)area.Height));
        canvas.DrawImage(_image, _original, new SKSamplingOptions(SKFilterMode.Linear), _paint);
    }

    public void Release()
    {
        _image?.Dispose();
        _image = null;
        _paint.Dispose();
    }
}
