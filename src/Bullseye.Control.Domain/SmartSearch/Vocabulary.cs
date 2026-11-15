using System.Reflection;
using System.Text.Json;

namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>One attribute of the vocabulary: its name, the object labels it is said of (<c>*</c> for every label), and its values.</summary>
public sealed record VocabularyEntry(string Attribute, IReadOnlyList<string> Labels, IReadOnlyList<string> Values);

/// <summary>
/// Smart search's attribute vocabulary (1g D5): data in <c>attributes.json</c>, versioned and add-only. What ships is what Task 1 found the
/// chosen models can tell apart: the colours from zero-shot, and the direction from the box path. Clothing types, bag
/// and hat wait on the attribute model's measurement (V4) and are added then. Words for each value come from the module's i18n namespace.
/// </summary>
public static class Vocabulary
{
    /// <summary>The attribute every label has, made from the track's path (<see cref="SmartSearch.Direction"/>), not by a model.</summary>
    public const string Direction = "direction";

    /// <summary>The label an entry names to be said of every label.</summary>
    public const string EveryLabel = "*";

    private static readonly (int Version, IReadOnlyList<VocabularyEntry> Entries) Loaded = Load();

    /// <summary>The vocabulary's version: raised whenever an attribute or value is added.</summary>
    public static int Version => Loaded.Version;

    /// <summary>Every attribute, in the file's order.</summary>
    public static IReadOnlyList<VocabularyEntry> All => Loaded.Entries;

    /// <summary>
    /// Whether <paramref name="value"/> is a value of <paramref name="attribute"/> said of objects labelled <paramref name="label"/>: what a
    /// model answers outside it is not stored, so a search key is always one the vocabulary names.
    /// </summary>
    public static bool Knows(string? label, string attribute, string value) =>
        All.Any(entry => string.Equals(entry.Attribute, attribute, StringComparison.Ordinal)
            && entry.Labels.Any(each => each == EveryLabel || string.Equals(each, label, StringComparison.Ordinal))
            && entry.Values.Contains(value, StringComparer.Ordinal));

    /// <summary>The search key of a value: <c>&lt;attribute&gt;:&lt;value&gt;</c> (D3, indexed by <c>enrichments_by_key</c>).</summary>
    public static string KeyOf(string attribute, string value) => attribute + ":" + value;

    private static (int, IReadOnlyList<VocabularyEntry>) Load()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SmartSearch/attributes.json")
            ?? throw new InvalidOperationException("The smart search vocabulary is not in the build.");
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        var entries = new List<VocabularyEntry>();
        foreach (JsonElement entry in root.GetProperty("attributes").EnumerateArray())
        {
            entries.Add(new VocabularyEntry(
                entry.GetProperty("attribute").GetString()!,
                [.. entry.GetProperty("labels").EnumerateArray().Select(each => each.GetString()!)],
                [.. entry.GetProperty("values").EnumerateArray().Select(each => each.GetString()!)]));
        }

        return (root.GetProperty("version").GetInt32(), entries);
    }
}
