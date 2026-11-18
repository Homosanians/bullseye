using System.Text.Json;

namespace Bullseye.Control.Domain.Events;

/// <summary>
/// What a module's tier-2 work added to an object's own event, when its manifest says its results enrich that event
/// (<see cref="Modules.ModuleTier2.EnrichesObjectEvent"/>) instead of making one. Each module's part is one key of <see cref="BoxEvent.Data"/>,
/// <see cref="Prefix"/> and the module's id, holding JSON text; the event's source, kind, times and id are never touched. Pure.
/// </summary>
public static class EventEnrichment
{
    /// <summary>What begins the key of every module's part.</summary>
    public const string Prefix = "enrichment.";

    /// <summary>The name, in a part, of its values: a JSON object of attribute to value.</summary>
    public const string AttributesName = "attributes";

    /// <summary>The name, in a part, of each value's probability: a JSON object of attribute to number.</summary>
    public const string ConfidencesName = "attributeConfidences";

    /// <summary>The name, in a part, of the ids of the <c>enrichments</c> rows it names: a JSON array.</summary>
    public const string RowsName = "enrichmentIds";

    /// <summary>The name, in a part, of its surest model value's probability; 0 when it names none.</summary>
    public const string ConfidenceName = "confidence";

    /// <summary>The name, in a part, of how many image vectors the object has: a new one is news to a sentence, whatever the values say.</summary>
    public const string VectorsName = "vectors";

    /// <summary>The name, in a part, of the mark of a re-index of old footage: what it says is kept and found, and alerts no one.</summary>
    public const string QuietName = "quiet";

    /// <summary>
    /// How long after a track ended a module's result may still tell anyone: longer than a live job's normal wait for its footage and its turn.
    /// A result that comes later (work held back by the budget, a queue that was stopped) is kept and found, and is no news.
    /// </summary>
    public static readonly TimeSpan NoticeWindow = TimeSpan.FromMinutes(5);

    /// <summary>The key of a module's part.</summary>
    public static string KeyOf(string moduleId)
    {
        ArgumentException.ThrowIfNullOrEmpty(moduleId);
        return Prefix + moduleId;
    }

    /// <summary>True for a key a module's part is kept under.</summary>
    public static bool IsKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.Length > Prefix.Length && key.StartsWith(Prefix, StringComparison.Ordinal);
    }

    /// <summary>Whether any module has enriched the event.</summary>
    public static bool Has(IReadOnlyDictionary<string, string> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Keys.Any(IsKey);
    }

    /// <summary>The JSON text of a module's part.</summary>
    public static string Json(IReadOnlyDictionary<string, string> attributes, IReadOnlyDictionary<string, double> confidences,
        IEnumerable<string> rows, double confidence, int vectors, bool quiet = false)
    {
        var part = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [AttributesName] = attributes,
            [ConfidencesName] = confidences,
            [RowsName] = rows,
            [ConfidenceName] = confidence,
            [VectorsName] = vectors,
        };
        if (quiet)
        {
            part[QuietName] = true;
        }

        return JsonSerializer.Serialize(part);
    }

    /// <summary>
    /// Whether what was added to the event tells no one: a part of it was written by a re-index (<see cref="QuietName"/>), or the event itself was found later,
    /// by a second look at frames the detector had no time for (<see cref="Analysis.FoundLater"/>), and whatever is added to it is as old as it is.
    /// </summary>
    public static bool IsQuiet(IReadOnlyDictionary<string, string> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (Analysis.FoundLater.Of(data))
        {
            return true;
        }

        foreach ((string key, string text) in data)
        {
            if (!IsKey(key))
            {
                continue;
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty(QuietName, out JsonElement quiet) && quiet.ValueKind == JsonValueKind.True)
                {
                    return true;
                }
            }
            catch (JsonException)
            {
                // A part that cannot be read says nothing.
            }
        }

        return false;
    }

    /// <summary>Whether what was added to the event is still news at <paramref name="now"/>: not a re-index's, and its track is live or just ended.</summary>
    public static bool MayTell(BoxEvent e, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(e);
        return !IsQuiet(e.Data) && (e.EndUtc is not { } end || now - end <= NoticeWindow);
    }

    /// <summary>The <paramref name="member"/> of the object <paramref name="name"/> in the event's parts, from the first part that has it; null when none does.</summary>
    public static JsonElement? Find(IReadOnlyDictionary<string, string> data, string name, string member)
    {
        ArgumentNullException.ThrowIfNull(data);
        foreach ((string key, string text) in data)
        {
            if (IsKey(key) && Member(text, name, member) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static JsonElement? Member(string text, string name, string member)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out JsonElement values) && values.ValueKind == JsonValueKind.Object
                && values.TryGetProperty(member, out JsonElement value)
                ? value.Clone()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
