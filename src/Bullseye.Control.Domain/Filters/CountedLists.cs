using System.Text.Json;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// What <c>events.counted</c> said when it was retired (F8 item 7): the global list (null: never set, the defaults) and each
/// camera's own list. Control migration 24 copied it from the stored settings into <c>meta</c> before any save could drop it; the camera
/// alarms conversion reads it, and so do the events that started before the conversion (their footage, their notices).
/// </summary>
public sealed record CountedLists(IReadOnlyList<CountedEvent>? Global, IReadOnlyDictionary<string, IReadOnlyList<CountedEvent>> Cameras)
{
    /// <summary>The meta key migration 24 wrote the lists under.</summary>
    public const string MetaKey = "events_counted_before";

    /// <summary>What the global list was when no one had set it: the camera's analytics, our detector, the camera's tamper.</summary>
    public static IReadOnlyList<CountedEvent> Defaults { get; } =
    [
        new CountedEvent(EventSource.OnvifProfileM),
        new CountedEvent(EventSource.ServerAnalytics),
        new CountedEvent(EventSource.OnvifProfileT, Events.CameraEventKinds.Tamper),
    ];

    /// <summary>No list was stored: the defaults everywhere.</summary>
    public static CountedLists None { get; } = new(null, new Dictionary<string, IReadOnlyList<CountedEvent>>(StringComparer.Ordinal));

    /// <summary>The global list in effect.</summary>
    public IReadOnlyList<CountedEvent> GlobalList => Global ?? Defaults;

    /// <summary>The list in effect on a camera: its own, or the global one it follows. Null is the box (the global list).</summary>
    public IReadOnlyList<CountedEvent> For(string? cameraId) =>
        cameraId is not null && Cameras.TryGetValue(cameraId, out IReadOnlyList<CountedEvent>? own) ? own : GlobalList;

    /// <summary>Whether an event of this source (as events carry it) and kind counted on the camera. A source the list cannot name never did.</summary>
    public bool Counts(string? cameraId, string source, string? kind) =>
        EventSourceNames.TryParse(source, out EventSource parsed) && For(cameraId).Any(counted => counted.Matches(parsed, kind));

    /// <summary>The lists as migration 24 wrote them: <c>{"global": [...] | null, "cameras": {"&lt;id&gt;": [...]}}</c>, each entry <c>{"source", "kind"?}</c>.</summary>
    public static CountedLists Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return None;
        }

        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        IReadOnlyList<CountedEvent>? global = root.TryGetProperty("global", out JsonElement g) && g.ValueKind == JsonValueKind.Array ? List(g) : null;
        var cameras = new Dictionary<string, IReadOnlyList<CountedEvent>>(StringComparer.Ordinal);
        if (root.TryGetProperty("cameras", out JsonElement c) && c.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty camera in c.EnumerateObject().Where(camera => camera.Value.ValueKind == JsonValueKind.Array))
            {
                cameras[camera.Name] = List(camera.Value);
            }
        }

        return new CountedLists(global, cameras);
    }

    /// <summary>The form <see cref="Parse"/> reads.</summary>
    public string ToJson()
    {
        static object[] Entries(IReadOnlyList<CountedEvent> list) =>
        [
            .. list.Select(entry => entry.Kind is null
                ? (object)new { source = EventSourceNames.Name(entry.Source) }
                : new { source = EventSourceNames.Name(entry.Source), kind = entry.Kind }),
        ];

        return JsonSerializer.Serialize(new
        {
            global = Global is null ? null : Entries(Global),
            cameras = Cameras.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => Entries(pair.Value), StringComparer.Ordinal),
        });
    }

    // An entry this release cannot read (a source it does not know, no source) is left out: it never counted anything here either.
    private static List<CountedEvent> List(JsonElement array)
    {
        var list = new List<CountedEvent>();
        foreach (JsonElement entry in array.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("source", out JsonElement source) && source.ValueKind == JsonValueKind.String
                && EventSourceNames.TryParse(source.GetString(), out EventSource parsed))
            {
                string? kind = entry.TryGetProperty("kind", out JsonElement k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                list.Add(new CountedEvent(parsed, kind));
            }
        }

        return list;
    }
}
