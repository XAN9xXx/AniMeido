using AniMeido.App.Services;
using System.Runtime.InteropServices;
using AniMeido.Contracts.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;

namespace AniMeido.Tests;

public sealed class WindowsAppNotificationServiceTests
{
    [Fact]
    public async Task Dispose_CancelsRunningHandlerAndDoesNotReleaseItEarly()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance,
            action => { action(); return true; });
        CancellationToken observed = default;
        using var subscription = service.RegisterActivationHandler("fixture", async (_, token) =>
        {
            observed = token;
            entered.SetResult();
            await finish.Task;
        });
        service.ReceiveActivation("category=fixture");

        Task? stopping = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stopping = service.DisposeAsync().AsTask();
            Assert.True(observed.IsCancellationRequested);
            Assert.False(stopping.IsCompleted);
            service.ReceiveActivation("category=fixture");
        }
        finally
        {
            finish.TrySetResult();
            if (stopping is not null)
            {
                await stopping.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    [Fact]
    public async Task RejectedDispatch_ReplaysOnlyTheLast32InArrivalOrderWhenTheUiIsReady()
    {
        var ready = false;
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, action =>
            {
                if (!ready) return false;
                action();
                return true;
            });
        var seen = new List<int>();
        using var initial = service.RegisterActivationHandler("fixture", (_, _) => throw new InvalidOperationException());
        for (var index = 0; index < 40; index++)
            service.ReceiveActivation($"category=fixture&index={index}");

        ready = true;
        using var replacement = service.RegisterActivationHandler("fixture", (item, _) =>
        {
            seen.Add(int.Parse(item.Arguments["index"]));
            return Task.CompletedTask;
        });
        Assert.Equal(Enumerable.Range(8, 32), seen);
    }

    [Fact]
    public async Task RegistrationReplaysOnlyItsOwnCategoryAndAnOldLeaseCannotDetachTheReplacement()
    {
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, action => { action(); return true; });
        var seen = new List<string>();
        service.ReceiveActivation("category=Plan&action=first");
        service.ReceiveActivation("category=plan&action=other");
        service.ReceiveActivation("category=Plan&action=second");

        using var old = service.RegisterActivationHandler("Plan", Record("old"));
        Assert.Equal(["old:first", "old:second"], seen);
        using var current = service.RegisterActivationHandler("Plan", Record("current"));
        old.Dispose();
        service.ReceiveActivation("category=Plan&action=third");
        current.Dispose();
        service.ReceiveActivation("category=Plan&action=fourth");
        using var other = service.RegisterActivationHandler("plan", Record("other"));
        using var next = service.RegisterActivationHandler("Plan", Record("next"));

        Assert.Equal(["old:first", "old:second", "current:third", "other:other", "next:fourth"], seen);

        Func<AppNotificationActivation, CancellationToken, Task> Record(string owner) => (item, _) =>
        {
            seen.Add($"{owner}:{item.Action}");
            return Task.CompletedTask;
        };
    }

    [Fact]
    public async Task ActivationDecodesEscapedValuesAndSeparatesRoutingKeysFromActionArguments()
    {
        var seen = new List<AppNotificationActivation>();
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, action => { action(); return true; });
        using var registration = service.RegisterActivationHandler("watch&plan", (item, _) =>
        {
            seen.Add(item);
            return Task.CompletedTask;
        });
        service.ReceiveActivation("CATEGORY=watch%26plan&ACTION=%20&Tag=old&tag=a%3Db%26c&flag&&id=x=y");

        var activation = Assert.Single(seen);
        Assert.Equal("watch&plan", activation.Category);
        Assert.Equal("open", activation.Action);
        Assert.Equal(3, activation.Arguments.Count);
        Assert.Equal("a=b&c", activation.Arguments["TAG"]);
        Assert.Equal("", activation.Arguments["flag"]);
        Assert.Equal("x=y", activation.Arguments["id"]);
    }

    [Fact]
    public async Task MissingCategoryDoesNotDispatchOrExposeTheArgumentsAndHandlerFailureIsLoggedOnce()
    {
        var logger = new RecordingLogger<WindowsAppNotificationService>();
        await using var service = new WindowsAppNotificationService(logger, action => { action(); return true; });
        var error = new InvalidOperationException("handler failure");
        using var registration = service.RegisterActivationHandler("fixture", (_, _) => Task.FromException(error));
        service.ReceiveActivation("action=open&note=private-value");
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.DoesNotContain("private-value", warning.Message);
        logger.Clear();
        service.ReceiveActivation("category=fixture&action=postpone&note=private-value");
        await service.StopActivationsAsync();
        var failure = logger.AssertSingleFailureWithout(LogLevel.Error, "private-value");
        Assert.Same(error, failure.Exception);
        Assert.Contains("postpone", failure.Message);
    }

    [Fact]
    public async Task StopActivations_WaitsForRunningHandlerEvenWhenItIgnoresCancellation()
    {
        var entered = NewSignal();
        var finish = NewSignal();
        var logger = new RecordingLogger<WindowsAppNotificationService>();
        await using var service = new WindowsAppNotificationService(
            logger, action => { action(); return true; });
        CancellationToken observed = default;
        using var subscription = service.RegisterActivationHandler("fixture", async (_, token) =>
        {
            observed = token;
            entered.SetResult();
            await finish.Task;
        });
        service.ReceiveActivation("category=fixture");

        Task? stopping = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stopping = service.StopActivationsAsync();

            Assert.True(observed.IsCancellationRequested);
            Assert.False(stopping.IsCompleted);
            Assert.Same(stopping, service.StopActivationsAsync());
        }
        finally
        {
            finish.TrySetResult();
            if (stopping is not null)
            {
                await stopping.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task StopActivations_WaitsForQueuedDispatchWithoutInvokingTheHandler()
    {
        Action? queued = null;
        var handlerCalled = false;
        var logger = new RecordingLogger<WindowsAppNotificationService>();
        await using var service = new WindowsAppNotificationService(logger, action =>
        {
            queued = action;
            return true;
        });
        using var subscription = service.RegisterActivationHandler("fixture", (_, _) =>
        {
            handlerCalled = true;
            return Task.CompletedTask;
        });
        service.ReceiveActivation("category=fixture");

        var stopping = service.StopActivationsAsync();
        try
        {
            Assert.False(stopping.IsCompleted);
            Assert.False(handlerCalled);
            var invoke = queued;
            Assert.NotNull(invoke);
            queued = null;
            invoke();

            await stopping.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(handlerCalled);
            Assert.Empty(logger.Entries);
        }
        finally
        {
            queued?.Invoke();
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task StopActivations_NormalHandlerCancellationDoesNotLogAnError()
    {
        var entered = NewSignal();
        var logger = new RecordingLogger<WindowsAppNotificationService>();
        await using var service = new WindowsAppNotificationService(
            logger, action => { action(); return true; });
        using var subscription = service.RegisterActivationHandler("fixture", async (_, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        service.ReceiveActivation("category=fixture");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await service.StopActivationsAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task StoppingInsideFirstReplay_DoesNotQueueTheRestOrFinishBeforeTheHandlerReturns()
    {
        var dispatched = 0;
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, run =>
            {
                dispatched++;
                run();
                return true;
            });
        service.ReceiveActivation("category=fixture&action=first");
        service.ReceiveActivation("category=fixture&action=second");

        Task? stopping = null;
        var seen = new List<string>();
        var completedInsideHandler = false;
        using var registration = service.RegisterActivationHandler("fixture", (item, _) =>
        {
            seen.Add(item.Action);
            stopping = service.StopActivationsAsync();
            completedInsideHandler = stopping.IsCompleted;
            return Task.CompletedTask;
        });

        Assert.NotNull(stopping);
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(stopping, service.StopActivationsAsync());
        Assert.False(completedInsideHandler);
        Assert.Equal(1, dispatched);
        Assert.Equal(["first"], seen);
    }

    [Fact]
    public async Task StopActivations_RejectsFurtherActivationsAndRegistration()
    {
        var enqueueCount = 0;
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, _ =>
            {
                enqueueCount++;
                return false;
            });
        using var registration = service.RegisterActivationHandler("fixture", (_, _) => Task.CompletedTask);
        service.ReceiveActivation("category=fixture");
        Assert.Equal(1, enqueueCount);

        await service.StopActivationsAsync();
        service.ReceiveActivation("category=fixture");

        Assert.Equal(1, enqueueCount);
        Assert.Throws<ObjectDisposedException>(() => service.RegisterActivationHandler(
            "fixture", (_, _) => Task.CompletedTask));
    }

    [Fact]
    public async Task StopActivations_LeavesOutboundCancellationAvailableUntilFullDisposal()
    {
        var delivery = new RecordingToastDelivery();
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, _ => false, delivery);
        await service.InitializeAsync(isolated: false, () => { });
        var stopping = service.StopActivationsAsync();
        await stopping;

        Assert.True(service.IsSupported);
        await service.CancelGroupAsync("fixture-group");
        await service.CancelAsync("fixture-group", "fixture-tag");

        await service.DisposeAsync();

        Assert.Same(stopping, service.StopActivationsAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.CancelGroupAsync("fixture-group"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.CancelAsync("fixture-group", "fixture-tag"));
        Assert.Equal([new ToastTarget("fixture-group"), new ToastTarget("fixture-group", "fixture-tag")],
            delivery.Removed);
        Assert.Throws<ObjectDisposedException>(() => service.RegisterActivationHandler(
            "fixture", (_, _) => Task.CompletedTask));
    }

    [Fact]
    public async Task StopActivations_PublishesSharedTaskBeforeCancellationCallbackReenters()
    {
        var entered = NewSignal();
        var finish = NewSignal();
        var reentered = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, action => { action(); return true; });
        using var subscription = service.RegisterActivationHandler("fixture", async (_, token) =>
        {
            using var registration = token.Register(() =>
                reentered.TrySetResult(service.StopActivationsAsync()));
            entered.SetResult();
            await finish.Task;
        });
        service.ReceiveActivation("category=fixture");

        Task? stopping = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stopping = service.StopActivationsAsync();
            var shared = await reentered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Same(stopping, shared);
            Assert.False(stopping.IsCompleted);
        }
        finally
        {
            finish.TrySetResult();
            if (stopping is not null)
            {
                await stopping.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    [Fact]
    public async Task StopActivations_CancellationCallbackFailureWaitsForHandlerBeforeStopAndDisposeFail()
    {
        var entered = NewSignal();
        var finish = NewSignal();
        var callbackError = new InvalidOperationException("Synthetic cancellation callback failure.");
        var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, action => { action(); return true; });
        using var subscription = service.RegisterActivationHandler("fixture", async (_, token) =>
        {
            using var registration = token.Register(() => throw callbackError);
            entered.SetResult();
            await finish.Task;
        });
        service.ReceiveActivation("category=fixture");

        Task? stopping = null;
        Task? disposing = null;
        Exception? stopFailure = null;
        Exception? disposeFailure = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stopping = service.StopActivationsAsync();
            disposing = service.DisposeAsync().AsTask();

            Assert.False(stopping.IsCompleted);
            Assert.False(disposing.IsCompleted);
            Assert.Same(stopping, service.StopActivationsAsync());
            Assert.Same(disposing, service.DisposeAsync().AsTask());
        }
        finally
        {
            finish.TrySetResult();
            stopping ??= service.StopActivationsAsync();
            disposing ??= service.DisposeAsync().AsTask();
            stopFailure = await Record.ExceptionAsync(() => stopping.WaitAsync(TimeSpan.FromSeconds(5)));
            disposeFailure = await Record.ExceptionAsync(() => disposing.WaitAsync(TimeSpan.FromSeconds(5)));
        }

        var aggregate = Assert.IsType<AggregateException>(stopFailure);
        Assert.Same(callbackError, Assert.Single(aggregate.InnerExceptions));
        Assert.Same(aggregate, disposeFailure);
        Assert.Same(stopping, service.StopActivationsAsync());
        Assert.Same(disposing, service.DisposeAsync().AsTask());
    }

    private static TaskCompletionSource NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task IsolatedStartupDoesNotRegisterWithWindows()
    {
        var logger = new RecordingLogger<WindowsAppNotificationService>();
        await using var service = new WindowsAppNotificationService(logger, _ => false);
        var attempts = 0;
        await service.InitializeAsync(isolated: true, () => attempts++);
        Assert.Equal(0, attempts);
        Assert.False(service.IsSupported);
        Assert.False(service.NotificationsEnabled);
        Assert.Empty(logger.Entries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegistrationFailureLeavesNotificationsUnavailableWithoutStoppingStartup(bool accessDenied)
    {
        var logger = new RecordingLogger<WindowsAppNotificationService>();
        await using var service = new WindowsAppNotificationService(logger, _ => false);
        Exception error = accessDenied
            ? new UnauthorizedAccessException("AppNotificationManager.Register")
            : new SEHException("AppNotificationManager.Register");
        await service.InitializeAsync(isolated: false, () => throw error);
        Assert.False(service.IsSupported);
        Assert.False(service.NotificationsEnabled);
        await service.CancelGroupAsync("fixture");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ScheduleAsync(
            new("fixture", "test", "one", DateTimeOffset.UtcNow, "", "", new Dictionary<string, string>(), [])));
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Same(error, warning.Exception);

        var attempts = 0;
        await service.InitializeAsync(isolated: false, () => attempts++);
        await service.InitializeAsync(isolated: false, () => attempts++);
        Assert.True(service.IsSupported);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task UnexpectedRegistrationErrorsAreNotSwallowed()
    {
        await using var service = new WindowsAppNotificationService(
            NullLogger<WindowsAppNotificationService>.Instance, _ => false);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.InitializeAsync(isolated: false, () => throw new ArgumentException("fixture")));
    }

    [Fact]
    public void IsNotificationInfrastructureError_ClassifiesWinRtFailures()
    {
        Assert.True(
            WindowsAppNotificationService.IsNotificationInfrastructureError(
                new COMException("Element not found", unchecked(
                    (int)0x80070490))));
        Assert.True(
            WindowsAppNotificationService.IsNotificationInfrastructureError(
                new InvalidOperationException()));
        Assert.True(
            WindowsAppNotificationService.IsNotificationInfrastructureError(
                new SEHException("AppNotificationManager.Register")));
        Assert.False(
            WindowsAppNotificationService.IsNotificationInfrastructureError(
                new AccessViolationException()));
        Assert.False(
            WindowsAppNotificationService.IsNotificationInfrastructureError(
                new OperationCanceledException()));
    }
}
