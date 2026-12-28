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
            beginShutdown: () =>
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
            beginShutdown: () => { stops++; return services.Task; },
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
    public async Task ShutdownFailureIsReportedOnceBeforeTheFinalWindowClose()
    {
        using var log = new CapturedLog();
        var lifetime = new DesktopLifetime();
        var failure = new AggregateException(new IOException("fixture"));
        var closed = false;

        await lifetime.CloseAsync(
            tryHide: () => false,
            beginShutdown: () => Task.FromException(failure),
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
