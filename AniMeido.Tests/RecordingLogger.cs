using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace AniMeido.Tests;

internal sealed record RecordedLog(LogLevel Level, Exception? Exception, string Message);

internal sealed class RecordingLogger<T>(
    LogLevel minimumLevel = LogLevel.Trace,
    Action<RecordedLog>? onWrite = null) : RecordingLogger(minimumLevel, onWrite), ILogger<T>;

internal class RecordingLogger(
    LogLevel minimumLevel = LogLevel.Trace,
    Action<RecordedLog>? onWrite = null) : ILogger
{
    private readonly ConcurrentQueue<RecordedLog> _entries = new();

    public IReadOnlyCollection<RecordedLog> Entries => _entries;

    public void Clear() => _entries.Clear();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= minimumLevel;

    public RecordedLog AssertSingleFailureWithout(LogLevel level, string privateValue)
    {
        var entry = Assert.Single(Entries);
        Assert.Equal(level, entry.Level);
        Assert.NotNull(entry.Exception);
        Assert.DoesNotContain(privateValue, entry.Message);
        return entry;
    }

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var entry = new RecordedLog(logLevel, exception, formatter(state, exception));
        _entries.Enqueue(entry);
        onWrite?.Invoke(entry);
    }
}
