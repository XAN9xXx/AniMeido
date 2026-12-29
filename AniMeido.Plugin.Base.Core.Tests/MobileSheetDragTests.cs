using AniMeido.Mobile;

namespace AniMeido.Tests;

public sealed class MobileSheetDragTests
{
    private static readonly (double Collapsed, double Expanded) Limits = (340, 820);

    [Theory]
    [InlineData(340, 0, -80, 420, 0)]
    [InlineData(780, 0, -90, 820, 50)]
    [InlineData(820, 90, 60, 820, 30)]
    [InlineData(820, 30, 90, 760, 0)]
    [InlineData(350, 0, 80, 340, 0)]
    [InlineData(820, 190, -60, 820, 200)]
    public void DetailsSwipe_SharesDistanceBetweenSheetAndBody(double height, double offset,
        double fingerDelta, double expectedHeight, double expectedOffset)
    {
        Assert.Equal((expectedHeight, expectedOffset), SheetDrag.Step(height, offset, fingerDelta, 340, 820, 200));
    }

    [Fact]
    public void ThresholdUsesTheWholeFirstStrokeAndOnlyClaimsOnce()
    {
        var drag = Begin();
        Assert.Equal((SheetTouchRoute.Pass, (float?)null), Move(drag, 96));
        Assert.Equal((SheetTouchRoute.Claim, (float?)-8), Move(drag, 92));
        drag.Advance(-8, Limits, maxOffset: 200);
        Assert.True(drag.Expanded);
        Assert.Equal(348, drag.Height);

        // 已接管后，界面控件的滞后尺寸不能覆盖手势的当前位置。
        Assert.Equal((SheetTouchRoute.Consume, (float?)5), Move(drag, 97));
        drag.Advance(5, Limits, maxOffset: 200);
        Assert.Equal(343, drag.Height);
        Assert.False(drag.Expanded);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 0)]
    [InlineData(true, false, 10)]
    [InlineData(true, false, 20)]
    public void StylusLongPressAndHorizontalStrokesStayWithTheOriginalTarget(bool finger, bool longPress, int dx)
    {
        var drag = Begin(finger);
        Assert.Equal(SheetTouchRoute.Pass, Move(drag, 90, dx: dx, longPress: longPress).Route);
        Assert.Equal(SheetTouchRoute.Pass, Move(drag, 10).Route);
        drag.Begin(10, 100, 8, finger: true);
        Assert.Equal(SheetTouchRoute.Claim, Move(drag, 90).Route);
    }

    [Fact]
    public void ScrolledBodyCanHandOffAtTheTopWithoutReplayingOldDistance()
    {
        var drag = Begin();
        Assert.Equal(SheetTouchRoute.Pass, Move(drag, 115, height: 820, offset: 35).Route);
        Assert.Equal(SheetTouchRoute.Pass, Move(drag, 150, height: 820, offset: .51).Route);
        Assert.Equal((SheetTouchRoute.Claim, (float?)2), Move(drag, 152, height: 820, offset: .5));
        drag.Advance(2, Limits, maxOffset: 200);
        Assert.Equal((818.5, 0d), (drag.Height, drag.Offset));
        Assert.False(drag.Expanded);
    }

    [Theory]
    [InlineData(340, 110)]
    [InlineData(341, 110)]
    [InlineData(819, 90)]
    [InlineData(820, 90)]
    public void OutwardStrokeAtAnEndLeavesTheScrollViewerInCharge(int height, int y)
        => Assert.Equal(SheetTouchRoute.Pass, Move(Begin(), y, height: height).Route);

    [Fact]
    public void AnotherFingerFreezesOnlyAnAlreadyClaimedGesture()
    {
        var drag = Begin();
        drag.IgnoreFurtherMovement();
        Assert.Equal((SheetTouchRoute.Pass, (float?)null), Move(drag, 40));

        drag.Begin(10, 100, 8, finger: true);
        Assert.Equal(SheetTouchRoute.Claim, Move(drag, 70, height: 810).Route);
        drag.Advance(-30, Limits, maxOffset: 200);
        Assert.Equal((820d, 20d), (drag.Height, drag.Offset));
        drag.IgnoreFurtherMovement();
        drag.IgnoreFurtherMovement();
        Assert.Equal((SheetTouchRoute.Consume, (float?)null), Move(drag, 120));
        Assert.True(drag.Expanded);
        drag.Reset();
        Assert.Equal(SheetTouchRoute.Pass, drag.Route);
    }

    private static SheetDrag Begin(bool finger = true)
    {
        var drag = new SheetDrag();
        drag.Begin(10, 100, 8, finger);
        return drag;
    }

    private static (SheetTouchRoute Route, float? Pixels) Move(
        SheetDrag drag, float y, double height = 340, double offset = 0, int dx = 0, bool longPress = false)
        => drag.Move(10 + dx, y, longPress, Limits, (height, offset, height == 820));
}
