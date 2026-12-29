using AniMeido.Plugin.Base.ViewModels;
using Xunit;

namespace AniMeido.Desktop.Tests;

public sealed class DesktopCalendarLayoutTests
{
    [Theory]
    [InlineData(634, 2)]
    [InlineData(634.4, 2)]
    [InlineData(490, 2)]
    [InlineData(650, 2)]
    [InlineData(430, 1)]
    [InlineData(350, 1)]
    public void TimeMachineMinimumWidthKeepsTheRequestedColumnsAfterNativeFill(
        double panelWidth, int columns)
    {
        const double paddingAndBorder = 34;
        const double spacing = 10;
        var available = (float)(panelWidth - paddingAndBorder);
        var layout = new DesktopCalendarLayout(panelWidth, HasDailyPick: false);
        Assert.Equal(columns, layout.Columns);
        var minimum = layout.MinimumItemWidth;

        // UniformGridLayout counts the final spacing while choosing its Fill column count.
        var nativeColumns = Math.Min(columns, Math.Max(1, (int)(available / (minimum + spacing))));
        Assert.Equal(columns, nativeColumns);
        var used = nativeColumns * (minimum + spacing) - spacing;
        var extra = (int)(available - used) / nativeColumns;
        var finalWidth = minimum + extra;
        Assert.InRange(available - (finalWidth * nativeColumns + spacing * (nativeColumns - 1)), 0, columns);
        Assert.InRange(finalWidth, (available - spacing * (columns - 1)) / columns - 1,
            (available - spacing * (columns - 1)) / columns);
    }

    [Theory]
    [InlineData(359.99, true, true)]
    [InlineData(360, true, false)]
    [InlineData(699.99, true, false)]
    [InlineData(700, false, false)]
    public void HeaderUsesTheSpaceInsideTheTimeMachine(double panelWidth, bool wrap, bool stack)
    {
        var layout = new DesktopCalendarLayout(panelWidth, HasDailyPick: false);
        Assert.Equal(wrap, layout.WrapHeader);
        Assert.Equal(stack, layout.StackActions);
    }

    [Theory]
    [InlineData(859.99, true)]
    [InlineData(860, false)]
    [InlineData(1440, false)]
    public void CrossingThePanelBreakpointKeepsTheDailyPickAndAccountsForOneGap(double width, bool stacked)
    {
        var layout = new DesktopCalendarLayout(width, HasDailyPick: true);
        Assert.Equal(stacked, layout.StackPanels);
        if (stacked)
        {
            Assert.Equal(width, layout.DailyPickWidth);
            Assert.Equal(width, layout.DiscoverWidth);
        }
        else
        {
            Assert.InRange(layout.DailyPickWidth, 335, 440);
            Assert.Equal(width, layout.DailyPickWidth + layout.DiscoverWidth + 22, 6);
        }
    }

    [Fact]
    public void WideCalendarKeepsTheDailyPickAndFourTimeMachineCards()
    {
        var layout = new DesktopCalendarLayout(1034, HasDailyPick: true);

        Assert.False(layout.StackPanels);
        Assert.InRange(layout.DailyPickWidth, 390, 430);
        Assert.Equal(2, layout.Columns);
        Assert.Equal(4, layout.Capacity);
        Assert.True(DesktopCalendarLayout.PanelHeight >= 260);
    }

    [Fact]
    public void NarrowCalendarStacksBothSectionsWithoutDroppingTheDailyPick()
    {
        var layout = new DesktopCalendarLayout(650, HasDailyPick: true);

        Assert.True(layout.StackPanels);
        Assert.Equal(650, layout.DailyPickWidth);
        Assert.Equal(650, layout.DiscoverWidth);
        Assert.Equal(4, layout.Capacity);
    }

    [Fact]
    public void VeryNarrowCalendarKeepsTwoReadableTimeMachineRows()
    {
        var layout = new DesktopCalendarLayout(430, HasDailyPick: true);

        Assert.Equal(1, layout.Columns);
        Assert.Equal(2, layout.Capacity);
    }

    [Theory]
    [InlineData(300, 2)]
    [InlineData(489.99, 2)]
    [InlineData(490, 4)]
    [InlineData(1034, 4)]
    public void MissingDailyPickGivesItsSpaceToTheTimeMachine(double width, int capacity)
    {
        var layout = new DesktopCalendarLayout(width, HasDailyPick: false);

        Assert.False(layout.StackPanels);
        Assert.Equal(0, layout.DailyPickWidth);
        Assert.Equal(width, layout.DiscoverWidth);
        Assert.Equal(capacity, layout.Capacity);
    }
}
