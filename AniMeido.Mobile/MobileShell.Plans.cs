using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private static readonly string[] PriorityNames = ["低", "普通", "高", "最高"];

    private void ShowPlanButton(int id) => DetailPlan.Visibility = _marks.GetValueOrDefault(id) == AnimeTrackingStatus.PlanToWatch
        ? Visibility.Visible : Visibility.Collapsed;

    private async Task ShowTodayPlansAsync(CancellationToken ct)
    {
        var rows = await _library!.ReadPlansAsync(ct);
        ct.ThrowIfCancellationRequested();
        TodayPlans.Children.Clear();
        TodayPlans.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (rows.Count == 0) return;
        TodayPlans.Children.Add(Label("补番计划", 22));
        foreach (var plan in rows)
        {
            var button = ActionButton(plan.Title, () => EditPlanAsync(plan.Id, plan.Title));
            var info = plan.Date?.ToString("M 月 d 日") ?? "未定日期";
            button.Content = new StackPanel { Children = { Label(plan.Title, 17),
                Label($"{info}　{PriorityNames[(int)plan.Priority]}优先级", 14) } };
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"调整{plan.Title}的计划，{info}");
            TodayPlans.Children.Add(button);
        }
    }

    private async void DetailPlanClick(object sender, RoutedEventArgs e)
    {
        if (_work is {} work) await EditPlanAsync(work.ID, work.Title);
    }

    private async Task EditPlanAsync(int id, string title)
    {
        if (_library == null || _markOpen) return;
        _markOpen = true;
        try
        {
            var plan = await _library.Plans.GetPlanAsync(id);
            var day = new CalendarDatePicker { Header = "计划开始日", PlaceholderText = "未定日期" };
            if (plan?.TargetStartDate is {} target)
                day.Date = new DateTimeOffset(target.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
            var clear = new Button { Content = "清除日期", MinHeight = 48 };
            clear.Click += (_, _) => day.Date = null;
            var priority = new ComboBox { Header = "优先级", ItemsSource = PriorityNames,
                SelectedIndex = (int)(plan?.Priority ?? AnimePlanPriority.Normal) };
            var form = new StackPanel { Spacing = 10, Children = { day, clear, priority } };
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = form,
                PrimaryButtonText = "保存计划", CloseButtonText = "取消" };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await _library.SavePlanAsync(id, title, (AnimePlanPriority)priority.SelectedIndex,
                day.Date is {} selected ? DateOnly.FromDateTime(selected.DateTime) : null);
            if (_work != null) _dirty = true;
            else if (_page == "今天") await RenderAsync();
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            await new ContentDialog { XamlRoot = XamlRoot, Title = "没能读取或保存计划", CloseButtonText = "关闭" }.ShowAsync();
        }
        finally { _markOpen = false; }
    }
}
