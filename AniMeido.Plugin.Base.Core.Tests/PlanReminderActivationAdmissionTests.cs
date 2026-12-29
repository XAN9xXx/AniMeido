using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class PlanReminderActivationAdmissionTests : IAsyncLifetime
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private readonly PersonalDatabaseFixture _database = new();

    public Task InitializeAsync() => _database.InitializeAsync();
    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task Snooze_KeepsOneAdmissionBetweenHandlingAndCreatingTheReplacement()
    {
        var service = new ActionCenterService(_database.Factory);
        await service.UpsertPlanAsync(42, "计划", AnimePlanPriority.Normal, null, 0);
        var notifications = new RecordingPlanNotifications();
        using var coordinator = new PlanReminderCoordinator(service, notifications, new RecordingPlanNavigation());
        var plan = Assert.IsType<AnimePlan>(await service.GetPlanAsync(42));
        var original = await coordinator.AddAbsoluteReminderAsync(plan, DateTimeOffset.Now.AddDays(1));
        using var blocker = await _database.LockExclusiveAsync();
        var context = new PausedUiContext();
        var snooze = notifications.SnoozeActivation();
        var started = Task.Run(() => new ActivationTask(context.Start(() => notifications.ActivateAsync(snooze))));
        PersonalDataAccess.Operation? import = null;
        Task? activation = null;
        try
        {
            activation = (await started.WaitAsync(Budget)).Value;
            blocker.Dispose();
            await context.FirstPost.WaitAsync(Budget);
            import = _database.Factory.Access.BeginExclusive();
            var drained = import.WaitForDrainAsync(CancellationToken.None);
            Assert.False(drained.IsCompleted);
            context.Resume();
            await activation.WaitAsync(Budget);
            await drained.WaitAsync(Budget);
        }
        finally
        {
            blocker.Dispose();
            import?.Dispose();
            context.Resume();
            activation ??= (await started.WaitAsync(Budget)).Value;
            await activation.WaitAsync(Budget);
        }

        var reminders = await service.GetRemindersAsync(42);
        Assert.Equal(2, reminders.Count);
        Assert.Equal(PlanReminderState.Handled, reminders.Single(r => r.ReminderId == original.ReminderId).State);
        Assert.Single(reminders, r => r.State == PlanReminderState.Pending);
        Assert.Equal(2, notifications.Requests.Count);
    }

    private sealed record ActivationTask(Task Value);
}
