using Serilog;
using Serilog.Core;
using Serilog.Events;
using System.Collections.Concurrent;

namespace AniMeido.Tests;

/// <summary>临时接管进程级 Serilog。只在禁止并行的测试集合中使用。</summary>
internal sealed class CapturedLog : IDisposable
{
    private readonly Serilog.ILogger _previous = Log.Logger;
    private readonly EventSink _sink = new();
    private readonly Logger _logger;

    internal CapturedLog()
    {
        _logger = new LoggerConfiguration().WriteTo.Sink(_sink).CreateLogger();
        Log.Logger = _logger;
    }

    internal IReadOnlyCollection<LogEvent> Events => _sink.Events;

    public void Dispose()
    {
        Log.Logger = _previous;
        _logger.Dispose();
    }

    private sealed class EventSink : ILogEventSink
    {
        internal ConcurrentQueue<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }
}
