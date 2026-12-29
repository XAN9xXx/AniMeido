using AniMeido.App.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;

namespace AniMeido.Tests;

public sealed class DesktopShutdownTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Shutdown_WaitsForEachBarrierAndKeepsOutboundNotificationsUntilPluginsStop()
    {
        var startup = Signal();
        var activationStopping = Signal();
        var activation = Signal();
        var shortcuts = Signal();
        var checks = Signal();
        var host = Signal();
        var draining = Signal();
        var plugins = Signal();
        var steps = new ConcurrentQueue<string>();
        await using var notifications = Notifications();
        await notifications.InitializeAsync(isolated: false, () => { });
        using var registration = notifications.RegisterActivationHandler("fixture", async (_, ct) =>
        {
            using var signal = ct.Register(() => activationStopping.TrySetResult());
            await activation.Task;
        });
        notifications.ReceiveActivation("category=fixture");

        Task Step(string name, Task pending)
        {
            steps.Enqueue(name);
            return pending;
        }

        var stopping = DesktopShutdown.StopAsync(
            notifications, new Cleanup(() => Step("services", Task.CompletedTask)),
            finishStartup: [() => startup.Task],
            resolveProducers: () =>
            {
                // 宿主首次解析时仍可注册提醒；真正停接点击后不再允许注册。
                using var late = notifications.RegisterActivationHandler("late", (_, _) => Task.CompletedTask);
                steps.Enqueue("resolve");
                return new(new Cleanup(() => Step("shortcuts", shortcuts.Task)),
                    new Cleanup(() => Step("checks", checks.Task)),
                    () =>
                    {
                        steps.Enqueue("host");
                        host.SetResult();
                        return Task.CompletedTask;
                    });
            },
            drainAndStopPlugins: () =>
            {
                steps.Enqueue("plugins");
                draining.SetResult();
                return plugins.Task;
            });

        try
        {
            Assert.Empty(steps);
            startup.SetResult();
            await activationStopping.Task.WaitAsync(Budget);
            Assert.Equal(["resolve"], steps);
            Assert.Throws<ObjectDisposedException>(() =>
                notifications.RegisterActivationHandler("later", (_, _) => Task.CompletedTask));

            activation.SetResult();
            await host.Task.WaitAsync(Budget);
            Assert.Equal(["resolve", "shortcuts", "checks", "host"], steps);
            checks.SetResult();
            Assert.False(draining.Task.IsCompleted);
            shortcuts.SetResult();
            await draining.Task.WaitAsync(Budget);
            Assert.True(notifications.IsSupported);
            Assert.DoesNotContain("services", steps);
            Assert.False(stopping.IsCompleted);
        }
        finally
        {
            startup.TrySetResult();
            activation.TrySetResult();
            shortcuts.TrySetResult();
            checks.TrySetResult();
            plugins.TrySetResult();
            await stopping.WaitAsync(Budget);
        }
        Assert.False(notifications.IsSupported);
        Assert.Equal(["resolve", "shortcuts", "checks", "host", "plugins", "services"], steps);
    }

    [Fact]
    public async Task AllPhaseFailures_AreReportedOnceAfterEveryIndependentCleanup()
    {
        var failures = Enumerable.Range(1, 7).Select(i => new IOException($"failure-{i}")).ToArray();
        var notifications = Notifications();
        await notifications.InitializeAsync(isolated: false, () => { });
        using var registration = notifications.RegisterActivationHandler("fixture", async (_, ct) =>
        {
            var canceled = Signal();
            using var fail = ct.Register(() =>
            {
                canceled.SetResult();
                throw failures[2];
            });
            await canceled.Task;
        });
        notifications.ReceiveActivation("category=fixture");

        var error = await Assert.ThrowsAsync<AggregateException>(() => DesktopShutdown.StopAsync(
            notifications,
            new Cleanup(() =>
            {
                Assert.False(notifications.IsSupported);
                return Task.FromException(new AggregateException(failures[3], failures[6]));
            }),
            finishStartup: [() => Task.FromException(failures[0]), () => Task.FromException(failures[1])],
            resolveProducers: () => new(
                new Cleanup(() => Task.FromException(failures[3])),
                new Cleanup(() => Task.FromException(failures[4])),
                () => Task.CompletedTask),
            drainAndStopPlugins: () => throw failures[5]).WaitAsync(Budget));

        Assert.Equal(failures.Length, error.InnerExceptions.Count);
        Assert.All(failures, failure => Assert.Contains(failure, error.InnerExceptions));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SynchronousProducerFailureCannotSkipAnotherProducerOrReleaseItsResourcesEarly(int throwing)
    {
        await using var notifications = Notifications();
        await notifications.InitializeAsync(isolated: false, () => { });
        var steps = new ConcurrentQueue<string>();
        var failure = new IOException("producer");
        var pending = Signal();
        Task Stop(int index)
        {
            steps.Enqueue($"stop-{index}");
            return index == throwing ? throw failure : pending.Task;
        }

        var stopping = DesktopShutdown.StopAsync(
            notifications, new Cleanup(() => { steps.Enqueue("services"); return Task.CompletedTask; }),
            finishStartup: [],
            resolveProducers: () => new(new Cleanup(() => Stop(0)), new Cleanup(() => Stop(1)), () => Stop(2)),
            drainAndStopPlugins: () => { steps.Enqueue("plugins"); return Task.CompletedTask; });
        var beforeRelease = steps.ToArray();
        pending.SetResult();
        var error = await Assert.ThrowsAsync<AggregateException>(() => stopping.WaitAsync(Budget));

        Assert.Equal(["stop-0", "stop-1", "stop-2"], beforeRelease);
        Assert.Equal([.. beforeRelease, "plugins", "services"], steps);
        Assert.Same(failure, Assert.Single(error.InnerExceptions));
    }

    [Fact]
    public async Task SynchronousStartupAndResolutionFailures_CannotSkipDataDrainOrFinalRelease()
    {
        await using var notifications = Notifications();
        await notifications.InitializeAsync(isolated: false, () => { });
        var steps = new List<string>();
        var startup = new InvalidOperationException("startup");
        var resolve = new InvalidOperationException("resolve");

        var error = await Assert.ThrowsAsync<AggregateException>(() => DesktopShutdown.StopAsync(
            notifications,
            new Cleanup(() =>
            {
                Assert.False(notifications.IsSupported);
                steps.Add("services");
                return Task.CompletedTask;
            }),
            finishStartup: [() => throw startup, () => { steps.Add("startup"); return Task.CompletedTask; }],
            resolveProducers: () => throw resolve,
            drainAndStopPlugins: () =>
            {
                steps.Add("drain");
                return Task.CompletedTask;
            }));

        Assert.Equal([startup, resolve], error.InnerExceptions);
        Assert.Equal(["startup", "drain", "services"], steps);
    }

    private static WindowsAppNotificationService Notifications() =>
        new(NullLogger<WindowsAppNotificationService>.Instance, action => { action(); return true; });

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Cleanup(Func<Task> action) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(action());
    }
}
