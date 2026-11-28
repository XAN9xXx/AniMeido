using System.Diagnostics;
using Android.Content;
using Android.Graphics;
using Android.Views;
using AniMeido.App.Services;
using Color = Android.Graphics.Color;
using View = Android.Views.View;

namespace AniMeido.Mobile;

// 由加载请求持有。分页脚注滑出再滑入时仍使用同一条轨迹、同一个起点。
internal sealed class MobileLoadingRun
{
    internal DesktopLoadingMotion Motion { get; } = DesktopLoadingMotion.For(DesktopLoadingSelection.RandomAnimation());
    internal long Start { get; } = Stopwatch.GetTimestamp();
    internal bool Animate { get; } = MobileShell.MotionEnabled;
}

internal sealed class NativeLoadingView : View
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly DesktopLoadingDotFrame[] _dots = new DesktopLoadingDotFrame[5];
    private readonly DesktopLoadingLineFrame[] _lines = new DesktopLoadingLineFrame[4];
    private MobileLoadingRun? _run;

    internal NativeLoadingView(Context context, string description) : base(context)
    {
        ContentDescription = description;
        using var accent = new Android.Util.TypedValue();
        _paint.Color = context.Theme?.ResolveAttribute(Android.Resource.Attribute.ColorAccent, accent, true) == true
            ? new Color(accent.Data) : Color.Rgb(208, 188, 255);
        _paint.StrokeCap = Paint.Cap.Round;
    }

    internal void Show(MobileLoadingRun? run)
    {
        if (ReferenceEquals(_run, run)) return;
        _run = run;
        Invalidate();
    }

    protected override void OnDraw(Android.Graphics.Canvas canvas)
    {
        base.OnDraw(canvas);
        if (_run is not {} run || !IsShown || WindowVisibility != ViewStates.Visible) return;
        var motion = run.Motion;
        DesktopLoadingArcFrame arc;
        if (run.Animate) motion.Sample(Stopwatch.GetElapsedTime(run.Start).TotalSeconds, _dots, _lines, out arc);
        else motion.SampleStill(_dots, out arc);

        var side = Math.Min(Width, Height);
        canvas.Save();
        canvas.Translate((Width - side) * .5f, (Height - side) * .5f);
        canvas.Scale(side / motion.CanvasSize, side / motion.CanvasSize);
        _paint.Alpha = 255;
        _paint.SetStyle(Paint.Style.Stroke!);
        if (motion.IsArc)
        {
            _paint.StrokeWidth = 7.5f;
            canvas.DrawArc(5, 5, 75, 75, arc.Rotation + 360 * arc.TrimStart,
                (arc.TrimEnd - arc.TrimStart) * 360, false, _paint);
        }
        if (run.Animate && motion.LineCount > 0)
        {
            _paint.StrokeWidth = 3;
            for (int i = 0; i < motion.LineCount; i++)
            {
                var line = _lines[i];
                canvas.DrawLine(line.Start.X, line.Start.Y, line.End.X, line.End.Y, _paint);
            }
        }
        _paint.SetStyle(Paint.Style.Fill!);
        for (int i = 0; i < motion.DotCount; i++)
        {
            var (p, r, opacity) = _dots[i];
            _paint.Alpha = (int)MathF.Round(255 * Math.Clamp(opacity, 0, 1));
            canvas.DrawOval(p.X - r.X, p.Y - r.Y, p.X + r.X, p.Y + r.Y, _paint);
        }
        canvas.Restore();
        if (run.Animate) PostInvalidateOnAnimation();
    }
}
