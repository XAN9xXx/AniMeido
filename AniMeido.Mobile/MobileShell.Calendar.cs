using AniMeido.Contracts.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private DateOnly? _calendarStart;
    private int _calendarOffset;
    private IReadOnlyList<Anime> _calendarSeason = [];

    private void ShowCalendar(DateOnly today, IReadOnlyList<Anime> season)
    {
        if (_calendarStart != today) _calendarOffset = 0;
        _calendarStart = today;
        _calendarSeason = season;
        CalendarTools.Visibility = Visibility.Visible;
        CalendarDates.Children.Clear();
        for (int i = 0; i < 7; i++)
        {
            int offset = i;
            var date = today.AddDays(i);
            string day = i == 0 ? "今天" : $"周{"日一二三四五六"[(int)date.DayOfWeek]}";
            var choice = new ToggleButton { Content = $"{day}\n{date.Month}/{date.Day}", MinHeight = 56,
                MinWidth = 56, CornerRadius = new CornerRadius(12), IsChecked = offset == _calendarOffset };
            AutomationProperties.SetName(choice, $"{date.Month} 月 {date.Day} 日，{day}");
            choice.Click += (_, _) =>
            {
                _calendarOffset = offset;
                foreach (ToggleButton button in CalendarDates.Children) button.IsChecked = button == choice;
                DrawCalendarDay();
                _grid.ScrollToPositionWithOffset(0, 0);
            };
            CalendarDates.Children.Add(choice);
        }
        DrawCalendarDay();
    }

    private void CalendarTrackingClick(object sender, RoutedEventArgs e)
    {
        DrawCalendarDay();
        _grid.ScrollToPositionWithOffset(0, 0);
    }
    private void DrawCalendarDay()
    {
        if (_page != MobileTab.Calendar || _calendarStart is not {} start) return;
        var tracking = CalendarTracked.IsChecked == true
            ? _marks.Where(pair => pair.Value == AnimeTrackingStatus.Watching).Select(pair => pair.Key).ToHashSet() : null;
        var day = MobileLibrary.CalendarDay(_calendarSeason, start.AddDays(_calendarOffset), tracking);
        var items = PosterItems.ForDiscovery(day, _marks);
        Results.Children.Clear();
        if (items.Count == 0) Message(tracking == null ? "这天暂无放送资料。" : "这天没有追番放送。");
        else BindPosters(items, false);
    }
}
