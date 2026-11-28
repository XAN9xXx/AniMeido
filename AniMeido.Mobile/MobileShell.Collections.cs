using AniMeido.Contracts.Models;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private AnimeTrackingStatus? _shelfFilter;
    private string _shelfQuery = "";
    private static SolidColorBrush Ink(byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(255, r, g, b));

    private void DateSection(DateOnly date, string title)
    {
        var day = Label(date.Day.ToString("00"), 35);
        day.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var month = Label($"{date.Month} 月", 13);
        var stamp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Children = { month, day } };
        var card = new Border { Width = 76, Padding = new Thickness(8, 10, 8, 10), CornerRadius = new CornerRadius(16),
            Background = Ink(66, 55, 76), Child = stamp };
        var headline = Label(title, 22); headline.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        headline.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 8, 0, 0),
            ColumnDefinitions = { new() { Width = GridLength.Auto }, new() } };
        grid.Children.Add(card); Grid.SetColumn(headline, 1); grid.Children.Add(headline);
        Results.Children.Add(grid);
    }

    private void BroadcastStrip(DateOnly date, string section, Anime[] works)
    {
        DateSection(date, section);
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var work in works)
        {
            var width = Math.Clamp((PageBody.ActualWidth - 44) / 2, 118, 172);
            var art = Cover(work); art.Width = width; art.Height = width * 1.5;
            var frame = new Border { CornerRadius = new CornerRadius(12), Background = Ink(44, 40, 47), Child = art };
            var title = Label(work.Title, 16);
            var tile = new StackPanel { Width = width, Spacing = 8, Children = { frame, title } };
            strip.Children.Add(WorkButton(work, tile, art));
        }
        Results.Children.Add(new ScrollViewer { Content = strip, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }

    private void DrawShelf()
    {
        FilterRow.Children.Clear();
        if (_shelf.Count == 0)
        {
            _shelfFilter = null;
            ShelfFilters.Visibility = Visibility.Collapsed;
            var spines = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
                Margin = new Thickness(0, 24, 0, 8) };
            foreach (var (height, color) in new[] { (52, Ink(128, 111, 146)), (68, Ink(192, 168, 198)), (58, Ink(150, 150, 177)) })
                spines.Children.Add(new Border { Width = 14, Height = height, VerticalAlignment = VerticalAlignment.Bottom,
                    Background = color, CornerRadius = new CornerRadius(3) });
            Results.Children.Add(spines);
            Results.Children.Add(Label("书架还是空的", 24));
            EmptySearch.Visibility = Visibility.Visible;
            return;
        }
        ShelfSearchBar.Visibility = ShelfFilters.Visibility = Visibility.Visible;
        var counts = _marks.Values.CountBy(s => s).ToDictionary();
        if (_shelfFilter is {} old && !counts.ContainsKey(old)) _shelfFilter = null;
        AddFilter(null, "全部", _shelf.Count);
        foreach (var (status, name) in Choices)
            if (counts.TryGetValue(status, out int count)) AddFilter(status, name, count);
        ApplyShelfFilter();

        void AddFilter(AnimeTrackingStatus? status, string name, int count)
        {
            var chip = new ToggleButton { Content = $"{name}  {count}", MinHeight = 48,
                Padding = new Thickness(14, 4, 14, 4), CornerRadius = new CornerRadius(24), IsChecked = status == _shelfFilter };
            AutomationProperties.SetName(chip, $"{name}，{count} 部");
            chip.Click += (_, _) =>
            {
                if (_shelfFilter == status) { chip.IsChecked = true; return; }
                _shelfFilter = status;
                foreach (ToggleButton other in FilterRow.Children) other.IsChecked = other == chip;
                ApplyShelfFilter();
                _grid.ScrollToPositionWithOffset(0, 0);
            };
            FilterRow.Children.Add(chip);
        }
    }

    private void ApplyShelfFilter()
    {
        var matches = _shelf.FilterByStatus(_shelfFilter, _marks, _shelfQuery);
        if (matches.Count == 0) Message("没有符合条件的作品。");
        else
        {
            Results.Children.Clear();
            BindPosters(matches, false);
        }
    }
}
