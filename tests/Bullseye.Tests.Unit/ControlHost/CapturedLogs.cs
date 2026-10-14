using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Every log line of every category at every level, with the values of its properties, for a test
/// to search: what a log shipper would see, Microsoft's own lines included.
/// </summary>
internal sealed class CapturedLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<Line> _lines = new();

    public IReadOnlyList<Line> Lines => [.. _lines];

    /// <summary>The whole log as one text: messages, property values and exceptions.</summary>
    public string Text => string.Join('\n', _lines.Select(line => line.ToString()));

    public ILogger CreateLogger(string categoryName) => new Writer(this, categoryName);

    public void Dispose()
    {
    }

    internal sealed record Line(string Category, LogLevel Level, string Message, IReadOnlyList<string> Values, string? Exception)
    {
        public override string ToString() => $"{Level} {Category}: {Message} [{string.Join(" | ", Values)}] {Exception}";
    }

    private sealed class Writer(CapturedLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            List<string> values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? [.. pairs.Select(pair => $"{pair.Key}={pair.Value}")]
                : [];
            owner._lines.Enqueue(new Line(category, logLevel, formatter(state, exception), values, exception?.ToString()));
        }
    }
}
