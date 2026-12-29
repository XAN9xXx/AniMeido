using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Tests;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTestPages;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopTodayActionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task EditingTheTargetMovesOnlyRelativeRemindersAndTheMenuCancelsTheSelectedOne(bool relative)
    {
        var target = DateTime.Today.AddDays(14);
        var delivery = target.AddDays(-2).AddHours(19).AddMinutes(15);
        return WithPlanAsync(relative ? DateOnly.FromDateTime(target) : null, async (page, action, notifications) =>
        {
            var add = await ReminderMenuAsync(page, "添加提醒");
            var kind = Find<ComboBox>(add, _ => true);
            var date = Find<CalendarDatePicker>(add, _ => true);
            var days = Find<NumberBox>(add, _ => true);
            Assert.Equal(relative ? 0 : 1, kind.SelectedIndex);
            Assert.Equal(relative ? Visibility.Collapsed : Visibility.Visible, date.Visibility);
            Assert.Equal(relative ? Visibility.Visible : Visibility.Collapsed, days.Visibility);
            if (relative) days.Value = 2;
            else date.Date = new DateTimeOffset(delivery);
            Find<TimePicker>(add, _ => true).Time = delivery.TimeOfDay;
            await ConfirmAsync(page, add);

            var saved = Assert.Single(await action.GetRemindersAsync());
            Assert.Equal(relative ? PlanReminderKind.RelativeToTargetDate : PlanReminderKind.Absolute, saved.Kind);
            Assert.Equal(delivery, saved.ScheduledFor.LocalDateTime);
            Assert.Contains("1 个提醒", Assert.Single(page.ViewModel.Plans).Subtitle);
            Assert.Equal(saved.ReminderId, Assert.Single(notifications.Scheduled));

            Invoke(Find<Button>(page, b => Equals(b.Content, "调整计划")));
            var edit = await WaitForDialogAsync(page);
            var priority = Find<ComboBox>(edit, _ => true);
            Assert.Equal(new[] { "低", "普通", "高", "最高" }, priority.Items.Cast<string>());
            Assert.Equal("普通", priority.SelectedItem);
            priority.SelectedIndex = 3;
            Find<CheckBox>(edit, _ => true).IsChecked = true;
            var start = Find<CalendarDatePicker>(edit, _ => true);
            Assert.True(start.IsEnabled);
            start.Date = new DateTimeOffset(target.AddDays(3));
            await ConfirmAsync(page, edit);

            var entry = Assert.Single(page.ViewModel.Plans);
            Assert.Equal(AnimePlanPriority.Critical, entry.Plan.Priority);
            Assert.Equal("最高", entry.PriorityText);
            Assert.Equal(DateOnly.FromDateTime(target.AddDays(3)), entry.Plan.TargetStartDate);
            var updated = Assert.Single(await action.GetRemindersAsync());
            Assert.Equal(saved.ReminderId, updated.ReminderId);
            Assert.Equal(relative ? delivery.AddDays(3) : delivery, updated.ScheduledFor.LocalDateTime);
            Assert.Equal(updated.ScheduledFor, notifications.Requests.Last().DeliveryTime);

            var manage = await ReminderMenuAsync(page, "管理提醒");
            var list = Assert.IsType<ListView>(manage.Content);
            Assert.Contains(relative ? "相对目标日期" : "自定义时间", list.Items[0].ToString());
            list.SelectedIndex = 0;
            await ConfirmAsync(page, manage);
            Assert.Equal(PlanReminderState.Cancelled, Assert.Single(await action.GetRemindersAsync()).State);
            Assert.DoesNotContain("提醒", Assert.Single(page.ViewModel.Plans).Subtitle);
            Assert.Empty(notifications.Scheduled);
        });
    }

    [Fact]
    public Task NotificationSupportCanDisappearWhileThePlanIsVisible()
        => WithPlanAsync(null, async (page, action, notifications) =>
        {
            notifications.IsSupported = false;
            InvokeReminder(page, "添加提醒");
            await page.PendingOperation;
            Assert.Null(OpenDialog(page));
            Assert.Equal("系统通知不可用，请先检查通知设置。", ((InfoBar)page.FindName("NotificationInfoBar")).Message);
            Assert.Empty(await action.GetRemindersAsync());
            Assert.Empty(notifications.Requests);
        });

    [Fact]
    public Task SwitchingToRelativeWithoutATargetExplainsWhyAndDoesNotSave()
        => WithPlanAsync(null, async (page, action, notifications) =>
        {
            var add = await ReminderMenuAsync(page, "添加提醒");
            Find<ComboBox>(add, _ => true).SelectedIndex = 0;
            Assert.Equal(Visibility.Visible, Find<NumberBox>(add, _ => true).Visibility);
            Assert.Equal(Visibility.Collapsed, Find<CalendarDatePicker>(add, _ => true).Visibility);
            await ConfirmAsync(page, add);
            var message = (InfoBar)page.FindName("NotificationInfoBar");
            Assert.True(message.IsOpen);
            Assert.Equal("相对提醒需要先设置目标日期。", message.Message);
            Assert.Empty(notifications.Requests);
            Assert.Empty(await action.GetRemindersAsync());
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RatingOpensTheSelectedArchiveWithoutReplacingAnExistingReview(bool existing)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archives = new ArchiveService(fixture.Factory);
            await new TrackingService(fixture.Factory).SetStatusAsync(3, AnimeTrackingStatus.Watching);
            var page = fixture.Today(ThemeSource());
            try
            {
                var menu = await LoadThemeMenuAsync(root, page, TodayThemeKind.UnratedThisSeason);
                // 列表展示后，用户可能已从另一个入口补上了评分。
                if (existing) await archives.UpsertArchiveAsync(3, "旧标题", 8.5, "保留这篇笔记");
                Invoke(menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "评分"));
                await page.PendingOperation;
                Assert.Equal(typeof(ArchivePage), fixture.Navigation.Page);
                Assert.Equal(3, fixture.Navigation.Parameter);
                var saved = Assert.IsType<AnimeArchive>(await archives.GetArchiveAsync(3));
                Assert.Equal(existing ? 8.5 : (double?)null, saved.PersonalRating);
                Assert.Equal(existing ? "保留这篇笔记" : "", saved.SummaryNote);
                Assert.Equal(existing ? "旧标题" : "作品3", saved.TitleSnapshot);
            }
            finally { await LeaveAsync(root, page); }
        });

    [Theory]
    [InlineData("补番", "补番中 ✓", AnimeTrackingStatus.PlanToWatch)]
    [InlineData("关注", "关注中 ✓", AnimeTrackingStatus.Following)]
    public Task ThemeActionsRefreshPersonalSectionsWithoutRereadingTheSchedule(
        string label, string active, AnimeTrackingStatus status)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = ThemeSource();
            var page = fixture.Today(source);
            var tracking = new TrackingService(fixture.Factory);
            try
            {
                var menu = await LoadThemeMenuAsync(root, page, TodayThemeKind.LastSeasonTop);
                var button = menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == label);
                Invoke(button);
                await page.PendingOperation;
                Assert.Equal(status, await tracking.GetStatusAsync(3));
                Assert.Equal(status, Assert.Single(page.ViewModel.Theme.Items).Status);
                Assert.Equal(status == AnimeTrackingStatus.PlanToWatch, page.ViewModel.Plans.Any(p => p.Plan.AnimeId == 3));
                Assert.Equal(active, button.Text);

                Invoke(button);
                await page.PendingOperation;
                Assert.Null(await tracking.GetStatusAsync(3));
                Assert.Empty(page.ViewModel.Plans);
                Assert.Equal(label, button.Text);
                Assert.Equal(1, source.ScheduleCalls);
            }
            finally { await LeaveAsync(root, page); }
        });

    private static Source ThemeSource()
        => new() { Seasonal = _ => Task.FromResult(new List<Anime> { Item(3) with { Score = 8 } }) };

    private static async Task<MenuFlyout> LoadThemeMenuAsync(Grid root, TodayPage page, TodayThemeKind kind)
    {
        await AttachAsync(root, page);
        await page.PendingActivation;
        await page.ViewModel.Theme.PendingLoad;
        var date = Enumerable.Range(0, TodayThemeSchedule.Count * 2)
            .Select(new DateOnly(2026, 1, 1).AddDays).First(day => TodayThemeSchedule.For(day).Kind == kind);
        await page.ViewModel.Theme.LoadForDateAsync(date);
        var entry = Assert.Single(page.ViewModel.Theme.Items);
        var rows = (ItemsRepeater)page.FindName("ThemeRows");
        await WaitForAsync(() => rows.TryGetElement(0) is Grid { ContextFlyout: MenuFlyout menu }
            && menu.Items.OfType<MenuFlyoutItem>().Any(action => ReferenceEquals(action.Tag, entry)));
        return Assert.IsType<MenuFlyout>(((Grid)rows.TryGetElement(0)).ContextFlyout);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ClearRecentVisitsKeepsTheHistoryUntilConfirmed(bool confirm)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var history = new BrowseHistoryService(fixture.Factory);
            await history.RecordAsync(3, "浏览过的作品");
            var page = fixture.Today(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Invoke(Find<Button>(page, button => Equals(button.Content, "清空")));
                var dialog = await WaitForDialogAsync(page);
                Assert.Equal("清空最近浏览", dialog.Title);
                Assert.True(page.ViewModel.HasBrowsed);
                if (confirm) await ConfirmAsync(page, dialog);
                else
                {
                    dialog.Hide();
                    await page.PendingOperation;
                }
                Assert.Equal(!confirm, page.ViewModel.HasBrowsed);
                Assert.Equal(confirm ? 0 : 1, (await history.GetHistoryAsync()).Count);
            }
            finally { await LeaveAsync(root, page); }
        });

    private static Task WithPlanAsync(DateOnly? target, Func<TodayPage, ActionCenterService, RecordingPlanNotifications, Task> check)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var action = new ActionCenterService(fixture.Factory);
            await action.UpsertPlanAsync(1, "计划1", AnimePlanPriority.Normal, target, 0);
            var notifications = new RecordingPlanNotifications();
            var page = fixture.Today(new Source(), notifications);
            var previous = DesktopPresentationPreferences.ShowPlanReminders;
            DesktopPresentationPreferences.Apply(DesktopPresentationPreferences.UseDetailedCatalogCards, true);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await check(page, action, notifications);
            }
            finally
            {
                try { await LeaveAsync(root, page); }
                finally { DesktopPresentationPreferences.Apply(DesktopPresentationPreferences.UseDetailedCatalogCards, previous); }
            }
        });

    private static Task<ContentDialog> ReminderMenuAsync(TodayPage page, string label)
    {
        InvokeReminder(page, label);
        return WaitForDialogAsync(page);
    }

    private static void InvokeReminder(TodayPage page, string label)
    {
        var button = Find<DropDownButton>(page, b => Equals(b.Content, "提醒"));
        Assert.Equal(Visibility.Visible, button.Visibility);
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        Invoke(menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == label));
    }

    private static async Task ConfirmAsync(TodayPage page, ContentDialog dialog)
    {
        Invoke(Find<Button>(dialog, "PrimaryButton"));
        await page.PendingOperation.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task LeaveAsync(Grid root, TodayPage page)
    {
        await DetachAsync(root, page);
        await page.PendingOperation;
        await page.ViewModel.Theme.PendingLoad;
    }
}
