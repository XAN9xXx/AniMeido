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
                PrimaryButtonText = "保存计划", SecondaryButtonText = "保存并管理提醒", CloseButtonText = "取消" };
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None) return;
            await _library.SavePlanAsync(id, title, (AnimePlanPriority)priority.SelectedIndex,
                day.Date is {} selected ? DateOnly.FromDateTime(selected.DateTime) : null);
            if (choice == ContentDialogResult.Secondary)
                await ManagePlanRemindersAsync(id, day.Date?.DateTime.Date ?? DateTime.Today);
            if (_work != null) _dirty = true;
            else if (_page == MobileTab.Today) await RenderAsync();
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            await new ContentDialog { XamlRoot = XamlRoot, Title = "没能读取或保存计划", CloseButtonText = "关闭" }.ShowAsync();
        }
        finally { _markOpen = false; }
    }
    private async Task ManagePlanRemindersAsync(int id, DateTime suggestedDate)
    {
        var library = _library!;
        while (true)
        {
            var pending = await library.Plans.GetRemindersAsync(id, PlanReminderState.Pending);
            var form = new StackPanel { Spacing = 8 };
            var day = new CalendarDatePicker { Header = "提醒日期", Date = new DateTimeOffset(suggestedDate < DateTime.Today ? DateTime.Today : suggestedDate),
                MinDate = new DateTimeOffset(DateTime.Today) };
            var time = new TimePicker { Header = "时间", ClockIdentifier = "24HourClock", Time = new TimeSpan(20, 0, 0) };
            form.Children.Add(day); form.Children.Add(time);
            var existing = new ComboBox { Header = "已设置的提醒",
                ItemsSource = pending.Select(r => r.ScheduledFor.LocalDateTime.ToString("yyyy-MM-dd HH:mm")).ToList(),
                SelectedIndex = pending.Count == 0 ? -1 : 0 };
            if (pending.Count != 0) form.Children.Add(existing);
            var editor = new ContentDialog { XamlRoot = XamlRoot, Title = "计划提醒", Content = form,
                PrimaryButtonText = "添加提醒", SecondaryButtonText = pending.Count == 0 ? "" : "移除所选提醒", CloseButtonText = "完成" };
            var action = await editor.ShowAsync();
            if (action == ContentDialogResult.None) return;
            if (action == ContentDialogResult.Secondary && existing.SelectedIndex >= 0)
            {
                var remove = pending[existing.SelectedIndex];
                await library.Plans.CancelReminderAsync(remove.ReminderId);
                PlanAlarms.Cancel(Activity, remove);
                continue;
            }
            if (day.Date is not {} date) continue;
            var local = DateTime.SpecifyKind(date.Date + time.Time, DateTimeKind.Unspecified);
            if (TimeZoneInfo.Local.IsInvalidTime(local) || new DateTimeOffset(local) <= DateTimeOffset.Now)
            {
                await new ContentDialog { XamlRoot = XamlRoot, Title = "请选择未来的有效时间", CloseButtonText = "返回" }.ShowAsync();
                continue;
            }
            if (Activity is not MainActivity host || !await host.RequestPlanNotificationsAsync() || !PlanAlarms.Enabled(host))
            {
                await new ContentDialog { XamlRoot = XamlRoot, Title = "计划已保存，未开启通知",
                    Content = "需要提醒时，可在系统设置中允许 AniMeido 发送通知。", CloseButtonText = "关闭" }.ShowAsync();
                return;
            }
            try { await library.AddLocalReminderAsync(id, new DateTimeOffset(local), reminder => PlanAlarms.Schedule(host, reminder)); }
            catch (Exception ex) when (CanRetry(ex) || ex is Java.Lang.SecurityException)
            {
                await new ContentDialog { XamlRoot = XamlRoot, Title = "计划已保存，未能添加提醒", CloseButtonText = "关闭" }.ShowAsync();
                return;
            }
        }
    }

}
