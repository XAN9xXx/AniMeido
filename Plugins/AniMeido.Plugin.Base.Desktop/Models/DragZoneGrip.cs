using Windows.Foundation;

namespace AniMeido.Plugin.Base.Models;

/// <summary>按下时确定两轴的操作。拖动中即使指针越过原来的边缘，也不切换操作。</summary>
internal readonly struct DragZoneGrip
{
    private enum Edge { Inside, Start, End }
    private readonly Edge _horizontal;
    private readonly Edge _vertical;

    private DragZoneGrip(Edge horizontal, Edge vertical)
        => (_horizontal, _vertical) = (horizontal, vertical);

    internal static DragZoneGrip Move => default;
    internal static DragZoneGrip Resize => new(Edge.End, Edge.End);

    internal static DragZoneGrip HitTest(Point point, double width, double height)
    {
        const double margin = 10;
        static Edge Locate(double p, double extent)
            => p <= margin ? Edge.Start : p >= extent - margin ? Edge.End : Edge.Inside;

        return new(Locate(point.X, width), Locate(point.Y, height));
    }

    internal void Apply(DragZoneConfig original, DragZoneConfig target, double dx, double dy)
    {
        // 只有两轴都在内部才平移；拖动一条边时，另一轴保持不动。
        var move = _horizontal == Edge.Inside && _vertical == Edge.Inside;
        (target.XPercent, target.WidthPercent) = Adjust(_horizontal, original.XPercent, original.WidthPercent, dx);
        (target.YPercent, target.HeightPercent) = Adjust(_vertical, original.YPercent, original.HeightPercent, dy);

        (double Position, double Size) Adjust(Edge edge, double position, double size, double delta)
        {
            if (move || edge == Edge.Start) position += delta;
            if (edge == Edge.Start) size -= delta;
            if (edge == Edge.End) size += delta;
            size = Math.Clamp(size, DragZoneConfig.MinExtent, DragZoneConfig.MaxExtent);
            return (Math.Clamp(position, 0, 1 - size), size);
        }
    }
}
