using System.Collections;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// Stands between the libraries the probe uses and the log they write to. A library's log
/// line is a template the library's authors wrote, filled with values of which some come
/// from a camera: an address, a status text, a reason. The probe does not go by what each
/// line of each library holds today; it goes by the kind of each value.
/// <list type="bullet">
/// <item>Numbers, names from the code (enums), booleans and times are written as they are.</item>
/// <item>Every other value, text above all, is untrusted: it goes through <see cref="HostScrubber.Untrusted"/>, and the line is written at Debug whatever level the library gave it. So a line that carries an address or a camera's words is seen only under <c>--debug-camera</c>, and cleaned.</item>
/// <item>A message without a template is untrusted as a whole. So is a template that has no value to fill in, unless it comes from one of this project's own libraries (a category that begins with <c>Bullseye.</c>).</item>
/// <item>An exception is never handed on, because the log would print all of it. The line names its type, and its message follows on a line of its own at Debug, cleaned.</item>
/// </list>
/// The lines of the probe's own category are passed through unchanged: the probe cleans
/// what it puts into them, piece by piece.
/// </summary>
public sealed class GuardedLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    /// <summary>The categories of this project's libraries, whose templates are known to be fixed text.</summary>
    private const string OwnLibraries = "Bullseye.";

    private readonly ILoggerProvider _inner;
    private readonly HostScrubber _scrubber;
    private readonly string _trustedCategory;

    public GuardedLoggerProvider(ILoggerProvider inner, HostScrubber scrubber, string trustedCategory)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(scrubber);
        ArgumentNullException.ThrowIfNull(trustedCategory);
        _inner = inner;
        _scrubber = scrubber;
        _trustedCategory = trustedCategory;
    }

    public ILogger CreateLogger(string categoryName)
    {
        ILogger logger = _inner.CreateLogger(categoryName);
        return string.Equals(categoryName, _trustedCategory, StringComparison.Ordinal)
            ? logger
            : new GuardedLogger(logger, _scrubber, categoryName.StartsWith(OwnLibraries, StringComparison.Ordinal));
    }

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => (_inner as ISupportExternalScope)?.SetScopeProvider(scopeProvider);

    public void Dispose()
    {
        // The provider behind this one belongs to the caller.
    }

    private sealed class GuardedLogger(ILogger inner, HostScrubber scrubber, bool ownLibrary) : ILogger
    {
        private const string TemplateKey = "{OriginalFormat}";

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!inner.IsEnabled(logLevel))
            {
                return;
            }

            IReadOnlyList<KeyValuePair<string, object?>> values = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
            (string message, bool untrusted) = Render(values) ?? (scrubber.Untrusted(formatter(state, null), HostScrubber.DetailCap), true);
            if (exception is not null)
            {
                message = $"{message} [{exception.GetType().Name}]";
            }

            LogLevel written = untrusted && logLevel > LogLevel.Debug ? LogLevel.Debug : logLevel;
            var line = new Rendered(values, message);
            inner.Log(written, eventId, line, null, static (rendered, _) => rendered.Message);
            if (exception is not null && inner.IsEnabled(LogLevel.Debug))
            {
                var words = new Rendered(values, $"{exception.GetType().Name}: {scrubber.Untrusted(exception.Message, HostScrubber.DetailCap)}");
                inner.Log(LogLevel.Debug, eventId, words, null, static (rendered, _) => rendered.Message);
            }
        }

        /// <summary>
        /// Fills the template with the values, the untrusted ones cleaned. Null when there is
        /// no template or it cannot be read; the caller then treats the whole message as untrusted.
        /// </summary>
        private (string Message, bool Untrusted)? Render(IReadOnlyList<KeyValuePair<string, object?>> values)
        {
            if (values.FirstOrDefault(pair => pair.Key == TemplateKey).Value is not string template)
            {
                return null;
            }

            // A template without a value to fill in may be no template at all: a library that logs a
            // text it built itself, with a camera's words in it, hands that text over as the template.
            // This project's libraries log through fixed templates only; of others it is not known.
            if (!ownLibrary && !template.Contains('{', StringComparison.Ordinal))
            {
                return null;
            }

            var message = new StringBuilder(template.Length + 32);
            bool untrusted = false;
            for (int i = 0; i < template.Length; i++)
            {
                char letter = template[i];
                bool doubled = i + 1 < template.Length && template[i + 1] == letter;
                if (letter is '{' or '}' && doubled)
                {
                    message.Append(letter);
                    i++;
                }
                else if (letter == '{')
                {
                    int end = template.IndexOf('}', i);
                    if (end < 0)
                    {
                        return null;
                    }

                    // {Name}, {Name:format} or {Name,width}; a width is not honoured.
                    string hole = template[(i + 1)..end];
                    int colon = hole.IndexOf(':', StringComparison.Ordinal);
                    string? format = colon < 0 ? null : hole[(colon + 1)..];
                    string name = (colon < 0 ? hole : hole[..colon]).Split(',')[0].TrimStart('@', '$');
                    int found = Enumerable.Range(0, values.Count).FirstOrDefault(index => values[index].Key == name, -1);
                    if (found < 0)
                    {
                        return null;
                    }

                    message.Append(Show(values[found].Value, format, ref untrusted));
                    i = end;
                }
                else
                {
                    message.Append(letter);
                }
            }

            return (message.ToString(), untrusted);
        }

        private string Show(object? value, string? format, ref bool untrusted)
        {
            switch (value)
            {
                case null:
                    return "(null)";
                case bool flag:
                    return flag ? "True" : "False";
                case sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal
                    or Enum or TimeSpan or DateTimeOffset or DateTime or Guid:
                    return ((IFormattable)value).ToString(format, CultureInfo.InvariantCulture);
                default:
                    untrusted = true;
                    return scrubber.Untrusted(Convert.ToString(value, CultureInfo.InvariantCulture), HostScrubber.DetailCap);
            }
        }
    }

    /// <summary>
    /// A log line with its message already made. It still gives the values of the original
    /// line, because the rules that decide whether a line is written look at them.
    /// </summary>
    private sealed class Rendered(IReadOnlyList<KeyValuePair<string, object?>> values, string message) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public string Message { get; } = message;

        public int Count => values.Count;

        public KeyValuePair<string, object?> this[int index] => values[index];

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() => Message;
    }
}
