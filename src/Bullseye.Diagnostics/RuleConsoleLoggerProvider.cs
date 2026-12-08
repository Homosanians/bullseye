using System.Globalization;

namespace Bullseye.Diagnostics;

/// <summary>
/// Writes log lines that pass the rules to a text writer as
/// <c>HH:mm:ss.fff LABEL category: message {Scope=value, …}</c>, the exception's text on the
/// lines after it. Only the scopes' values are printed after the message; the message's own
/// values are already in its text.
/// </summary>
public sealed class RuleConsoleLoggerProvider : RuleLoggerProviderBase
{
    private readonly TextWriter _output;
    private readonly Lock _writeGate = new();

    public RuleConsoleLoggerProvider(LogRuleSource rules, TextWriter output, TimeProvider time)
        : base(rules, time)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
    }

    protected override void Write(LogLine line, IReadOnlyDictionary<string, string> scope)
    {
        string time = line.Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        string context = scope.Count == 0
            ? string.Empty
            : " {" + string.Join(", ", scope.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}")) + "}";

        lock (_writeGate)
        {
            _output.WriteLine($"{time} {Label(line.Level)} {line.Category}: {line.Message}{context}");
            if (line.Exception is not null)
            {
                _output.WriteLine(line.Exception.ToString());
            }
        }
    }
}
