using System.Globalization;
using System.Security;
using System.Text;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>What an event message says about the thing it reports.</summary>
public enum SimEventState
{
    /// <summary>A property that exists now (sent again on a synchronization point).</summary>
    Initialized,

    /// <summary>A property that changed.</summary>
    Changed,

    /// <summary>A property that is gone.</summary>
    Deleted,

    /// <summary>A single message with no state and no end (the message has no PropertyOperation).</summary>
    Pulse,
}

/// <summary>A box around an object, in the 0 to 1 range of the picture.</summary>
public readonly record struct SimBox(double Left, double Top, double Right, double Bottom);

/// <summary>
/// One event a simulated camera raises. The topics are the simulator's own; the real ones, and which source and
/// kind they mean, come from the topic map of the box. The time is the camera's clock at the moment of the raise
/// unless a test sets one.
/// </summary>
public sealed record SimEvent(string Topic, SimEventState State, IReadOnlyList<KeyValuePair<string, string>> Data)
{
    /// <summary>Profile T motion topic.</summary>
    public const string MotionTopic = "tns1:RuleEngine/CellMotionDetector/Motion";

    /// <summary>Profile T tamper topic.</summary>
    public const string TamperTopic = "tns1:RuleEngine/TamperDetector/Tamper";

    /// <summary>Profile M person topic.</summary>
    public const string PersonTopic = "tns1:RuleEngine/ObjectDetector/Person";

    /// <summary>Profile M vehicle topic.</summary>
    public const string VehicleTopic = "tns1:RuleEngine/ObjectDetector/Vehicle";

    /// <summary>A topic of a camera that only pulses: one message, no end.</summary>
    public const string PulseTopic = "tns1:VideoSource/MotionAlarm";

    /// <summary>The source items (name, value) the message names; a video source by default.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Source { get; init; } = [new("VideoSourceConfigurationToken", "source")];

    /// <summary>A box, for the object events of Profile M.</summary>
    public SimBox? Box { get; init; }

    /// <summary>When set, this time is written; otherwise the camera's clock at the raise.</summary>
    public DateTimeOffset? UtcTime { get; init; }

    /// <summary>The name of the thing this event is a property of; null for a pulse.</summary>
    internal string PropertyKey => Topic + "|" + (Data.FirstOrDefault(item => item.Key == "ObjectId").Value ?? string.Empty);

    /// <summary>Motion started (<paramref name="active"/>) or stopped.</summary>
    public static SimEvent Motion(bool active) =>
        new(MotionTopic, SimEventState.Changed, [new("IsMotion", active ? "true" : "false")]);

    /// <summary>The camera's cover or view was tampered with (or, with false, is clear again).</summary>
    public static SimEvent Tamper(bool active = true) =>
        new(TamperTopic, SimEventState.Changed, [new("IsTamper", active ? "true" : "false")]);

    /// <summary>A person seen: a Profile M object event with an object id and a box.</summary>
    public static SimEvent Person(int objectId = 1, SimBox? box = null) => Object(PersonTopic, objectId, box);

    /// <summary>A vehicle seen: a Profile M object event with an object id and a box.</summary>
    public static SimEvent Vehicle(int objectId = 1, SimBox? box = null) => Object(VehicleTopic, objectId, box);

    /// <summary>A camera that only pulses: one message and no end.</summary>
    public static SimEvent Pulse() => new(PulseTopic, SimEventState.Pulse, [new("State", "true")]);

    /// <summary>Profile T processor usage topic, a status property.</summary>
    public const string ProcessorUsageTopic = "tns1:Monitoring/ProcessorUsage";

    /// <summary>Profile T last reset topic, a status property.</summary>
    public const string LastResetTopic = "tns1:Monitoring/OperatingTime/LastReset";

    /// <summary>The video source's motion alarm as a property (start or stop), as Hikvision sends it beside the rule-engine motion; its source item is named otherwise.</summary>
    public static SimEvent MotionAlarm(bool active) =>
        new(PulseTopic, SimEventState.Changed, [new("State", active ? "true" : "false")]) { Source = [new("Source", "VideoSource_1")] };

    /// <summary>A status property of the camera (processor usage, last reset) with its value: health telemetry, not an event of the scene.</summary>
    public static SimEvent Status(string topic, string value, SimEventState state = SimEventState.Changed) =>
        new(topic, state, [new("Value", value)]) { Source = [] };

    private static SimEvent Object(string topic, int objectId, SimBox? box) =>
        new(topic, SimEventState.Pulse, [new("ObjectId", objectId.ToString(CultureInfo.InvariantCulture))])
        {
            Source = [new("VideoSourceConfigurationToken", "source"), new("VideoAnalyticsConfigurationToken", "analytics")],
            Box = box ?? new SimBox(0.25, 0.25, 0.5, 0.75),
        };
}

/// <summary>One subscription of a simulated camera, with the messages waiting for it.</summary>
internal sealed class SimulatedSubscription(string id, bool pull, Uri? consumer, DateTimeOffset expires)
{
    private const int MaxQueued = 1000;

    private readonly Lock _gate = new();
    private readonly Queue<string> _queue = new();
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTimeOffset _expires = expires;
    private bool _closed;

    public string Id => id;

    /// <summary>True for a pull point; false for a Basic Notification subscription, which the simulator posts to <see cref="Consumer"/>.</summary>
    public bool Pull => pull;

    public Uri? Consumer => consumer;

    /// <summary>When the subscription ends, by the real clock.</summary>
    public DateTimeOffset Expires
    {
        get
        {
            lock (_gate)
            {
                return _expires;
            }
        }

        set
        {
            lock (_gate)
            {
                _expires = value;
            }
        }
    }

    /// <summary>Ends the subscription: a poll in flight wakes and gets null.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _signal.TrySetResult();
        }
    }

    public void Enqueue(string message)
    {
        lock (_gate)
        {
            if (_queue.Count >= MaxQueued)
            {
                _queue.Dequeue();
            }

            _queue.Enqueue(message);
            _signal.TrySetResult();
        }
    }

    /// <summary>Takes up to <paramref name="limit"/> waiting messages; waits up to <paramref name="timeout"/> for the first when there are none.</summary>
    public async Task<IReadOnlyList<string>?> PullAsync(int limit, TimeSpan timeout, TimeProvider time, CancellationToken cancellation)
    {
        Task signal;
        lock (_gate)
        {
            if (_closed)
            {
                return null;
            }

            if (_queue.Count > 0 || timeout <= TimeSpan.Zero)
            {
                return Take(limit);
            }

            signal = _signal.Task;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Task delay = Task.Delay(timeout, time, stop.Token);
        await Task.WhenAny(signal, delay).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        lock (_gate)
        {
            // A subscription that ended while the pull was held answers as one that is gone, not with an empty reply.
            return _closed || _expires <= time.GetUtcNow() ? null : Take(limit);
        }
    }

    private List<string> Take(int limit)
    {
        var taken = new List<string>();
        while (taken.Count < limit && _queue.TryDequeue(out string? message))
        {
            taken.Add(message);
        }

        if (_queue.Count == 0)
        {
            _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return taken;
    }
}

/// <summary>
/// The event side of a simulated camera: its subscriptions and the properties that are on now. A test or the
/// simulator's control path calls <see cref="RaiseAsync"/>; the ONVIF calls of <see cref="OnvifResponder"/> make
/// and end the subscriptions.
/// </summary>
/// <param name="motionAlarmToo">Motion is said twice: a motion raised is preceded by the same state on the video source's motion alarm.</param>
/// <param name="standing">Properties the camera has from its start (status properties), replayed to new subscriptions with the others.</param>
public sealed class SimulatedEvents(
    TimeProvider time,
    Func<DateTimeOffset> cameraNow,
    Func<Uri, string, CancellationToken, Task>? sender,
    bool motionAlarmToo = false,
    IReadOnlyList<SimEvent>? standing = null)
{
    /// <summary>At most this many subscriptions at a time; a camera has a few.</summary>
    internal const int MaxSubscriptions = 16;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SimulatedSubscription> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SimEvent> _properties = (standing ?? []).ToDictionary(property => property.PropertyKey, StringComparer.Ordinal);

    /// <summary>How many subscriptions are alive now.</summary>
    public int LiveSubscriptions
    {
        get
        {
            lock (_gate)
            {
                Purge();
                return _subscriptions.Count;
            }
        }
    }

    /// <summary>Sends one notification to every live subscription: queued for a pull point, posted for Basic Notification.</summary>
    public async Task RaiseAsync(SimEvent e, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (motionAlarmToo && e.Topic == SimEvent.MotionTopic && e.State == SimEventState.Changed)
        {
            bool active = e.Data.Any(item => item.Key == "IsMotion" && item.Value == "true");
            await RaiseOneAsync(SimEvent.MotionAlarm(active) with { UtcTime = e.UtcTime }, cancellation).ConfigureAwait(false);
        }

        await RaiseOneAsync(e, cancellation).ConfigureAwait(false);
    }

    private async Task RaiseOneAsync(SimEvent e, CancellationToken cancellation)
    {
        SimEvent stamped = e.UtcTime is null ? e with { UtcTime = cameraNow() } : e;
        List<SimulatedSubscription> targets;
        lock (_gate)
        {
            if (stamped.State == SimEventState.Deleted)
            {
                _properties.Remove(stamped.PropertyKey);
            }
            else if (stamped.State != SimEventState.Pulse)
            {
                _properties[stamped.PropertyKey] = stamped;
            }

            Purge();
            targets = [.. _subscriptions.Values];
        }

        string message = Message(stamped);
        List<Task> posts = [];
        foreach (SimulatedSubscription subscription in targets)
        {
            if (subscription.Pull)
            {
                subscription.Enqueue(message);
            }
            else if (subscription.Consumer is { } consumer && sender is not null)
            {
                posts.Add(PostAsync(consumer, message, cancellation));
            }
        }

        await Task.WhenAll(posts).ConfigureAwait(false);
    }

    /// <summary>Sends the properties that are on now again to one subscription (ONVIF SetSynchronizationPoint).</summary>
    internal async Task SynchronizeAsync(SimulatedSubscription subscription, CancellationToken cancellation)
    {
        List<Task> posts = [];
        foreach (string message in Replay())
        {
            if (subscription.Pull)
            {
                subscription.Enqueue(message);
            }
            else if (subscription.Consumer is { } consumer && sender is not null)
            {
                posts.Add(PostAsync(consumer, message, cancellation));
            }
        }

        await Task.WhenAll(posts).ConfigureAwait(false);
    }

    /// <summary>Drops every subscription: a camera that forgot them. The properties that are on stay.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            foreach (SimulatedSubscription subscription in _subscriptions.Values)
            {
                subscription.Close();
            }

            _subscriptions.Clear();
        }
    }

    internal SimulatedSubscription? Create(bool pull, Uri? consumer, TimeSpan lifetime)
    {
        lock (_gate)
        {
            Purge();
            if (_subscriptions.Count >= MaxSubscriptions)
            {
                return null;
            }

            var subscription = new SimulatedSubscription(Guid.NewGuid().ToString("N"), pull, consumer, time.GetUtcNow() + lifetime);
            _subscriptions[subscription.Id] = subscription;
            return subscription;
        }
    }

    internal SimulatedSubscription? Find(string id)
    {
        lock (_gate)
        {
            Purge();
            return _subscriptions.GetValueOrDefault(id);
        }
    }

    internal bool Remove(string id)
    {
        lock (_gate)
        {
            if (!_subscriptions.Remove(id, out SimulatedSubscription? removed))
            {
                return false;
            }

            removed.Close();
            return true;
        }
    }

    /// <summary>The messages for the properties that are on now (what a synchronization point replays), as Initialized.</summary>
    internal List<string> Replay()
    {
        lock (_gate)
        {
            return [.. _properties.Values.Select(property => Message(property with { State = SimEventState.Initialized, UtcTime = cameraNow() }))];
        }
    }

    private void Purge()
    {
        DateTimeOffset now = time.GetUtcNow();
        foreach (string id in _subscriptions.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToList())
        {
            _subscriptions.Remove(id, out SimulatedSubscription? ended);
            ended?.Close();
        }
    }

    private async Task PostAsync(Uri consumer, string message, CancellationToken cancellation)
    {
        string envelope = "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
            + "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body>"
            + "<wsnt:Notify xmlns:wsnt=\"http://docs.oasis-open.org/wsn/b-2\" xmlns:tt=\"http://www.onvif.org/ver10/schema\" xmlns:tns1=\"http://www.onvif.org/ver10/topics\">"
            + message + "</wsnt:Notify></s:Body></s:Envelope>";
        try
        {
            await sender!(consumer, envelope, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            // A consumer that is gone is not the simulator's problem.
        }
    }

    /// <summary>One wsnt:NotificationMessage; the prefixes (wsnt, tt, tns1) are the caller's to declare.</summary>
    internal static string Message(SimEvent e)
    {
        var text = new StringBuilder("<wsnt:NotificationMessage><wsnt:Topic Dialect=\"http://www.onvif.org/ver10/tev/topicExpression/ConcreteSet\">");
        text.Append(Escape(e.Topic)).Append("</wsnt:Topic><wsnt:Message><tt:Message UtcTime=\"")
            .Append((e.UtcTime ?? DateTimeOffset.UnixEpoch).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)).Append('"');
        if (e.State != SimEventState.Pulse)
        {
            text.Append(" PropertyOperation=\"").Append(e.State).Append('"');
        }

        text.Append("><tt:Source>");
        foreach (KeyValuePair<string, string> item in e.Source)
        {
            text.Append("<tt:SimpleItem Name=\"").Append(Escape(item.Key)).Append("\" Value=\"").Append(Escape(item.Value)).Append("\"/>");
        }

        text.Append("</tt:Source><tt:Data>");
        foreach (KeyValuePair<string, string> item in e.Data)
        {
            text.Append("<tt:SimpleItem Name=\"").Append(Escape(item.Key)).Append("\" Value=\"").Append(Escape(item.Value)).Append("\"/>");
        }

        if (e.Box is { } box)
        {
            text.Append(CultureInfo.InvariantCulture, $"<tt:ElementItem Name=\"BoundingBox\"><tt:BoundingBox left=\"{box.Left}\" top=\"{box.Top}\" right=\"{box.Right}\" bottom=\"{box.Bottom}\"/></tt:ElementItem>");
        }

        return text.Append("</tt:Data></tt:Message></wsnt:Message></wsnt:NotificationMessage>").ToString();
    }

    private static string Escape(string text) => SecurityElement.Escape(text) ?? string.Empty;
}
