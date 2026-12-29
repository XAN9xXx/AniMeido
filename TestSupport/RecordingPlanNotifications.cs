using AniMeido.Contracts.Notifications;
using AniMeido.Plugin.Base.Services;
using Xunit;

namespace AniMeido.Tests;

internal sealed class RecordingPlanNotifications : IAppNotificationService
{
    private Func<AppNotificationActivation, CancellationToken, Task>? _handler;

    public bool IsSupported { get; set; } = true;
    public bool NotificationsEnabled => true;
    internal List<AppNotificationRequest> Requests { get; } = [];
    internal List<string> CancelledGroups { get; } = [];
    internal Func<Task>? BeforeSchedule { get; set; }
    internal HashSet<string> Scheduled { get; } = [];

    public async Task ScheduleAsync(AppNotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (!IsSupported) throw new InvalidOperationException("系统通知不可用");
        if (BeforeSchedule is { } before) await before();
        Requests.Add(request);
        Scheduled.Add(request.Tag);
    }

    public Task CancelAsync(string group, string tag, CancellationToken cancellationToken = default)
    {
        if (Requests.Any(item => item.Group == group && item.Tag == tag)) Scheduled.Remove(tag);
        return Task.CompletedTask;
    }

    public Task CancelGroupAsync(string group, CancellationToken cancellationToken = default)
    {
        CancelledGroups.Add(group);
        foreach (var request in Requests.Where(item => item.Group == group)) Scheduled.Remove(request.Tag);
        return Task.CompletedTask;
    }

    public IDisposable RegisterActivationHandler(string category, Func<AppNotificationActivation, CancellationToken, Task> handler)
    {
        Assert.Equal(PlanReminderCoordinator.NotificationCategory, category);
        _handler = handler;
        return new Registration(() => { if (ReferenceEquals(_handler, handler)) _handler = null; });
    }

    public Task OpenNotificationSettingsAsync() => Task.CompletedTask;

    // 用实际发出的按钮和参数回放点击，避免手写一份正好符合接收端预期的参数。
    internal AppNotificationActivation SnoozeActivation()
    {
        var request = Assert.Single(Requests);
        Assert.Equal(PlanReminderCoordinator.NotificationCategory, request.Category);
        var button = Assert.Single(request.Actions, action => action.Action == "snooze");
        return new(request.Category, button.Action, request.Arguments);
    }

    internal Task ActivateAsync(AppNotificationActivation activation)
        => (_handler ?? throw new InvalidOperationException("未注册通知处理器。"))(activation, CancellationToken.None);

    private sealed class Registration(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

internal sealed class RecordingPlanNavigation : IPlanReminderNavigation
{
    internal int? OpenedId { get; private set; }
    public void OpenPlan(int animeId) => OpenedId = animeId;
}
