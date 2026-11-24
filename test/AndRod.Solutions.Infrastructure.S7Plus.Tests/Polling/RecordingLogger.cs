using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Polling;

/// <summary>A logger that keeps every entry, for tests that check what was logged.</summary>
internal sealed class RecordingLogger : ILogger
{
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

    public int Count(LogLevel level) => Entries.Count(entry => entry.Level == level);

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    ) => Entries.Enqueue((logLevel, formatter(state, exception), exception));
}
