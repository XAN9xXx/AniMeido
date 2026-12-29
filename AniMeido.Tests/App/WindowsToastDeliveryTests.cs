using AniMeido.App.Services;
using AniMeido.Contracts.Notifications;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;

namespace AniMeido.Tests;

public sealed class WindowsToastDeliveryTests
{
    private static readonly AppNotificationRequest Request = new(
        "plan", "season", "episode", DateTimeOffset.UnixEpoch, "标题", "正文",
        new Dictionary<string, string> { ["id"] = "a=b&第 3 集" },
        [new("稍后", "later", new Dictionary<string, string> { ["delay"] = "5" }),
         new("完成", "done")]);

    [Fact]
    public async Task DisabledNotifications_BlockDeliveryButStillAllowRemovingPendingAndVisibleItems()
    {
        var delivery = new RecordingToastDelivery { Enabled = false };
        await using var service = new WindowsAppNotificationService(
            new RecordingLogger<WindowsAppNotificationService>(), _ => false, delivery);
        await service.InitializeAsync(isolated: false, () => { });

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ScheduleAsync(Request));
        Assert.Empty(delivery.Published);
        await service.CancelAsync("season", "episode");
        await service.CancelGroupAsync("season");

        delivery.Enabled = true;
        await service.ScheduleAsync(Request);
        Assert.Same(Request, Assert.Single(delivery.Published));
        Assert.Equal([new ToastTarget("season", "episode"), new ToastTarget("season")], delivery.Removed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCanceledOperations_DoNotReachWindowsRegardlessOfSupport(bool isolated)
    {
        var delivery = new RecordingToastDelivery();
        await using var service = new WindowsAppNotificationService(
            new RecordingLogger<WindowsAppNotificationService>(), _ => false, delivery);
        await service.InitializeAsync(isolated, () => { });
        var token = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ScheduleAsync(Request, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CancelAsync("g", "t", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CancelGroupAsync("g", token));
        Assert.Empty(delivery.Published);
        Assert.Empty(delivery.Removed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removal_LogsOnlyPlatformFailuresAndPreservesCancellation(bool wholeGroup)
    {
        var logger = new RecordingLogger<WindowsAppNotificationService>();
        var delivery = new RecordingToastDelivery { Failure = new COMException() };
        await using var service = new WindowsAppNotificationService(logger, _ => false, delivery);
        await service.InitializeAsync(isolated: false, () => { });
        using var source = new CancellationTokenSource();
        Task Remove() => wholeGroup
            ? service.CancelGroupAsync("season", source.Token)
            : service.CancelAsync("season", "episode", source.Token);

        await Remove();
        var warning = Assert.Single(logger.Entries);
        Assert.Same(delivery.Failure, warning.Exception);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(wholeGroup ? "group season" : "season/episode", warning.Message);

        delivery.Failure = new OperationCanceledException(source.Token);
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(Remove);
        Assert.Equal(source.Token, canceled.CancellationToken);
        Assert.Equal(source.Token, delivery.LastRemovalToken);
        delivery.Failure = new ArgumentException();
        await Assert.ThrowsAsync<ArgumentException>(Remove);
        Assert.Single(logger.Entries);
    }

    [Fact]
    public void ReplacementAndCancellation_NeverMatchAnotherGroupOrIgnoreCase()
    {
        var single = new ToastTarget("plan", "id");
        var group = new ToastTarget("plan");
        Assert.True(single.Matches("plan", "id"));
        Assert.False(single.Matches("plan", "ID"));
        Assert.False(single.Matches("Plan", "id"));
        Assert.True(group.Matches("plan", "ID"));
        Assert.False(group.Matches("Plan", "id"));
        Assert.False(new ToastTarget("plan", "").Matches("plan", "id"));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    public void DeliveryWithinOneSecond_IsImmediate(int milliseconds, bool immediate)
    {
        var now = DateTimeOffset.UnixEpoch;
        var due = now.AddMilliseconds(milliseconds).ToOffset(TimeSpan.FromHours(8));
        Assert.Equal(immediate, WindowsToastDelivery.IsImmediate(due, now));
    }

    [Theory]
    [InlineData(null, "open")]
    [InlineData(0, "later")]
    [InlineData(1, "done")]
    public async Task BodyAndButtons_RouteSharedAndActionSpecificArguments(int? button, string action)
    {
        await using var service = new WindowsAppNotificationService(
            new RecordingLogger<WindowsAppNotificationService>(), run => { run(); return true; });
        var received = new List<AppNotificationActivation>();
        using var subscription = service.RegisterActivationHandler("plan", (item, _) =>
        {
            received.Add(item);
            return Task.CompletedTask;
        });
        var arguments = WindowsToastDelivery.Arguments(Request, button is int i ? Request.Actions[i] : null);
        service.ReceiveActivation(string.Join("&", arguments.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}")));

        var activation = Assert.Single(received);
        Assert.Equal(action, activation.Action);
        Assert.Equal("season", activation.Arguments["group"]);
        Assert.Equal("episode", activation.Arguments["tag"]);
        Assert.Equal("a=b&第 3 集", activation.Arguments["id"]);
        Assert.Equal(button == 0 ? "5" : null, activation.Arguments.GetValueOrDefault("delay"));
    }
}

internal sealed class RecordingToastDelivery : IWindowsToastDelivery
{
    public bool Enabled { get; set; } = true;
    public List<AppNotificationRequest> Published { get; } = [];
    public List<ToastTarget> Removed { get; } = [];
    public CancellationToken LastRemovalToken { get; private set; }
    public Exception? Failure { get; set; }

    public void Publish(AppNotificationRequest request) => Published.Add(request);

    public Task RemoveAsync(ToastTarget target, CancellationToken cancellationToken)
    {
        Removed.Add(target);
        LastRemovalToken = cancellationToken;
        return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
    }
}
