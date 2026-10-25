using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Bullseye.Control.Domain.Events;

/// <summary>How a topic's messages describe an event.</summary>
public enum TopicShape
{
    /// <summary>A property that goes true and false (<c>IsMotion</c>): the event lasts from the one to the other.</summary>
    State,

    /// <summary>One message for each occurrence: pulses of one key are folded into one event (<see cref="PulseFolder"/>).</summary>
    Pulse,
}

/// <summary>What the box makes of a topic.</summary>
/// <param name="Topic">The topic as the file writes it: no namespace prefixes.</param>
/// <param name="Source">One of <see cref="CameraEventSources"/>.</param>
/// <param name="Kind">The kind within the source.</param>
/// <param name="Shape">State or pulse.</param>
/// <param name="EndAfter">For a pulse, how long without a new one ends the event. Null for a state.</param>
/// <param name="StateProperty">For a state, the name of the data item that goes true and false.</param>
public sealed record TopicRule(string Topic, string Source, string Kind, TopicShape Shape, TimeSpan? EndAfter, string? StateProperty)
{
    /// <summary>True for a rule of the map's file; false for the one <see cref="TopicMap.Resolve"/> makes up for a topic the file does not name.</summary>
    public bool Mapped { get; init; }

    /// <summary>
    /// The name of the map's group of alternates this topic is in (topics a camera sends side by side for one occurrence, such as a
    /// rule-engine motion and a video-source motion alarm), or null. Only a group the map names is one occurrence; two topics that only
    /// share a kind are two.
    /// </summary>
    public string? Alternates { get; init; }
}

/// <summary>
/// Turns the topics a camera sends into a source and a kind. The map is a file (<c>topic-map.json</c>): a generic entry that holds
/// the ONVIF-standard topics, and an entry for each vendor, found by a word of the manufacturer string the camera reports. A
/// topic is matched with its namespace prefixes dropped and its case ignored, in the camera's vendor entry first. A topic with no
/// rule is kept, as a pulse of the Profile T source with a kind of <c>vendor.</c> and the topic, so nothing a camera says is lost.
/// </summary>
public sealed class TopicMap
{
    /// <summary>The name of the entry that holds the standard topics.</summary>
    public const string Generic = "generic";

    /// <summary>How long a pulse of a topic with no rule goes on for.</summary>
    public static readonly TimeSpan UnknownEndAfter = TimeSpan.FromSeconds(10);

    private const int MaxKindLength = 80;

    private readonly Dictionary<string, Dictionary<string, TopicRule>> _entries;
    private readonly List<(string Name, string[] Manufacturers)> _vendors;

    private TopicMap(Dictionary<string, Dictionary<string, TopicRule>> entries, List<(string, string[])> vendors)
    {
        _entries = entries;
        _vendors = vendors;
    }

    /// <summary>The vendor entries' names.</summary>
    public IEnumerable<string> Vendors => _vendors.Select(vendor => vendor.Name);

    /// <summary>Every rule of every entry, with the entry's name.</summary>
    public IEnumerable<(string Entry, TopicRule Rule)> Rules => _entries.SelectMany(entry => entry.Value.Values.Select(rule => (entry.Key, rule)));

    /// <summary>Reads the file. Throws <see cref="InvalidDataException"/> when it is not a map this version understands.</summary>
    public static TopicMap Load(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The topic map is not JSON.", error);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The topic map is not an object.");
            }

            var entries = new Dictionary<string, Dictionary<string, TopicRule>>(StringComparer.OrdinalIgnoreCase);
            var vendors = new List<(string, string[])>();
            entries[Generic] = ReadRules(Member(root, "generic"), Generic);
            if (root.TryGetProperty("vendors", out JsonElement vendorList))
            {
                if (vendorList.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException("vendors is not a list.");
                }

                foreach (JsonElement vendor in vendorList.EnumerateArray())
                {
                    string name = Text(vendor, "name");
                    if (entries.ContainsKey(name))
                    {
                        throw new InvalidDataException("A vendor is listed twice.");
                    }

                    string[] manufacturers = [.. Member(vendor, "manufacturers").EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString()! : throw new InvalidDataException("A manufacturer is not text."))];
                    entries[name] = ReadRules(Member(vendor, "rules"), name);
                    vendors.Add((name, manufacturers));
                }
            }

            RejectTopicsWithTwoSources(entries);
            if (root.TryGetProperty("alternates", out JsonElement groups))
            {
                ReadAlternates(groups, entries);
            }

            return new TopicMap(entries, vendors);
        }
    }

    /// <summary>
    /// The vendor entry for a manufacturer string as <c>GetDeviceInformation</c> gives it: the first vendor with a listed word in
    /// it, ignoring case. <see cref="Generic"/> when none matches or the string is empty.
    /// </summary>
    public string VendorOf(string? manufacturer)
    {
        if (string.IsNullOrWhiteSpace(manufacturer))
        {
            return Generic;
        }

        foreach ((string name, string[] words) in _vendors)
        {
            if (words.Any(word => word.Length > 0 && manufacturer.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                return name;
            }
        }

        return Generic;
    }

    /// <summary>
    /// The rule for a topic, matched on the topic with namespace prefixes dropped and case ignored, for the camera's vendor entry first
    /// and then the generic one. A topic with no rule becomes Source=onvif_profile_t, Kind="vendor.&lt;topic&gt;", Pulse, EndAfter 10 s.
    /// </summary>
    public TopicRule Resolve(string? vendor, string topic)
    {
        ArgumentNullException.ThrowIfNull(topic);
        string normal = Normalize(topic);
        string key = normal.ToLowerInvariant();
        if (vendor is not null && !string.Equals(vendor, Generic, StringComparison.OrdinalIgnoreCase)
            && _entries.TryGetValue(vendor, out Dictionary<string, TopicRule>? own) && own.TryGetValue(key, out TopicRule? ruled))
        {
            return ruled;
        }

        if (_entries[Generic].TryGetValue(key, out TopicRule? standard))
        {
            return standard;
        }

        return new TopicRule(
            normal,
            CameraEventSources.ProfileT,
            CameraEventKinds.VendorPrefix + Clean(normal),
            TopicShape.Pulse,
            UnknownEndAfter,
            null);
    }

    /// <summary>The topic with the namespace prefix of each segment dropped: <c>tns1:RuleEngine/tnsaxis:Motion</c> is <c>RuleEngine/Motion</c>.</summary>
    public static string Normalize(string topic)
    {
        ArgumentNullException.ThrowIfNull(topic);
        string[] parts = topic.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            int colon = parts[i].LastIndexOf(':');
            if (colon >= 0)
            {
                parts[i] = parts[i][(colon + 1)..];
            }
        }

        return string.Join('/', parts.Where(part => part.Length > 0));
    }

    // A kind is stored and offered in filters: letters, digits and a few marks, of a bounded length, whatever the camera wrote.
    private static string Clean(string normal)
    {
        var text = new StringBuilder(Math.Min(normal.Length, MaxKindLength));
        foreach (char c in normal)
        {
            if (text.Length >= MaxKindLength)
            {
                break;
            }

            text.Append(char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '.' ? c : '_');
        }

        return text.Length == 0 ? "unnamed" : text.ToString();
    }

    private static Dictionary<string, TopicRule> ReadRules(JsonElement list, string entry)
    {
        if (list.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The rules of an entry are not a list.");
        }

        var rules = new Dictionary<string, TopicRule>(StringComparer.Ordinal);
        foreach (JsonElement item in list.EnumerateArray())
        {
            string topic = Normalize(Text(item, "topic"));
            string source = Text(item, "source");
            string kind = Text(item, "kind");
            if (!CameraEventSources.IsKnown(source))
            {
                throw new InvalidDataException($"The entry {entry} names a source this version does not know.");
            }

            TopicShape shape = Text(item, "shape").ToLowerInvariant() switch
            {
                "state" => TopicShape.State,
                "pulse" => TopicShape.Pulse,
                _ => throw new InvalidDataException("A shape is neither state nor pulse."),
            };
            TimeSpan? endAfter = null;
            if (item.TryGetProperty("endAfterSeconds", out JsonElement seconds) && seconds.ValueKind != JsonValueKind.Null)
            {
                if (!seconds.TryGetDouble(out double value) || value <= 0 || value > 3600)
                {
                    throw new InvalidDataException("An end timeout is not from 0 to 3600 seconds.");
                }

                endAfter = TimeSpan.FromSeconds(value);
            }

            string? property = item.TryGetProperty("stateProperty", out JsonElement named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
            if (shape == TopicShape.State && string.IsNullOrEmpty(property))
            {
                throw new InvalidDataException("A state rule names no property.");
            }

            if (shape == TopicShape.Pulse)
            {
                endAfter ??= TimeSpan.FromSeconds(10);
                property = null;
            }
            else
            {
                endAfter = null;
            }

            if (!rules.TryAdd(topic.ToLowerInvariant(), new TopicRule(topic, source, kind, shape, endAfter, property) { Mapped = true }))
            {
                throw new InvalidDataException($"The entry {entry} holds a topic twice.");
            }
        }

        return rules;
    }

    // The groups of alternates: state topics of the generic entry, of one source and kind, that a camera sends side by side for one
    // occurrence. A topic is in one group at most. A vendor's rule for a member is in the group too when it keeps the member's source,
    // kind and shape; one that makes the topic something else is not.
    private static void ReadAlternates(JsonElement groups, Dictionary<string, Dictionary<string, TopicRule>> entries)
    {
        if (groups.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("alternates is not a list.");
        }

        var grouped = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement group in groups.EnumerateArray())
        {
            string name = Text(group, "name");
            if (!names.Add(name))
            {
                throw new InvalidDataException("A group of alternates is named twice.");
            }

            JsonElement topics = Member(group, "topics");
            if (topics.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The topics of a group of alternates are not a list.");
            }

            List<TopicRule> members = [];
            foreach (JsonElement item in topics.EnumerateArray())
            {
                string key = Normalize(item.ValueKind == JsonValueKind.String ? item.GetString()! : throw new InvalidDataException("A topic of a group of alternates is not text.")).ToLowerInvariant();
                if (!entries[Generic].TryGetValue(key, out TopicRule? rule) || rule.Shape != TopicShape.State)
                {
                    throw new InvalidDataException("A group of alternates names a topic that is no state topic of the generic entry.");
                }

                if (!grouped.TryAdd(key, name))
                {
                    throw new InvalidDataException("A topic is in two groups of alternates, or twice in one.");
                }

                members.Add(rule);
            }

            if (members.Count < 2 || members.Any(rule => rule.Source != members[0].Source || rule.Kind != members[0].Kind))
            {
                throw new InvalidDataException("A group of alternates is not two or more topics of one source and kind.");
            }
        }

        TopicRule Standard(string key) => entries[Generic][key];
        foreach (Dictionary<string, TopicRule> rules in entries.Values)
        {
            foreach ((string key, string name) in grouped)
            {
                if (rules.TryGetValue(key, out TopicRule? rule)
                    && rule.Source == Standard(key).Source && rule.Kind == Standard(key).Kind && rule.Shape == TopicShape.State)
                {
                    rules[key] = rule with { Alternates = name };
                }
            }
        }
    }

    // A topic that is two things in two entries would be one fact told as two sources.
    private static void RejectTopicsWithTwoSources(Dictionary<string, Dictionary<string, TopicRule>> entries)
    {
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (TopicRule rule in entries.Values.SelectMany(rules => rules.Values))
        {
            string key = rule.Topic.ToLowerInvariant();
            if (seen.TryGetValue(key, out string? source) && source != rule.Source)
            {
                throw new InvalidDataException("A topic is given two sources.");
            }

            seen[key] = rule.Source;
        }
    }

    private static JsonElement Member(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out JsonElement found) ? found : throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"{name} is missing."));

    private static string Text(JsonElement from, string name)
    {
        JsonElement member = Member(from, name);
        return member.ValueKind == JsonValueKind.String && member.GetString() is { Length: > 0 } text ? text : throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"{name} is not text."));
    }
}
