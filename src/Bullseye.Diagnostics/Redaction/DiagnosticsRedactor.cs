using System.Text.Json.Nodes;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// Hides sensitive values in a diagnostics file: by field for log properties and JSON fields, and in free text for
/// the seeded values and the address, MAC, email, path and URL patterns. One instance per bundle.
/// </summary>
public sealed class DiagnosticsRedactor
{
    /// <summary>
    /// Builds a redactor over <paramref name="seed"/>. With <paramref name="hide"/> off only secrets go.
    /// <paramref name="templateWords"/> are the words of the log message templates, which a seeded value never replaces in free text.
    /// </summary>
    public DiagnosticsRedactor(RedactionSeed seed, TokenKey key, bool hide, IEnumerable<string> templateWords) =>
        throw new NotImplementedException();

    /// <summary>How many values each rule replaced in each file (file, rule, count); no values.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Counts => throw new NotImplementedException();

    /// <summary>Hides sensitive values in free text.</summary>
    public string Text(string text) => throw new NotImplementedException();

    /// <summary>Hides a field by its key: safe values pass, known keys get their kind's token, other strings a token.</summary>
    public JsonNode? Field(string key, JsonNode? value) => throw new NotImplementedException();

    /// <summary>Hides one JSON log line: the message and exception as free text, the properties by field.</summary>
    public JsonObject LogLine(JsonObject line) => throw new NotImplementedException();

    /// <summary>Counts what follows under <paramref name="name"/>.</summary>
    public void BeginFile(string name) => throw new NotImplementedException();
}
