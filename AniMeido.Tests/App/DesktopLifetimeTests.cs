using AniMeido.App.Services;
using Serilog.Events;

namespace AniMeido.Tests;

[Collection(DevDataRootCollection.Name)]
public sealed class DesktopLifetimeTests
{
    [Fact]
    public async Task ClosingToTrayLeavesStartupRunningUntilTheTrayIsLost()
    {
        var lifetime = new DesktopLifetime();
        var startup = lifetime.Token;
        var trayAvailable = true;
        var steps = new List<string>();
        Task Close() => lifetime.CloseAsync(
            tryHide: () =>
            {
                if (!trayAvailable) return false;
                steps.Add("hide");
                return true;
            },
            stopWindow: () => { },
            stopServices: () =>
            {
                Assert.True(startup.IsCancellationRequested);
                Assert.True(lifetime.IsStopping);
                steps.Add("stop");
                return Task.CompletedTask;
            },
            finalClose: () =>
            {
                Assert.True(lifetime.IsClosed);
                steps.Add("close");
            });

        await Close();
        Assert.Equal(["hide"], steps);
        Assert.False(lifetime.IsExiting);
        Assert.False(startup.IsCancellationRequested);
        trayAvailable = false;
        await Close();

        Assert.Equal(["hide", "stop", "close"], steps);
    }

    [Fact]
    public async Task ExplicitExitNeverHidesOrStartsASecondShutdownOnReentry()
    {
        var lifetime = new DesktopLifetime();
        var services = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stops = 0;
        var closes = 0;
        Task Close() => lifetime.CloseAsync(
            tryHide: () => throw new InvalidOperationException("Explicit exit must bypass the tray."),
            stopWindow: () => { },
            stopServices: () => { stops++; return services.Task; },
            finalClose: () => closes++);

        Task? reentered = null;
        using var registration = lifetime.Token.Register(() => reentered = Close());
        lifetime.RequestExit();
        Assert.True(lifetime.IsExiting);
        Assert.False(lifetime.IsStopping);
        var stopping = Close();
        try
        {
            Assert.NotNull(reentered);
            await reentered.WaitAsync(TimeSpan.FromSeconds(5));
            await Close().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, stops);
            Assert.Equal(0, closes);
            Assert.False(lifetime.IsClosed);
            Assert.False(stopping.IsCompleted);
        }
        finally
        {
            services.TrySetResult();
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await Close();
        Assert.True(lifetime.IsClosed);
        Assert.Equal(1, stops);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task CancellationCallbackFailureStillWaitsForShutdownAndOnlyClosesOnce()
    {
        using var log = new CapturedLog();
        var lifetime = new DesktopLifetime();
        var failure = new IOException("cancel");
        using var registration = lifetime.Token.Register(() => throw failure);
        var services = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var steps = new List<string>();
        Task Close() => lifetime.CloseAsync(
            tryHide: () => { steps.Add("hide"); return false; },
            stopWindow: () => { },
            stopServices: () => { steps.Add("stop"); return services.Task; },
            finalClose: () => steps.Add("close"));

        var closing = Close();
        try
        {
            await Close();
            Assert.Equal(["hide", "stop"], steps);
            Assert.False(closing.IsCompleted);
        }
        finally
        {
            services.TrySetResult();
            await closing.WaitAsync(TimeSpan.FromSeconds(5));
        }

        await Close();
        Assert.True(lifetime.IsClosed);
        Assert.Equal(["hide", "stop", "close"], steps);
        var aggregate = Assert.IsType<AggregateException>(Assert.Single(log.Events).Exception);
        Assert.Same(failure, Assert.Single(aggregate.Flatten().InnerExceptions));
    }

    [Fact]
    public async Task WindowFailureCannotSkipServiceDrainOrHideItsFailure()
    {
        using var log = new CapturedLog();
        var lifetime = new DesktopLifetime();
        var window = new IOException("window");
        var services = new IOException("services");
        var steps = new List<string>();

        await lifetime.CloseAsync(
            tryHide: () => false,
            stopWindow: () => { steps.Add("window"); throw window; },
            stopServices: () => { steps.Add("drain"); return Task.FromException(services); },
            finalClose: () => steps.Add("close"));

        Assert.Equal(["window", "drain", "close"], steps);
        var error = Assert.IsType<AggregateException>(Assert.Single(log.Events).Exception);
        Assert.Equal([window, services], error.InnerExceptions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownFailureIsReportedOnceBeforeTheFinalWindowClose(bool synchronous)
    {
        using var log = new CapturedLog();
        var lifetime = new DesktopLifetime();
        var failure = new AggregateException(new IOException("fixture"));
        var closed = false;

        await lifetime.CloseAsync(
            tryHide: () => false,
            stopWindow: () => { },
            stopServices: () => synchronous ? throw failure : Task.FromException(failure),
            finalClose: () =>
            {
                Assert.True(lifetime.IsClosed);
                var error = Assert.Single(log.Events);
                Assert.Equal(LogEventLevel.Error, error.Level);
                Assert.Same(failure, error.Exception);
                closed = true;
            });

        Assert.True(closed);
    }
}
