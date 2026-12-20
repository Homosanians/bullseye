using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Bullseye.Diagnostics;

/// <summary>
/// Hands each log line that passes the rules to a <see cref="JsonLinesFileWriter"/> as one
/// line of JSON (see <see cref="Format"/>). The writer belongs to the caller.
/// </summary>
public sealed class JsonLinesFileLoggerProvider(LogRuleSource rules, JsonLinesFileWriter writer, TimeProvider time)
    : RuleLoggerProviderBase(rules, time)
{
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    // Relaxed: log files are read by people and tools, not embedded in HTML; quotes and
    // control characters, newlines included, are still escaped.
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly JsonLinesFileWriter _writer = writer ?? throw new ArgumentNullException(nameof(writer));

    /// <summary>
    /// One line of JSON, without a newline: <c>t</c> (UTC, milliseconds), <c>l</c> (the
    /// console's label), <c>c</c>, <c>e</c> (event id, left out when 0), <c>mt</c> (template,
    /// left out when none), <c>m</c>, <c>p</c> (numbers and booleans as JSON numbers and
    /// booleans, everything else as text, a value whose ToString throws as <c>&lt;error&gt;</c>)
    /// and <c>x</c> (<c>type</c> and <c>text</c>, left out when there is no exception).
    /// </summary>
    public static string Format(LogLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var output = new ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(output, Options))
        {
            json.WriteStartObject();
            json.WriteString("t", line.Time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture));
            json.WriteString("l", Label(line.Level));
            json.WriteString("c", line.Category);
            if (line.EventId.Id != 0)
            {
                json.WriteNumber("e", line.EventId.Id);
            }

            if (line.Template is not null)
            {
                json.WriteString("mt", line.Template);
            }

            json.WriteString("m", line.Message);
            json.WriteStartObject("p");
            foreach (KeyValuePair<string, object?> pair in line.Properties)
            {
                WriteValue(json, pair.Key, pair.Value);
            }

            json.WriteEndObject();
            if (line.Exception is not null)
            {
                json.WriteStartObject("x");
                json.WriteString("type", line.Exception.GetType().FullName);
                json.WriteString("text", Text(line.Exception));
                json.WriteEndObject();
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    protected override void Write(LogLine line, IReadOnlyDictionary<string, string> scope) =>
        _writer.Enqueue(Format(line));

    private static void WriteValue(Utf8JsonWriter json, string name, object? value)
    {
        switch (value)
        {
            case null:
                json.WriteNull(name);
                break;
            case bool flag:
                json.WriteBoolean(name, flag);
                break;
            case byte or sbyte or short or ushort or int:
                json.WriteNumber(name, Convert.ToInt32(value, CultureInfo.InvariantCulture));
                break;
            case uint or long:
                json.WriteNumber(name, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong number:
                json.WriteNumber(name, number);
                break;
            case float number when float.IsFinite(number):
                json.WriteNumber(name, number);
                break;
            case double number when double.IsFinite(number):
                json.WriteNumber(name, number);
                break;
            case decimal number:
                json.WriteNumber(name, number);
                break;
            default:
                // NaN and infinities have no JSON number; they go as text like everything else.
                json.WriteString(name, Text(value));
                break;
        }
    }
}
