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
/// (<see cref="IFrameProcessor"/>, D14) run in a fixed order, each once per frame of its kind:
/// <list type="number">
/// <item><b>Motion</b> on the grey plane (D12), when the camera's motion source includes the server: one measure with two
/// cutoffs, the wake sensitivity for the gate and the event sensitivity for the motion changes sent to the sink.</item>
/// <item><b>The gate:</b> a frame is due for the detector at the camera's cap while tier 0 is active (server motion, a trigger
/// not yet expired, or a PTZ camera that is moving, D26), and at 1 fps while a reported track is alive (D11's floor).</item>
/// <item><b>Tracking</b>, when the detections come back: the labels and D27's minimum size, then D23's stationary memory for a
/// detection that matches no live track, the tracker, the zones while they apply (D9, D10, D26) and D23's moved test.</item>
/// <item><b>Best frame and path:</b> D15's score, a JPEG at most once per 2 s per track when it beats the best by 10 %, and D8's
/// path.</item>
/// </list>
/// A track is reported once it is confirmed, has moved and is not excluded. A reported track's change is sent at once on a zone
/// entry or exit, at most every 2 s otherwise, and with its whole path when it ends. Not thread-safe: one per camera, on its thread.
/// </summary>
public sealed class CameraPipeline
{
    /// <summary>D11's floor: the detector's rate while a reported track is alive and tier 0 is not.</summary>
    public static readonly TimeSpan FloorInterval = TimeSpan.FromSeconds(1);

    /// <summary>How often a reported track's path tail is sent while it is updated (zone entries and exits are not held).</summary>
    public static readonly TimeSpan UpdateEvery = TimeSpan.FromSeconds(2);

    /// <summary>D15: a track's best frame is encoded at most this often.</summary>
    public static readonly TimeSpan BestFrameEvery = TimeSpan.FromSeconds(2);

    /// <summary>D15: a new best frame must score this much above the best so far.</summary>
    public const float BestFrameGain = 1.1f;

    /// <summary>D23: the ground point must move this far (a fraction of the frame) before the track is reported.</summary>
    public const float MovedDistance = 0.02f;

    /// <summary>The detector's floor: the tracker's low threshold (D13).</summary>
    public const float DetectorFloor = 0.1f;

    /// <summary>F7: the first weak track number less one (2^40): the AI host's shared counter never reaches it.</summary>
    public const long WeakNumbersFrom = 1L << 40;

    /// <summary>F7: a weak track's one picture is at most this many pixels on its long side.</summary>
    public const int WeakThumbnailSide = 320;

    /// <summary>A detection overlapping a live track of its label at least this much (the tracker's matching IoU) belongs to it.</summary>
    private const float LiveTrackIoU = 0.2f;

    private readonly Func<long> _nextTrackNumber;
    private readonly IPipelineSink _sink;
    private readonly StationaryMemory _stationary = new();
    private readonly Dictionary<long, TrackState> _tracks = [];

    // F7 (detection.keep_weak): the weak tracker and its tracks, apart from the camera's own, which they never touch.
    private readonly Dictionary<long, TrackState> _weakTracks = [];
    private readonly List<Detection.Detection> _weakInput = [];
    private readonly List<TrackState> _touched = [];
    private readonly List<Detection.Detection> _raw = [];
    private readonly List<Detection.Detection> _kept = [];
    private readonly List<Detection.Detection> _crops = [];
    private readonly HashSet<string> _labels = new(StringComparer.Ordinal);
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

    // F7: the weak tracker numbers its tracks itself, from far above any number of the AI host's counter, so the camera's track numbers are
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

    /// <param name="nextTrackNumber">The AI host's one counter of track numbers (D30's <c>n</c>), shared by every camera.</param>
    public CameraPipeline(CameraSettings settings, Func<long> nextTrackNumber, IPipelineSink sink)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(nextTrackNumber);
        ArgumentNullException.ThrowIfNull(sink);
        _nextTrackNumber = nextTrackNumber;
        _sink = sink;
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

    /// <summary>Confirmed tracks alive now, reported or not.</summary>
    public int LiveTracks => _tracks.Count;

    /// <summary>Detections dropped under the minimum size since the start (D27's <c>bullseye.ai.detect.too_small</c>).</summary>
    public long TooSmall => _tooSmallBefore + _size.Dropped;

    /// <summary>The boxes D23's memory holds now.</summary>
    public int Stationary => _stationary.Count;

    /// <summary>Called with each stage's name just before it runs: the tests' view of the order.</summary>
    internal Action<string>? StageObserver { get; set; }

    /// <summary>Steps 1 and 2 for a decoded frame: motion, then whether the frame is due for the detector, and its priority.</summary>
    public FrameVerdict OnDecoded(DecodedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        _lastFrameAt = frame.At;
        var analysis = new AnalysisFrame(CameraId, frame, []);
        Run(_motionStage, analysis);
        Run(_gateStage, analysis);
        return _verdict;
    }

    /// <summary>Step 3: the detections the worker found on <paramref name="frame"/>, the copy the slot held (D22).</summary>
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

        Run(_trackingStage, new AnalysisFrame(CameraId, frame, CollectionsMarshal.AsSpan(_raw)));

        _crops.Clear();
        foreach (TrackState track in _touched)
        {
            _crops.Add(new Detection.Detection(track.LastBox, track.Score, track.Label, track.SubLabel));
        }

        Run(_bestFrameStage, new AnalysisFrame(CameraId, frame, CollectionsMarshal.AsSpan(_crops)));
        Report(frame.At);
    }

    /// <summary>A camera event wakes tier 1 until <paramref name="until"/> (Q5).</summary>
    public void Trigger(DateTimeOffset until)
    {
        if (until > _triggerUntil)
        {
            _triggerUntil = until;
        }
    }

    /// <summary>D26: where the PTZ camera is. When a move ends, the live tracks end and the stationary memory is cleared, because boxes jump.</summary>
    public void SetPtz(bool atHome, bool moving)
    {
        if (!_settings.Ptz)
        {
            return;
        }

        bool moveEnded = _ptz.Moving && !moving;
        _ptz = new PtzState(IsPtz: true, AtHome: atHome, Moving: moving);
        if (moveEnded)
        {
            EndAll(remember: false);
            _stationary.Clear();
        }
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
        _alertZones.Clear();
        _alertZones.UnionWith(settings.Zones.Where(z => z.Kind == "alert").Select(z => z.Id));
        _masks = [.. settings.Zones.Where(z => z.Kind == "motion_mask").Select(z => z.Shape)];
        _size = new SizeFilter(settings.MinBoxHeight, settings.Zones);
        _zones = new ZoneTracker(settings.Zones);
        _tracker = new ByteTracker(ByteTracker.Options.FromMinScore(settings.MinScore), _nextTrackNumber);
        _weakTracker = settings.WeakFloor > 0 ? new ByteTracker(ByteTracker.Options.Weak(settings.WeakFloor), () => ++_weakNumbers) : null;
        _motion?.Configure(settings.MotionSensitivity, settings.MotionEventSensitivity, MotionMask.From(_masks, 160, 90));
        _lastDueAt = null;
    }

    private void Run(IFrameProcessor stage, in AnalysisFrame frame)
    {
        StageObserver?.Invoke(stage.Name);
        stage.OnFrame(frame);
    }

    private void EndAll(bool remember)
    {
        foreach (TrackUpdate update in _tracker.EndAll(_lastFrameAt))
        {
            if (_tracks.Remove(update.Number, out TrackState? track))
            {
                End(track, remember);
            }
        }

        foreach (TrackState track in _tracks.Values)
        {
            End(track, remember);
        }

        _tracks.Clear();
        EndWeak();
        _touched.Clear();
    }

    /// <summary>Ends every weak track (F7); a weak track is never put in the stationary memory.</summary>
    private void EndWeak()
    {
        if (_weakTracker is not null)
        {
            _weakTracker.EndAll(_lastFrameAt);
        }

        foreach (TrackState track in _weakTracks.Values)
        {
            End(track, remember: false);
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

        _motion ??= new MotionDetector(_settings.MotionSensitivity, _settings.MotionEventSensitivity, MotionMask.From(_masks, grey.Width, grey.Height));
        if (_motion.Offer(frame.At, grey) is { } change)
        {
            _sink.Motion(CameraId, change);
        }
    }

    private void Gate(in AnalysisFrame frame)
    {
        DateTimeOffset at = frame.At;
        bool tierZero = _settings.Always || MotionActive || at < _triggerUntil || _ptz is { IsPtz: true, Moving: true };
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
            return;
        }

        // A tenth of the interval of slack, so a frame a millisecond early is not put off to the next one.
        if (_lastDueAt is { } last && at >= last && at - last < interval - (interval / 10))
        {
            _verdict = FrameVerdict.NotDue;
            return;
        }

        _lastDueAt = at;
        _verdict = new FrameVerdict(true, Priority());
    }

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
        _kept.Clear();
        foreach (Detection.Detection detection in frame.Detections)
        {
            if (_labels.Count > 0 && !_labels.Contains(detection.Label))
            {
                continue;
            }

            if (!_size.Keep(detection))
            {
                continue;
            }

            if (!MatchesLiveTrack(detection) && _stationary.Absorb(detection, at))
            {
                continue;
            }

            _kept.Add(detection);
        }

        _touched.Clear();
        foreach (TrackUpdate update in _tracker.Step(at, _kept))
        {
            switch (update.Phase)
            {
                case TrackPhase.Confirmed:
                    var track = new TrackState(update, _model);
                    _tracks[track.Number] = track;
                    Matched(track, update, at);
                    break;
                case TrackPhase.Updated when update.Matched && _tracks.TryGetValue(update.Number, out TrackState? updated):
                    Matched(updated, update, at);
                    break;
                case TrackPhase.Ended when _tracks.Remove(update.Number, out TrackState? ended):
                    End(ended, remember: true);
                    break;
            }
        }

        if (_weakTracker is not null)
        {
            TrackWeak(at);
        }
    }

    /// <summary>
    /// F7: the weak tracker steps on the detections below the camera's threshold (<c>detection.min_score</c>) that the camera's tracker did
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

        foreach (TrackUpdate update in _weakTracker!.Step(at, _weakInput))
        {
            switch (update.Phase)
            {
                case TrackPhase.Confirmed:
                    var track = new TrackState(update, _model) { Weak = true };
                    _weakTracks[track.Number] = track;
                    MatchedWeak(track, update, at);
                    break;
                case TrackPhase.Updated when update.Matched && _weakTracks.TryGetValue(update.Number, out TrackState? updated):
                    MatchedWeak(updated, update, at);
                    break;
                case TrackPhase.Ended when _weakTracks.Remove(update.Number, out TrackState? ended):
                    End(ended, remember: false);
                    break;
            }
        }
    }

    /// <summary>
    /// F7: a weak track over a live track of the camera's, of its label, is that object seen less surely, so it is not kept apart: it ends
    /// (if it was reported) and its later changes are dropped.
    /// </summary>
    private void MatchedWeak(TrackState track, TrackUpdate update, DateTimeOffset at)
    {
        Matched(track, update, at);
        if (OverStrong(track))
        {
            _touched.Remove(track);
            _weakTracks.Remove(track.Number);
            End(track, remember: false);
        }
    }

    /// <summary>F7: whether a weak track lies over a live track of the camera's, of its label.</summary>
    private bool OverStrong(TrackState weak)
    {
        foreach (TrackState track in _tracks.Values)
        {
            if (string.Equals(track.Label, weak.Label, StringComparison.Ordinal) && Box.IoU(track.LastBox, weak.LastBox) >= LiveTrackIoU)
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
            if (string.Equals(track.Label, detection.Label, StringComparison.Ordinal) && Box.IoU(track.LastBox, detection.Box) >= LiveTrackIoU)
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
            ZoneStep step = _zones.Step(track.Number, at, update.Box);
            track.Excluded = step.Excluded;
            foreach (string zone in step.Entered)
            {
                track.Entered.Add(zone);
                track.ZoneChanged = true;
                track.AlertZones += _alertZones.Contains(zone) ? 1 : 0;
            }

            foreach (string zone in step.Left)
            {
                track.ZoneChanged = true;
                track.AlertZones -= _alertZones.Contains(zone) ? 1 : 0;
            }
        }

        if (!track.Moved)
        {
            (float x, float y) = update.Box.GroundPoint;
            float dx = x - track.FirstGround.X, dy = y - track.FirstGround.Y;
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
                // F7: one small picture per weak track, the first time it is seen, never a full best frame.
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
                if (track.Moved && !track.Excluded)
                {
                    track.Reported = true;
                    Send(track, TrackReportPhase.Confirmed, at, Visits(track), end: null);
                }
            }
            else if (track.ZoneChanged || at - track.LastSentAt >= UpdateEvery)
            {
                Send(track, TrackReportPhase.Updated, at, Visits(track), end: null);
            }
        }
    }

    private IReadOnlyList<ZoneVisit> Visits(TrackState track) => _ptz.ZonesApply ? _zones.Visits(track.Number) : [];

    private void End(TrackState track, bool remember)
    {
        IReadOnlyList<ZoneVisit> visits = _zones.Close(track.Number, track.LastMatchedAt);
        if (track.Reported)
        {
            Send(track, TrackReportPhase.Ended, track.LastMatchedAt, _ptz.ZonesApply ? visits : [], end: track.LastMatchedAt);
        }
        else if (remember && !track.Moved)
        {
            _stationary.Remember(track.LastBox, track.LastMatchedAt);
        }
    }

    private void Send(TrackState track, TrackReportPhase phase, DateTimeOffset at, IReadOnlyList<ZoneVisit> zones, DateTimeOffset? end)
    {
        bool whole = phase != TrackReportPhase.Updated;
        byte[] boxes = whole ? track.Path.Boxes() : PathCodec.WriteBoxes(track.Tail);
        byte[] ground = whole ? track.Path.Ground() : PathCodec.WriteGround([.. track.Tail.Select(r => (r.Ms, r.Box.GroundPoint.X, r.Box.GroundPoint.Y))]);
        IReadOnlyList<string> entered = track.Entered.Count > 0 ? [.. track.Entered] : [];
        var report = new TrackReport(
            CameraId, track.Number, phase, track.Label, track.SubLabel, track.MaxScore, track.Start, end, boxes, ground,
            zones, entered, track.BestAt, track.PendingJpeg, track.Model, track.PtzAway, track.Weak);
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
        {
            Number = confirmed.Number;
            Label = confirmed.Label;
            Start = confirmed.Start;
            Model = model;
            FirstGround = confirmed.Box.GroundPoint;
            SubLabelScore = float.MinValue;
        }

        public long Number { get; }

        /// <summary>F7: a track of the weak tracker, below the camera's threshold for its whole life.</summary>
        public bool Weak { get; init; }

        public string Label { get; }

        public DateTimeOffset Start { get; }

        public DetectorIdentity Model { get; }

        public (float X, float Y) FirstGround { get; }

        public string? SubLabel { get; set; }

        public float SubLabelScore { get; set; }

        public float Score { get; set; }

        public float MaxScore { get; set; }

        public Box LastBox { get; set; }

        public DateTimeOffset LastMatchedAt { get; set; }

        public bool Moved { get; set; }

        public bool Excluded { get; set; }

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
