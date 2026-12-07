using System.Runtime.InteropServices;
using Bullseye.Ai.Domain.BestFrame;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Ai.Domain.Tracking;
using Bullseye.Ai.Domain.Zones;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// One camera's tiers 0 and 1, pure: no thread, no clock but the frames' own times, no I/O. Its stages
/// (<see cref="IFrameProcessor"/>) run in a fixed order, each once per frame of its kind:
/// <list type="number">
/// <item><b>Motion</b> on the grey plane, when the camera's motion source includes the server: one measure with two
/// cutoffs, the wake sensitivity for the gate and the event sensitivity for the motion changes sent to the sink.</item>
/// <item><b>The gate:</b> a frame is due for the detector at the camera's cap while tier 0 is active (server motion, a trigger
/// not yet expired, or a PTZ camera that is moving), and at 1 fps while a reported track is alive (the floor).</item>
/// <item><b>Tracking</b>, when the detections come back: the labels and the minimum size, then the stationary memory for a
/// detection that matches no live track, the tracker, the zones while they apply and the moved test.</item>
/// <item><b>Best frame and path:</b> the best-frame score, a JPEG at most once per 2 s per track when it beats the best by 10 %, and
/// the path.</item>
/// </list>
/// A track is reported once it is confirmed, has moved and is not excluded. A reported track's change is sent at once on a zone
/// entry or exit, at most every 2 s otherwise, and with its whole path when it ends. Not thread-safe: one per camera, on its thread.
/// </summary>
public sealed class CameraPipeline
{
    /// <summary>The floor: the detector's rate while a reported track is alive and tier 0 is not.</summary>
    public static readonly TimeSpan FloorInterval = TimeSpan.FromSeconds(1);

    /// <summary>How often a reported track's path tail is sent while it is updated (zone entries and exits are not held).</summary>
    public static readonly TimeSpan UpdateEvery = TimeSpan.FromSeconds(2);

    /// <summary>A track's best frame is encoded at most this often.</summary>
    public static readonly TimeSpan BestFrameEvery = TimeSpan.FromSeconds(2);

    /// <summary>A new best frame must score this much above the best so far.</summary>
    public const float BestFrameGain = 1.1f;

    /// <summary>The ground point must move this far (a fraction of the frame) before the track is reported.</summary>
    public const float MovedDistance = 0.02f;

    /// <summary>The detector's floor: the tracker's low threshold.</summary>
    public const float DetectorFloor = 0.1f;

    /// <summary>The first weak track number less one (2^40): the AI host's shared counter never reaches it.</summary>
    public const long WeakNumbersFrom = 1L << 40;

    /// <summary>A weak track's one picture is at most this many pixels on its long side.</summary>
    public const int WeakThumbnailSide = 320;

    /// <summary>A detection overlapping a live track of its label at least this much (the tracker's matching IoU) belongs to it.</summary>
    private const float LiveTrackIoU = 0.2f;

    /// <summary>
    /// The label whose confirmed track is never dropped unreported when a PTZ move ends it: a person in the picture when the camera turned away was seen,
    /// whether or not the moved test had passed yet (a person always leaves an object and an event). A parked car keeps the moved test.
    /// </summary>
    public const string KeptAtPtzEnd = "person";

    /// <summary>
    /// A confirmed track seen this long without passing the moved test stands (a person seated in view): a PTZ move that ends it does not keep it. Far longer
    /// than someone who walks in and is caught by a move, far shorter than a patrol's stop.
    /// </summary>
    public static readonly TimeSpan StandingAfter = TimeSpan.FromSeconds(10);

    private readonly Func<long> _nextTrackNumber;
    private readonly IPipelineSink _sink;

    // The verdicts' observer (analysis replay); null in live analysis, where each hook costs one null check.
    private readonly IPipelineTrace? _trace;
    private readonly StationaryMemory _stationary = new();

    // The image motion of autotrack's own moves, and the time of the last tracker step it was applied up to.
    private readonly MotionPlan _plan = new();
    private DateTimeOffset? _lastStepAt;

    // The followed track's number while autotrack follows one; tier 0 stays on, and its box goes out at every detector step.
    private long? _follow;

    // The token of the request that made the follow: only that request's undo (UndoFollow) ends it.
    private long _followToken;
    private readonly List<FollowCandidate> _candidates = [];
    private readonly Dictionary<long, TrackState> _tracks = [];

    // detection.keep_weak: the weak tracker and its tracks, apart from the camera's own, which they never touch.
    private readonly Dictionary<long, TrackState> _weakTracks = [];
    private readonly List<Detection.Detection> _weakInput = [];
    private readonly List<TrackState> _touched = [];
    private readonly List<Detection.Detection> _raw = [];
    private readonly List<Detection.Detection> _kept = [];
    private readonly List<Detection.Detection> _crops = [];
    private readonly HashSet<string> _labels = new(StringComparer.Ordinal);

    // The labels the tracker is given: the looked-for ones and every label grouped with one (LabelGroups), so one object keeps one track
    // whatever each picture calls it. What is reported is still decided by the track's own label against _labels.
    private readonly HashSet<string> _tracked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _alertZones = new(StringComparer.Ordinal);
    private readonly IFrameProcessor _motionStage;
    private readonly IFrameProcessor _gateStage;
    private readonly IFrameProcessor _trackingStage;
    private readonly IFrameProcessor _bestFrameStage;
    private CameraSettings _settings;
    private List<Polygon> _masks = [];
    private SizeFilter _size = null!;
    private ZoneTracker _zones = null!;
    private ByteTracker _tracker = null!;
    private ByteTracker? _weakTracker;

    // The weak tracker numbers its tracks itself, from far above any number of the AI host's counter, so the camera's track numbers are
    // the same with weak detections kept or not. Track ids are looked up per camera, and this counter is the camera's, never reset.
    private long _weakNumbers = WeakNumbersFrom;
    private MotionDetector? _motion;
    private PtzState _ptz;
    private FrameVerdict _verdict;
    private DetectorIdentity _model;
    private DateTimeOffset _triggerUntil = DateTimeOffset.MinValue;
    private DateTimeOffset? _lastDueAt;
    private DateTimeOffset _lastFrameAt;
    private long _tooSmallBefore;

    // detection.motion_lookback_seconds: the frames kept while the detector sleeps (null when off, or with no server motion), the
    // time of the last one kept, whether the last frame was tier 0, and the frames lent at the last wake.
    private LookbackRing? _ring;
    private DateTimeOffset? _lastKeptAt;
    private bool _awake;
    private DateTimeOffset _awakeSince;
    private long _wakes;
    private long _motionWakes;

    // Whether the analysis of the wake counted last still runs. Apart from _awake, which decides the lookback and stays as it was over a pause.
    private bool _wakeOpen;
    private readonly List<DecodedFrame> _lookback = [];

    // Rings replaced by new settings with frames still lent: each is dropped once its last frame is back.
    private readonly List<LookbackRing> _retired = [];

    /// <param name="nextTrackNumber">The AI host's one counter of track numbers (the <c>n</c> of track ids), shared by every camera.</param>
    /// <param name="trace">The verdicts' observer, with the reason of each; null in live analysis. It changes nothing the sink gets.</param>
    public CameraPipeline(CameraSettings settings, Func<long> nextTrackNumber, IPipelineSink sink, IPipelineTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(nextTrackNumber);
        ArgumentNullException.ThrowIfNull(sink);
        _nextTrackNumber = nextTrackNumber;
        _sink = sink;
        _trace = trace;
        _settings = settings;
        _motionStage = new MotionStage(this);
        _gateStage = new GateStage(this);
        _trackingStage = new TrackingStage(this);
        _bestFrameStage = new BestFrameStage(this);
        Stages = [_motionStage, _gateStage, _trackingStage, _bestFrameStage];
        Build(settings);
        _ptz = settings.Ptz ? PtzState.Home : PtzState.Fixed;
    }

    public string CameraId => _settings.CameraId;

    public CameraSettings Settings => _settings;

    /// <summary>The stages in the order they run.</summary>
    public IReadOnlyList<IFrameProcessor> Stages { get; }

    public PtzState Ptz => _ptz;

    /// <summary>Server motion over the wake sensitivity is active now: it wakes the detector.</summary>
    public bool MotionActive => _motion?.Active ?? false;

    /// <summary>Tier 0 was active at the last frame and the analysis has not stopped since: the detector runs at the camera's rate.</summary>
    public bool Awake => _wakeOpen;

    /// <summary>Stretches of awake analysis since the start: tier 0 became active, or came back after the analysis stopped (<see cref="AnalysisStopped"/>).</summary>
    public long Wakes => _wakes;

    /// <summary>No frames come for now (decoding paused, the feed ended): the next awake frame starts a new stretch. Changes nothing the pipeline decides.</summary>
    public void AnalysisStopped() => _wakeOpen = false;

    /// <summary>Those wakes that came from server motion with a lookback kept: the ones that send lookback frames. Read from any thread; it may lag a frame.</summary>
    public long MotionWakes => Volatile.Read(ref _motionWakes);

    /// <summary>What confirming at hit 2 would have done with the camera's tracks (counted, never applied), across new settings. Read from any thread.</summary>
    public ShadowConfirmCounts ShadowConfirm { get; } = new();

    /// <summary>The motion detector, once the first frame has made it; null before, or with the camera's own motion.</summary>
    internal MotionDetector? Motion => _motion;

    /// <summary>The number of the track autotrack follows; null while none is.</summary>
    public long? Followed => _follow;

    /// <summary>Confirmed tracks alive now, reported or not.</summary>
    public int LiveTracks => _tracks.Count;

    /// <summary>Detections dropped under the minimum size since the start (<c>bullseye.ai.detect.too_small</c>).</summary>
    public long TooSmall => _tooSmallBefore + _size.Dropped;

    /// <summary>The boxes the stationary memory holds now.</summary>
    public int Stationary => _stationary.Count;

    /// <summary>Called with each stage's name just before it runs: the tests' view of the order.</summary>
    internal Action<string>? StageObserver { get; set; }

    /// <summary>
    /// The frames from before a server-motion wake (<c>detection.motion_lookback_seconds</c>), lent at the frame that woke the
    /// detector: oldest first, each older than that frame and newer than any the detector saw, for the detector before that frame,
    /// at the verdict's priority. Empty at any other frame; the list is rewritten at the next frame, the frames stay valid until
    /// they are given back (<see cref="ReturnLookback"/>).
    /// </summary>
    public IReadOnlyList<DecodedFrame> Lookback => _lookback;

    /// <summary>
    /// The detector is done with a lookback frame: it goes back to the ring that lent it (the ring keeps frames again once all of
    /// its own are back), the one in force or one new settings replaced.
    /// </summary>
    public void ReturnLookback(DecodedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_ring?.Return(frame) == true)
        {
            return;
        }

        // A frame lent before the settings changed goes back to the ring that lent it, never to the new one.
        for (int i = 0; i < _retired.Count; i++)
        {
            if (_retired[i].Return(frame))
            {
                if (_retired[i].Lent == 0)
                {
                    _retired.RemoveAt(i);
                }

                return;
            }
        }
    }

    /// <summary>Old rings still waiting for lent frames, for the tests.</summary>
    internal int RetiredRings => _retired.Count;

    /// <summary>The lookback ring, for the tests; null when the lookback is off.</summary>
    internal LookbackRing? Ring => _ring;

    /// <summary>Steps 1 and 2 for a decoded frame: motion, then whether the frame is due for the detector, and its priority.</summary>
    public FrameVerdict OnDecoded(DecodedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_lookback.Count > 0)
        {
            _lookback.Clear();
        }

        _lastFrameAt = frame.At;
        var analysis = new AnalysisFrame(CameraId, frame, []);
        Run(_motionStage, analysis);
        Run(_gateStage, analysis);
        return _verdict;
    }

    /// <summary>Step 3: the detections the worker found on <paramref name="frame"/>, the copy the slot held.</summary>
    public void OnDetections(DecodedFrame frame, IReadOnlyList<Detection.Detection> detections, DetectorIdentity model)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(detections);
        _model = model;
        _raw.Clear();
        for (int i = 0; i < detections.Count; i++)
        {
            _raw.Add(detections[i]);
        }

        _trace?.Detected(frame.At, CollectionsMarshal.AsSpan(_raw));
        Run(_trackingStage, new AnalysisFrame(CameraId, frame, CollectionsMarshal.AsSpan(_raw)));

        _crops.Clear();
        foreach (TrackState track in _touched)
        {
            _crops.Add(new Detection.Detection(track.LastBox, track.Score, track.Label, track.SubLabel));
        }

        Run(_bestFrameStage, new AnalysisFrame(CameraId, frame, CollectionsMarshal.AsSpan(_crops)));
        Report(frame.At);
    }

    /// <summary>A camera event wakes tier 1 until <paramref name="until"/>.</summary>
    public void Trigger(DateTimeOffset until)
    {
        if (until > _triggerUntil)
        {
            _triggerUntil = until;
        }
    }

    /// <summary>
    /// Where the PTZ camera is. When a move ends, the live tracks end and the stationary memory is cleared, because boxes jump.
    /// When the move that ends is autotrack's own (<paramref name="ownMove"/>), its image motion was applied to the boxes
    /// (<see cref="SetMotion"/>), so the tracks go on; the stationary memory is cleared all the same.
    /// </summary>
    public void SetPtz(bool atHome, bool moving, bool ownMove = false)
    {
        if (!_settings.Ptz)
        {
            return;
        }

        bool moveEnded = _ptz.Moving && !moving;
        _ptz = new PtzState(IsPtz: true, AtHome: atHome, Moving: moving, OwnMove: ownMove);
        if (moveEnded)
        {
            if (!ownMove)
            {
                // EndAll drops the planned motion too: a move that is not ours ended, and what autotrack planned no longer holds.
                EndAll(remember: false, byPtz: true);
            }

            _stationary.Clear();
        }
    }

    /// <summary>
    /// The image motion autotrack's commands should cause, on the frames' timeline. Before each tracker step the pipeline adds up
    /// the motion since the step before and shifts every live box, of the camera's tracker and the weak one, by it, and the moved test
    /// by the same, so it compares places in the scene. The segments replace what was planned from their first start on.
    /// </summary>
    public void SetMotion(IReadOnlyList<MotionSegment> segments) => _plan.Set(segments);

    /// <summary>
    /// Autotrack follows the track picked at (<paramref name="x"/>, <paramref name="y"/>) among the camera's confirmed tracks of
    /// <paramref name="labels"/> (<see cref="FollowTarget.Pick"/>). From then on tier 0 stays on and each detector step sends the
    /// track's box (<see cref="IPipelineSink.Target"/>). Every follow ends with exactly one lost box: its track ended, another pick
    /// replaced it, <see cref="StopFollow"/>, or <see cref="UndoFollow"/>. Refused <see cref="FollowTarget.NothingThere"/> when no track
    /// is picked; the follow before it then goes on. Picking the track followed already keeps its follow, with the new token.
    /// </summary>
    /// <param name="token">The request's own number, for <see cref="UndoFollow"/>; 0 for none.</param>
    public FollowOutcome Follow(float x, float y, IReadOnlyCollection<string> labels, long token = 0)
    {
        ArgumentNullException.ThrowIfNull(labels);
        _candidates.Clear();
        foreach (TrackState track in _tracks.Values)
        {
            if (LooksFor(track.Label))
            {
                _candidates.Add(new FollowCandidate(track.Number, track.Label, track.SubLabel, track.LastBox));
            }
        }

        return FollowPicked(FollowTarget.Pick(_candidates, x, y, labels), token);
    }

    /// <summary>
    /// Autotrack follows the confirmed track numbered <paramref name="number"/> (a filter's start names the track it matched), as
    /// <see cref="Follow(float, float, IReadOnlyCollection{string}, long)"/> does the one at a point. Refused <see cref="FollowTarget.NothingThere"/>
    /// when that track is gone, not confirmed, or of none of <paramref name="labels"/>.
    /// </summary>
    public FollowOutcome FollowTrack(long number, IReadOnlyCollection<string> labels, long token = 0)
    {
        ArgumentNullException.ThrowIfNull(labels);
        _candidates.Clear();
        foreach (TrackState track in _tracks.Values)
        {
            if (LooksFor(track.Label))
            {
                _candidates.Add(new FollowCandidate(track.Number, track.Label, track.SubLabel, track.LastBox));
            }
        }

        return FollowPicked(FollowTarget.Find(_candidates, number, labels), token);
    }

    private FollowOutcome FollowPicked(int picked, long token)
    {
        if (picked < 0)
        {
            return FollowOutcome.Refuse(FollowTarget.NothingThere);
        }

        FollowCandidate target = _candidates[picked];
        if (_follow != target.Number)
        {
            EndFollow(FollowTarget.Replaced);
        }

        _follow = target.Number;
        _followToken = token;
        if (!_tracks.TryGetValue(target.Number, out TrackState? followed))
        {
            return new FollowOutcome(target.Number, target.Label, target.SubLabel, target.Box, Refused: null);
        }

        followed.Followed = true;

        // A lost follow's pickup takes a standing track only when it began after the target was last seen (the moved test, the track's start).
        return new FollowOutcome(target.Number, target.Label, target.SubLabel, target.Box, Refused: null) { Unmoved = !followed.Moved, Start = followed.Start };
    }

    /// <summary>Autotrack follows nothing any more (its lost box goes out); the detector's gate is the camera's own again.</summary>
    public void StopFollow() => EndFollow(FollowTarget.Stopped);

    /// <summary>
    /// The request <paramref name="token"/> made a follow its caller never learnt of (it gave up waiting): when that follow is still
    /// the one in force, it ends, with its lost box. Otherwise (the request was refused, or its follow was replaced, stopped or ended)
    /// nothing changes: no follow is ever put back.
    /// </summary>
    public void UndoFollow(long token)
    {
        if (token != 0 && _follow is not null && _followToken == token)
        {
            EndFollow(FollowTarget.Undone);
        }
    }

    // The follow in force ends: its last box goes out, lost, with the reason.
    private void EndFollow(string reason)
    {
        if (_follow is not { } number)
        {
            return;
        }

        _follow = null;
        _followToken = 0;
        Box box = _tracks.TryGetValue(number, out TrackState? track) ? track.LastBox : default;
        _sink.Target(new TargetReport(CameraId, number, box, 0f, 0f, _lastFrameAt, Matched: false, Lost: true, reason));
    }

    /// <summary>
    /// Changed settings for the camera: its live tracks end, and the stages start again with them; motion keeps its background.
    /// The caller sends only a real change (the AI host compares the configuration it was pushed).
    /// </summary>
    public void Configure(CameraSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.CameraId != _settings.CameraId)
        {
            throw new ArgumentException("A pipeline belongs to one camera.", nameof(settings));
        }

        EndAll(remember: true);
        _tooSmallBefore += _size.Dropped;
        _settings = settings;
        Build(settings);
        _ptz = settings.Ptz ? new PtzState(true, _ptz.AtHome, _ptz.Moving) : PtzState.Fixed;
    }

    /// <summary>Ends every live track (the camera turned off, its feed ended, the model switched): reported ones with their whole path.</summary>
    public void EndAll() => EndAll(remember: true);

    private void Build(CameraSettings settings)
    {
        _labels.Clear();
        _labels.UnionWith(settings.Labels);
        _tracked.Clear();
        _tracked.UnionWith(settings.Labels);
        _tracked.UnionWith(LabelGroups.Mates(settings.Labels));
        _alertZones.Clear();
        _alertZones.UnionWith(settings.Zones.Where(z => ZoneKinds.IsZone(z.Kind)).Select(z => z.Id));
        _masks = [.. settings.Zones.Where(z => ZoneKinds.IsMotionMask(z.Kind)).Select(z => z.Shape)];
        _size = new SizeFilter(settings.MinBoxHeight, settings.Zones);
        _zones = new ZoneTracker(settings.Zones);
        _tracker = new ByteTracker(ByteTracker.Options.FromMinScore(settings.MinScore), _nextTrackNumber, ShadowConfirm);
        _weakTracker = settings.WeakFloor > 0 ? new ByteTracker(ByteTracker.Options.Weak(settings.WeakFloor), () => ++_weakNumbers) : null;
        _motion?.Configure(settings.MotionSensitivity, settings.MotionEventSensitivity, MotionMask.From(_masks, 160, 90));
        _lastDueAt = null;
        BuildRing(settings);
    }

    // The ring only for a camera whose detector server motion wakes, sized for the lookback at the rate; one of the same size is
    // kept with its buffers. What it held goes: the stages started again.
    private void BuildRing(CameraSettings settings)
    {
        int capacity = settings.Always || settings.MotionSource == MotionSource.Camera || settings.MotionLookbackSeconds <= 0
            ? 0
            : (int)Math.Ceiling(settings.MotionLookbackSeconds * settings.RateFps);
        if (_ring?.Capacity == capacity)
        {
            _ring.Clear();
        }
        else
        {
            // The old ring goes; one with frames still lent waits for them, so their pictures are not written over.
            if (_ring is { Lent: > 0 })
            {
                _retired.Add(_ring);
            }

            _ring = capacity == 0 ? null : new LookbackRing(capacity);
        }

        _lastKeptAt = null;
        _awake = false;
        _wakeOpen = false;
    }

    private void Run(IFrameProcessor stage, in AnalysisFrame frame)
    {
        StageObserver?.Invoke(stage.Name);
        stage.OnFrame(frame);
    }

    /// <param name="byPtz">A PTZ move ended them: the trace says so.</param>
    private void EndAll(bool remember, bool byPtz = false)
    {
        // No track is left to shift, and a new track must never take motion planned for the boxes before it.
        _plan.Clear();
        foreach (TrackUpdate update in _tracker.EndAll(_lastFrameAt))
        {
            if (_tracks.Remove(update.Number, out TrackState? track))
            {
                End(track, remember, _lastFrameAt, byPtz);
            }
        }

        foreach (TrackState track in _tracks.Values)
        {
            End(track, remember, _lastFrameAt, byPtz);
        }

        _tracks.Clear();
        EndWeak(byPtz);
        _touched.Clear();
    }

    /// <summary>Ends every weak track; a weak track is never put in the stationary memory.</summary>
    private void EndWeak(bool byPtz)
    {
        if (_weakTracker is not null)
        {
            _weakTracker.EndAll(_lastFrameAt);
        }

        foreach (TrackState track in _weakTracks.Values)
        {
            End(track, remember: false, _lastFrameAt, byPtz);
        }

        _weakTracks.Clear();
    }

    private void RunMotion(in AnalysisFrame frame)
    {
        if (_settings.MotionSource == MotionSource.Camera)
        {
            return;
        }

        Frames.GreyPlane grey = frame.Frame.Grey;
        if (grey.Width < 3 || grey.Height < 3)
        {
            return;
        }

        // The trace's view of the cells costs a pass over the plane, so only a traced pipeline asks for it.
        _motion ??= new MotionDetector(_settings.MotionSensitivity, _settings.MotionEventSensitivity, MotionMask.From(_masks, grey.Width, grey.Height))
        {
            CaptureCells = _trace is not null,
        };
        long samples = _motion.SamplesExamined;
        if (_motion.Offer(frame.At, grey) is { } change)
        {
            _sink.Motion(CameraId, change);
        }

        if (_trace is not null && _motion.SamplesExamined != samples)
        {
            _trace.Motion(frame.At, _motion.Last);
        }
    }

    private void Gate(in AnalysisFrame frame)
    {
        DateTimeOffset at = frame.At;
        // A followed camera runs at its rate whatever motion says. The trace names no cause of its own (a replay never follows).
        bool tierZero = _settings.Always || MotionActive || at < _triggerUntil || _ptz is { IsPtz: true, Moving: true } || _follow is not null;
        bool woke = tierZero && !_awake;
        if (tierZero && !_wakeOpen)
        {
            _wakes++;
        }

        _wakeOpen = tierZero;
        if (woke)
        {
            _awakeSince = at;
        }
        else if (tierZero && _ring is not null && at - _awakeSince >= LookbackRing.FreeAfterAwake)
        {
            // Awake a long while: the ring's buffers go back until the camera sleeps again.
            _ring.Free();
        }

        _awake = tierZero;
        if (woke && _ring is not null && TierZeroCause(at) == GateCause.Motion)
        {
            Volatile.Write(ref _motionWakes, _motionWakes + 1);
            LendLookback(at);
        }

        TimeSpan interval;
        if (tierZero)
        {
            interval = TimeSpan.FromSeconds(1.0 / _settings.RateFps);
        }
        else if (AnyReported())
        {
            interval = FloorInterval;
        }
        else
        {
            _verdict = FrameVerdict.NotDue;
            _trace?.Gate(at, GateCause.Asleep, due: false);
            Keep(frame.Frame);
            return;
        }

        // A tenth of the interval of slack, so a frame a millisecond early is not put off to the next one.
        if (_lastDueAt is { } last && at >= last && at - last < interval - (interval / 10))
        {
            // Only an awake camera's rate cap skips a frame it would have run; the floor of reported tracks is not a cap.
            _verdict = tierZero ? FrameVerdict.Capped : FrameVerdict.NotDue;
            _trace?.Gate(at, GateCause.Rate, due: false);
            if (!tierZero)
            {
                Keep(frame.Frame);
            }

            return;
        }

        _lastDueAt = at;
        _verdict = new FrameVerdict(true, Priority());
        _trace?.Gate(at, tierZero ? TierZeroCause(at) : GateCause.Floor, due: true);
    }

    // A frame the sleeping detector does not see, into the ring at the detection rate.
    private void Keep(DecodedFrame frame)
    {
        if (_ring is null)
        {
            return;
        }

        TimeSpan interval = TimeSpan.FromSeconds(1.0 / _settings.RateFps);
        if (_lastKeptAt is { } kept && frame.At < kept)
        {
            // Time stepped back (a new feed): what was kept is not before this frame.
            _ring.Clear();
        }
        else if (_lastKeptAt is { } last && frame.At - last < interval - (interval / 10))
        {
            return;
        }

        if (_ring.Capture(frame))
        {
            _lastKeptAt = frame.At;
        }
    }

    // Server motion woke the detector at this frame: the frames kept from the lookback before it, newer than the last the
    // detector saw (its tracker takes frames in time order), go to it first.
    private void LendLookback(DateTimeOffset at)
    {
        DateTimeOffset after = _lastDueAt ?? DateTimeOffset.MinValue;
        _ring!.Lend(after, at - TimeSpan.FromSeconds(_settings.MotionLookbackSeconds), at, _lookback);
        _lastKeptAt = null;
        if (_trace is not null)
        {
            foreach (DecodedFrame frame in _lookback)
            {
                _trace.Gate(frame.At, GateCause.MotionLookback, due: true);
            }
        }
    }

    /// <summary>For the trace: the first of tier 0's reasons that holds, in the gate's own order.</summary>
    private GateCause TierZeroCause(DateTimeOffset at) =>
        _settings.Always ? GateCause.Always
        : MotionActive ? GateCause.Motion
        : at < _triggerUntil ? GateCause.Trigger
        : GateCause.Ptz;

    private DetectionPriority Priority()
    {
        DetectionPriority priority = DetectionPriority.TierZero;
        foreach (TrackState track in _tracks.Values)
        {
            if (track.AlertZones > 0)
            {
                return DetectionPriority.AlertZoneTrack;
            }

            priority = DetectionPriority.ConfirmedTrack;
        }

        return priority;
    }

    private bool AnyReported()
    {
        foreach (TrackState track in _tracks.Values)
        {
            if (track.Reported)
            {
                return true;
            }
        }

        return false;
    }

    private void Track(in AnalysisFrame frame)
    {
        DateTimeOffset at = frame.At;
        ApplyMotion(at);
        _kept.Clear();
        foreach (Detection.Detection detection in frame.Detections)
        {
            if (_labels.Count > 0 && !_tracked.Contains(detection.Label))
            {
                _trace?.Dropped(at, detection, DropReason.LabelNotLookedFor);
                continue;
            }

            if (!_size.Keep(detection))
            {
                _trace?.Dropped(at, detection, DropReason.TooSmall);
                continue;
            }

            if (!MatchesLiveTrack(detection) && _stationary.Absorb(detection, at))
            {
                _trace?.Dropped(at, detection, DropReason.Stationary);
                continue;
            }

            _kept.Add(detection);
        }

        _touched.Clear();
        IReadOnlyList<TrackUpdate> updates = _tracker.Step(at, _kept);
        if (_trace is not null)
        {
            TraceAssociations(at);
        }

        foreach (TrackUpdate update in updates)
        {
            switch (update.Phase)
            {
                case TrackPhase.Confirmed:
                    var track = new TrackState(update, _model);
                    _tracks[track.Number] = track;
                    _trace?.Track(at, track.Number, TrackEvent.Confirmed, TrackHold.None, weak: false);
                    Matched(track, update, at);
                    break;
                case TrackPhase.Updated when update.Matched && _tracks.TryGetValue(update.Number, out TrackState? updated):
                    Matched(Relabel(_tracker, _tracks, updated, update, at, _settings.MinScore), update, at);
                    break;
                case TrackPhase.Ended when _tracks.Remove(update.Number, out TrackState? ended):
                    End(ended, remember: true, at);
                    break;
            }
        }

        if (_weakTracker is not null)
        {
            TrackWeak(at);
        }

        SendTarget(at);
    }

    /// <summary>
    /// The track's label moved to that of a surer box (<see cref="ByteTracker"/>). Before the track is reported it just takes the new label.
    /// After, its events keep the label they were opened with: when the new label is looked for and its box is at or over
    /// <paramref name="least"/>, the reported track ends here and the same object goes on as a new track of the new label, numbered anew,
    /// starting now; otherwise the report keeps its label.
    /// </summary>
    private TrackState Relabel(ByteTracker tracker, Dictionary<long, TrackState> tracks, TrackState track, TrackUpdate update, DateTimeOffset at, float least)
    {
        if (string.Equals(update.Label, track.TrackerLabel, StringComparison.Ordinal))
        {
            return track;
        }

        track.TrackerLabel = update.Label;
        if (!track.Reported)
        {
            track.Label = update.Label;
            return track;
        }

        if (!LooksFor(update.Label) || update.Score < least)
        {
            return track;
        }

        tracks.Remove(track.Number);
        End(track, remember: false, at, relabelled: true);
        var next = new TrackState(tracker.Renumber(update.Number), update.Label, at, _model, update.Box) { Weak = track.Weak, Moved = track.Moved };
        tracks[next.Number] = next;
        _trace?.Track(at, next.Number, TrackEvent.Confirmed, TrackHold.None, next.Weak);
        return next;
    }

    /// <summary>Whether this camera looks for the label: what it reports. An empty list looks for every label.</summary>
    private bool LooksFor(string label) => _labels.Count == 0 || _labels.Contains(label);

    /// <summary>The followed track's box at this step, while one is followed (its end sends the last one, lost).</summary>
    private void SendTarget(DateTimeOffset at)
    {
        if (_follow is not { } number || !_tracks.TryGetValue(number, out TrackState? track))
        {
            return;
        }

        _tracker.TryEstimate(number, out _, out float vx, out float vy);
        _sink.Target(new TargetReport(CameraId, number, track.LastBox, vx, vy, at, Matched: track.LastMatchedAt == at, Lost: false));
    }

    /// <summary>
    /// The image motion of our own moves since the last step, applied to every live box before this step: the trackers' predictions,
    /// the tracks' last boxes, and the first box the moved test measures from. A time that does not go forward shifts nothing.
    /// </summary>
    private void ApplyMotion(DateTimeOffset at)
    {
        if (_lastStepAt is { } last && at > last)
        {
            MotionShift shift = _plan.Integral(last, at);
            if (!shift.IsNone)
            {
                _tracker.Shift(shift.Dx, shift.Dy, shift.Scale);
                _weakTracker?.Shift(shift.Dx, shift.Dy, shift.Scale);
                Shift(_tracks.Values, shift);
                Shift(_weakTracks.Values, shift);
            }

            _plan.DropBefore(at);
        }

        _lastStepAt = at;
    }

    private static void Shift(Dictionary<long, TrackState>.ValueCollection tracks, MotionShift shift)
    {
        foreach (TrackState track in tracks)
        {
            track.LastBox = track.LastBox.Shifted(shift.Dx, shift.Dy, shift.Scale);
            track.FirstBox = track.FirstBox.Shifted(shift.Dx, shift.Dy, shift.Scale);
        }
    }

    /// <summary>
    /// The weak tracker steps on the detections below the camera's threshold (<c>detection.min_score</c>) that the camera's tracker did
    /// not take, so the camera's tracks are exactly as without it. A weak track is never in the stationary memory, never keeps the detector
    /// awake and never counts for its priority.
    /// </summary>
    private void TrackWeak(DateTimeOffset at)
    {
        _weakInput.Clear();
        for (int i = 0; i < _kept.Count; i++)
        {
            if (!_tracker.Took(i) && _kept[i].Score < _settings.MinScore)
            {
                _weakInput.Add(_kept[i]);
            }
        }

        IReadOnlyList<TrackUpdate> updates = _weakTracker!.Step(at, _weakInput);
        if (_trace is not null)
        {
            for (int i = 0; i < _weakInput.Count; i++)
            {
                _trace.Associated(at, _weakInput[i], _weakTracker.Outcome(i), _weakTracker.TrackOf(i), weak: true);
            }
        }

        foreach (TrackUpdate update in updates)
        {
            switch (update.Phase)
            {
                case TrackPhase.Confirmed:
                    var track = new TrackState(update, _model) { Weak = true };
                    _weakTracks[track.Number] = track;
                    _trace?.Track(at, track.Number, TrackEvent.Confirmed, TrackHold.None, weak: true);
                    MatchedWeak(track, update, at);
                    break;
                case TrackPhase.Updated when update.Matched && _weakTracks.TryGetValue(update.Number, out TrackState? updated):
                    MatchedWeak(Relabel(_weakTracker!, _weakTracks, updated, update, at, _settings.WeakFloor), update, at);
                    break;
                case TrackPhase.Ended when _weakTracks.Remove(update.Number, out TrackState? ended):
                    End(ended, remember: false, at);
                    break;
            }
        }
    }

    /// <summary>For the trace: what the camera's tracker did with each detection it was given, mapped back through <see cref="_kept"/>.</summary>
    private void TraceAssociations(DateTimeOffset at)
    {
        for (int i = 0; i < _kept.Count; i++)
        {
            _trace!.Associated(at, _kept[i], _tracker.Outcome(i), _tracker.TrackOf(i), weak: false);
        }
    }

    /// <summary>
    /// A weak track over a live track of the camera's, of its label, is that object seen less surely, so it is not kept apart: it ends
    /// (if it was reported) and its later changes are dropped.
    /// </summary>
    private void MatchedWeak(TrackState track, TrackUpdate update, DateTimeOffset at)
    {
        Matched(track, update, at);
        if (OverStrong(track))
        {
            _touched.Remove(track);
            _weakTracks.Remove(track.Number);
            End(track, remember: false, at, merged: true);
        }
    }

    /// <summary>Whether a weak track lies over a live track of the camera's, of its label.</summary>
    private bool OverStrong(TrackState weak)
    {
        foreach (TrackState track in _tracks.Values)
        {
            if (LabelGroups.Same(LabelGroups.Of(track.Label), weak.Label) && Box.IoU(track.LastBox, weak.LastBox) >= LiveTrackIoU)
            {
                return true;
            }
        }

        return false;
    }

    private bool MatchesLiveTrack(in Detection.Detection detection)
    {
        foreach (TrackState track in _tracks.Values)
        {
            if (LabelGroups.Same(LabelGroups.Of(track.Label), detection.Label) && Box.IoU(track.LastBox, detection.Box) >= LiveTrackIoU)
            {
                return true;
            }
        }

        return false;
    }

    private void Matched(TrackState track, TrackUpdate update, DateTimeOffset at)
    {
        track.LastMatchedAt = at;
        track.LastBox = update.Box;
        track.Score = update.Score;
        track.MaxScore = update.MaxScore;

        // The sub-label of the best-scoring detection so far (the carried rule asks for one): it cannot flip back and forth.
        if (update.Score >= track.SubLabelScore)
        {
            track.SubLabel = update.SubLabel;
            track.SubLabelScore = update.Score;
        }

        if (_ptz.Away)
        {
            track.PtzAway = true;
        }

        track.Excluded = false;
        if (_ptz.ZonesApply)
        {
            ZoneStep step = _zones.Step(track.Number, at, update.Box, update.Label);
            track.Excluded = step.Excluded;
            track.HomeExcluded = step.Excluded;
            foreach (string zone in step.Entered)
            {
                track.Entered.Add(zone);
                track.ZoneChanged = true;
                track.AlertZones += _alertZones.Contains(zone) ? 1 : 0;
                _trace?.Zone(at, track.Number, zone, entered: true);
            }

            foreach (string zone in step.Left)
            {
                track.ZoneChanged = true;
                track.AlertZones -= _alertZones.Contains(zone) ? 1 : 0;
                _trace?.Zone(at, track.Number, zone, entered: false);
            }
        }

        if (!track.Moved)
        {
            (float x, float y) = update.Box.GroundPoint;
            (float firstX, float firstY) = track.FirstBox.GroundPoint;
            float dx = x - firstX, dy = y - firstY;
            track.Moved = (dx * dx) + (dy * dy) >= MovedDistance * MovedDistance;
        }

        _touched.Add(track);
    }

    private void ScoreAndRecord(in AnalysisFrame frame)
    {
        DateTimeOffset at = frame.At;
        foreach (TrackState track in _touched)
        {
            if (track.Weak)
            {
                // One small picture per weak track, the first time it is seen, never a full best frame.
                if (track.BestAt is null)
                {
                    track.PendingJpeg = _sink.EncodeBestFrame(FrameThumbnail.Of(frame.Frame, WeakThumbnailSide));
                    track.BestAt = at;
                }
            }
            else
            {
                Best(track, frame);
            }

            int ms = (int)Math.Clamp((at - track.Start).TotalMilliseconds, 0, int.MaxValue);
            if (track.Path.Add(ms, track.LastBox) && track.Reported)
            {
                track.Tail.Add((ms, track.LastBox));
            }
        }
    }

    private void Best(TrackState track, in AnalysisFrame frame)
    {
        DateTimeOffset at = frame.At;
        float sharpness = BestFrameScorer.Sharpness(frame.Frame.Grey, track.LastBox);
        track.AddSharpness(sharpness);
        float score = BestFrameScorer.Score(track.Score, track.LastBox, sharpness, track.MedianSharpness());
        bool better = track.BestAt is null || score > track.BestScore * BestFrameGain;
        bool allowed = track.LastEncodeAt is not { } encoded || at - encoded >= BestFrameEvery;
        if (better && allowed)
        {
            track.PendingJpeg = _sink.EncodeBestFrame(frame.Frame);
            track.BestScore = score;
            track.BestAt = at;
            track.LastEncodeAt = at;
        }
    }

    private void Report(DateTimeOffset at)
    {
        foreach (TrackState track in _touched)
        {
            if (!track.Reported)
            {
                if (track.Moved && !track.Excluded && LooksFor(track.Label))
                {
                    track.Reported = true;
                    Send(track, TrackReportPhase.Confirmed, at, Visits(track), end: null);
                    _trace?.Track(at, track.Number, TrackEvent.Reported, track.PtzAway ? TrackHold.PtzAway : TrackHold.None, track.Weak);
                }
                else
                {
                    TrackHold hold = !track.Moved ? TrackHold.NotMoved : track.Excluded ? TrackHold.Excluded : TrackHold.LabelNotLookedFor;
                    _trace?.Track(at, track.Number, TrackEvent.Held, hold, track.Weak);
                }
            }
            else if (track.ZoneChanged || at - track.LastSentAt >= UpdateEvery)
            {
                Send(track, TrackReportPhase.Updated, at, Visits(track), end: null);
                _trace?.Track(at, track.Number, TrackEvent.Updated, track.PtzAway ? TrackHold.PtzAway : TrackHold.None, track.Weak);
            }
        }
    }

    private IReadOnlyList<ZoneVisit> Visits(TrackState track) => _ptz.ZonesApply ? _zones.Visits(track.Number) : [];

    /// <param name="at">When it ended: the step that ended it, or the last frame for an end between frames.</param>
    /// <param name="byPtz">A PTZ move ended it (the trace's reason).</param>
    /// <param name="merged">A weak track ended because it lay over a live track (the trace's reason).</param>
    /// <param name="relabelled">A reported track ended because its label changed: the same object goes on as a new track (the trace's reason).</param>
    private void End(TrackState track, bool remember, DateTimeOffset at, bool byPtz = false, bool merged = false, bool relabelled = false)
    {
        bool lateKept = !track.Reported && Kept(track, byPtz);
        if (lateKept)
        {
            // A track autotrack followed at any time, or a person a PTZ move ended, is reported now, whole (the ended report makes its object and event at
            // once): the camera turned for it, or away from it, before the moved test passed, and nothing of it would be left otherwise. Its path was not
            // read live, so the report says it is late: it alerts no one.
            track.Reported = true;
            _trace?.Track(at, track.Number, TrackEvent.Reported, byPtz ? TrackHold.EndedByPtz : TrackHold.None, track.Weak);
        }

        if (!track.Weak && _follow == track.Number)
        {
            // The followed track ended (unseen, a move not ours, new settings, the feed's end): its last box, lost, ends the follow.
            _follow = null;
            _followToken = 0;
            _sink.Target(new TargetReport(CameraId, track.Number, track.LastBox, 0f, 0f, at, Matched: false, Lost: true, FollowTarget.Ended));
        }

        IReadOnlyList<ZoneVisit> visits = _zones.Close(track.Number, track.LastMatchedAt);
        bool remembered = false;
        if (track.Reported)
        {
            Send(track, TrackReportPhase.Ended, track.LastMatchedAt, _ptz.ZonesApply ? visits : [], end: track.LastMatchedAt, lateKept);
        }
        else if (remember && !track.Moved)
        {
            _stationary.Remember(track.LastBox, track.LastMatchedAt);
            remembered = true;
        }

        _trace?.Track(at, track.Number, remembered ? TrackEvent.Remembered : TrackEvent.Ended, merged ? TrackHold.MergedIntoLive : relabelled ? TrackHold.Relabelled : EndHold(track, byPtz), track.Weak);
    }

    /// <summary>
    /// Whether an unreported track is kept as it ends: one autotrack followed at any time (the camera turned for it, whether or not that follow is still on),
    /// or a confirmed person a PTZ move ended. Never a weak track, nor one an exclusion zone held back at its last step at home: a step away from home
    /// reads no zone, so it does not clear that.
    /// </summary>
    private bool Kept(TrackState track, bool byPtz) =>
        !track.Weak && !track.HomeExcluded && LooksFor(track.Label)
        && (track.Followed || byPtz && string.Equals(track.Label, KeptAtPtzEnd, StringComparison.Ordinal) && !Standing(track));

    /// <summary>
    /// A standing person, not kept at a PTZ end: seen in place for <see cref="StandingAfter"/> or longer, or on a box the stationary memory holds (read before the
    /// move clears it). Someone seated in view would otherwise make an event at every patrol stop or manual move; someone who came and went around the move is kept.
    /// </summary>
    private bool Standing(TrackState track) => track.LastMatchedAt - track.Start >= StandingAfter || _stationary.Holds(track.LastBox);

    /// <summary>For the trace: why an ending track is as it is: ended by a PTZ move, seen away from home, or what held it back from the report.</summary>
    private static TrackHold EndHold(TrackState track, bool byPtz) =>
        byPtz ? TrackHold.EndedByPtz
        : track.Reported ? (track.PtzAway ? TrackHold.PtzAway : TrackHold.None)
        : !track.Moved ? TrackHold.NotMoved
        : track.Excluded ? TrackHold.Excluded
        : TrackHold.None;

    /// <param name="lateKept">The track is reported only as it ends (<see cref="Kept"/>): its report says so.</param>
    private void Send(TrackState track, TrackReportPhase phase, DateTimeOffset at, IReadOnlyList<ZoneVisit> zones, DateTimeOffset? end, bool lateKept = false)
    {
        bool whole = phase != TrackReportPhase.Updated;
        byte[] boxes = whole ? track.Path.Boxes() : PathCodec.WriteBoxes(track.Tail);
        byte[] ground = whole ? track.Path.Ground() : PathCodec.WriteGround([.. track.Tail.Select(r => (r.Ms, r.Box.GroundPoint.X, r.Box.GroundPoint.Y))]);
        IReadOnlyList<string> entered = track.Entered.Count > 0 ? [.. track.Entered] : [];
        // The camera's state at this change (a filter's zone stands for the whole picture only while it is turned); a track reported only
        // as it ends says whether it was ever seen turned, all there is.
        bool away = lateKept ? track.PtzAway : track.PtzAway && _ptz.Away;
        var report = new TrackReport(
            CameraId, track.Number, phase, track.Label, track.SubLabel, track.MaxScore, track.Start, end, boxes, ground,
            zones, entered, track.BestAt, track.PendingJpeg, track.Model, away, track.Weak, lateKept);
        track.Entered.Clear();
        track.Tail.Clear();
        track.ZoneChanged = false;
        track.PendingJpeg = [];
        track.LastSentAt = at;
        _sink.Track(report);
    }

    private sealed class TrackState
    {
        private const int SharpnessHistory = 15;

        private readonly float[] _sharpness = new float[SharpnessHistory];
        private int _sharpnessCount;
        private int _sharpnessNext;

        public TrackState(TrackUpdate confirmed, DetectorIdentity model)
            : this(confirmed.Number, confirmed.Label, confirmed.Start, model, confirmed.Box)
        {
        }

        public TrackState(long number, string label, DateTimeOffset start, DetectorIdentity model, Box first)
        {
            Number = number;
            Label = label;
            TrackerLabel = label;
            Start = start;
            Model = model;
            FirstBox = first;
            SubLabelScore = float.MinValue;
        }

        public long Number { get; }

        /// <summary>A track of the weak tracker, below the camera's threshold for its whole life.</summary>
        public bool Weak { get; init; }

        /// <summary>The label it is reported with: the tracker's until it is reported, then fixed (<see cref="Relabel"/>).</summary>
        public string Label { get; set; }

        /// <summary>The tracker's label at its last change.</summary>
        public string TrackerLabel { get; set; }

        public DateTimeOffset Start { get; }

        public DetectorIdentity Model { get; }

        /// <summary>The box the track was confirmed with, shifted by our own moves since: the moved test measures from its ground point.</summary>
        public Box FirstBox { get; set; }

        public string? SubLabel { get; set; }

        public float SubLabelScore { get; set; }

        public float Score { get; set; }

        public float MaxScore { get; set; }

        public Box LastBox { get; set; }

        public DateTimeOffset LastMatchedAt { get; set; }

        public bool Moved { get; set; }

        public bool Excluded { get; set; }

        /// <summary>An exclusion zone held the track back at its last step at home; steps away from home, which read no zone, leave it as it was.</summary>
        public bool HomeExcluded { get; set; }

        /// <summary>Autotrack followed the track at some time: it stays so after the follow ends, which clears the follow before the track ends.</summary>
        public bool Followed { get; set; }

        public bool Reported { get; set; }

        public bool PtzAway { get; set; }

        public int AlertZones { get; set; }

        public bool ZoneChanged { get; set; }

        public List<string> Entered { get; } = [];

        public PathRecorder Path { get; } = new();

        public List<(int Ms, Box Box)> Tail { get; } = [];

        public DateTimeOffset LastSentAt { get; set; }

        public float BestScore { get; set; }

        public DateTimeOffset? BestAt { get; set; }

        public DateTimeOffset? LastEncodeAt { get; set; }

        public byte[] PendingJpeg { get; set; } = [];

        public void AddSharpness(float value)
        {
            _sharpness[_sharpnessNext] = value;
            _sharpnessNext = (_sharpnessNext + 1) % SharpnessHistory;
            _sharpnessCount = Math.Min(_sharpnessCount + 1, SharpnessHistory);
        }

        public float MedianSharpness()
        {
            Span<float> sorted = stackalloc float[SharpnessHistory];
            sorted = sorted[.._sharpnessCount];
            _sharpness.AsSpan(0, _sharpnessCount).CopyTo(sorted);
            sorted.Sort();
            return _sharpnessCount == 0 ? 0f : sorted[_sharpnessCount / 2];
        }
    }

    private sealed class MotionStage(CameraPipeline pipeline) : IFrameProcessor
    {
        public string Name => "motion";

        public Stage Consumes => Stage.Frames;

        public void OnFrame(in AnalysisFrame frame) => pipeline.RunMotion(frame);
    }

    private sealed class GateStage(CameraPipeline pipeline) : IFrameProcessor
    {
        public string Name => "detection gate";

        public Stage Consumes => Stage.Frames;

        public void OnFrame(in AnalysisFrame frame) => pipeline.Gate(frame);
    }

    private sealed class TrackingStage(CameraPipeline pipeline) : IFrameProcessor
    {
        public string Name => "tracker and zones";

        public Stage Consumes => Stage.Detections;

        public void OnFrame(in AnalysisFrame frame) => pipeline.Track(frame);
    }

    private sealed class BestFrameStage(CameraPipeline pipeline) : IFrameProcessor
    {
        public string Name => "best frame and path";

        public Stage Consumes => Stage.TrackCrops;

        public void OnFrame(in AnalysisFrame frame) => pipeline.ScoreAndRecord(frame);
    }
}
