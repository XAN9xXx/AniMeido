using Android.Views;
using Microsoft.UI.Xaml.Input;

namespace AniMeido.Mobile;

internal enum SheetTouchRoute { Pass, Claim, Consume }

public sealed partial class MobileShell
{
    private bool _bodyContact, _bodyDragging, _ignoreContact, _pastSlop;
    private float _startX, _startY, _lastY;
    private double _dragHeight, _dragOffset;
    private bool _dragExpanded;
    private int _touchSlop;

    // 让 XAML 决定按下位置是否在可滚动正文内，避免猜测状态栏、刘海和窗口坐标。
    private void BodyPressed(object sender, PointerRoutedEventArgs e) => _bodyContact = true;

    private void ResetSheetTouch() =>
        _bodyContact = _bodyDragging = _ignoreContact = _pastSlop = false;

    internal SheetTouchRoute RouteSheetTouch(MotionEvent e)
    {
        var action = e.ActionMasked;
        if (action == MotionEventActions.Down)
        {
            ResetSheetTouch();
            _startX = e.RawX; _lastY = _startY = e.RawY;
            _ignoreContact = e.GetToolType(0) != MotionEventToolType.Finger;
            _touchSlop = ViewConfiguration.Get(Activity)!.ScaledTouchSlop;
            return SheetTouchRoute.Pass;
        }
        if (!_bodyContact || _markOpen || _closing || _work == null) return SheetTouchRoute.Pass;
        if (action is MotionEventActions.Up or MotionEventActions.Cancel)
        {
            bool owned = _bodyDragging;
            if (owned) SetSheet(_dragExpanded, true);
            ResetSheetTouch();
            return owned ? SheetTouchRoute.Consume : SheetTouchRoute.Pass;
        }
        if (e.PointerCount > 1) _ignoreContact = true;
        if (_ignoreContact || action != MotionEventActions.Move)
            return _bodyDragging ? SheetTouchRoute.Consume : SheetTouchRoute.Pass;

        float dy = e.RawY - _lastY;
        _lastY = e.RawY;
        bool claim = false;
        double lo = SheetHeight(false), hi = SheetHeight(true);
        if (!_bodyDragging)
        {
            if (!_pastSlop)
            {
                float totalY = e.RawY - _startY, totalX = e.RawX - _startX;
                if (Math.Max(Math.Abs(totalX), Math.Abs(totalY)) < _touchSlop) return SheetTouchRoute.Pass;
                if (Math.Abs(totalX) >= Math.Abs(totalY) || e.EventTime - e.DownTime >= ViewConfiguration.LongPressTimeout)
                {
                    _ignoreContact = true;
                    return SheetTouchRoute.Pass;
                }
                _pastSlop = true;
                dy = totalY;
            }
            double height = Math.Clamp(Sheet.ActualHeight, lo, hi);
            if (!(dy < 0 && height < hi - 1 || dy > 0 && height > lo + 1 && CopyScroll.VerticalOffset <= .5))
                return SheetTouchRoute.Pass;

            _dragHeight = height;
            _dragOffset = CopyScroll.VerticalOffset;
            _dragExpanded = _expanded;
            _sheetMotion?.Stop();
            _sheetMotion = null;
            _bodyDragging = claim = true;
        }

        double delta = dy / (XamlRoot?.RasterizationScale ?? Activity.Resources!.DisplayMetrics!.Density);
        var oldHeight = _dragHeight;
        (_dragHeight, var offset) = SheetDrag.Step(_dragHeight, _dragOffset, delta, lo, hi, CopyScroll.ScrollableHeight);
        Sheet.Height = _dragHeight;
        if (Math.Abs(offset - _dragOffset) > .01) CopyScroll.ChangeView(null, offset, null, true);
        _dragOffset = offset;
        if (Math.Abs(oldHeight - _dragHeight) > .1) _dragExpanded = _dragHeight > oldHeight;
        return claim ? SheetTouchRoute.Claim : SheetTouchRoute.Consume;
    }
}
