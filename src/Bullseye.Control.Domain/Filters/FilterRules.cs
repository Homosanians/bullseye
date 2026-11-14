using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The kinds of rule on a filter (R5): "a new action is a new rule kind, never a filter field". The table keeps any kind as text,
/// so a later kind is a new constant and a new <see cref="FilterRuleParams"/> record, never a change of the table.
/// </summary>
public static class FilterRuleKinds
{
    /// <summary>
    /// The filter's urgency: normal, important or critical, set by an admin for everyone. It marks the events (critical is the
    /// urgent mark of the feed, the old Urgent), and every subscriber's notices go at it, moved by their own nudge. Normal is no rule.
    /// </summary>
    public const string Urgency = "urgency";

    /// <summary>
    /// The kind before a project decision (normal or urgent): still read, as <see cref="UrgencyParams"/> (urgent is critical), until
    /// <c>UrgencyMigration</c> rewrites it; never written.
    /// </summary>
    public const string LegacyPriority = "priority";

    /// <summary>The event's footage is event footage (the keeping, which today reads "alert").</summary>
    public const string KeepFootage = "keep_footage";

    /// <summary>
    /// 1k D13: a confirmed track on the PTZ camera of <see cref="PtzAutotrackParams.CameraId"/> that the filter matches starts a follow of that
    /// track, at autotrack's priority. The filter gives the zone and the object types; a camera has at most one such rule.
    /// </summary>
    public const string PtzAutotrack = "ptz_autotrack";

    // Later kinds, each with its own params record and its own reader, not built yet: "webhook", "mqtt", "siren".
}

/// <summary>
/// A rule's params, as typed JSON with a <c>version</c>. A text this release cannot read (another version, a value it does not know, a kind it
/// does not know) reads as null, and such a rule does nothing; it is kept as it is.
/// </summary>
public abstract record FilterRuleParams
{
    /// <summary>The version every params text carries.</summary>
    public const int Version = 1;

    /// <summary>The params as the <c>params</c> column keeps them.</summary>
    public static string ToJson(FilterRuleParams value)
    {
        ArgumentNullException.ThrowIfNull(value);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", Version);
            value.Write(json);
            json.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The params of a rule of <paramref name="kind"/> that <see cref="ToJson"/> wrote; null for a text this release cannot read.</summary>
    public static FilterRuleParams? FromJson(string kind, string json)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != Version)
            {
                return null;
            }

            return kind switch
            {
                FilterRuleKinds.Urgency => root.TryGetProperty("level", out JsonElement level) && level.ValueKind == JsonValueKind.String
                    && NoticeLevels.Parse(level.GetString()) is { } urgency
                    ? new UrgencyParams(urgency)
                    : null,
                FilterRuleKinds.LegacyPriority => root.TryGetProperty("level", out JsonElement old) && old.ValueKind == JsonValueKind.String
                    ? old.GetString() switch
                    {
                        "urgent" => new UrgencyParams(NoticeLevel.Critical),
                        // An urgency's own names too: a priority rule an urgency was written to before the migration rewrote its kind.
                        var name => NoticeLevels.Parse(name) is { } named ? new UrgencyParams(named) : null,
                    }
                    : null,
                FilterRuleKinds.KeepFootage => new KeepFootageParams(),
                FilterRuleKinds.PtzAutotrack => root.TryGetProperty("camera_id", out JsonElement camera) && camera.ValueKind == JsonValueKind.String
                    && camera.GetString() is { Length: > 0 } cameraId
                    ? new PtzAutotrackParams(cameraId)
                    : null,
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Writes the fields after the version.</summary>
    protected abstract void Write(Utf8JsonWriter json);
}

/// <summary>The params of a <see cref="FilterRuleKinds.Urgency"/> rule.</summary>
public sealed record UrgencyParams(NoticeLevel Level) : FilterRuleParams
{
    /// <summary>True for the critical mark of the feed and the notices' "Critical:" (the old Urgent).</summary>
    public bool Critical => Level == NoticeLevel.Critical;

    protected override void Write(Utf8JsonWriter json)
    {
        ArgumentNullException.ThrowIfNull(json);
        json.WriteString("level", NoticeLevels.Name(Level));
    }
}

/// <summary>The params of a <see cref="FilterRuleKinds.KeepFootage"/> rule: none yet; the camera's event mode says how long.</summary>
public sealed record KeepFootageParams : FilterRuleParams
{
    protected override void Write(Utf8JsonWriter json)
    {
    }
}

/// <summary>The params of a <see cref="FilterRuleKinds.PtzAutotrack"/> rule (1k D13): the PTZ camera that follows what the filter matches on it.</summary>
public sealed record PtzAutotrackParams(string CameraId) : FilterRuleParams
{
    protected override void Write(Utf8JsonWriter json)
    {
        ArgumentNullException.ThrowIfNull(json);
        json.WriteString("camera_id", CameraId);
    }
}

/// <summary>
/// A rule on a filter (R5): an admin's record on top of the filter, never a field of it. Only admins write rules.
/// </summary>
/// <param name="Id">A global id (D30); a migrated rule's is made from its alert rule's id and its kind, so every box names it alike.</param>
/// <param name="FilterId">The filter it acts on; it goes with its filter.</param>
/// <param name="Kind">One of <see cref="FilterRuleKinds"/>, or a later kind this release keeps but does not act on.</param>
/// <param name="Params">Null when the stored text is one this release cannot read: such a rule does nothing.</param>
/// <param name="On">Off: the rule does nothing until an admin turns it on.</param>
/// <param name="OffUntil">Off until this moment, then on again by itself (a mute of today's rule, or an admin's "off for a while").</param>
/// <param name="MadeByUserId">The admin who made it; null for the migration (shown as "System").</param>
public sealed record FilterRule(
    string Id,
    string FilterId,
    string Kind,
    FilterRuleParams? Params,
    bool On,
    DateTimeOffset? OffUntil,
    string? MadeByUserId,
    DateTimeOffset Created,
    DateTimeOffset Updated)
{
    /// <summary>True when the rule acts at <paramref name="now"/>: on, not within an off-until, and with params this release can read.</summary>
    public bool Acts(DateTimeOffset now) => On && (OffUntil is not { } until || now >= until) && Params is not null;
}

/// <summary>What the rules make of one event: its urgency (normal or critical), and whether its footage is event footage.</summary>
public readonly record struct RuleVerdict(NoticeLevel Urgency, bool KeepsFootage)
{
    /// <summary>No rule acts on the event: normal, and its footage is kept as any other counted event's.</summary>
    public static RuleVerdict None => new(NoticeLevel.Normal, false);

    /// <summary>The verdict of either: critical when one is, keeping when one keeps. A verdict, once given at an event's change, never goes back.</summary>
    public RuleVerdict With(RuleVerdict other) =>
        new(Urgency == NoticeLevel.Critical || other.Urgency == NoticeLevel.Critical ? NoticeLevel.Critical : NoticeLevel.Normal, KeepsFootage || other.KeepsFootage);
}

/// <summary>
/// The reader of the rules on filters (F4): an event's urgency and whether it keeps footage. Only the filters that carry a rule
/// that acts are checked (R7), each once, in memory against the event. Pure.
/// </summary>
public static class FilterRuleReader
{
    /// <summary>The ids of the filters that carry a rule that acts at <paramref name="now"/>, in ordinal order: the only ones the reader checks.</summary>
    public static IReadOnlyList<string> Carrying(IEnumerable<FilterRule> rules, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return [.. rules.Where(rule => rule.Acts(now)).Select(rule => rule.FilterId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// A filter's urgency: its urgency rule's level, normal with none. The rules being off for everyone for a while does not
    /// move it: that switch acts on the feed's critical mark and the footage kept, as it always did, never on where a notice goes.
    /// </summary>
    public static NoticeLevel UrgencyOf(IEnumerable<FilterRule> rules, string filterId)
    {
        ArgumentNullException.ThrowIfNull(rules);
        NoticeLevel level = NoticeLevel.Normal;
        foreach (FilterRule rule in rules)
        {
            if (rule.FilterId == filterId && rule.Params is UrgencyParams urgency && urgency.Level > level)
            {
                level = urgency.Level;
            }
        }

        return level;
    }

    /// <summary>
    /// The verdict of the rules on the event: critical when a filter it passes carries a critical urgency rule, keeping when one carries a
    /// keep-footage rule. <paramref name="checking"/> is told each filter checked (a test's count of the work); <paramref name="passing"/>
    /// each filter the event passed (kept with the verdict).
    /// </summary>
    public static RuleVerdict Of(
        IReadOnlyList<FilterRule> rules,
        IReadOnlyDictionary<string, Filter> filters,
        FilterEvent e,
        FilterContext context,
        DateTimeOffset now,
        Action<string>? checking = null,
        Action<string>? passing = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        RuleVerdict verdict = RuleVerdict.None;
        foreach (string filterId in Carrying(rules, now))
        {
            if (!filters.TryGetValue(filterId, out Filter? filter))
            {
                continue;
            }

            checking?.Invoke(filterId);
            if (!filter.Passes(e, FilterReader.Admin, context))
            {
                continue;
            }

            passing?.Invoke(filterId);
            foreach (FilterRule rule in rules.Where(rule => rule.FilterId == filterId && rule.Acts(now)))
            {
                verdict = verdict.With(rule.Params switch
                {
                    UrgencyParams urgency => new RuleVerdict(urgency.Critical ? NoticeLevel.Critical : NoticeLevel.Normal, false),
                    KeepFootageParams => new RuleVerdict(NoticeLevel.Normal, true),
                    _ => RuleVerdict.None,
                });
            }
        }

        return verdict;
    }
}
