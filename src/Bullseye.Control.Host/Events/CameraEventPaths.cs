namespace Bullseye.Control.Host.Events;

/// <summary>
/// How a camera's events reach the box, as <c>GET devices/{id}/events</c> says it. <paramref name="Path"/> is
/// <c>pullpoint</c>, <c>basic</c> or <c>none</c>, and null until the box has looked at the camera; <paramref name="State"/> is
/// <c>checking</c> (not looked at yet, or never answered), <c>receiving</c> (the subscription is alive), <c>subscribing</c>, <c>failing</c>
/// (both only after it worked), <c>blocked</c> (the box cannot check it, path null) or <c>none</c>. <c>none</c> is only said once the camera confirmed it, never for a camera not looked at yet.
/// <paramref name="Reason"/> is fixed words, such as "This camera sends no events". <paramref name="Profiles"/> is the ONVIF profiles the camera
/// claims in its scopes, by letter ("S", "T", "M"), as read when the box last opened its events; null until read, or when the camera would not
/// say (a camera's panel tells where each group of its events comes from).
/// </summary>
public sealed record CameraEventPathModel(string? Path, string State, DateTimeOffset? LastEventAt, string? Reason, IReadOnlyList<string>? Profiles = null);

/// <summary>
/// What each camera's event loop is doing: the path, whether it receives, when it last had an event, and for how long it has been
/// failing. Read by the camera's API route and by the health report. Nothing here holds an address or a login.
/// </summary>
public sealed class CameraEventPaths(TimeProvider time)
{
    /// <summary>The reason shown for a camera that has no events service.</summary>
    public const string NoEventsReason = "This camera sends no events";

    /// <summary>The reason shown for a camera that has no PullPoint when the box takes nothing over plain HTTP (Task 36).</summary>
    public const string BasicNeedsHttpReason = "This camera has no PullPoint, and Basic Notification needs the server to listen on HTTP";

    /// <summary>The reason shown for a camera that has no PullPoint on a box behind a reverse proxy, whose plain port serves the proxy alone.</summary>
    public const string BasicBehindProxyReason = "This camera has no PullPoint, and Basic Notification is not offered behind a reverse proxy";

    /// <summary>The reason shown when the camera cannot post to the box: no address of the box on its network, or no first notification in time.</summary>
    public const string BasicNeedsReachReason = "This camera has no PullPoint, and Basic Notification needs the server reachable from the camera";

    /// <summary>The reason shown for a camera whose saved login cannot be opened: the box cannot ask it (state <c>blocked</c>).</summary>
    public const string LoginCannotBeOpenedReason = "The camera's login cannot be opened. Give it again in the camera's settings.";

    /// <summary>The reason shown for a camera beyond the box's limit of cameras it takes events from (state <c>blocked</c>).</summary>
    public const string BeyondLimitReason = "This server takes events from a limited number of cameras, and this one is beyond it.";

    /// <summary>How long a camera that had a working subscription must fail before the box says so.</summary>
    public static readonly TimeSpan FailingAlertAfter = TimeSpan.FromMinutes(5);

    /// <summary>What is said of a camera the watch has not looked at yet: no path, checking. Never <c>none</c>.</summary>
    public static readonly CameraEventPathModel Checking = new(null, "checking", null, null);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>The camera's path, or null for a camera the watch has not looked at yet.</summary>
    public CameraEventPathModel? Find(string cameraId)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(cameraId, out Entry? entry) ? new CameraEventPathModel(entry.Path, entry.State, entry.LastEventAt, entry.Reason, entry.Profiles) : null;
        }
    }

    /// <summary>The camera has no events to take: none offered, or none this box can take.</summary>
    public void None(string cameraId, string reason)
    {
        lock (_gate)
        {
            Entry entry = Of(cameraId);
            entry.Path = "none";
            entry.State = "none";
            entry.Reason = reason;
            entry.FailingSince = null;
        }
    }

    /// <summary>
    /// The box cannot check the camera for a cause of its own (a login it cannot open, its camera limit): no path, state <c>blocked</c>,
    /// and the reason. Not <c>none</c>, which only the camera's answer gives.
    /// </summary>
    public void Blocked(string cameraId, string reason)
    {
        lock (_gate)
        {
            Entry entry = Of(cameraId);
            entry.Path = null;
            entry.State = "blocked";
            entry.Reason = reason;
            entry.FailingSince = null;
        }
    }

    /// <summary>
    /// A subscription is being made. A camera that has never worked stays checking with no path: only a camera that worked is
    /// subscribing again (the card's "Reconnecting…").
    /// </summary>
    public void Subscribing(string cameraId, string path = "pullpoint")
    {
        lock (_gate)
        {
            Entry entry = Of(cameraId);
            if (!entry.EverWorked)
            {
                entry.Path = null;
                entry.State = "checking";
                entry.Reason = null;
                return;
            }

            entry.Path = path;
            if (entry.State != "failing")
            {
                entry.State = "subscribing";
            }

            entry.Reason = null;
        }
    }

    /// <summary>A pull was answered: the subscription is alive, and a failure is over.</summary>
    public void Receiving(string cameraId, string path = "pullpoint")
    {
        lock (_gate)
        {
            Entry entry = Of(cameraId);
            entry.Path = path;
            entry.State = "receiving";
            entry.Reason = null;
            entry.EverWorked = true;
            entry.WorkedBy = path;
            entry.FailingSince = null;
        }
    }

    /// <summary>
    /// The subscription failed or could not be made. A camera that has never worked is still checking, with no path and this reason; only
    /// one that worked is failing.
    /// </summary>
    public void Failed(string cameraId, string reason, string path = "pullpoint")
    {
        lock (_gate)
        {
            Entry entry = Of(cameraId);
            entry.Path = entry.EverWorked ? path : null;
            entry.State = entry.EverWorked ? "failing" : "checking";
            entry.Reason = reason;
            entry.FailingSince ??= time.GetUtcNow();
        }
    }

    /// <summary>
    /// The ONVIF profiles the camera claims, as read when its events were opened. A read that failed (null) keeps what an earlier one
    /// found: a camera's profiles do not change between reconnects.
    /// </summary>
    public void Profiles(string cameraId, IReadOnlyList<string>? profiles)
    {
        if (profiles is null)
        {
            return;
        }

        lock (_gate)
        {
            Of(cameraId).Profiles = [.. profiles];
        }
    }

    /// <summary>An event came in at <paramref name="at"/> by the box's clock.</summary>
    public void EventSeen(string cameraId, DateTimeOffset at)
    {
        lock (_gate)
        {
            Of(cameraId).LastEventAt = at;
        }
    }

    /// <summary>True when the camera has had a working subscription since the box started.</summary>
    public bool EverWorked(string cameraId)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(cameraId, out Entry? entry) && entry.EverWorked;
        }
    }

    /// <summary>The path (<c>pullpoint</c> or <c>basic</c>) the camera last received by since the box started, or null.</summary>
    public string? WorkedBy(string cameraId)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(cameraId, out Entry? entry) ? entry.WorkedBy : null;
        }
    }

    /// <summary>The cameras that have a path.</summary>
    public IReadOnlyList<string> Known()
    {
        lock (_gate)
        {
            return [.. _entries.Keys];
        }
    }

    /// <summary>Forgets a camera that is gone.</summary>
    public void Forget(string cameraId)
    {
        lock (_gate)
        {
            _entries.Remove(cameraId);
        }
    }

    /// <summary>
    /// Cameras that had a working subscription and have failed for <see cref="FailingAlertAfter"/> (<c>camera-events-failing</c>), with
    /// when the failing began. A camera that never worked is not in the list.
    /// </summary>
    public IReadOnlyList<(string CameraId, DateTimeOffset Since)> Failing()
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            return
            [
                .. _entries
                    .Where(pair => pair.Value is { EverWorked: true, FailingSince: { } since } && now - since >= FailingAlertAfter)
                    .Select(pair => (pair.Key, pair.Value.FailingSince!.Value))
                    .OrderBy(item => item.Key, StringComparer.Ordinal),
            ];
        }
    }

    private Entry Of(string cameraId)
    {
        if (!_entries.TryGetValue(cameraId, out Entry? entry))
        {
            entry = new Entry();
            _entries[cameraId] = entry;
        }

        return entry;
    }

    private sealed class Entry
    {
        // Until a path is found the camera is checking: an event seen first must not make it read as "none".
        public string? Path { get; set; }

        public string State { get; set; } = "checking";

        public DateTimeOffset? LastEventAt { get; set; }

        public string? Reason { get; set; }

        public bool EverWorked { get; set; }

        public string? WorkedBy { get; set; }

        public DateTimeOffset? FailingSince { get; set; }

        public IReadOnlyList<string>? Profiles { get; set; }
    }
}
