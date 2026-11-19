using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Infrastructure.OpcUa.IntegrationTests;

/// <summary>Keeps the log messages of the client or the test server, to observe what they did in the background.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    /// <summary>
    /// Set <c>OPCUA_IT_LOG=1</c> to also write the log to the console, to debug a test: messages from
    /// <see cref="LogLevel.Information"/> up, or all of them with <c>OPCUA_IT_LOG_LEVEL=debug</c>.
    /// </summary>
    private static readonly bool EchoToConsole = Environment.GetEnvironmentVariable("OPCUA_IT_LOG") == "1";

    private static readonly LogLevel EchoLevel =
        Environment.GetEnvironmentVariable("OPCUA_IT_LOG_LEVEL") == "debug" ? LogLevel.Trace : LogLevel.Information;

    private readonly ConcurrentQueue<(string Template, string Message)> _entries = new();
    private readonly string _name;

    /// <param name="name">Prefixes the messages echoed to the console.</param>
    public CapturingLoggerProvider(string name)
    {
        _name = name;
    }

    /// <summary>Whether a message was logged from a template containing <paramref name="templatePart"/>.</summary>
    public bool Contains(string templatePart)
    {
        return _entries.Any(e => e.Template.Contains(templatePart, StringComparison.Ordinal));
    }

    public int Count(string templatePart)
    {
        return _entries.Count(e => e.Template.Contains(templatePart, StringComparison.Ordinal));
    }

    /// <summary>Waits until a message from a template containing <paramref name="templatePart"/> is logged.</summary>
    public async Task WaitForAsync(string templatePart, int count = 1)
    {
        using CancellationTokenSource timeout = TestWait.CreateTimeout();

        try
        {
            while (Count(templatePart) < count)
            {
                await Task.Delay(50, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (TestWait.TimedOut(timeout))
        {
            Assert.Fail(
                $"Expected {count} log message(s) containing '{templatePart}' within "
                    + $"{TestWait.Timeout.TotalSeconds:0}s. Logged:\n"
                    + string.Join("\n", _entries.Select(e => e.Message))
            );
        }
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new Logger(this);
    }

    public void Dispose() { }

    private sealed class Logger(CapturingLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            // The template ({OriginalFormat}) does not change with the logged values.
            string template =
                (state as IReadOnlyList<KeyValuePair<string, object?>>)
                    ?.FirstOrDefault(p => p.Key == "{OriginalFormat}")
                    .Value as string
                ?? string.Empty;

            string message = formatter(state, exception);
            provider._entries.Enqueue((template, message));

            if (EchoToConsole && logLevel >= EchoLevel)
            {
                Console.WriteLine($"[{provider._name}] [{logLevel}] {message} {exception?.Message}");
            }
        }
    }
}
