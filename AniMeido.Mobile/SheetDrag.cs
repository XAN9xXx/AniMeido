namespace AniMeido.Mobile;

internal static class SheetDrag
{
    // fingerDelta 为手指向下的距离。正文读到顶部前，下拉距离不能算进浮层。
    internal static (double Height, double Offset) Step(double height, double offset, double fingerDelta,
        double collapsed, double expanded, double maxOffset)
    {
        if (fingerDelta < 0)
        {
            double lift = Math.Min(expanded - height, -fingerDelta);
            return (height + lift, Math.Min(maxOffset, offset - fingerDelta - lift));
        }
        double scrollBack = Math.Min(offset, fingerDelta);
        return (Math.Max(collapsed, height - fingerDelta + scrollBack), offset - scrollBack);
    }
}
