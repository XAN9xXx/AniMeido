using AniMeido.App.Services;
using AniMeido.Contracts.Playback;
using AniMeido.PluginProtocol;
using Microsoft.Extensions.Logging;

namespace AniMeido.Tests;

public sealed partial class PluginHostSupervisorRestartTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlaybackContextProvider_ActualReadFailureReturnsNullAndWarnsOnce(bool timeout)
    {
        var fixture = await CreateAsync();
        await using var supervisor = fixture.Supervisor;
        Exception failure = timeout
            ? new TimeoutException("Synthetic playback context timeout.")
            : new InvalidOperationException("Synthetic playback context failure.");
        var session = Assert.Single(fixture.Sessions);
        session.ActiveContextRequest = _ => Task.FromException<HostedActivePlaybackContext?>(failure);
        var logger = new RecordingLogger<HostedActivePlaybackContextProvider>();
        var provider = new HostedActivePlaybackContextProvider(supervisor, logger);

        var result = await provider.GetActiveContextAsync().WaitAsync(Budget);

        Assert.Null(result);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Same(failure, entry.Exception);
        Assert.Empty(fixture.Logger.Entries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlaybackContextProvider_ContinuesPastAnEmptyOrClosedCommandSession(bool disconnected)
    {
        // v5 清单里的播放入口与运行中的上下文提供者是两件事。
        var fixture = await CreateAsync(includeSecondSession: true);
        await using var supervisor = fixture.Supervisor;
        var observed = new DateTimeOffset(2026, 6, 1, 18, 0, 0, TimeSpan.FromHours(8));
        var context = new HostedActivePlaybackContext(42, "合成作品", 3, 72.5, observed);
        var requests = 0;
        foreach (var session in fixture.Sessions)
        {
            session.ActiveContextRequest = _ =>
            {
                if (++requests == 1 && disconnected)
                    throw new IOException("通道已断开");
                return Task.FromResult<HostedActivePlaybackContext?>(requests == 1 ? null : context);
            };
        }

        var logger = new RecordingLogger<HostedActivePlaybackContextProvider>();
        var provider = new HostedActivePlaybackContextProvider(supervisor, logger);
        var active = await provider.GetActiveContextAsync().WaitAsync(Budget);

        Assert.Equal(new ActiveAnimePlaybackContext(42, "合成作品", 3, 72.5, observed), active);
        Assert.Equal(2, requests);
        Assert.Empty(logger.Entries);
        Assert.All(fixture.Sessions, session => Assert.Equal(1, session.StartCount));
    }

    [Fact]
    public async Task PlaybackContextProvider_NoPlaybackCapabilityAndNullContextDoesNotWarn()
    {
        var fixture = await CreateAsync();
        await using var supervisor = fixture.Supervisor;
        Assert.True(Assert.Single(fixture.Sessions).IsRunning);
        var logger = new RecordingLogger<HostedActivePlaybackContextProvider>();
        var provider = new HostedActivePlaybackContextProvider(supervisor, logger);

        var result = await provider.GetActiveContextAsync().WaitAsync(Budget);

        Assert.Null(result);
        Assert.Empty(logger.Entries);
        Assert.Empty(fixture.Logger.Entries);
    }

    [Fact]
    public async Task PlaybackContextProvider_NoRunningHostReturnsNullWithoutWarning()
    {
        var fixture = await CreateAsync();
        await using var supervisor = fixture.Supervisor;
        var session = Assert.Single(fixture.Sessions);
        await StatusAsync(supervisor, "Fixture 已关闭，用到时会自动启动", () => session.Exit(0));
        var logger = new RecordingLogger<HostedActivePlaybackContextProvider>();
        var provider = new HostedActivePlaybackContextProvider(supervisor, logger);

        var result = await provider.GetActiveContextAsync().WaitAsync(Budget);

        Assert.Null(result);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task PlaybackContextProvider_CancellationPropagatesWithoutWarning()
    {
        var fixture = await CreateAsync();
        await using var supervisor = fixture.Supervisor;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var failure = new OperationCanceledException("Synthetic playback context cancellation.", cancellation.Token);
        Assert.Single(fixture.Sessions).ActiveContextRequest = token =>
        {
            Assert.Equal(cancellation.Token, token);
            return Task.FromException<HostedActivePlaybackContext?>(failure);
        };
        var logger = new RecordingLogger<HostedActivePlaybackContextProvider>();
        var provider = new HostedActivePlaybackContextProvider(supervisor, logger);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.GetActiveContextAsync(cancellation.Token).WaitAsync(Budget));

        Assert.Same(failure, actual);
        Assert.Empty(logger.Entries);
        Assert.Empty(fixture.Logger.Entries);
    }
}
