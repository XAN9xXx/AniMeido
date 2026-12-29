namespace AniMeido.Mobile;

internal enum SheetTouchRoute { Pass, Claim, Consume }

internal sealed class SheetDrag
{
    private enum Phase { Pending, Vertical, Dragging, Ignored, Frozen }

    private Phase _phase = Phase.Ignored;
    private float _startX, _startY, _lastY;
    private int _slop;

    internal double Height { get; private set; }
    internal double Offset { get; private set; }
    internal bool Expanded { get; private set; }

    // Claim 只发送一次，Android 据此取消原接收者。之后即使第二根手指按下也不能交回事件。
    internal SheetTouchRoute Route => _phase is Phase.Dragging or Phase.Frozen
        ? SheetTouchRoute.Consume : SheetTouchRoute.Pass;

    internal void Begin(float x, float y, int slop, bool finger)
    {
        _startX = x;
        _lastY = _startY = y;
        _slop = slop;
        _phase = finger ? Phase.Pending : Phase.Ignored;
    }

    internal void Reset() => _phase = Phase.Ignored;

    internal void IgnoreFurtherMovement()
        => _phase = Route == SheetTouchRoute.Consume ? Phase.Frozen : Phase.Ignored;

    internal (SheetTouchRoute Route, float? Pixels) Move(
        float x, float y, bool longPress,
        (double Collapsed, double Expanded) limits,
        (double Height, double Offset, bool Expanded) current)
    {
        if (_phase is Phase.Ignored or Phase.Frozen) return (Route, null);
        var delta = y - _lastY;
        _lastY = y;
        if (_phase == Phase.Dragging) return (SheetTouchRoute.Consume, delta);

        if (_phase == Phase.Pending)
        {
            // 第一次越过触摸阈值时计入整段移动。之后若正文滚到顶部，只接管剩余距离。
            delta = y - _startY;
            var horizontal = Math.Abs(x - _startX);
            if (Math.Max(horizontal, Math.Abs(delta)) < _slop) return (SheetTouchRoute.Pass, null);
            if (horizontal >= Math.Abs(delta) || longPress)
            {
                _phase = Phase.Ignored;
                return (SheetTouchRoute.Pass, null);
            }
            _phase = Phase.Vertical;
        }

        var height = Math.Clamp(current.Height, limits.Collapsed, limits.Expanded);
        var canExpand = delta < 0 && height < limits.Expanded - 1;
        var canCollapse = delta > 0 && height > limits.Collapsed + 1 && current.Offset <= .5;
        if (!canExpand && !canCollapse) return (SheetTouchRoute.Pass, null);

        _phase = Phase.Dragging;
        (Height, Offset, Expanded) = (height, current.Offset, current.Expanded);
        return (SheetTouchRoute.Claim, delta);
    }

    internal void Advance(double fingerDelta, (double Collapsed, double Expanded) limits, double maxOffset)
    {
        var before = Height;
        (Height, Offset) = Step(Height, Offset, fingerDelta, limits.Collapsed, limits.Expanded, maxOffset);
        if (Math.Abs(before - Height) > .1) Expanded = Height > before;
    }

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
