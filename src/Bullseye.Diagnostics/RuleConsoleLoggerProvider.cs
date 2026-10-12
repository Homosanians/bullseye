using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Bullseye.Diagnostics;

/// <summary>
/// Writes log lines to a text writer, filtered by a <see cref="LogRuleSource"/>. The
/// attributes a rule can match are the named properties of the message and of every
/// active scope, so <c>logger.BeginScope</c> with a camera id puts that camera's lines
/// under the camera's own severity rule.
/// </summary>
public sealed class RuleConsoleLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly LogRuleSource _rules;
    private readonly TextWriter _output;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, RuleLogger> _loggers = new(StringComparer.Ordinal);
    private readonly Lock _writeGate = new();
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public RuleConsoleLoggerProvider(LogRuleSource rules, TextWriter output, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(time);
        _rules = rules;
        _output = output;
        _time = time;
    }

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, name => new RuleLogger(this, name));

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
        // The writer belongs to the caller.
    }

    private static void Collect(object? state, Dictionary<string, string> attributes)
    {
        if (state is not IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            return;
        }

        foreach (KeyValuePair<string, object?> pair in pairs)
        {
            if (pair.Key != "{OriginalFormat}" && pair.Value is not null)
            {
                attributes[pair.Key] = Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }
    }

    private void Write(string category, LogLevel level, string message, Exception? exception, Dictionary<string, string> scope)
    {
        string time = _time.GetUtcNow().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        string context = scope.Count == 0
            ? string.Empty
            : " {" + string.Join(", ", scope.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}")) + "}";

        lock (_writeGate)
        {
            _output.WriteLine($"{time} {Label(level)} {category}: {message}{context}");
            if (exception is not null)
            {
                _output.WriteLine(exception.ToString());
            }
        }
    }

    private static string Label(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRCE",
        LogLevel.Debug => "DBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "FAIL",
        LogLevel.Critical => "CRIT",
        _ => "NONE",
    };

    private sealed class RuleLogger(RuleConsoleLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => owner._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None && logLevel >= owner._rules.Current.LowestLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var scope = new Dictionary<string, string>(StringComparer.Ordinal);
            owner._scopes.ForEachScope((scopeState, collected) => Collect(scopeState, collected), scope);

            var attributes = new Dictionary<string, string>(scope, StringComparer.Ordinal);
            Collect(state, attributes);

            if (owner._rules.Current.IsEnabled(category, logLevel, attributes))
            {
                owner.Write(category, logLevel, formatter(state, exception), exception, scope);
            }
        }
    }
}
