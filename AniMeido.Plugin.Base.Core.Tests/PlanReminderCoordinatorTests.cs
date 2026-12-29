using AniMeido.Contracts.Notifications;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class PlanReminderCoordinatorTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _database = new();
    private readonly ActionCenterService _plans;
    private readonly RecordingPlanNotifications _notifications = new();
    private readonly RecordingPlanNavigation _navigation = new();

    public PlanReminderCoordinatorTests() => _plans = new(_database.Factory);

    private PlanReminderCoordinator Start(bool initiallyEnabled = true)
        => new(_plans, _notifications, _navigation, initiallyEnabled);

    private async Task<AnimePlan> SavePlanAsync(int id, string title, DateOnly? target = null,
        AnimePlanPriority priority = AnimePlanPriority.Normal)
    {
        await _plans.UpsertPlanAsync(id, title, priority, target, 0);
        return Assert.IsType<AnimePlan>(await _plans.GetPlanAsync(id));
    }

    public Task InitializeAsync() => _database.InitializeAsync();
    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task IncompleteOrPastReminder_IsRejectedBeforeItReachesTheCalendarOrThePlatform()
    {
        var plan = await SavePlanAsync(11, "还没决定日期");
        using var coordinator = Start();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.AddRelativeReminderAsync(plan, -2, new TimeOnly(20, 0)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.AddAbsoluteReminderAsync(plan, DateTimeOffset.Now.AddDays(-1)));

        Assert.Empty(await _plans.GetRemindersAsync());
        Assert.Empty(_notifications.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSchedule_WithdrawsOnlyTheNewReminder_EvenAfterCallerCancellation(bool cancel)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var plan = await SavePlanAsync(12, "已有一个提醒", today.AddDays(3));
        using var coordinator = Start();
        var existing = await coordinator.AddAbsoluteReminderAsync(plan, DateTimeOffset.Now.AddDays(1));
        using var caller = new CancellationTokenSource();
        var failure = new InvalidOperationException("排期失败");
        _notifications.BeforeSchedule = () =>
        {
            if (!cancel) return Task.FromException(failure);
            caller.Cancel();
            return Task.FromCanceled(caller.Token);
        };

        var error = await Record.ExceptionAsync(() =>
            coordinator.AddRelativeReminderAsync(plan, -1, new TimeOnly(20, 0), caller.Token));

        if (cancel) Assert.Equal(caller.Token, Assert.IsAssignableFrom<OperationCanceledException>(error).CancellationToken);
        else Assert.Same(failure, error);
        var saved = await _plans.GetRemindersAsync(12);
        Assert.Equal(2, saved.Count);
        Assert.Equal(existing.ReminderId, Assert.Single(saved, r => r.State == PlanReminderState.Pending).ReminderId);
        Assert.Equal(PlanReminderKind.RelativeToTargetDate, Assert.Single(saved, r => r.State == PlanReminderState.Cancelled).Kind);
        Assert.Equal(existing.ReminderId, Assert.Single(_notifications.Scheduled));
        Assert.Empty(_notifications.CancelledGroups);
    }

    [Fact]
    public async Task ClearingTheTarget_CancelsOnlyRelativeReminders_AndExplicitRemovalCancelsTheAbsoluteOne()
    {
        var plan = await SavePlanAsync(13, "暂缓计划", DateOnly.FromDateTime(DateTime.Today).AddDays(5));
        using var coordinator = Start();
        var relative = await coordinator.AddRelativeReminderAsync(plan, -1, new TimeOnly(20, 0));
        var absolute = await coordinator.AddAbsoluteReminderAsync(plan, DateTimeOffset.Now.AddDays(2));

        await coordinator.RescheduleAnimeAsync(await SavePlanAsync(13, plan.TitleSnapshot, target: null));

        Assert.Equal(absolute.ReminderId, Assert.Single(_notifications.Scheduled));
        Assert.Equal(relative.ReminderId, Assert.Single(await _plans.GetRemindersAsync(13, PlanReminderState.Cancelled)).ReminderId);
        Assert.Equal(absolute.ReminderId, Assert.Single(await _plans.GetRemindersAsync(13, PlanReminderState.Pending)).ReminderId);
        await coordinator.RemoveReminderAsync(absolute);
        Assert.Empty(_notifications.Scheduled);
        Assert.Empty(_notifications.CancelledGroups);
        Assert.Equal(2, (await _plans.GetRemindersAsync(13, PlanReminderState.Cancelled)).Count);
    }

    [Fact]
    public async Task RelativeReminder_ReschedulesWhenTargetDateChanges()
    {
        var targetDate = DateOnly.FromDateTime(DateTime.Today).AddDays(5);
        var reminderTime = new TimeOnly(20, 0);
        using var coordinator = Start();
        var plan = await SavePlanAsync(10, "测试番剧", targetDate);
        await coordinator.AddRelativeReminderAsync(
            plan,
            -1,
            reminderTime);
        var originalDelivery = _notifications.Requests.Single().DeliveryTime;
        Assert.Equal(
            new DateTimeOffset(targetDate.AddDays(-1).ToDateTime(reminderTime)),
            originalDelivery);

        var updatedTargetDate = targetDate.AddDays(3);
        var updated = await SavePlanAsync(10, "测试番剧", updatedTargetDate);
        await coordinator.RescheduleAnimeAsync(updated);

        Assert.Equal(
            new DateTimeOffset(updatedTargetDate.AddDays(-1).ToDateTime(reminderTime)),
            _notifications.Requests.Last().DeliveryTime);
    }

    [Fact]
    public async Task MovingTargetEarlier_RemovesTheOldScheduleWithoutTouchingOtherReminders()
    {
        using var coordinator = Start();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var plan = await SavePlanAsync(15, "提前补番", today.AddDays(10));
        var relative = await coordinator.AddRelativeReminderAsync(plan, -5, new TimeOnly(12, 0));
        var absolute = await coordinator.AddAbsoluteReminderAsync(plan, DateTimeOffset.Now.AddDays(2));

        await coordinator.RescheduleAnimeAsync(await SavePlanAsync(15, plan.TitleSnapshot, today.AddDays(1)));
        await coordinator.ReconcileAsync();

        Assert.Equal(absolute.ReminderId, Assert.Single(_notifications.Scheduled));
        var moved = Assert.Single(await _plans.GetRemindersAsync(15), r => r.ReminderId == relative.ReminderId);
        Assert.Equal(today.AddDays(-4), DateOnly.FromDateTime(moved.ScheduledFor.LocalDateTime));
    }

    [Fact]
    public async Task ChangingOnlyPriority_DoesNotRepeatACatchUp()
    {
        using var coordinator = Start();
        var past = DateTimeOffset.Now.AddHours(-2);
        var target = DateOnly.FromDateTime(past.LocalDateTime);
        await _plans.UpsertPlanAsync(16, "修改优先级", AnimePlanPriority.Normal, target, 0);
        var relative = new PlanReminder("relative", 16, PlanReminderKind.RelativeToTargetDate, 0,
            TimeOnly.FromDateTime(past.LocalDateTime), null, past, PlanReminderState.Pending, null, null);
        await _plans.AddReminderAsync(relative);
        await coordinator.ReconcileAsync();
        var first = Assert.Single(await _plans.GetRemindersAsync(16));
        Assert.NotNull(first.CatchUpSentAt);

        await coordinator.RescheduleAnimeAsync(await SavePlanAsync(16, "修改优先级", target, AnimePlanPriority.High));
        await coordinator.ReconcileAsync();

        Assert.Single(_notifications.Requests);
        Assert.Equal(first.CatchUpSentAt, Assert.Single(await _plans.GetRemindersAsync(16)).CatchUpSentAt);
    }

    [Fact]
    public async Task LegacyStartAction_OnlyOpensPlan()
    {
        using var coordinator = Start();
        var plan = await SavePlanAsync(20, "测试番剧", priority: AnimePlanPriority.High);
        var reminder = await coordinator.AddAbsoluteReminderAsync(
            plan,
            DateTimeOffset.Now.AddDays(1));
        Assert.DoesNotContain(
            _notifications.Requests.Single().Actions,
            action => action.Action == "start");

        await _notifications.ActivateAsync(
            new AppNotificationActivation(
                PlanReminderCoordinator.NotificationCategory,
                "start",
                new Dictionary<string, string>
                {
                    ["animeId"] = "20",
                    ["reminderId"] = reminder.ReminderId,
                }));

        var status = await new TrackingService(_database.Factory).GetStatusAsync(20);
        Assert.Null(status);
        var currentPlan = await _plans.GetPlanAsync(20);
        Assert.NotNull(currentPlan);
        Assert.Null(currentPlan.StartedAt);
        Assert.Null(currentPlan.ArchivedAt);
        Assert.Empty(_notifications.CancelledGroups);
        Assert.Equal(
            PlanReminderState.Handled,
            Assert.Single(await _plans.GetRemindersAsync(animeId: 20)).State);
        Assert.Equal(20, _navigation.OpenedId);
    }

    [Fact]
    public async Task SnoozeWithoutAValidPlanId_NeitherOpensNorHandlesTheOriginalReminder()
    {
        using var coordinator = Start();
        var plan = await SavePlanAsync(29, "参数不完整");
        var original = await coordinator.AddAbsoluteReminderAsync(plan, DateTimeOffset.Now.AddDays(1));
        var activation = _notifications.SnoozeActivation();

        await _notifications.ActivateAsync(activation with
        {
            Arguments = new Dictionary<string, string> { ["reminderId"] = original.ReminderId },
        });

        Assert.Null(_navigation.OpenedId);
        Assert.Single(_notifications.Requests);
        Assert.Equal(PlanReminderState.Pending, Assert.Single(await _plans.GetRemindersAsync(29)).State);
    }

    [Fact]
    public async Task SnoozeAction_RepeatedActivationCreatesOneReminder()
    {
        using var coordinator = Start();
        var plan = await SavePlanAsync(30, "测试番剧");
        var reminder = await coordinator.AddAbsoluteReminderAsync(
            plan,
            DateTimeOffset.Now.AddDays(1));
        var activation = _notifications.SnoozeActivation();
        Assert.Equal("30", activation.Arguments["animeId"]);
        Assert.Equal(reminder.ReminderId, activation.Arguments["reminderId"]);

        await _notifications.ActivateAsync(activation);
        await _notifications.ActivateAsync(activation);

        var reminders = await _plans.GetRemindersAsync(animeId: 30);
        Assert.Equal(2, reminders.Count);
        Assert.Equal(reminder.ReminderId, Assert.Single(reminders, item => item.State == PlanReminderState.Handled).ReminderId);
        var replacement = Assert.Single(reminders, item => item.State == PlanReminderState.Pending);
        Assert.Equal(2, _notifications.Requests.Count);
        Assert.Equal(replacement.ReminderId, _notifications.Requests[1].Tag);
        Assert.Equal(30, _navigation.OpenedId);
    }

    [Fact]
    public async Task DisabledStartupCancelsOldSchedulesAndKeepsPendingRecords()
    {
        await _plans.UpsertPlanAsync(40, "保留的计划", AnimePlanPriority.Normal, null, 0);
        var reminder = PlanReminder.Absolute(40, DateTimeOffset.Now.AddHours(-1));
        await _plans.AddReminderAsync(reminder);
        using var coordinator = Start(initiallyEnabled: false);
        await coordinator.ReconcileAsync();
        Assert.Empty(_notifications.Requests);
        Assert.Equal("anime-plan-40", Assert.Single(_notifications.CancelledGroups));
        var saved = Assert.Single(await _plans.GetRemindersAsync());
        Assert.Equal(PlanReminderState.Pending, saved.State);
        Assert.Null(saved.CatchUpSentAt);
        Assert.NotNull(await _plans.GetPlanAsync(40));
    }

    [Fact]
    public async Task DisableWaitsForAcceptedScheduleThenCancelsItAndBlocksReschedule()
    {
        var plan = await SavePlanAsync(41, "在途提醒");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _notifications.BeforeSchedule = () =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        using var coordinator = Start();
        var adding = coordinator.AddAbsoluteReminderAsync(plan, DateTimeOffset.Now.AddDays(1));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disabling = coordinator.SetEnabledAsync(false);
        try { Assert.False(disabling.IsCompleted); }
        finally { release.TrySetResult(); }
        await adding;
        await disabling;
        Assert.Empty(_notifications.Scheduled);
        await coordinator.RescheduleAnimeAsync(plan);
        Assert.Single(_notifications.Requests);
        Assert.Equal(PlanReminderState.Pending, Assert.Single(await _plans.GetRemindersAsync()).State);
    }

    [Fact]
    public async Task ReenableSchedulesFutureAndOnlyCatchesUpWithinExistingWindow()
    {
        await _plans.UpsertPlanAsync(42, "重新启用", AnimePlanPriority.Normal, null, 0);
        var future = PlanReminder.Absolute(42, DateTimeOffset.Now.AddDays(1));
        var recent = PlanReminder.Absolute(42, DateTimeOffset.Now.AddHours(-1));
        var old = PlanReminder.Absolute(42, DateTimeOffset.Now.AddDays(-2));
        foreach (var reminder in new[] { future, recent, old }) await _plans.AddReminderAsync(reminder);
        using var coordinator = Start(initiallyEnabled: false);
        await coordinator.ReconcileAsync();
        await coordinator.SetEnabledAsync(true);
        Assert.Equal(new[] { future.ReminderId, recent.ReminderId }.Order(), _notifications.Requests.Select(item => item.Tag).Order());
        var saved = await _plans.GetRemindersAsync();
        Assert.NotNull(saved.Single(item => item.ReminderId == recent.ReminderId).CatchUpSentAt);
        Assert.Null(saved.Single(item => item.ReminderId == old.ReminderId).CatchUpSentAt);
    }

    [Fact]
    public async Task DisabledSnoozeKeepsTheOriginalReminderAndDoesNotCreateAnotherSchedule()
    {
        var plan = await SavePlanAsync(43, "关闭后稍后提醒");
        using var coordinator = Start();
        await coordinator.AddAbsoluteReminderAsync(plan, DateTimeOffset.Now.AddDays(1));
        await coordinator.SetEnabledAsync(false);
        await _notifications.ActivateAsync(_notifications.SnoozeActivation());
        Assert.Single(_notifications.Requests);
        Assert.Empty(_notifications.Scheduled);
        Assert.Equal(PlanReminderState.Pending, Assert.Single(await _plans.GetRemindersAsync()).State);
        Assert.Equal(43, _navigation.OpenedId);
    }

    [Fact]
    public async Task RapidEnableThenDisableFinishesInAcceptedOrder()
    {
        await _plans.UpsertPlanAsync(44, "快速开关", AnimePlanPriority.Normal, null, 0);
        await _plans.AddReminderAsync(PlanReminder.Absolute(44, DateTimeOffset.Now.AddDays(1)));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _notifications.BeforeSchedule = () =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        using var coordinator = Start(initiallyEnabled: false);
        var enabling = coordinator.SetEnabledAsync(true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disabling = coordinator.SetEnabledAsync(false);
        release.SetResult();
        await Task.WhenAll(enabling, disabling);
        Assert.Empty(_notifications.Scheduled);
        await coordinator.ReconcileAsync();
        Assert.Single(_notifications.Requests);
    }
}
