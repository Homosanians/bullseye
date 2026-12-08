using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Bullseye.Diagnostics;

/// <summary>
/// Filters log lines by a <see cref="LogRuleSource"/> and hands each line that passes to
/// <see cref="Write"/>. The attributes a rule can match are the named values of the message
/// and of every active scope, so <c>logger.BeginScope</c> with a camera id puts that
/// camera's lines under the camera's own severity rule. Logging never throws to the caller:
/// a value whose text cannot be had reads <c>&lt;error&gt;</c>, and a line that still fails
/// to write is dropped.
/// </summary>
public abstract class RuleLoggerProviderBase : ILoggerProvider, ISupportExternalScope
{
    /// <summary>The text that stands for a value, message or exception whose ToString throws.</summary>
    internal const string Unreadable = "<error>";

    private const string OriginalFormat = "{OriginalFormat}";

    private readonly LogRuleSource _rules;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, RuleLogger> _loggers = new(StringComparer.Ordinal);
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    protected RuleLoggerProviderBase(LogRuleSource rules, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(time);
        _rules = rules;
        _time = time;
    }

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, name => new RuleLogger(this, name));

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Writes a line that passed the rules. <paramref name="scope"/> holds the active scopes'
    /// values alone, as the invariant text the rules matched, for a provider that prints the
    /// scope apart from the message.
    /// </summary>
    protected abstract void Write(LogLine line, IReadOnlyDictionary<string, string> scope);

    protected virtual void Dispose(bool disposing)
    {
        // Nothing of its own to release; a subclass's output belongs to the caller.
    }

    /// <summary>The level as the console prints it: TRCE, DBUG, INFO, WARN, FAIL, CRIT.</summary>
    internal static string Label(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRCE",
        LogLevel.Debug => "DBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "FAIL",
        LogLevel.Critical => "CRIT",
        _ => "NONE",
    };

    /// <summary>A value as invariant text, or <see cref="Unreadable"/> when its ToString throws.</summary>
    internal static string Text(object? value)
    {
        try
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        catch (Exception)
        {
            return Unreadable;
        }
    }

    /// <summary>Adds the named, non-null values of a message or scope state; returns its template, if any.</summary>
    private static string? Collect(object? state, Dictionary<string, object?> values)
    {
        if (state is not IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            return null;
        }

        string? template = null;
        foreach (KeyValuePair<string, object?> pair in pairs)
        {
            if (pair.Key == OriginalFormat)
            {
                template = pair.Value as string;
            }
            else if (pair.Value is not null)
            {
                values[pair.Key] = pair.Value;
            }
        }

        return template;
    }

    private static Dictionary<string, string> Texts(Dictionary<string, object?> values)
    {
        var texts = new Dictionary<string, string>(values.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> pair in values)
        {
            texts[pair.Key] = Text(pair.Value);
        }

        return texts;
    }

    private sealed class RuleLogger(RuleLoggerProviderBase owner, string category) : ILogger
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

            try
            {
                var scopeValues = new Dictionary<string, object?>(StringComparer.Ordinal);
                owner._scopes.ForEachScope((scopeState, collected) => Collect(scopeState, collected), scopeValues);
                Dictionary<string, string> scope = Texts(scopeValues);

                var properties = new Dictionary<string, object?>(scopeValues, StringComparer.Ordinal);
                var messageValues = new Dictionary<string, object?>(StringComparer.Ordinal);
                string? template = Collect(state, messageValues);
                var attributes = new Dictionary<string, string>(scope, StringComparer.Ordinal);
                foreach (KeyValuePair<string, object?> pair in messageValues)
                {
                    properties[pair.Key] = pair.Value;
                    attributes[pair.Key] = Text(pair.Value);
                }

                if (!owner._rules.Current.IsEnabled(category, logLevel, attributes))
                {
                    return;
                }

                string message;
                try
                {
                    message = formatter(state, exception);
                }
                catch (Exception)
                {
                    message = Unreadable;
                }

                var line = new LogLine(owner._time.GetUtcNow(), logLevel, category, eventId, template, message, properties, exception);
                owner.Write(line, scope);
            }
            catch (Exception)
            {
                // Logging never throws to the caller: a line that cannot be written is dropped.
            }
        }
    }
}
