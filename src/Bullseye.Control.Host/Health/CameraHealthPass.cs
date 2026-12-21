using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Health;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Health;

/// <summary>
/// Turns each camera's stream facts into at most one open health problem, kept as a system event through <see cref="OpenEvents"/>.
/// <list type="bullet">
/// <item><b>Judged:</b> a stream is down once it has had no frame for <c>health.stream_down_after</c>, and flapping at <c>health.flap_count</c>
/// session ends within <c>health.flap_window</c>; <see cref="CameraHealth.Judge"/> picks the one problem. A camera set to record nothing is
/// judged on nothing.</item>
/// <item><b>Settled first:</b> a camera is judged only once each of its streams has either had a frame since the last restart or is down.
/// Until then nothing of it opens, clears or counts: after a deploy or a restart of the media core every stream starts a fresh delay, and an
/// open problem is never cleared by a delay that has merely started again.</item>
/// <item><b>Merged:</b> a problem that clears is noted with <see cref="HealthData.ClearedAt"/> and ends there once it stays clear for
/// <c>health.merge_within</c>; back sooner, it is the same problem counted once more.</item>
/// <item><b>One problem a camera:</b> a wider verdict replaces the open problem only after it held for <c>health.group_window</c> on every
/// pass; a narrower one waits until the open problem ends.</item>
/// <item><b>Told:</b> once open for <c>health.group_window</c> with no group, <see cref="HealthData.Told"/> is marked, which publishes an update.
/// Cameras that go offline together are one group (<see cref="CameraGroups"/>): their own problems are held while a group can still form and
/// while it is open, and one still down as it ends is told then.
/// An offline event opened before these rules is adopted without a word and never told again.</item>
/// <item><b>Fresh reads only:</b> a camera is judged only on a status read within <see cref="StreamFactsTracker.StaleAfter"/>. An older one means this server (or its
/// link to the media core) stalled while the recorder went on: nothing opens, clears, groups or is told, one log line says so, and judging
/// resumes with the next fresh read. The stall never counts as silence (<see cref="StreamFactsTracker"/>), and it is never a camera's problem
/// nor the network's.</item>
/// </list>
/// What is held in memory (when a problem opened, when it cleared on the monotonic clock, a pending escalation) starts again after a restart
/// of this process: a wait restarts, and a clear is read back from <see cref="HealthData.ClearedAt"/>.
/// </summary>
public sealed class CameraHealthPass
{
    /// <summary>The kinds this pass opens and closes for a camera.</summary>
    private static readonly string[] Judged =
        [SystemEventKinds.CameraOffline, SystemEventKinds.CameraStreamDown, SystemEventKinds.RecordingDegraded, SystemEventKinds.CameraStreamFlapping];

    /// <summary>The key of <c>camera_offline</c>, the same as before the health rules so an event already open is found again.</summary>
    private const string CameraKey = "camera";

    /// <summary>The longest gap between two passes counted as lost footage; a longer one (a pass that failed, a stall) counts as this.</summary>
    private static readonly TimeSpan LongestPass = MediaLink.Interval * 3;

    private readonly StreamFactsTracker _facts;
    private readonly OpenEvents _events;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _openedAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _clearedAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CameraProblem Verdict, long Since)> _pending = new(StringComparer.Ordinal);

    /// <summary>Lost seconds not written yet, by event, and when the event's count was last written: written at most every <see cref="LostWriteEvery"/>.</summary>
    private readonly Dictionary<string, (long Pending, long WrittenAt)> _lost = new(StringComparer.Ordinal);
    private readonly List<(string Kind, string Camera, string Key)> _toTell = [];
    private long? _lastRun;

    /// <summary>True while the newest status is too old to judge on: said once as it starts and once as it ends.</summary>
    private bool _stale;

    /// <summary>True while passes run late: said once as it starts and once as it ends.</summary>
    private bool _late;

    /// <summary>The open problems whose lost footage the last judged pass counted: they go on counting while the status is too old to judge.</summary>
    private readonly Dictionary<string, (string Key, BoxEvent Event)> _counting = new(StringComparer.Ordinal);

    /// <summary>When this process, or the media core's present lifetime, started: a problem older than this is held while its camera has had no frame since.</summary>
    private long _lifetimeStart;
    private long _stamp;

    /// <summary>How often an open problem's lost seconds are written while it holds; they are written too as it clears or ends.</summary>
    public static readonly TimeSpan LostWriteEvery = TimeSpan.FromMinutes(1);

    public CameraHealthPass(StreamFactsTracker facts, OpenEvents events, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _facts = facts;
        _events = events;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        Groups = new CameraGroups(events, time);
        _lifetimeStart = time.GetTimestamp();
    }

    /// <summary>The cameras that go down together: told down only through them, as one problem.</summary>
    internal CameraGroups Groups { get; }

    /// <summary>One pass over every camera, with the status the media core gave.</summary>
    /// <param name="now">The wall time of the pass.</param>
    /// <param name="status">The newest status the media link has.</param>
    /// <param name="cameras">The cameras.</param>
    /// <param name="stored">The settings.</param>
    /// <param name="statusReadAt">When the media link read <paramref name="status"/>, on the monotonic clock; null for now.</param>
    public void Run(DateTimeOffset now, Wire.StatusReply status, IReadOnlyList<CameraRecord> cameras, StoredSettings stored, long? statusReadAt = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(stored);
        lock (_gate)
        {
            long stamp = _time.GetTimestamp();
            _stamp = stamp;
            TimeSpan gap = _lastRun is { } last ? _time.GetElapsedTime(last, stamp) : TimeSpan.Zero;
            TimeSpan sinceLast = Min(gap, LongestPass);
            _lastRun = stamp;
            bool late = gap > StreamFactsTracker.StaleAfter;
            if (late != _late)
            {
                // A late pass is judged on the newest read only, so the delay is no camera's silence.
                if (late)
                {
                    ControlLog.HealthPassLate(_logger, (int)gap.TotalSeconds);
                }
                else
                {
                    ControlLog.HealthPassOnTime(_logger);
                }

                _late = late;
            }

            long? lifetime = _facts.StartedUnixMs;
            _facts.Observe(status, statusReadAt);
            if (lifetime is not null && lifetime != _facts.StartedUnixMs)
            {
                // A new lifetime of the media core while the link stayed: as much a restart as one after an outage.
                Groups.Restart();
                _openedAt.Clear();
                _lifetimeStart = stamp;
            }

            TimeSpan age = _facts.LastReadAt is { } readAt ? _time.GetElapsedTime(readAt, stamp) : TimeSpan.Zero;
            if (age > StreamFactsTracker.StaleAfter)
            {
                // The recorder went on; this server did not read it. Unknown is not down: nothing of any camera changes until a fresh read.
                if (!_stale)
                {
                    ControlLog.HealthStatusStale(_logger, (int)age.TotalSeconds);
                    _stale = true;
                }

                // What was losing footage at the last judged pass still is, as far as anyone knows.
                foreach ((string key, BoxEvent e) in _counting.Values.ToList())
                {
                    CountLost(key, e, stamp, sinceLast);
                }

                return;
            }

            _counting.Clear();

            if (_stale)
            {
                ControlLog.HealthStatusFresh(_logger);
                _stale = false;
            }

            int expected = 0;
            foreach (CameraRecord camera in cameras)
            {
                EffectiveSettings settings = stored.Resolve(camera.Id).Settings;
                expected += HealthRoles.Of(settings, _facts.HasSub(camera.Id)).Count > 0 ? 1 : 0;
                Judge(camera, settings, now, stamp, sinceLast);
            }

            Groups.Pass(now, expected, stored.ResolveGlobal().Settings);

            // Told only now, after the groups had their look: a camera whose group formed on this very pass is folded into it, never told too.
            foreach ((string kind, string camera, string key) in _toTell)
            {
                if (_events.Find(EventSources.System, kind, camera, key) is not { } e || e.Data.ContainsKey(HealthData.Told) || IsCleared(e))
                {
                    continue;
                }

                // A stream problem of a camera still online that began within a group window of a group that holds: the same blip, folded into
                // the group and told only if it still holds when the group clears.
                string group = e.Data.GetValueOrDefault(HealthData.Group) ?? string.Empty;
                if (group.Length == 0 && kind != SystemEventKinds.CameraOffline && Groups.HoldingAround(e.StartUtc) is { } holding)
                {
                    _events.Note(EventSources.System, kind, camera, key, HealthData.Group, holding);
                    continue;
                }

                // A member of a group that ended, down again (or still down when this process started): told on its own.
                if (group.Length == 0 || !Groups.IsOpen(group))
                {
                    _events.Mark(EventSources.System, kind, camera, key, new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [HealthData.Told] = group.Length > 0 ? HealthData.AfterGroup : HealthData.Yes,
                    });
                }
            }

            _toTell.Clear();
        }
    }

    /// <summary>The media core was away and is back: every stream starts a fresh delay, no escalation is pending, and no group opens for a while.</summary>
    public void Restart()
    {
        lock (_gate)
        {
            _facts.Restart();
            _pending.Clear();
            _lastRun = null;
            Groups.Restart();

            // A problem not told yet waits its group window again from now: what went dark with the restart has a fresh delay first.
            _lifetimeStart = _time.GetTimestamp();
            _openedAt.Clear();
        }
    }

    /// <summary>Ends, quietly, the health problems of every camera not in <paramref name="present"/>: it was deleted.</summary>
    public void EndDeleted(IReadOnlySet<string> present)
    {
        ArgumentNullException.ThrowIfNull(present);
        lock (_gate)
        {
            foreach (string kind in SystemEventKinds.Health)
            {
                foreach ((string key, BoxEvent open) in _events.OpenOf(EventSources.System, kind))
                {
                    if (open.CameraId is { } camera && !present.Contains(camera))
                    {
                        EndNotExpected(open, key);
                    }
                }
            }

            // What is known of a deleted camera goes too, whether or not it had a problem open.
            foreach (string camera in _facts.KnownCameras().Where(camera => !present.Contains(camera)))
            {
                _facts.Forget(camera);
                _pending.Remove(camera);
            }
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a <= b ? a : b;

    private static string RoleName(StreamRole role) => role == StreamRole.Sub ? "sub" : "main";

    private static string KeyOf(CameraProblem problem) => problem.Role is { } role ? RoleName(role) : CameraKey;

    private static int RankOf(BoxEvent e) => CameraHealth.Rank(e.Kind, e.Severity);

    private static bool Same(CameraProblem verdict, BoxEvent open, string key) =>
        verdict.Kind == open.Kind && KeyOf(verdict) == key && CameraHealth.Rank(verdict.Kind, verdict.Severity) == RankOf(open);

    private static bool IsCleared(BoxEvent e) => e.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty).Length > 0;

    private static int CountOf(BoxEvent e) =>
        int.TryParse(e.Data.GetValueOrDefault(HealthData.Count), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ? count : 1;

    private static string Message(CameraRecord camera, CameraProblem problem) => (problem.Kind, problem.Role) switch
    {
        (SystemEventKinds.CameraOffline, _) => $"{camera.Name} stopped sending video.",
        (SystemEventKinds.CameraStreamDown, { } role) when problem.Severity == EventSeverity.Error => $"{camera.Name} is not recording: its {RoleName(role)} stream sends no video.",
        (SystemEventKinds.CameraStreamDown, { } role) => $"The {RoleName(role)} stream of {camera.Name} sends no video.",
        (SystemEventKinds.RecordingDegraded, _) => $"{camera.Name} is recording low quality only: its main stream is not getting through.",
        (SystemEventKinds.CameraStreamFlapping, { } role) => $"The {RoleName(role)} stream of {camera.Name} keeps dropping.",
        _ => $"{camera.Name} has a problem.",
    };

    private void Judge(CameraRecord camera, EffectiveSettings settings, DateTimeOffset now, long stamp, TimeSpan sinceLast)
    {
        List<(string Key, BoxEvent Event)> open = OpenOf(camera.Id);
        Adopt(open);

        IReadOnlyList<StreamDuty> duties = HealthRoles.Of(settings, _facts.HasSub(camera.Id));
        if (duties.Count == 0)
        {
            // Set to record nothing: nothing is expected of it, and what was open ends without a word.
            foreach ((string key, BoxEvent e) in open)
            {
                EndNotExpected(e, key);
            }

            _pending.Remove(camera.Id);
            return;
        }

        var facts = duties.Select(duty => (Duty: duty, Facts: _facts.Facts(camera.Id, duty.Stream, settings.FlapWindow))).ToList();
        var streams = facts.Select(item => new StreamHealth(
            item.Duty,
            item.Facts.SinceLastFrame >= settings.StreamDownAfter,
            item.Facts.SessionEndsInWindow >= settings.FlapCount)).ToList();

        // Settled: each stream has had a frame since the last restart, or is down. Until then nothing of the camera changes.
        if (!facts.Zip(streams).All(pair => pair.First.Facts.ReceivedThisLifetime || pair.Second.Down))
        {
            return;
        }

        CameraProblem? verdict = CameraHealth.Judge(streams);
        List<Seen> seen = [.. facts.Zip(streams, (item, health) => new Seen(item.Duty, item.Facts, health))];
        open = OpenOf(camera.Id);

        // No frame since the media core last started (a deploy, a crash): the camera is not judged yet, fine or not. Its problems, open or
        // cleared, stay exactly as they are: a dark spell that ends when the video comes back is the restart's, and nothing clears or ends
        // on a delay that merely started again. Dark for the down delay and the group window together, it is judged as any camera.
        if (!facts.Any(item => item.Facts.ReceivedThisLifetime) && open.Exists(item => !_openedAt.TryGetValue(item.Event.Id, out long at) || at < _lifetimeStart)
            && facts.Min(item => item.Facts.SinceLastFrame) < settings.StreamDownAfter + settings.GroupWindow)
        {
            // Held as it is, but a recorded stream that sends nothing still loses footage: an open problem keeps counting it.
            if (facts.Any(item => item.Duty.Recorded))
            {
                foreach ((string key, BoxEvent e) in open.Where(item => !IsCleared(item.Event)))
                {
                    CountLost(key, e, stamp, sinceLast);
                }
            }

            return;
        }

        // The camera's problem is the widest that still holds. An offline that cleared because a stream came back (and handed over to a
        // narrower problem) is still within its merge window: offline again, it is that same offline once more, never a new one.
        (string Key, BoxEvent Event)? resumed = verdict?.Kind == SystemEventKinds.CameraOffline
            ? open.Where(item => item.Event.Kind == SystemEventKinds.CameraOffline).Select(item => ((string Key, BoxEvent Event)?)item).FirstOrDefault()
            : null;
        var holding = open.Where(item => !IsCleared(item.Event)).ToList();
        (string Key, BoxEvent Event)? primary = resumed ?? (holding.Count > 0 ? holding : open).Select(item => ((string Key, BoxEvent Event)?)item).MinBy(item => RankOf(item!.Value.Event));

        // Any other problem of the camera clears and ends by the merge rule; one an offline coming back takes the place of ends at once.
        foreach ((string key, BoxEvent e) in open.Where(item => primary is not { } p || item.Event.Id != p.Event.Id))
        {
            if (resumed is not null)
            {
                EndSuperseded(camera.Id, key, e, now);
            }
            else
            {
                Clear(e, key, settings, now, stamp);
            }
        }

        if (primary is not { } current)
        {
            _pending.Remove(camera.Id);
            if (verdict is not null)
            {
                Open(camera, verdict, seen, settings, now, stamp, inheritFrom: null);
            }

            return;
        }

        if (verdict is not null && Same(verdict, current.Event, current.Key))
        {
            _pending.Remove(camera.Id);
            string message = Message(camera, verdict);
            if (current.Event.Message != message)
            {
                // The camera was renamed: the message follows, at the severity the event already has.
                _events.Ensure(EventSources.System, current.Event.Kind, camera.Id, current.Key, current.Event.Severity, message);
            }

            if (IsCleared(current.Event))
            {
                // Back within the merge window: the same problem, once more.
                _events.Note(EventSources.System, current.Event.Kind, camera.Id, current.Key, HealthData.ClearedAt, string.Empty);
                _events.Mark(EventSources.System, current.Event.Kind, camera.Id, current.Key, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [HealthData.Count] = (CountOf(current.Event) + 1).ToString(CultureInfo.InvariantCulture),
                });
                _clearedAt.Remove(current.Event.Id);
                if (current.Event.Kind == SystemEventKinds.CameraOffline)
                {
                    // Offline again is a camera going down again: a second blip of the network may be a group of its own.
                    ReportDown(camera.Id, seen, stamp);
                }
            }

            Holds(current.Key, OpenOf(camera.Id).First(item => item.Event.Id == current.Event.Id).Event, streams, settings, stamp, sinceLast);
            return;
        }

        if (verdict is not null && CameraHealth.Rank(verdict.Kind, verdict.Severity) < RankOf(current.Event))
        {
            // Wider: it takes the camera's one problem only once it held for the group window on every pass.
            if (!_pending.TryGetValue(camera.Id, out var pending) || pending.Verdict != verdict)
            {
                _pending[camera.Id] = (verdict, stamp);
                pending = (verdict, stamp);
            }

            if (_time.GetElapsedTime(pending.Since, stamp) >= settings.GroupWindow)
            {
                _pending.Remove(camera.Id);
                Supersede(camera, current.Key, current.Event, verdict, seen, settings, now, stamp);
            }
            else if (!IsCleared(current.Event))
            {
                Holds(current.Key, current.Event, streams, settings, stamp, sinceLast);
            }

            return;
        }

        _pending.Remove(camera.Id);
        if (current.Event.Kind == SystemEventKinds.CameraOffline && verdict is not null && CameraHealth.Rank(verdict.Kind, verdict.Severity) is 2 or 3)
        {
            // Offline, and now a stream is back while the recording still lacks one: that is the camera's problem from now, opened at once, so
            // the camera is never shown as fine before it. Offline clears and waits out its merge window: if the stream goes again, it is the
            // same offline once more (a sub stream that keeps dropping is one offline, told once), and once it has stayed away it ends
            // without being told as back.
            Clear(current.Event, current.Key, settings, now, stamp);
            Open(camera, verdict, seen, settings, now, stamp, inheritFrom: null);
            return;
        }

        // Narrower, or nothing: the open problem clears, and ends by the merge rule.
        Clear(current.Event, current.Key, settings, now, stamp);
    }

    private void Supersede(CameraRecord camera, string key, BoxEvent current, CameraProblem verdict, IReadOnlyList<Seen> facts, EffectiveSettings settings, DateTimeOffset now, long stamp)
    {
        BoxEvent? superseded = EndSuperseded(camera.Id, key, current, now);
        Open(camera, verdict, facts, settings, now, stamp, superseded ?? current);
    }

    /// <summary>Ends a problem a wider one takes the place of, marked as superseded so it is never told as recovered.</summary>
    private BoxEvent? EndSuperseded(string cameraId, string key, BoxEvent current, DateTimeOffset now)
    {
        FlushLost(current.Kind, cameraId, key, current.Id);
        _events.Mark(EventSources.System, current.Kind, cameraId, key, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HealthData.EndedBecause] = HealthData.Superseded,
        });
        BoxEvent? superseded = _events.Close(EventSources.System, current.Kind, cameraId, key, now);
        Forget(current.Id);
        ControlLog.HealthProblemEnded(_logger, cameraId, current.Kind, HealthData.Superseded);
        return superseded;
    }

    /// <summary>Writes the lost seconds counted since they were last written.</summary>
    private void FlushLost(string kind, string? cameraId, string key, string eventId)
    {
        if (!_lost.TryGetValue(eventId, out var lost))
        {
            return;
        }

        _lost[eventId] = (0, _stamp);
        if (lost.Pending <= 0 || _events.Find(EventSources.System, kind, cameraId, key) is not { } e)
        {
            return;
        }

        long held = long.TryParse(e.Data.GetValueOrDefault(HealthData.LostSeconds), NumberStyles.Integer, CultureInfo.InvariantCulture, out long stored) ? stored : 0;
        _events.Note(EventSources.System, kind, cameraId, key, HealthData.LostSeconds, (held + lost.Pending).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>An offline event opened before the health rules: counted once and marked as told before, published to no one.</summary>
    private void Adopt(List<(string Key, BoxEvent Event)> open)
    {
        foreach ((string key, BoxEvent e) in open.Where(item => item.Event.Kind == SystemEventKinds.CameraOffline && !item.Event.Data.ContainsKey(HealthData.Count)))
        {
            _events.Note(EventSources.System, e.Kind, e.CameraId, key, HealthData.Told, HealthData.Before);
            _events.Note(EventSources.System, e.Kind, e.CameraId, key, HealthData.Count, "1");
        }
    }

    /// <summary>The open problem still holds: what the recorded stream lost is counted, and once it held for the group window it is told.</summary>
    /// <summary>Adds the time since the last pass to the problem's lost footage: counted each pass, written at most once a minute.</summary>
    private void CountLost(string key, BoxEvent e, long stamp, TimeSpan sinceLast)
    {
        if (sinceLast <= TimeSpan.Zero)
        {
            return;
        }

        _counting[e.Id] = (key, e);

        // A camera down for hours is not a write every 5 seconds.
        (long pending, long writtenAt) = _lost.TryGetValue(e.Id, out var lost) ? lost : (0, stamp);
        _lost[e.Id] = (pending + (long)Math.Round(sinceLast.TotalSeconds), writtenAt);
        if (_time.GetElapsedTime(writtenAt, stamp) >= LostWriteEvery)
        {
            FlushLost(e.Kind, e.CameraId, key, e.Id);
        }
    }

    private void Holds(string key, BoxEvent e, IReadOnlyList<StreamHealth> streams, EffectiveSettings settings, long stamp, TimeSpan sinceLast)
    {
        if (IsCleared(e))
        {
            return;
        }

        if (streams.Any(stream => stream.Duty.Recorded && stream.Down))
        {
            CountLost(key, e, stamp, sinceLast);
        }

        // Told already, or while a group could still form around the camera, or while the group it folded into is open: not now.
        string group = e.Data.GetValueOrDefault(HealthData.Group) ?? string.Empty;
        if (e.Data.ContainsKey(HealthData.Told) || (e.CameraId is { } camera && Groups.MayGroup(camera, group.Length > 0)) || (group.Length > 0 && Groups.IsOpen(group)))
        {
            return;
        }

        // A problem found open after a restart of this process waits its window again from now.
        long opened = _openedAt.TryGetValue(e.Id, out long at) ? at : _openedAt[e.Id] = stamp;
        if (_time.GetElapsedTime(opened, stamp) >= settings.GroupWindow && e.CameraId is { } toTell)
        {
            // Told at the end of the pass, once the groups had their look.
            _toTell.Add((e.Kind, toTell, key));
        }
    }

    /// <summary>
    /// Tells the groups the camera went offline, as of the last frame of its streams, when one of them had a frame since the media core's
    /// last start: a stream that has only started its delay again (a deploy) never makes a group.
    /// </summary>
    private void ReportDown(string cameraId, IReadOnlyList<Seen> seen, long stamp)
    {
        var received = seen.Where(item => item.Facts.ReceivedThisLifetime).ToList();
        if (received.Count > 0)
        {
            Groups.WentDown(cameraId, stamp - (long)(received.Min(item => item.Facts.SinceLastFrame).TotalSeconds * _time.TimestampFrequency));
        }
    }

    /// <summary>The problem does not hold now: noted as cleared, and ended where it cleared once it stays clear for the merge window.</summary>
    private void Clear(BoxEvent e, string key, EffectiveSettings settings, DateTimeOffset now, long stamp)
    {
        if (!IsCleared(e))
        {
            FlushLost(e.Kind, e.CameraId, key, e.Id);
            _events.Note(EventSources.System, e.Kind, e.CameraId, key, HealthData.ClearedAt, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            _clearedAt[e.Id] = stamp;
            return;
        }

        long cleared = ClearedStamp(e, settings, now, stamp, out DateTimeOffset clearedUtc);
        if (_time.GetElapsedTime(cleared, stamp) >= settings.MergeWithin)
        {
            if (e.CameraId is { } camera && OpenOf(camera).Exists(item => item.Event.Id != e.Id && !IsCleared(item.Event)))
            {
                // Another problem of the camera holds: it did not recover, a narrower problem took over.
                _events.Mark(EventSources.System, e.Kind, e.CameraId, key, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [HealthData.EndedBecause] = HealthData.Superseded,
                });
            }

            _events.Close(EventSources.System, e.Kind, e.CameraId, key, clearedUtc);
            Forget(e.Id);
            ControlLog.HealthProblemEnded(_logger, e.CameraId ?? string.Empty, e.Kind, "recovered");
        }
    }

    /// <summary>When the problem cleared, on the monotonic clock; after a restart of this process, read back from the wall clock and held within the merge window.</summary>
    private long ClearedStamp(BoxEvent e, EffectiveSettings settings, DateTimeOffset now, long stamp, out DateTimeOffset clearedUtc)
    {
        long unixMs = long.TryParse(e.Data[HealthData.ClearedAt], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms) ? ms : now.ToUnixTimeMilliseconds();
        clearedUtc = DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
        if (_clearedAt.TryGetValue(e.Id, out long held))
        {
            return held;
        }

        TimeSpan ago = now - clearedUtc;
        ago = ago < TimeSpan.Zero ? TimeSpan.Zero : Min(ago, settings.MergeWithin);
        long cleared = stamp - (long)(ago.TotalSeconds * _time.TimestampFrequency);
        _clearedAt[e.Id] = cleared;
        return cleared;
    }

    private void Open(CameraRecord camera, CameraProblem verdict, IReadOnlyList<Seen> facts, EffectiveSettings settings, DateTimeOffset now, long stamp, BoxEvent? inheritFrom)
    {
        // Dated when it began: the last frame of the stream it is about, or of any stream for the whole camera; now for flapping.
        TimeSpan silent = verdict.Kind switch
        {
            SystemEventKinds.CameraOffline => facts.Min(item => item.Facts.SinceLastFrame),
            SystemEventKinds.CameraStreamFlapping => TimeSpan.Zero,
            _ => facts.Where(item => item.Duty.Stream == verdict.Role).Select(item => item.Facts.SinceLastFrame).DefaultIfEmpty(TimeSpan.Zero).Min(),
        };
        if (inheritFrom is not null)
        {
            silent = TimeSpan.Zero;
        }

        string key = KeyOf(verdict);
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HealthData.Count] = (inheritFrom is null ? 1 : CountOf(inheritFrom)).ToString(CultureInfo.InvariantCulture),
        };
        if (verdict.Role is { } role)
        {
            data[HealthData.Role] = RoleName(role);
        }

        // What the notice's words need, kept with the problem as it opens.
        if (facts.FirstOrDefault(item => item.Duty.Recorded) is { } recorded)
        {
            data[HealthData.Recorded] = RoleName(recorded.Duty.Stream);
        }

        Seen? about = facts.FirstOrDefault(item => item.Duty.Stream == verdict.Role);
        if (about is { Duty: { Recorded: false, FeedsAnalysis: true } })
        {
            data[HealthData.DetectionOnly] = "true";
        }

        if (verdict.Kind == SystemEventKinds.RecordingDegraded && facts.FirstOrDefault(item => item.Duty.Stream == StreamRole.Main) is { Health.Down: false })
        {
            data[HealthData.Dropping] = "true";
        }

        if (verdict.Kind == SystemEventKinds.CameraStreamFlapping && about is not null)
        {
            data[HealthData.Drops] = about.Facts.SessionEndsInWindow.ToString(CultureInfo.InvariantCulture);
            data[HealthData.FlapWindow] = ((long)settings.FlapWindow.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        BoxEvent opened = _events.Ensure(EventSources.System, verdict.Kind, camera.Id, key, verdict.Severity, Message(camera, verdict), startUtc: now - silent, data: data);
        _openedAt[opened.Id] = stamp;
        _lost[opened.Id] = (0, stamp);
        ControlLog.HealthProblemStarted(_logger, camera.Id, verdict.Kind);
        if (verdict.Kind == SystemEventKinds.CameraOffline)
        {
            ReportDown(camera.Id, facts, stamp);
        }

        // A wider problem in place of one already told is told at once, with no second wait.
        if (inheritFrom?.Data.ContainsKey(HealthData.Told) == true)
        {
            _events.Mark(EventSources.System, verdict.Kind, camera.Id, key, new Dictionary<string, string>(StringComparer.Ordinal) { [HealthData.Told] = HealthData.Yes });
        }
    }

    private void EndNotExpected(BoxEvent e, string key)
    {
        FlushLost(e.Kind, e.CameraId, key, e.Id);
        _events.Mark(EventSources.System, e.Kind, e.CameraId, key, new Dictionary<string, string>(StringComparer.Ordinal) { [HealthData.EndedBecause] = HealthData.NotExpected });
        _events.Close(EventSources.System, e.Kind, e.CameraId, key);
        Forget(e.Id);
        ControlLog.HealthProblemEnded(_logger, e.CameraId ?? string.Empty, e.Kind, HealthData.NotExpected);
    }

    private void Forget(string eventId)
    {
        _counting.Remove(eventId);
        _openedAt.Remove(eventId);
        _clearedAt.Remove(eventId);
        _lost.Remove(eventId);
    }

    private List<(string Key, BoxEvent Event)> OpenOf(string cameraId) =>
        [.. Judged.SelectMany(kind => _events.OpenOf(EventSources.System, kind)).Where(item => item.Event.CameraId == cameraId)];

    /// <summary>One stream of a camera on this pass: what it is for, what is known of it, and how it is judged.</summary>
    private sealed record Seen(StreamDuty Duty, StreamFacts Facts, StreamHealth Health);
}
