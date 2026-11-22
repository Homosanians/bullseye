using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using AlertRule = Bullseye.Control.Domain.Analysis.AlertRule;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;
using Zone = Bullseye.Control.Domain.Analysis.Zone;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// The AI host's results as the box keeps them (1d Task 13; D7, D8, D15, D16): our motion and our tracks become events of their own
/// sources (<see cref="AnalysisSources"/>), each track an object with its paths, zones and best frame, linked to the camera's own objects
/// of the same moment and never merged with them. The results come from the one watch <see cref="AnalysisConfigurationPusher"/> keeps
/// open, which hands each to <see cref="Apply"/>.
/// <list type="bullet">
/// <item>Motion: a start begins the camera's <c>server_motion.motion</c> event, a stop ends it at the stop unless motion starts again
/// within <see cref="MotionFold"/>, which keeps the same event.</item>
/// <item>A track: <c>confirmed</c> makes the <c>server_analytics.&lt;label&gt;</c> event and the object, placed in a review item;
/// <c>updated</c> raises the score, appends the path's tail and keeps the zones and best frame; <c>ended</c> writes the whole path, ends
/// the object and its event, and links it (D16). An <c>ended</c> whose <c>confirmed</c> was lost makes the whole object; an
/// <c>updated</c> before any <c>confirmed</c> waits for the <c>ended</c>, which carries everything (D6).</item>
/// <item>Every change is applied by (camera, track id): one seen twice changes nothing, and none changes an ended object.</item>
/// <item>Each of our kinds is a switch (<c>events.record.server_motion.motion</c>, <c>events.record.server_analytics.&lt;label&gt;</c>;
/// a project decision), read per camera as the camera's own event loop reads its kinds (<see cref="CameraEventRecording"/>). A kind that is off
/// makes nothing new: no motion event, and for a track no event, no object, no best frame and so no alert. What is already open ends as
/// it would. The AI host is told nothing of it: our motion keeps waking the detector there, whatever its event.</item>
/// <item>A change that enters zones, one seen while a PTZ camera is away, or a track's first, asks the alert rule (<see cref="Alert"/>): the first fire makes
/// the review item an alert and writes <see cref="AlertData"/> into the event, which only then notifies.</item>
/// <item>A newer start id of the AI host (start ids are global ids and sort by time; from a track's id or its status when the watch opens
/// again) ends every open object of an older start at its last update, with its event, and our open motion events: the process that
/// tracked them is gone. A late result of an older start is dropped: it makes nothing and ends nothing.</item>
/// </list>
/// <para>
/// Each change reads, decides and writes under one lock, and each write is one transaction of the log database's writer, through
/// <see cref="ObjectStore"/> and <see cref="OpenEvents"/>; nothing is held across an await. The best frame's bytes are written by
/// <see cref="BestFrameStore"/> alone.
/// </para>
/// </summary>
public sealed class AnalysisResultsIngest : IDisposable
{
    /// <summary>D7: motion that starts again within this of a stop is the same event.</summary>
    public static readonly TimeSpan MotionFold = TimeSpan.FromSeconds(10);

    /// <summary>The stream the detector reads (D3), kept with every object.</summary>
    public const string DetectorStream = "sub";

    /// <summary>The key of a camera's motion event: it has one at a time.</summary>
    public const string MotionKey = "motion";

    /// <summary>The names the model and its version are kept under in an event's data.</summary>
    public const string ModelData = "model", ModelVersionData = "modelVersion";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTimeOffset At, ITimer Timer)> _motionStops = new(StringComparer.Ordinal);
    private readonly ObjectStore _objects;
    private readonly OpenEvents _events;
    private readonly BestFrameStore _frames;
    private readonly IAiHost _ai;
    private readonly string _site;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private string? _startId;

    private readonly Func<string, CameraAlerting?>? _alerting;
    private readonly SettingsStore? _settings;
    private readonly AlertMatchStore? _matches;

    /// <summary>Takes the spans of frames a camera's detector had no time for (<c>detection.recheck_skipped</c>); none when null.</summary>
    public Action<ShedInterval>? Skipped { get; init; }

    /// <summary>Told of each object stored, after its alert (1f Task 12: the tier-2 enqueuer); none when null.</summary>
    public ITrackListener? Tracks { get; init; }

    // Which of our kinds each camera's settings record, read again only after a save; used under _gate only.
    private readonly Dictionary<string, CameraEventRecording> _recording = new(StringComparer.Ordinal);

    // Our open objects as the triggers follow them (1d Task 15c), by object id: whether each moves, and the zones it is inside since when.
    // The objects table keeps the zones' ids only, so the visits' in times live here; a restart rebuilds them from the next change. Under _gate.
    private readonly Dictionary<string, Followed> _followed = new(StringComparer.Ordinal);

    // The live filters of each camera, mapped once while its rules and zones stay the same (F2). Under _gate.
    private readonly LiveFilterCache _live = new();

    // The detector wakes decided under _gate, sent once it is let go: nothing is sent to the AI host while the lock is held.
    private readonly List<(string Camera, DateTimeOffset Until)> _wakes = [];
    private readonly WarningLimit _wakeFailed = new();

    /// <param name="alerting">What the alert rule needs of a camera, read when a change could alert; null: nothing alerts.</param>
    /// <param name="settings">Where each camera's switches of our kinds are read; null: every kind has its default.</param>
    /// <param name="matches">Where the alert rules' matches are kept; null: nothing alerts.</param>
    public AnalysisResultsIngest(ObjectStore objects, OpenEvents events, BestFrameStore frames, IAiHost ai, string siteId, TimeProvider time, ILoggerFactory loggers,
        Func<string, CameraAlerting?>? alerting = null, SettingsStore? settings = null, AlertMatchStore? matches = null)
    {
        _alerting = alerting;
        _matches = matches;
        _settings = settings;
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _frames = frames ?? throw new ArgumentNullException(nameof(frames));
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        ArgumentException.ThrowIfNullOrEmpty(siteId);
        _site = siteId;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
        _ai.Connected += Reconnected;
    }

    public void Dispose()
    {
        _ai.Connected -= Reconnected;
        lock (_gate)
        {
            foreach ((DateTimeOffset _, ITimer timer) in _motionStops.Values)
            {
                timer.Dispose();
            }

            _motionStops.Clear();
        }
    }

    /// <summary>Stores one result. A result the log cannot take is logged and let go: the watch goes on.</summary>
    public void Apply(AnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        string camera = result.ResultCase switch
        {
            AnalysisResult.ResultOneofCase.Motion => result.Motion.CameraId,
            AnalysisResult.ResultOneofCase.Track => result.Track.CameraId,
            AnalysisResult.ResultOneofCase.Shed => result.Shed.CameraId,
            _ => string.Empty,
        };
        try
        {
            if (result.ResultCase == AnalysisResult.ResultOneofCase.Shed)
            {
                // Nothing of the events or tracks: it is only remembered, off the lock the tracks are applied under.
                Skipped?.Invoke(result.Shed);
                return;
            }

            lock (_gate)
            {
                switch (result.ResultCase)
                {
                    case AnalysisResult.ResultOneofCase.Motion:
                        ApplyMotion(result.Motion);
                        break;
                    case AnalysisResult.ResultOneofCase.Track:
                        ApplyTrack(result.Track);
                        break;
                    default:
                        // A feed's state is the status page's (Task 12b), not an event.
                        break;
                }
            }
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            NotStored(camera, error);
        }

        SendWakes();
    }

    /// <summary>
    /// One pass of the stays rules (1d Task 15c), run each second by <see cref="StaysSweep"/>: each open object of ours, seen
    /// within <see cref="AlertRules.StaysWakeMargin"/>, that has been inside a stays rule's zones its N seconds (or, for a rule without
    /// zones, visible that long) becomes that visit's row of <c>alert_matches</c>, and with push on an update of its event, as an Enters
    /// match does. Returns how many rows were made.
    /// </summary>
    public int SweepStays()
    {
        int made = 0;
        string camera = "-";
        try
        {
            lock (_gate)
            {
                if (_alerting is null || _matches is null || _followed.Count == 0)
                {
                    return 0;
                }

                DateTimeOffset now = _time.GetUtcNow();
                foreach (IGrouping<string, Followed> group in _followed.Values.ToArray().GroupBy(followed => followed.CameraId, StringComparer.Ordinal))
                {
                    camera = group.Key;
                    if (_alerting(camera) is not { } setup)
                    {
                        continue;
                    }

                    // F2, R3: the sweep writes the dwells per zone the live filters ask for, once each, then today's stays rules match.
                    IReadOnlyList<DwellThreshold> thresholds = _live.For(camera, setup.Rules, ContextOf(camera, setup)).Thresholds;
                    bool stays = setup.Rules.Any(rule => rule.Trigger.Kind == RuleTriggerKind.Stays);
                    if (thresholds.Count == 0 && !stays)
                    {
                        continue;
                    }

                    foreach (Followed followed in group)
                    {
                        made += Sweep(followed, setup, thresholds, stays, now);
                    }
                }
            }
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            NotStored(camera, error);
        }

        return made;
    }

    /// <summary>
    /// One pass for an open object seen lately, its row read once: the dwells that came of age since the last pass (the dwell writer, F2),
    /// then today's stays rules. Returns how many stays matches were made.
    /// </summary>
    private int Sweep(Followed followed, CameraAlerting setup, IReadOnlyList<DwellThreshold> thresholds, bool stays, DateTimeOffset now)
    {
        if (now - followed.LastSeen > AlertRules.StaysWakeMargin)
        {
            // Not seen lately: the detector lost it or stopped, and what is not seen does not stay.
            return 0;
        }

        ObjectRow? row = _objects.ByTrack(followed.CameraId, followed.TrackId, followed.Start);
        if (thresholds.Count > 0 && row is { End: null } open && Records(open.CameraId, AnalysisSources.ServerAnalytics, open.Label))
        {
            WriteFacts(open, followed, setup, thresholds, null, seenMoving: false, end: null, now);
        }

        return stays ? SweepStays(followed, row, setup, now) : 0;
    }

    private int SweepStays(Followed followed, ObjectRow? read, CameraAlerting setup, DateTimeOffset now)
    {
        if (read is not { End: null, ReviewItemId: { } item } row)
        {
            _followed.Remove(followed.ObjectId);
            return 0;
        }

        if (!Records(row.CameraId, AnalysisSources.ServerAnalytics, row.Label)
            || _events.Find(AnalysisSources.ServerAnalytics, row.Label, row.CameraId, followed.TrackId) is not { } e)
        {
            return 0;
        }

        int made = 0;
        foreach (StayMatch stay in AlertRules.MatchStays(StayFactsOf(row, followed), setup.Rules, setup.Zones, now, setup.BoxZone))
        {
            if (Record(row, followed.TrackId, item, ref e, stay.Match, stay.VisitIn.ToUnixTimeMilliseconds()))
            {
                made++;
            }
        }

        return made;
    }

    /// <summary>The AI host's start id from its status: a newer one ends the open objects of the older starts.</summary>
    internal void StartIdSeen(string startId)
    {
        ArgumentNullException.ThrowIfNull(startId);
        if (!IsStartId(startId))
        {
            MalformedStart("-");
            return;
        }

        lock (_gate)
        {
            if (IsNewer(startId))
            {
                EndOlderStarts(startId);
            }
        }
    }

    /// <summary>How often, at most, each warning of the ingest is logged: the cases between are counted into the next line.</summary>
    public static readonly TimeSpan NotStoredWarningEvery = TimeSpan.FromMinutes(1);

    private readonly WarningLimit _notStored = new();
    private readonly WarningLimit _malformedStart = new();

    /// <summary>A result the log could not take: warned of at once, then at most once a minute with how many there were since.</summary>
    private void NotStored(string camera, Exception error)
    {
        if (_notStored.Due(_time.GetUtcNow(), out int count))
        {
            ControlLog.AnalysisResultsNotStored(_logger, count, camera, error.GetType().Name);
        }
    }

    /// <summary>A start id that is not a global id (D30): never the current start; warned of as <see cref="NotStored"/> is.</summary>
    private void MalformedStart(string camera)
    {
        if (_malformedStart.Due(_time.GetUtcNow(), out int count))
        {
            ControlLog.AiStartIdMalformed(_logger, count, camera);
        }
    }

    /// <summary>A warning logged at once, then at most once per <see cref="NotStoredWarningEvery"/>, with how many cases there were since.</summary>
    private sealed class WarningLimit
    {
        private readonly Lock _gate = new();
        private DateTimeOffset? _warnedAt;
        private int _count;

        public bool Due(DateTimeOffset now, out int count)
        {
            lock (_gate)
            {
                _count++;
                if (_warnedAt is { } at && now - at < NotStoredWarningEvery)
                {
                    count = 0;
                    return false;
                }

                count = _count;
                _count = 0;
                _warnedAt = now;
                return true;
            }
        }
    }

    private void Reconnected() => _ = CheckStartAsync();

    /// <summary>Asks the AI host's status when the watch opens again; run on its own, so it catches and logs whatever it meets.</summary>
    private async Task CheckStartAsync()
    {
        try
        {
            if (await _ai.StatusAsync(CancellationToken.None).ConfigureAwait(false) is { StartId.Length: > 0 } status)
            {
                StartIdSeen(status.StartId);
            }
        }
#pragma warning disable CA1031 // Nothing awaits this task: every failure is logged here, never left unobserved.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.AiStartNotChecked(_logger, error.GetType().Name);
        }
    }

    /// <summary>
    /// Whether <paramref name="startId"/> is the AI host's latest start: start ids are global ids, which sort by the time of the start
    /// (D30), so an older one is a late result of a process that is gone.
    /// </summary>
    private bool IsNewer(string startId) => _startId is null || string.CompareOrdinal(startId, _startId) > 0;

    /// <summary>Whether <paramref name="startId"/> has a global id's shape: 32 lower-case hex digits (D30).</summary>
    private static bool IsStartId(string startId) =>
        startId.Length == GlobalIds.Length && startId.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>A track the AI host reported only as it ended, short of the moved test (<c>late_kept</c>): kept, alerting no one.</summary>
    private static bool KeptLate(TrackChange change) => change.LateKept && change.Phase == "ended";

    private void ApplyMotion(MotionChange change)
    {
        string camera = change.CameraId;
        if (camera.Length == 0)
        {
            return;
        }

        DateTimeOffset at = change.AtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(change.AtUnixMs) : _time.GetUtcNow();
        if (change.Started)
        {
            // A start within the fold keeps the event the stop would have ended.
            if (_motionStops.Remove(camera, out (DateTimeOffset At, ITimer Timer) stop))
            {
                stop.Timer.Dispose();
            }

            // Off: no event, while the AI host goes on waking the detector on this motion.
            if (Records(camera, AnalysisSources.ServerMotion, CameraEventKinds.Motion))
            {
                _events.Ensure(AnalysisSources.ServerMotion, CameraEventKinds.Motion, camera, MotionKey, EventSeverity.Info, "Detector: motion", at);
            }

            return;
        }

        // A stop seen twice keeps the first; a stop with no event open has nothing to end.
        if (_motionStops.ContainsKey(camera) || _events.Find(AnalysisSources.ServerMotion, CameraEventKinds.Motion, camera, MotionKey) is null)
        {
            return;
        }

        ITimer timer = _time.CreateTimer(_ => EndMotion(camera), null, MotionFold, Timeout.InfiniteTimeSpan);
        _motionStops[camera] = (at, timer);
    }

    private void EndMotion(string camera)
    {
        try
        {
            lock (_gate)
            {
                if (_motionStops.Remove(camera, out (DateTimeOffset At, ITimer Timer) stop))
                {
                    stop.Timer.Dispose();
                    _events.Close(AnalysisSources.ServerMotion, CameraEventKinds.Motion, camera, MotionKey, stop.At);
                }
            }
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            NotStored(camera, error);
        }
    }

    private void ApplyTrack(TrackChange change)
    {
        string camera = change.CameraId;
        if (camera.Length == 0 || StartIdOf(change.TrackId) is not { } startId || change.Label.Length == 0)
        {
            ControlLog.AnalysisTrackRefused(_logger, camera.Length == 0 ? "-" : camera);
            return;
        }

        if (!IsStartId(startId))
        {
            // Not a global id: it never becomes the current start, so it can neither end nor block a valid one.
            MalformedStart(camera);
            return;
        }

        if (startId != _startId)
        {
            if (!IsNewer(startId))
            {
                // A late result of an older start: its objects were ended when the newer start was seen, and nothing of it is made.
                ControlLog.AnalysisTrackRefused(_logger, camera);
                return;
            }

            EndOlderStarts(startId);
        }

        DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(change.StartUnixMs);
        ObjectRow? existing = _objects.ByTrack(camera, change.TrackId, start);
        if (existing?.End is not null)
        {
            // Ended: every later change of the track is one seen again.
            return;
        }

        switch (change.Phase)
        {
            case "confirmed":
                if (existing is null)
                {
                    Make(change, start, ended: false);
                }
                else
                {
                    // A confirmed change seen again: its whole path is the start of the one held, which the updates since have grown.
                    Change(existing, change, wholePath: false, ended: false);
                }

                break;
            case "updated":
                if (existing is not null)
                {
                    Change(existing, change, wholePath: false, ended: false);
                }

                break;
            case "ended":
                if (existing is null)
                {
                    Make(change, start, ended: true);
                }
                else
                {
                    Change(existing, change, wholePath: true, ended: true);
                }

                break;
            default:
                ControlLog.AnalysisTrackRefused(_logger, camera);
                break;
        }
    }

    /// <summary>Makes the event and the object of a track first seen; an ended change makes both whole, already ended.</summary>
    private void Make(TrackChange change, DateTimeOffset start, bool ended)
    {
        string camera = change.CameraId;
        if (!Records(camera, AnalysisSources.ServerAnalytics, change.Label))
        {
            // Off for this label: nothing of the track is kept, so its later changes find no object and make nothing either.
            return;
        }

        string id = GlobalIds.New(start, Random);
        var data = new Dictionary<string, string>(StringComparer.Ordinal) { [ModelData] = change.Model, [ModelVersionData] = change.ModelVersion };
        if (change.Weak)
        {
            // F7: below the camera's threshold for its whole life. It gets no review item (ObjectStore), so no span, no alert and no stays.
            data[WeakDetections.Data] = WeakDetections.Yes;
        }

        bool late = KeptLate(change);
        if (late)
        {
            // Reported only as it ended (a track autotrack followed, or a person a PTZ move ended, short of the moved test): kept, and its footage as any
            // event's, but its path was never read live and autotrack's own moves are in it: it tells no one and starts no autotrack (LateKept).
            data[LateKept.Data] = LateKept.Yes;
            if (JoinFoundLater(change, start, EndOf(change, start)))
            {
                return;
            }
        }

        BoxEvent e = _events.Ensure(AnalysisSources.ServerAnalytics, change.Label, camera, change.TrackId, EventSeverity.Info, $"Detector: {CameraEventKinds.PlainWords(change.Label)}", start, data);
        DateTimeOffset? end = ended ? EndOf(change, start) : null;
        var row = new ObjectRow(id, camera, AnalysisSources.ServerAnalytics, change.Label, change.SubLabel.Length > 0 ? change.SubLabel : null,
            start, end, ended ? ObjectStore.EndedByEvent : null, change.MaxScore > 0 ? change.MaxScore : null, change.TrackId, e.Id, null, _time.GetUtcNow(),
            BoxPath: change.BoxPath.ToByteArray(), GroundPointPath: change.GroundPointPath.ToByteArray(), ZonesEntered: Zones(null, change),
            Stream: DetectorStream, Model: change.Model, ModelVersion: change.ModelVersion, PtzAway: change.PtzAway, Weak: change.Weak);
        row = WithBestFrame(row, change);
        WriteBestFrame(row, change);
        ObjectRow? stored = _objects.UpsertDetector(row);
        if (stored is not null)
        {
            // Before the end: the alert is an update of the open event. The track is seen for the first time, confirmed: the rules without
            // zones match at the first step it moves, which is this one when its path cannot tell.
            bool seenMoving = Follow(stored, change, made: true);
            if (!late)
            {
                Alert(stored, change, firstSeen: seenMoving);
            }

            KeepAwake(stored, change);
            WriteFacts(stored, change, seenMoving, end);
            Tracks?.Stored(stored, change.Phase);
        }

        if (ended)
        {
            _followed.Remove(stored?.Id ?? id);
            _events.Close(AnalysisSources.ServerAnalytics, change.Label, camera, change.TrackId, end);
            EndMatches(e.Id, end);
            if (stored is not null)
            {
                _objects.LinkSameMoment(stored);
            }
        }
    }

    /// <summary>
    /// A late-kept track that a second look at skipped frames found already (<c>detection.recheck_skipped</c>: the same object as <see cref="FoundLater.SameObject"/>
    /// tells, as the sweep's own dedupe does the other way round) joins that detection rather than making a second event of one person: its event is found
    /// later no more but kept late, so its footage is kept as any event's and it still tells no one, and it lasts to the track's end. True when it joined one.
    /// </summary>
    private bool JoinFoundLater(TrackChange change, DateTimeOffset start, DateTimeOffset end)
    {
        byte[] path = change.BoxPath.ToByteArray();
        foreach (ObjectRow other in _objects.DetectorAround(change.CameraId, start - FoundLater.SameMoment, end + FoundLater.SameMoment, Tier2.RecheckResults.MostTracks))
        {
            if (other.EventId is not { } eventId || !FoundLater.SameClass(other.Label, change.Label) || !FoundLater.SameObject(path, start, other.BoxPath, other.Start)
                || _events.FindRecorded(eventId) is not { } held || !FoundLater.Of(held.Data))
            {
                continue;
            }

            var data = new Dictionary<string, string>(held.Data, StringComparer.Ordinal) { [LateKept.Data] = LateKept.Yes };
            data.Remove(FoundLater.Data);
            _events.Revise(held, held with { Data = data, EndUtc = held.EndUtc is { } heldEnd && heldEnd > end ? heldEnd : end });
            return true;
        }

        return false;
    }

    /// <summary>Changes the object of a known track; nothing is written when the change tells nothing new.</summary>
    private void Change(ObjectRow existing, TrackChange change, bool wholePath, bool ended)
    {
        ObjectRow changed = existing with
        {
            MaxScore = Highest(existing.MaxScore, change.MaxScore > 0 ? change.MaxScore : null),
            SubLabel = change.SubLabel.Length > 0 ? change.SubLabel : existing.SubLabel,
            BoxPath = wholePath ? change.BoxPath.ToByteArray() : Append(existing.BoxPath, change.BoxPath.Span),
            GroundPointPath = wholePath ? change.GroundPointPath.ToByteArray() : Append(existing.GroundPointPath, change.GroundPointPath.Span),
            ZonesEntered = Zones(existing.ZonesEntered, change),
            // The camera's state at this change, not the track's history (PR 396 review): back home, the zones judge the track again. That it was
            // ever seen turned is the event's own fact (PtzTurned).
            PtzAway = change.PtzAway,
        };
        changed = WithBestFrame(changed, change);
        if (ended)
        {
            changed = changed with { End = EndOf(change, existing.Start), EndReason = ObjectStore.EndedByEvent };
        }

        bool seenMoving = Follow(existing, change, made: false);
        if (Same(changed, existing))
        {
            // Nothing new, the best frame included: no row and no file is written. A zone entered again, or a move away, can still alert.
            Alert(existing, change, seenMoving);
            KeepAwake(existing, change);
            WriteFacts(existing, change, seenMoving, null);
            return;
        }

        if (changed.BestFrameAt != existing.BestFrameAt || changed.BestFrameRef != existing.BestFrameRef)
        {
            WriteBestFrame(changed, change);
        }

        ObjectRow? stored = _objects.UpsertDetector(changed with { LastUpdate = Latest(existing.LastUpdate, _time.GetUtcNow()) });
        if (stored is not null)
        {
            // Before the end: the alert is an update of the open event.
            Alert(stored, change, seenMoving);
            KeepAwake(stored, change);
            WriteFacts(stored, change, seenMoving, changed.End);
            Tracks?.Stored(stored, change.Phase);
        }

        if (ended)
        {
            _followed.Remove(existing.Id);
            _events.Close(AnalysisSources.ServerAnalytics, existing.Label, existing.CameraId, change.TrackId, changed.End);
            EndMatches(existing.EventId, changed.End);
            if (stored is not null)
            {
                _objects.LinkSameMoment(stored);
            }
        }
    }

    /// <summary>
    /// Asks the alert rules about the change (D10, D26; <see cref="AlertRules.Match"/>). Each rule matched for the first time
    /// for this object becomes a row of <c>alert_matches</c> (Enters is once per object and rule, so a zone entered again or a replay adds
    /// nothing), and the first makes the review item an alert. Each new match of a rule with push on writes one update of the track's open
    /// event, in push order (urgent first), which the dispatcher sends through that rule's matrix row; the delivery log lets each user have at
    /// most one push per track, from the first push-on rule they opted into (one push per tracked object). The event keeps
    /// its first alert under the zone's names (<see cref="AlertData.Zone"/>), as before the rules.
    /// <para>
    /// Enters is for a moving object only (1d Task 15c). At the step it is first seen moving (<paramref name="firstSeen"/>, soon after its
    /// confirmation) the zones it is inside count as entered; one that stood first never matches for the zones it stood in.
    /// </para>
    /// </summary>
    private void Alert(ObjectRow row, TrackChange change, bool firstSeen = false)
    {
        if (_alerting is null || row.ReviewItemId is not { } item || (change.EnteredNow.Count == 0 && !change.PtzAway && !firstSeen))
        {
            return;
        }

        // A track already open when its label was switched off goes on to its end, and alerts no more.
        if (!Records(row.CameraId, AnalysisSources.ServerAnalytics, row.Label))
        {
            return;
        }

        if (_matches is null || _events.Find(AnalysisSources.ServerAnalytics, row.Label, row.CameraId, change.TrackId) is not { } e
            || _alerting(row.CameraId) is not { } setup)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        Followed? followed = _followed.GetValueOrDefault(row.Id);
        IEnumerable<string> zones = firstSeen && followed is not null ? change.EnteredNow.Concat(followed.Inside.Select(visit => visit.ZoneId)) : change.EnteredNow;
        ZoneEntry[] entered =
        [
            .. zones.Distinct(StringComparer.Ordinal).Select(zone => new ZoneEntry(zone, change.Zones.LastOrDefault(visit => visit.ZoneId == zone) is { InUnixMs: > 0 } visit
                ? DateTimeOffset.FromUnixTimeMilliseconds(visit.InUnixMs)
                : now)),
        ];
        var facts = new ObjectFacts(row.CameraId, row.Source, row.Label, row.MaxScore ?? change.MaxScore, entered, firstSeen, change.PtzAway, followed?.Moving ?? true);
        foreach (RuleMatch match in AlertRules.Match(facts, setup.Rules, setup.Zones, now, setup.BoxZone))
        {
            Record(row, change.TrackId, item, ref e, match, visitMs: 0);
        }
    }

    /// <summary>
    /// Keeps one match of a rule: its row of <c>alert_matches</c> unless the rule matched this object (and visit) already, the review item
    /// an alert, and with push on an update of the track's event that the dispatcher sends. Returns whether the row is new.
    /// </summary>
    private bool Record(ObjectRow row, string trackId, string item, ref BoxEvent e, RuleMatch match, long visitMs)
    {
        Rule rule = match.Rule;
        string urgency = AlertRuleStore.UrgencyName(rule.Urgency);
        if (_matches!.Add(rule.Id, rule.Name, urgency, row.CameraId, e.Id, row.Id, item, match.At, match.Trigger, [.. match.Zones.Select(zone => zone.Id)], visitMs)
            is not { } matchId)
        {
            // Matched already: Enters is once per object and rule, so a zone entered again or a replay adds nothing; Stays once per visit.
            return false;
        }

        _objects.MakeAlert(item);
        ControlLog.AlertRuleMatched(_logger, row.CameraId, row.Label, rule.Id, match.Trigger);
        if (!rule.Push)
        {
            return true;
        }

        string at = match.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        string pushed = e.Data.GetValueOrDefault(AlertData.Rules) is { Length: > 0 } before ? before + "," + rule.Id : rule.Id;
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AlertData.Rule] = rule.Id,
            [AlertData.RuleName] = rule.Name,
            [AlertData.Urgency] = urgency,
            [AlertData.Match] = matchId,
            [AlertData.RuleZoneNames] = string.Join(", ", match.Zones.Select(zone => zone.Name)),
            [AlertData.RuleTrigger] = match.Trigger,
            [AlertData.RuleAt] = at,
            [AlertData.Rules] = pushed,
            [AlertData.ObjectId] = row.Id,
        };
        if (!e.Data.ContainsKey(AlertData.Zone))
        {
            // The event's first alert, under the names of the alert zones: what an older reader, and the review item, show.
            Zone? first = match.Zones.Count > 0 ? match.Zones[0] : null;
            data[AlertData.Zone] = first?.Id ?? AlertRule.WholeFrame;
            data[AlertData.ZoneName] = first?.Name ?? string.Empty;
            data[AlertData.At] = at;
            if (match.Trigger == MatchTriggers.NoZone)
            {
                data[AlertData.NoAlertZone] = "true";
            }

            ControlLog.DetectorAlerted(_logger, row.CameraId, row.Label, data[AlertData.Zone]);
        }

        // One update per push-on match, in push order: the dispatcher sends each user at most one per track.
        e = _events.Mark(AnalysisSources.ServerAnalytics, row.Label, row.CameraId, trackId, data) ?? e;
        return true;
    }

    /// <summary>
    /// Follows an object for the triggers (1d Task 15c): whether it moves, and the zones it is inside since when (the change's visits with no
    /// out time; the AI host sends them all each time). Moving is the ground point's travel of <see cref="GroundTravel.MovedDistance"/> from
    /// where it was confirmed, read from this change's path only, and once moving it stays so, as the AI host's own test. A path that cannot
    /// be read counts as moving from the start, as before Task 15c; an object first met after a restart counts from this change's first
    /// point. Returns whether the object is first seen moving at this step: it starts moving within
    /// <see cref="GroundTravel.FirstSeenMovingWithin"/> of its confirmation (a car that stood and then drives off is not).
    /// </summary>
    private bool Follow(ObjectRow row, TrackChange change, bool made)
    {
        IReadOnlyList<GroundPoint> points = GroundTravel.Read(change.GroundPointPath.Span);
        bool started = false;
        if (!_followed.TryGetValue(row.Id, out Followed? followed))
        {
            followed = new Followed(row.Id, row.CameraId, change.TrackId, row.Start);
            _followed[row.Id] = followed;
            if (points.Count == 0)
            {
                followed.Moving = true;
                started = made;
            }
            else if (made && change.Phase == "confirmed")
            {
                // Where the AI host confirmed it: the travel that counts is what comes after.
                followed.From = points[^1];
            }
            else
            {
                // An ended change whose confirmation was lost, or an object first met after a restart: its first point is all there is.
                followed.From = points[0];
                GroundPoint? move = GroundTravel.FirstMove(points[0], points);
                followed.Moving = move is not null;
                started = made && move is { } to && GroundTravel.SoonAfter(points[0], to);
            }
        }
        else if (!followed.Moving && followed.From is { } from && GroundTravel.FirstMove(from, points) is { } move)
        {
            // Seen moving only if it moved soon after it was confirmed: a car that stood in the drive and then leaves was seen standing.
            followed.Moving = true;
            started = GroundTravel.SoonAfter(from, move);
        }

        followed.Inside =
        [
            .. change.Zones.Where(visit => visit.ZoneId.Length > 0).GroupBy(visit => visit.ZoneId, StringComparer.Ordinal)
                .Select(visits => visits.Last())
                .Where(visit => visit.OutUnixMs == 0 && visit.InUnixMs > 0)
                .Select(visit => new ZoneStay(visit.ZoneId, DateTimeOffset.FromUnixTimeMilliseconds(visit.InUnixMs))),
        ];
        followed.PtzAway = change.PtzAway;
        followed.LastSeen = _time.GetUtcNow();
        return started;
    }

    /// <summary>
    /// Keeps the camera's detector awake while the object is inside a stays rule's zones (a person standing still is not lost):
    /// until the visit's in time, N and <see cref="AlertRules.StaysWakeMargin"/>, renewed on each change while inside and never past that.
    /// For a stays rule without zones, from the object's start, asked at its first step. Nothing is asked while the object is in no zone, after
    /// its first step.
    /// </summary>
    private void KeepAwake(ObjectRow row, TrackChange change)
    {
        if (_alerting is null || change.Phase == "ended" || !_followed.TryGetValue(row.Id, out Followed? followed)
            || (followed.Inside.Count == 0 && followed.WokenUntil is not null)
            || !Records(row.CameraId, AnalysisSources.ServerAnalytics, row.Label) || _alerting(row.CameraId) is not { } setup)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        followed.WokenUntil ??= DateTimeOffset.MinValue;
        // F2: a zone is kept awake while some live filter has a dwell condition on it (today's rule, re-keyed from the stays rules).
        FilterContext context = ContextOf(row.CameraId, setup);
        if (LiveFilters.WakeUntil(_live.For(row.CameraId, setup.Rules, context).Filters, FilterEventOf(row), followed.Inside, followed.PtzAway, setup.Zones,
            context, now) is { } until)
        {
            followed.WokenUntil = until;
            _wakes.Add((row.CameraId, until));
        }
    }

    /// <summary>
    /// Writes the track's facts into its event (R3; F2): per zone visit its in time, whether it entered moving, how many of our
    /// objects were inside when it entered, and its dwell once it comes of age for a live filter (or ends); for the track its first confirmed
    /// step, when it first moved, and how long it was seen. Written once per track and zone, never per filter: one event update for whatever
    /// changed, none when nothing did.
    /// </summary>
    private void WriteFacts(ObjectRow row, TrackChange change, bool seenMoving, DateTimeOffset? end)
    {
        if (_alerting is null || !_followed.TryGetValue(row.Id, out Followed? followed)
            || !Records(row.CameraId, AnalysisSources.ServerAnalytics, row.Label) || _alerting(row.CameraId) is not { } setup)
        {
            return;
        }

        IReadOnlyList<DwellThreshold> thresholds = _live.For(row.CameraId, setup.Rules, ContextOf(row.CameraId, setup)).Thresholds;
        WriteFacts(row, followed, setup, thresholds, change, seenMoving, end, _time.GetUtcNow());
    }

    private void WriteFacts(ObjectRow row, Followed followed, CameraAlerting setup, IReadOnlyList<DwellThreshold> thresholds, TrackChange? change,
        bool seenMoving, DateTimeOffset? end, DateTimeOffset now)
    {
        if (_events.Find(AnalysisSources.ServerAnalytics, row.Label, row.CameraId, followed.TrackId) is not { } e)
        {
            return;
        }

        followed.Facts ??= TrackFacts.Read(e.Data, row.Start);
        long nowMs = now.ToUnixTimeMilliseconds();
        bool lookedFor = setup.Zones.DetectorOn && setup.Zones.DetectorLabels.Contains(row.Label, StringComparer.Ordinal);
        bool away = change?.PtzAway ?? followed.PtzAway;
        IReadOnlyList<(string Zone, long InMs, long OutMs)> visits = change is null
            ? [.. followed.Inside.Select(visit => (visit.ZoneId, visit.In.ToUnixTimeMilliseconds(), 0L))]
            : [.. change.Zones.Where(visit => visit.ZoneId.Length > 0 && visit.InUnixMs > 0).Select(visit => (visit.ZoneId, visit.InUnixMs, visit.OutUnixMs))];
        IEnumerable<string> entered = change is null ? [] : seenMoving ? change.EnteredNow.Concat(followed.Inside.Select(visit => visit.ZoneId)) : change.EnteredNow;
        int Others(string zone) => _followed.Values.Count(other => other != followed && other.CameraId == followed.CameraId && other.Inside.Any(visit => visit.ZoneId == zone));
        IReadOnlyDictionary<string, string> changed = followed.Facts.Step(new TrackStep(
            nowMs, end?.ToUnixTimeMilliseconds(), visits, [.. entered.Where(zone => zone.Length > 0).Distinct(StringComparer.Ordinal)], followed.Moving, seenMoving && lookedFor,
            away, lookedFor, thresholds, Others, row.MaxScore ?? change?.MaxScore ?? 0, _live.For(row.CameraId, setup.Rules, ContextOf(row.CameraId, setup)).LeastScores));
        if ((away || row.PtzAway) && !PtzTurned.Of(e.Data))
        {
            // Seen with the camera turned: the zones were not checked, and the event says so (the card's note), in the same update as its facts.
            changed = new Dictionary<string, string>(changed, StringComparer.Ordinal) { [PtzTurned.Data] = PtzTurned.Yes };
        }

        if (changed.Count > 0 && _events.Mark(AnalysisSources.ServerAnalytics, row.Label, row.CameraId, followed.TrackId, changed) is not null)
        {
            FactWrites++;
        }
    }

    /// <summary>How many event updates the fact writer made (F2's load test): one per change or sweep that brought a fact, however many filters.</summary>
    internal int FactWrites { get; private set; }

    /// <summary>One of our objects as a filter reads it now.</summary>
    private static FilterEvent FilterEventOf(ObjectRow row) =>
        new(row.EventId ?? row.Id, row.CameraId, row.Source, row.Label, row.Start, [new FilterObject(row.Label, row.MaxScore, row.ZonesEntered ?? [], row.PtzAway, row.Weak)]) { ObjectId = row.Id };

    /// <summary>The camera's zones and the box's clock, as the live filters read them.</summary>
    private static FilterContext ContextOf(string camera, CameraAlerting setup) =>
        new([.. setup.Zones.Zones.Select(zone => new FilterZone(camera, zone.Id, zone.Name))], setup.BoxZone);

    private static StayFacts StayFactsOf(ObjectRow row, Followed followed) =>
        new(row.CameraId, row.Source, row.Label, row.MaxScore ?? 0, row.Start, followed.Inside, followed.PtzAway);

    /// <summary>Sends the wakes decided under the lock, each on its own: a wake that fails is logged, at most once a minute.</summary>
    private void SendWakes()
    {
        (string Camera, DateTimeOffset Until)[] wakes;
        lock (_gate)
        {
            if (_wakes.Count == 0)
            {
                return;
            }

            wakes = [.. _wakes];
            _wakes.Clear();
        }

        foreach ((string camera, DateTimeOffset until) in wakes)
        {
            _ = WakeAsync(camera, until);
        }
    }

    private async Task WakeAsync(string camera, DateTimeOffset until)
    {
        try
        {
            await _ai.TriggerAsync(camera, until, AnalysisSources.ServerAnalytics, MatchTriggers.Stays, CancellationToken.None).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException)
        {
            // Not dialled, or not answering: the detector is not running for this camera, and the next change asks again.
        }
#pragma warning disable CA1031 // Nothing awaits a wake: every failure is logged here, never left unobserved.
        catch (Exception error)
#pragma warning restore CA1031
        {
            if (_wakeFailed.Due(_time.GetUtcNow(), out int count))
            {
                ControlLog.StaysWakeFailed(_logger, count, camera, error.GetType().Name);
            }
        }
    }

    /// <summary>An open object as the triggers follow it (<see cref="Follow"/>).</summary>
    private sealed class Followed(string objectId, string cameraId, string trackId, DateTimeOffset start)
    {
        public string ObjectId { get; } = objectId;

        public string CameraId { get; } = cameraId;

        public string TrackId { get; } = trackId;

        public DateTimeOffset Start { get; } = start;

        /// <summary>Where moving is measured from; null when the path could not be read.</summary>
        public GroundPoint? From { get; set; }

        public bool Moving { get; set; }

        public IReadOnlyList<ZoneStay> Inside { get; set; } = [];

        public bool PtzAway { get; set; }

        public DateTimeOffset LastSeen { get; set; }

        /// <summary>The last wake asked for it; null before its first step was looked at.</summary>
        public DateTimeOffset? WokenUntil { get; set; }

        /// <summary>Its facts as written into its event (F2); read from the event when first needed, so a restart goes on from them.</summary>
        public TrackFacts? Facts { get; set; }
    }

    /// <summary>Whether the camera's settings record this kind of ours: its switch, or the default (<see cref="CameraEventRecording"/>).</summary>
    private bool Records(string camera, string source, string kind)
    {
        if (!_recording.TryGetValue(camera, out CameraEventRecording? recording))
        {
            recording = new CameraEventRecording(_settings, camera, _logger);
            _recording[camera] = recording;
        }

        return recording.Records(source, kind);
    }

    /// <summary>Gives the alert rules' rows of the object's event its end: a car at the gate is one row with its duration.</summary>
    private void EndMatches(string? eventId, DateTimeOffset? end)
    {
        if (_matches is not null && eventId is not null && end is { } at)
        {
            _matches.End(eventId, at);
        }
    }

    /// <summary>Ends every open object of ours whose track is of an older start of the AI host, at its last update, and our motion events.</summary>
    private void EndOlderStarts(string startId)
    {
        _startId = startId;
        int ended = 0;
        foreach (ObjectRow open in _objects.OpenDetector())
        {
            // The current start's own, and any of a start that sorts after it, stay open.
            if (open.TrackId is { } track && StartIdOf(track) is { } of && IsStartId(of) && string.CompareOrdinal(of, startId) >= 0)
            {
                continue;
            }

            DateTimeOffset end = Latest(open.LastUpdate, open.Start);
            _followed.Remove(open.Id);
            ObjectRow? stored = _objects.UpsertDetector(open with { End = end, EndReason = ObjectStore.EndedByEvent });
            if (open.TrackId is { } key)
            {
                _events.Close(AnalysisSources.ServerAnalytics, open.Label, open.CameraId, key, end);
            }

            EndMatches(open.EventId, end);

            if (stored is not null)
            {
                _objects.LinkSameMoment(stored);
            }

            ended++;
        }

        foreach ((string _, BoxEvent motion) in _events.OpenOf(AnalysisSources.ServerMotion, CameraEventKinds.Motion))
        {
            if (motion.CameraId is { } camera)
            {
                DateTimeOffset? at = null;
                if (_motionStops.Remove(camera, out (DateTimeOffset At, ITimer Timer) stop))
                {
                    stop.Timer.Dispose();
                    at = stop.At;
                }

                _events.Close(AnalysisSources.ServerMotion, CameraEventKinds.Motion, camera, MotionKey, at);
            }
        }

        ControlLog.AiHostStartSeen(_logger, startId, ended);
    }

    /// <summary>The AI host's start id in a track id, <c>&lt;site id&gt;:&lt;start id&gt;:&lt;n&gt;</c> (D30); null for one of another site or shape.</summary>
    private string? StartIdOf(string trackId)
    {
        string[] parts = trackId.Split(':');
        return parts.Length == 3 && parts[0] == _site && parts[1].Length > 0 && parts[2].Length > 0 ? parts[1] : null;
    }

    /// <summary>The row referring to the change's best frame, when it carries one; the row as it was otherwise. Nothing is written yet.</summary>
    private static ObjectRow WithBestFrame(ObjectRow row, TrackChange change)
    {
        if (change.BestFrameJpeg.IsEmpty)
        {
            return row;
        }

        DateTimeOffset at = change.BestFrameAtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(change.BestFrameAtUnixMs) : row.Start;
        return row with { BestFrameRef = BestFrameStore.ReferenceOf(row.CameraId, row.Id, row.Start), BestFrameAt = at };
    }

    /// <summary>Writes the change's best frame, when it carries one, to the file the row refers to.</summary>
    private void WriteBestFrame(ObjectRow row, TrackChange change)
    {
        if (!change.BestFrameJpeg.IsEmpty)
        {
            _frames.Write(row.CameraId, row.Id, row.Start, change.BestFrameJpeg.Span);
        }
    }

    private DateTimeOffset EndOf(TrackChange change, DateTimeOffset start)
    {
        DateTimeOffset end = change.EndUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(change.EndUnixMs) : _time.GetUtcNow();
        return Latest(end, start);
    }

    /// <summary>The zones the object was in so far, in the order first seen: the known ones, then the change's visits and its new entries.</summary>
    private static string[] Zones(IReadOnlyList<string>? known, TrackChange change)
    {
        var zones = new List<string>(known ?? []);
        foreach (string zone in change.Zones.Select(visit => visit.ZoneId).Concat(change.EnteredNow))
        {
            if (zone.Length > 0 && !zones.Contains(zone, StringComparer.Ordinal))
            {
                zones.Add(zone);
            }
        }

        return [.. zones];
    }

    /// <summary>
    /// The path with the tail's records after it. Both are D8's encoding, a version byte and then records, so the tail's version byte is
    /// left out: a path is one version byte and its records, or every record past the first update reads shifted. The same path when
    /// the tail holds no record, its records are already the path's end (an update seen twice), it is the path's start (a confirmed
    /// change, whose whole path it is, seen twice), or it is of another version than the path. A path still empty takes the tail whole.
    /// </summary>
    public static byte[] Append(byte[]? path, ReadOnlySpan<byte> tail)
    {
        byte[] head = path ?? [];
        if (tail.Length <= 1)
        {
            return head;
        }

        if (head.Length == 0)
        {
            return tail.ToArray();
        }

        ReadOnlySpan<byte> records = tail[1..];
        if (head[0] != tail[0] || head.AsSpan().StartsWith(tail) || head.AsSpan(1).EndsWith(records))
        {
            return head;
        }

        return [.. head, .. records];
    }

    private static bool Same(ObjectRow a, ObjectRow b) =>
        a with { BoxPath = null, GroundPointPath = null, ZonesEntered = null } == b with { BoxPath = null, GroundPointPath = null, ZonesEntered = null }
        && (a.BoxPath ?? []).AsSpan().SequenceEqual(b.BoxPath ?? [])
        && (a.GroundPointPath ?? []).AsSpan().SequenceEqual(b.GroundPointPath ?? [])
        && (a.ZonesEntered ?? []).SequenceEqual(b.ZonesEntered ?? [], StringComparer.Ordinal);

    private static double? Highest(double? a, double? b) => a is { } x && b is { } y ? Math.Max(x, y) : a ?? b;

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}
