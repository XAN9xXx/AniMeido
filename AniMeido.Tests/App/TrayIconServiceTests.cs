using AniMeido.App.Services;
using Microsoft.Extensions.Logging;

namespace AniMeido.Tests;

public sealed class TrayIconServiceTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(8);

    [Fact]
    public async Task ConcurrentStartsShareReadinessAndOnlyTheFirstOwnersCommands()
    {
        var tray = new TrayIconHarness();
        await using var service = tray.CreateService();
        var actions = new List<string>();
        var first = service.StartAsync(() => actions.Add("open"), () => actions.Add("exit"));
        var second = service.StartAsync(() => actions.Add("other"), () => actions.Add("other"));
        var loop = Assert.Single(tray.Loops);
        await loop.Started.Task.WaitAsync(Budget);
        Assert.False(service.IsRunning);
        Assert.False(first.IsCompleted || second.IsCompleted);

        loop.Ready.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Budget);
        Assert.True(service.IsRunning);
        Assert.Empty(tray.Clock.OpenTimerPeriods);
        loop.Open();
        loop.Exit();
        Assert.Empty(actions);
        (await tray.NextAsync())();
        (await tray.NextAsync())();
        Assert.Equal(["open", "exit"], actions);
        await service.StopAsync().WaitAsync(Budget);
        Assert.False(service.IsRunning);
        Assert.False(tray.HasPostedActions);
    }

    [Fact]
    public async Task StopDuringStartupRejectsRestartUntilTheWindowHasFinishedCleaningUp()
    {
        var tray = new TrayIconHarness();
        await using var service = tray.CreateService();
        var starting = service.StartAsync(Noop, Noop);
        var loop = Assert.Single(tray.Loops);
        loop.PauseCleanup();
        try
        {
            var stopping = service.StopAsync();
            await loop.Cleaning.Task.WaitAsync(Budget);
            Assert.False(stopping.IsCompleted);
            Assert.Same(stopping, service.StopAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(Noop, Noop));
            Assert.False(service.IsRunning);
        }
        finally { loop.AllowCleanup(); }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting.WaitAsync(Budget));
        await service.StopAsync().WaitAsync(Budget);
        var retry = service.StartAsync(Noop, Noop);
        Assert.Equal(2, tray.Loops.Count);
        tray.Loops[1].Ready.SetResult();
        await retry.WaitAsync(Budget);
        Assert.True(service.IsRunning);
        Assert.False(tray.HasPostedActions);
    }

    [Fact]
    public async Task StartupFailurePreservesTheCauseAndCanRetryWithoutARecoveryCallback()
    {
        var tray = new TrayIconHarness();
        await using var service = tray.CreateService();
        var starting = service.StartAsync(Noop, Noop);
        var failure = new InvalidOperationException("模拟创建窗口失败");
        Assert.Single(tray.Loops).Ready.SetException(failure);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => starting.WaitAsync(Budget));
        Assert.Same(failure, error.InnerException);
        Assert.False(service.IsRunning);
        Assert.False(tray.HasPostedActions);

        var retry = service.StartAsync(Noop, Noop);
        tray.Loops[1].Ready.SetResult();
        await retry.WaitAsync(Budget);
        Assert.True(service.IsRunning);
    }

    [Fact]
    public async Task EachTaskbarRestartOnlyRestoresTheRunningSession()
    {
        var tray = new TrayIconHarness();
        await using var service = tray.CreateService();
        var restores = 0;
        var starting = service.StartAsync(Noop, Noop);
        var loop = Assert.Single(tray.Loops);
        await loop.Started.Task.WaitAsync(Budget);
        loop.TaskbarCreated(() => ++restores);
        Assert.Equal(0, restores);

        loop.Ready.SetResult();
        await starting.WaitAsync(Budget);
        loop.TaskbarCreated(() => ++restores);
        loop.TaskbarCreated(() => ++restores);
        Assert.Equal(2, restores);
        Assert.True(service.IsRunning);

        await service.StopAsync().WaitAsync(Budget);
        loop.TaskbarCreated(() => ++restores);
        Assert.Equal(2, restores);
        Assert.False(tray.HasPostedActions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RuntimeFailureNotifiesAfterCleanupUnlessAReplacementHasTakenOver(bool replace, bool recovering)
    {
        var tray = new TrayIconHarness();
        await using var service = tray.CreateService();
        var actions = new List<string>();
        var starting = service.StartAsync(() => actions.Add("stale"), Noop, () => actions.Add("unavailable"));
        var loop = Assert.Single(tray.Loops);
        loop.Ready.SetResult();
        await starting.WaitAsync(Budget);
        loop.Open();
        var oldOpen = await tray.NextAsync();

        var failure = new InvalidOperationException("模拟任务栏恢复失败");
        loop.PauseCleanup();
        try
        {
            if (recovering)
            {
                loop.TaskbarCreated(() => throw failure);
                Assert.False(service.IsRunning);
            }
            else loop.End.SetException(failure);
            await loop.Cleaning.Task.WaitAsync(Budget);
            Assert.False(tray.HasPostedActions);
        }
        finally { loop.AllowCleanup(); }
        var recovery = await tray.NextAsync();
        Assert.False(service.IsRunning);
        var warning = Assert.Single(tray.Logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Same(failure, warning.Exception);

        if (replace)
        {
            var retry = service.StartAsync(() => actions.Add("current"), Noop);
            var current = tray.Loops[1];
            current.Ready.SetResult();
            await retry.WaitAsync(Budget);
            loop.Open();
            Assert.False(tray.HasPostedActions);
            current.Open();
            (await tray.NextAsync())();
        }

        oldOpen();
        recovery();
        recovery();
        Assert.Equal(replace ? "current" : "unavailable", Assert.Single(actions));
    }

    [Fact]
    public async Task DisposeRejectsNewCommandsAndSharesThePendingStopWithEveryCaller()
    {
        var tray = new TrayIconHarness();
        var service = tray.CreateService();
        var calls = 0;
        var starting = service.StartAsync(() => calls++, () => calls++);
        var loop = Assert.Single(tray.Loops);
        loop.Ready.SetResult();
        await starting.WaitAsync(Budget);
        loop.Open();
        var queued = await tray.NextAsync();
        loop.PauseCleanup();
        try
        {
            var stopping = service.DisposeAsync().AsTask();
            Assert.Same(stopping, service.DisposeAsync().AsTask());
            Assert.Same(stopping, service.StopAsync());
            Assert.False(stopping.IsCompleted);
            queued();
            loop.Exit();
            Assert.Equal(0, calls);
            Assert.False(tray.HasPostedActions);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => service.StartAsync(Noop, Noop));
        }
        finally
        {
            loop.AllowCleanup();
            await service.DisposeAsync().AsTask().WaitAsync(Budget);
        }
    }

    [Fact]
    public async Task ReadinessTimeoutRequestsShutdownOfTheStalledLoop()
    {
        var tray = new TrayIconHarness();
        await using var service = tray.CreateService();
        var starting = service.StartAsync(Noop, Noop);
        var loop = Assert.Single(tray.Loops);
        await loop.Started.Task.WaitAsync(Budget);

        tray.Clock.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.False(starting.IsCompleted);
        Assert.False(loop.Cleaning.Task.IsCompleted);
        tray.Clock.Advance(TimeSpan.FromMilliseconds(1));

        await Assert.ThrowsAsync<TimeoutException>(() => starting).WaitAsync(Budget);
        await loop.Cleaning.Task.WaitAsync(Budget);
        Assert.Empty(tray.Clock.OpenTimerPeriods);
        Assert.False(service.IsRunning);
        Assert.False(tray.HasPostedActions);
    }

    private static void Noop() { }
}
