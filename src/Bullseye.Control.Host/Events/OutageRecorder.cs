using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Turns the outages of the recorder that the media core reports into <c>bullseye_offline</c> events, one per outage, and takes them
/// off the media core's hands. Called by <see cref="SystemEventWatch"/> at each pass that reached the media core, under its lock.
/// <list type="bullet">
/// <item><b>Once.</b> An event's id is made of the outage's start and the media core's id for it, so an outage reported again (its
/// acknowledgement failed, or this process restarted in between) finds its event and records nothing.</item>
/// <item><b>A crash loop is one outage.</b> An outage that starts within <see cref="SystemEventWatch.RecorderGrace"/> of the end of the
/// last one moves that one's end out; the worse reason wins.</item>
/// <item><b>Quiet.</b> An outage during which a <c>recorder_unreachable</c> event started was told to users already: it is marked
/// <see cref="OutageData.Quiet"/>, and that event, if open, ends where the outage did.</item>
/// <item><b>Settled.</b> Once the recorder has run for the grace after the outage, the event is published as ended and marked
/// <see cref="OutageData.Notified"/>: one notification per outage, also across a restart of this process.</item>
/// </list>
/// The acknowledgement goes out off the pass. One that fails is logged once and simply made again at a later pass.
/// </summary>
public sealed class OutageRecorder
{
    // More unsettled outages than this after a restart are older than any notification is worth.
    private const int UnsettledAtStart = 20;
    private const string RecorderKey = "recorder";

    private readonly MediaLink _link;
    private readonly EventStore _store;
    private readonly OpenEvents _events;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Dictionary<string, BoxEvent> _unsettled = new(StringComparer.Ordinal);
    private bool _acknowledgeFailing;

    public OutageRecorder(MediaLink link, EventStore store, OpenEvents events, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _link = link;
        _store = store;
        _events = events;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);

        // An outage this process recorded but did not get to settle before it stopped settles at the next start.
        foreach (BoxEvent left in store.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.BullseyeOffline, null, null, UnsettledAtStart)))
        {
            if (left.EndUtc is not null && !left.Data.ContainsKey(OutageData.Notified))
            {
                _unsettled[left.Id] = left;
            }
        }
    }

    /// <summary>The acknowledgement last sent, done or not: a test awaits it.</summary>
    internal Task Acknowledging { get; private set; } = Task.CompletedTask;

    /// <summary>Records the outages <paramref name="status"/> offers, settles those the recorder has run long enough after, and acknowledges what is kept.</summary>
    public void Pass(DateTimeOffset now, Wire.StatusReply status)
    {
        ArgumentNullException.ThrowIfNull(status);
        List<string> taken = [];
        foreach (Wire.Outage outage in status.Outages)
        {
            if (Take(outage))
            {
                taken.Add(outage.Id);
            }
        }

        Settle(now, status);

        // One acknowledgement at a time; the ids of one still on its way are offered again and sent with the next.
        if (taken.Count > 0 && Acknowledging.IsCompleted)
        {
            Acknowledging = Task.Run(() => AcknowledgeAsync(taken));
        }
    }

    /// <summary>The message of an outage event: when, in the box's zone, and why.</summary>
    internal static string Message(DateTimeOffset start, DateTimeOffset end, string why, TimeZoneInfo zone) =>
        string.Create(CultureInfo.InvariantCulture, $"Bullseye was down from {NoticeTexts.Clock(start, zone, ClockFormat.H24)} to {NoticeTexts.Clock(end, zone, ClockFormat.H24)}: {why}.");

    private static (string Reason, EventSeverity Severity, string Why) Describe(Wire.Outage outage) => outage.Reason switch
    {
        Wire.OutageReason.Stopped => (OutageData.Stopped, EventSeverity.Info, "stopped"),
        // The version stays in the event's data; the words say only that it was an update.
        Wire.OutageReason.Updated => (OutageData.Updated, EventSeverity.Info, "updated"),
        Wire.OutageReason.LostPower => (OutageData.LostPower, EventSeverity.Error, "lost power"),

        // A reason this reader does not know is not taken for a harmless one.
        _ => (OutageData.StoppedUnexpectedly, EventSeverity.Error, "stopped unexpectedly"),
    };

    /// <summary>Records one outage, or finds it recorded. True when the log holds it, so the media core may forget it.</summary>
    private bool Take(Wire.Outage outage)
    {
        DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(outage.StartUnixMs);
        DateTimeOffset end = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(outage.StartUnixMs, outage.EndUnixMs));
        string id = EventIds.Prefix(start) + outage.Id;
        if (_store.Find(id) is not null)
        {
            return true;
        }

        // The newest outage that began before this one. A From of start minus the grace would miss one that began longer ago and ended within it.
        IReadOnlyList<BoxEvent> before = _store.List(new EventQuery(null, start, EventSources.System, SystemEventKinds.BullseyeOffline, null, null, 1));
        BoxEvent? last = before.Count > 0 ? before[0] : null;

        // An outage folded into that one already has no event of its own: offered again (even after the event settled), it is taken.
        if (last is { EndUtc: { } coveredTo } && coveredTo >= end)
        {
            return true;
        }

        (string reason, EventSeverity severity, string why) = Describe(outage);
        bool quiet = QuietenUnreachable(start, end, reason);
        string? toVersion = reason == OutageData.Updated && outage.ToVersion.Length > 0 ? outage.ToVersion : null;
        if (last is { EndUtc: { } lastEnd } && lastEnd >= start - SystemEventWatch.RecorderGrace && !last.Data.ContainsKey(OutageData.Notified))
        {
            return Merge(_unsettled.GetValueOrDefault(last.Id) ?? last, end, reason, severity, why, quiet, toVersion);
        }

        var data = new Dictionary<string, string>(StringComparer.Ordinal) { [OpenEvents.KeyName] = outage.Id, [OutageData.Reason] = reason };
        if (toVersion is not null)
        {
            data[OutageData.ToVersion] = toVersion;
        }

        if (quiet)
        {
            data[OutageData.Quiet] = "true";
        }

        var recorded = new BoxEvent(id, EventSources.System, SystemEventKinds.BullseyeOffline, null, severity, start, end, Message(start, end, why, _time.LocalTimeZone), data);
        BoxEvent kept = _events.Record(recorded);
        if (_store.Find(id) is null)
        {
            // Not written: the media core keeps offering it, and it is recorded at a later pass.
            return false;
        }

        _unsettled[kept.Id] = kept;
        ControlLog.OutageRecorded(_logger, start, end, reason);
        return true;
    }

    /// <summary>Folds an outage into the one before it. An outage folded already (reported again) changes nothing.</summary>
    private bool Merge(BoxEvent last, DateTimeOffset end, string reason, EventSeverity severity, string why, bool quiet, string? toVersion)
    {
        DateTimeOffset lastEnd = last.EndUtc ?? end;
        bool worse = severity > last.Severity;
        bool later = end > lastEnd;
        bool quieter = quiet && !last.Data.ContainsKey(OutageData.Quiet);
        if (!later && !worse && !quieter)
        {
            return true;
        }

        // The worse reason wins; between two as bad, the later one.
        bool takeThis = worse || (severity == last.Severity && later);
        string keptReason = takeThis ? reason : last.Data.GetValueOrDefault(OutageData.Reason, reason);
        EventSeverity keptSeverity = takeThis ? severity : last.Severity;
        DateTimeOffset newEnd = later ? end : lastEnd;
        string keptWhy = takeThis ? why : WhyOf(last.Message);
        var basisData = new Dictionary<string, string>(last.Data);
        if (quieter)
        {
            basisData[OutageData.Quiet] = "true";
        }

        if (takeThis)
        {
            // The version belongs to the reason that wins.
            if (toVersion is not null)
            {
                basisData[OutageData.ToVersion] = toVersion;
            }
            else
            {
                basisData.Remove(OutageData.ToVersion);
            }
        }

        BoxEvent basis = last with { Data = basisData };
        BoxEvent extended = _events.Extend(basis, newEnd, keptSeverity, Message(last.StartUtc, newEnd, keptWhy, _time.LocalTimeZone), keptReason);
        _unsettled[extended.Id] = extended;
        return true;
    }

    // The reason's words of a message this class wrote: what follows the last ": ", without the full stop.
    private static string WhyOf(string message)
    {
        int colon = message.LastIndexOf(": ", StringComparison.Ordinal);
        return colon < 0 ? message.TrimEnd('.') : message[(colon + 2)..].TrimEnd('.');
    }

    /// <summary>
    /// True when the outage is told already, or is not to be told: a loud <c>recorder_unreachable</c> event started within it (users were told),
    /// or a quiet one did (a planned restart of our own processes, <see cref="SystemEventWatch.PlannedStartLimit"/>) and the outage was an
    /// update. A quiet one told no one: after a crash or a power loss that took the recorder over a minute to come back, the outage is told
    /// (F3 review). A <c>recorder_unreachable</c> event of the outage that is still open, quiet or loud, ends where the outage did.
    /// </summary>
    private bool QuietenUnreachable(DateTimeOffset start, DateTimeOffset end, string reason)
    {
        IReadOnlyList<BoxEvent> within = _store.List(new EventQuery(start, end.AddMilliseconds(1), EventSources.System, SystemEventKinds.RecorderUnreachable, null, null, UnsettledAtStart));
        if (within.Count == 0)
        {
            return false;
        }

        if (_events.Find(EventSources.System, SystemEventKinds.RecorderUnreachable, null, RecorderKey) is { } open && within.Any(e => e.Id == open.Id))
        {
            _events.Close(EventSources.System, SystemEventKinds.RecorderUnreachable, null, RecorderKey, end);
        }

        return within.Any(e => !e.Data.ContainsKey(OutageData.Quiet)) || reason == OutageData.Updated;
    }

    private void Settle(DateTimeOffset now, Wire.StatusReply status)
    {
        // The recorder has run for the grace when both the outage and the process's own start are that far behind.
        DateTimeOffset? started = status.StartedUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(status.StartedUnixMs) : null;
        foreach (BoxEvent e in _unsettled.Values.ToList())
        {
            DateTimeOffset end = e.EndUtc ?? now;
            DateTimeOffset running = started is { } since && since > end ? since : end;
            if (now - running >= SystemEventWatch.RecorderGrace)
            {
                _events.Settle(e);
                _unsettled.Remove(e.Id);
            }
        }
    }

    private async Task AcknowledgeAsync(IReadOnlyCollection<string> ids)
    {
        try
        {
            await _link.AcknowledgeOutagesAsync(ids, CancellationToken.None).ConfigureAwait(false);
            _acknowledgeFailing = false;
        }
#pragma warning disable CA1031 // Whatever the failure, the outages stay offered and are acknowledged at a later pass; the task must not fault unseen.
        catch (Exception error)
#pragma warning restore CA1031
        {
            if (!_acknowledgeFailing)
            {
                _acknowledgeFailing = true;
                ControlLog.OutagesNotAcknowledged(_logger, error.GetType().Name);
            }
        }
    }
}
