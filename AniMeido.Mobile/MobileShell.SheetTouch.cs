using Android.Views;
using Microsoft.UI.Xaml.Input;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private readonly SheetDrag _sheetDrag = new();
    private bool _bodyContact;

    // 让 XAML 决定按下位置是否在可滚动正文内，避免猜测状态栏、刘海和窗口坐标。
    private void BodyPressed(object sender, PointerRoutedEventArgs e) => _bodyContact = true;

    private void ResetSheetTouch()
    {
        _bodyContact = false;
        _sheetDrag.Reset();
    }

    internal SheetTouchRoute RouteSheetTouch(MotionEvent e)
    {
        var action = e.ActionMasked;
        if (action == MotionEventActions.Down)
        {
            _bodyContact = false;
            _sheetDrag.Begin(e.RawX, e.RawY, ViewConfiguration.Get(Activity)!.ScaledTouchSlop,
                e.GetToolType(0) == MotionEventToolType.Finger);
            return SheetTouchRoute.Pass;
        }
        if (!_bodyContact || _dialogs.IsActive || _closing || _work == null) return SheetTouchRoute.Pass;
        if (action is MotionEventActions.Up or MotionEventActions.Cancel)
        {
            var finalRoute = _sheetDrag.Route;
            if (finalRoute == SheetTouchRoute.Consume) SetSheet(_sheetDrag.Expanded, true);
            ResetSheetTouch();
            return finalRoute;
        }
        if (e.PointerCount > 1) _sheetDrag.IgnoreFurtherMovement();
        if (action != MotionEventActions.Move) return _sheetDrag.Route;

        var limits = (SheetHeight(false), SheetHeight(true));
        var (route, pixels) = _sheetDrag.Move(e.RawX, e.RawY, e.EventTime - e.DownTime >= ViewConfiguration.LongPressTimeout,
            limits, (Sheet.ActualHeight, CopyScroll.VerticalOffset, _expanded));
        if (pixels is not { } dy) return route;
        if (route == SheetTouchRoute.Claim)
        {
            _sheetMotion?.Stop();
            _sheetMotion = null;
        }

        var scale = XamlRoot?.RasterizationScale ?? Activity.Resources!.DisplayMetrics!.Density;
        var previousOffset = _sheetDrag.Offset;
        _sheetDrag.Advance(dy / scale, limits, CopyScroll.ScrollableHeight);
        Sheet.Height = _sheetDrag.Height;
        if (Math.Abs(_sheetDrag.Offset - previousOffset) > .01)
            CopyScroll.ChangeView(null, _sheetDrag.Offset, null, true);
        return route;
    }
}
