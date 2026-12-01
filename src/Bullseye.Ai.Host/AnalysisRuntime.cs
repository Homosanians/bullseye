using System.Diagnostics.Metrics;
using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Zones;
using Bullseye.Ai.Inference;
using Bullseye.Contracts.Ai;
using Bullseye.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>Where the cameras' feeds come from: the feed client, or a test's stand-in.</summary>
public interface IFeedSource
{
    /// <summary>The cameras to feed from now on; one left out is removed and its feed ends.</summary>
    void SetCameras(IEnumerable<string> cameras);

    /// <summary>The camera's feed, or null when it is not set.</summary>
    IAnalysisFeed? Feed(string cameraId);

    /// <summary>The camera's packet buffer, for a trigger's seek back (Q5); null when there is none.</summary>
    PacketBuffer? Buffer(string cameraId) => null;
}

/// <summary>
/// The AI host's analysis: one <see cref="CameraRunner"/> per camera with our detector on, the one <see cref="InferenceWorker"/>,
/// and the model. <see cref="ApplyAsync"/> diffs the configuration per camera: a camera turned on is added to the feed and gets a
/// runner, one turned off is removed from the feed and its live tracks end, one whose settings changed starts its stages again.
/// A change of <c>detection.model</c> ends every camera's live tracks and switches the model on the worker (D2). Track ids are
/// <c>&lt;site id&gt;:&lt;start id&gt;:&lt;n&gt;</c> (D30), with <c>n</c> counted across every camera from the start.
/// </summary>
public sealed class AnalysisRuntime : IDisposable
{
    /// <summary>How long <see cref="ApplyAsync"/> waits for a model switch to say whether the new model loaded.</summary>
    public static readonly TimeSpan SwitchWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The analysis width when no registry entry is known for the model: the stream's own width, but no wider than this. A 4K sub
    /// stream decoded at its own width is about 25 MB a frame.
    /// </summary>
    public const int UnknownModelWidth = 1280;

    private readonly IFeedSource _feed;
    private readonly Func<string, HardwareDecode, IDecoder>? _decoders;
    private readonly string _decoderProblem;
    private readonly Func<BestFrameEncoder?> _encoders;
    private readonly IDetectorFactory _factory;
    private readonly ResultQueue _results;
    private readonly DecoderMetrics _decoderMetrics;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly InferenceWorker _worker;
    private readonly GpuFigures? _gpu;
    private readonly HardwareCodecs? _hardwareDecode;
    private readonly CpuMeter? _cpu;
    private readonly HashSet<string> _advised = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, CameraRunner> _runners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PtzCommandState> _ptz = new(StringComparer.Ordinal);

    // The camera's part of the configuration its runner runs with: protobuf messages compare by value, so an unchanged camera
    // in a new push is left alone and keeps its tracks.
    private readonly Dictionary<string, CameraAnalysis> _applied = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _applying = new(1, 1);
    private IReadOnlyList<(string Camera, string State, int Rate)> _cameras = [];
    private HardwareDecode _hardware = HardwareDecode.Auto;
    private string _siteId = string.Empty;
    private string _requestedModel = string.Empty;
    private string _refusedModel = string.Empty;
    private long _refusedGeneration;
    private long _trackNumbers;
    private long _followTokens;
    private int _analysisWidth;
    private long _order;
    private bool _disposed;

    /// <param name="decoders">Makes a camera's decoder; null when FFmpeg's libraries are not available (<paramref name="decoderProblem"/> says why).</param>
    /// <param name="encoders">Makes a camera's best-frame encoder; it may return null (no picture).</param>
    /// <param name="startId">D30: this run's global id, made at start.</param>
    /// <param name="gpu">The GPU's figures for the status; null to report them unavailable.</param>
    /// <param name="hardwareDecode">What the codec probe found (<see cref="HardwareCodecs"/>); null, or not found yet, reports no codecs.</param>
    /// <param name="cpu">Reads this process's CPU for the status; null to leave it out.</param>
    /// <param name="computingJobs">The tier-2 jobs computing now, counted at each live frame's start; none without it.</param>
    public AnalysisRuntime(
        IFeedSource feed, Func<string, HardwareDecode, IDecoder>? decoders, string? decoderProblem, Func<BestFrameEncoder?> encoders, IDetectorFactory factory,
        ResultQueue results, string startId, DecoderMetrics decoderMetrics, DetectorMetrics? detectorMetrics, TimeProvider time, ILogger logger, Meter? meter = null,
        GpuFigures? gpu = null, HardwareCodecs? hardwareDecode = null, CpuMeter? cpu = null, ComputingJobs? computingJobs = null)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(encoders);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrEmpty(startId);
        ArgumentNullException.ThrowIfNull(decoderMetrics);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _feed = feed;
        _decoders = decoders;
        _decoderProblem = decoderProblem ?? "decoder unavailable";
        _encoders = encoders;
        _factory = factory;
        _results = results;
        StartId = startId;
        _decoderMetrics = decoderMetrics;
        _time = time;
        _logger = logger;
        _worker = new InferenceWorker(factory, detectorMetrics, time, logger, computingJobs, LinuxThreadClock.TryOpen);
        BackgroundPacing = new Tier2.BackgroundPacing(() => _worker.LiveWait, () => ShedByRecheckTotal + ShedByModuleWorkTotal, time);
        _gpu = gpu;
        _hardwareDecode = hardwareDecode;
        _cpu = cpu;
        _analysisWidth = WidthOf(factory.DefaultModel);
        meter?.CreateObservableCounter("bullseye.ai.detect.too_small", ObserveTooSmall, unit: "{detection}", description: "Detections dropped under the minimum box height before the tracker (D27), per camera.");

        // D11: shown, never acted on. Beside too_small, since only the runtime knows the cameras' slots.
        meter?.CreateObservableCounter("bullseye.ai.detect.shed", ObserveShed, unit: "{frame}", description: "Frames replaced in a camera's latest-frame slot before the worker took them (D11), per camera.");
    }

    public string StartId { get; }

    internal InferenceWorker Worker => _worker;

    /// <summary>The one pace of every background class of tier-2 work: how fast the second look's frames and a module's background steps may go beside the live cameras'.</summary>
    internal Tier2.BackgroundPacing BackgroundPacing { get; }

    /// <summary>The width the cameras decode at now: the model's input width (<see cref="WidthOf"/>).</summary>
    internal int AnalysisWidth
    {
        get
        {
            lock (_gate)
            {
                return _analysisWidth;
            }
        }
    }

    /// <summary>
    /// Tests only: an observer for the pipelines of the runners started after it is set, to prove the trace changes nothing a
    /// runner sends. Live analysis leaves it null.
    /// </summary>
    internal IPipelineTrace? PipelineTrace { get; set; }

    internal CameraRunner? Runner(string cameraId)
    {
        lock (_gate)
        {
            return _runners.GetValueOrDefault(cameraId);
        }
    }

    public void Start() => _worker.Start();

    /// <summary>Applies <paramref name="configuration"/>; the reply names the cameras and the model that were refused.</summary>
    public async Task<ApplyAnalysisReply> ApplyAsync(AnalysisConfiguration configuration, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        await _applying.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var reply = new ApplyAnalysisReply { AppliedVersion = configuration.Version };
            (List<CameraRunner> stopped, List<Restart> restarts) = ApplyCameras(configuration, reply);

            // Outside the lock: each waits for its camera's thread, then queues the ended changes of its live tracks.
            foreach (CameraRunner runner in stopped)
            {
                runner.Dispose();
            }

            StartAgain(restarts);

            await ApplyModelAsync(configuration.Model, reply).ConfigureAwait(false);
            FollowModelWidth();
            return reply;
        }
        finally
        {
            _applying.Release();
        }
    }

    /// <summary>A camera event wakes tier 1 until the trigger's time (Q5).</summary>
    public void Trigger(TriggerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        CameraRunner? runner;
        lock (_gate)
        {
            _runners.TryGetValue(request.CameraId, out runner);
        }

        runner?.Trigger(DateTimeOffset.FromUnixTimeMilliseconds(request.UntilUnixMs));
    }

    /// <summary>D26: where a PTZ camera is, and (1k D4) whether the move is autotrack's own. Kept for a camera that is not running yet.</summary>
    public void SetPtzState(PtzStateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        CameraRunner? runner;
        lock (_gate)
        {
            _ptz[request.CameraId] = new PtzCommandState(request.AtHome, request.Moving, request.OwnMove);
            _runners.TryGetValue(request.CameraId, out runner);
        }

        runner?.SetPtz(request.AtHome, request.Moving, request.OwnMove);
    }

    /// <summary>
    /// 1k D2: how long a follow request waits for its camera's thread to take it (its next unit or frame). A camera whose feed is quiet
    /// that long is answered <see cref="FollowTarget.NotRunning"/>.
    /// </summary>
    public static readonly TimeSpan FollowWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 1k D2: picks the camera's track at the request's point and follows it, or, with <c>stop</c>, follows nothing. A camera whose analysis
    /// does not run is refused <see cref="FollowTarget.NotRunning"/>; a point on no track of the labels, <see cref="FollowTarget.NothingThere"/>.
    /// </summary>
    public async Task<FollowReply> FollowAsync(FollowRequest request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CameraRunner? runner;
        lock (_gate)
        {
            _runners.TryGetValue(request.CameraId, out runner);
        }

        if (request.Stop)
        {
            runner?.StopFollow();
            return new FollowReply();
        }

        if (runner is null)
        {
            return new FollowReply { Refused = FollowTarget.NotRunning };
        }

        // A filter's start names its track (1k Task 11): one that is not of this camera's tracks now is nothing there.
        long number = 0;
        if (request.TrackId.Length > 0 && (number = runner.TrackNumber(request.TrackId)) == 0)
        {
            return new FollowReply { Refused = FollowTarget.NothingThere };
        }

        var ticket = new FollowTicket(Interlocked.Increment(ref _followTokens));
        FollowOutcome outcome;
        try
        {
            outcome = await runner.FollowAsync(request.X, request.Y, [.. request.Labels], ticket, number).WaitAsync(FollowWait, _time, cancellation).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The camera's thread did not take it in time (a quiet feed).
            GiveUp(runner, ticket);
            return new FollowReply { Refused = FollowTarget.NotRunning };
        }
        catch (OperationCanceledException)
        {
            GiveUp(runner, ticket);
            throw;
        }

        if (cancellation.IsCancellationRequested)
        {
            // Picked, but the caller is gone and will not get the reply.
            GiveUp(runner, ticket);
            cancellation.ThrowIfCancellationRequested();
        }

        return outcome.Refused is { } refused
            ? new FollowReply { Refused = refused }
            : new FollowReply
            {
                TrackId = runner.TrackId(outcome.Number),
                Label = outcome.Label,
                SubLabel = outcome.SubLabel ?? string.Empty,
                Box = CameraRunner.ToWire(outcome.Box),
                Unmoved = outcome.Unmoved,
                StartUnixMs = outcome.Start?.ToUnixTimeMilliseconds() ?? 0,
            };
    }

    /// <summary>
    /// A follow request whose reply will not reach its caller makes no follow: not yet taken, it never will be; taken, the follow it made
    /// ends (lost, undone) if it is still the one in force. Any other follow of the camera stays; none is put back.
    /// </summary>
    private static void GiveUp(CameraRunner runner, FollowTicket ticket)
    {
        if (!ticket.TryAbandon())
        {
            runner.UndoFollow(ticket.Token);
        }
    }

    /// <summary>
    /// 1k D4: the image motion autotrack's commands should cause, for the camera's pipeline. Segments it cannot take are refused here with
    /// <see cref="ArgumentException"/>, never on the camera's thread. A camera that is not running drops them: it has no tracks to shift.
    /// </summary>
    public void SetPtzMotion(PtzMotion request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var segments = new MotionSegment[request.Segments.Count];
        for (int i = 0; i < segments.Length; i++)
        {
            PtzMotionSegment segment = request.Segments[i];
            segments[i] = new MotionSegment(
                DateTimeOffset.FromUnixTimeMilliseconds(segment.FromUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(segment.ToUnixMs),
                segment.DxPerS, segment.DyPerS, segment.ScalePerS);
        }

        MotionPlan.Check(segments);
        CameraRunner? runner;
        lock (_gate)
        {
            _runners.TryGetValue(request.CameraId, out runner);
        }

        if (segments.Length > 0)
        {
            runner?.SetMotion(segments);
        }
    }

    /// <summary>The camera's last picture as a small grey copy (<see cref="CameraRunner.Picture"/>); a reply without one when the camera is not running.</summary>
    public PictureReply Picture(string cameraId)
    {
        CameraRunner? runner;
        lock (_gate)
        {
            _runners.TryGetValue(cameraId, out runner);
        }

        return runner?.Picture() ?? new PictureReply();
    }

    public AiStatusReply GetStatus()
    {
        WorkerStatus worker = _worker.Status;
        var reply = new AiStatusReply
        {
            Device = worker.Device,
            Model = worker.Model.Length > 0 ? worker.Model : _requestedModel,
            ModelVersion = worker.ModelVersion,
            ModelLoaded = worker.Loaded,
            ModelLoadMs = worker.LoadMs,
            StartId = StartId,
            DetectorFrames = _worker.Frames.ToWire(),
            RecheckPacing = BackgroundPacing.ToWire(),
        };
        GpuReading gpu = _gpu?.Read() ?? new GpuReading(GpuFigures.Unavailable, -1);
        reply.GpuBusy = gpu.Busy;
        reply.GpuMemoryBytes = gpu.MemoryBytes;
        foreach (CodecDecode codec in _hardwareDecode?.Found ?? [])
        {
            reply.HardwareDecode.Add(new CodecSupport { Codec = codec.Codec, Hardware = codec.Hardware });
        }

        if (_cpu?.Read().Process is { } process)
        {
            reply.ProcessCpuPercent = process;
        }

        foreach (ModelEntry entry in _factory.Known)
        {
            string refused = _factory is DetectorFactory known && known.Registry.RefusalOf(entry.Name) is { } refusal
                ? refusal.Reason
                : entry.Name == worker.Refused ? worker.RefusedReason : string.Empty;
            reply.Models.Add(new ModelInfo
            {
                Name = entry.Name,
                Version = entry.Version,
                Family = entry.Family,
                Licence = entry.Licence,
                TrainingData = entry.TrainingData,
                Refused = refused,
                Sha256 = entry.Sha256?.ToLowerInvariant() ?? string.Empty,
            });
        }

        var running = new List<CameraAnalysisStatus>();
        lock (_gate)
        {
            foreach ((string camera, string state, int rate) in _cameras)
            {
                if (_runners.TryGetValue(camera, out CameraRunner? runner))
                {
                    CameraAnalysisStatus status = runner.Status();
                    running.Add(status);
                    reply.Cameras.Add(status);
                }
                else
                {
                    reply.Cameras.Add(new CameraAnalysisStatus { CameraId = camera, Feed = state, RateInForce = rate });
                }
            }
        }

        reply.CapacityEstimate = Capacity(running);
        Advise(running);
        return reply;
    }

    public void Dispose()
    {
        List<CameraRunner> runners;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            runners = [.. _runners.Values];
            _runners.Clear();
        }

        foreach (CameraRunner runner in runners)
        {
            runner.Dispose();
        }

        _worker.Dispose();
        _applying.Dispose();
    }

    /// <summary>
    /// D20's values as the pipeline takes them, checked here once: percents to fractions (a zone's 0 is the camera's value),
    /// defaults for unset numbers, and the shapes. Null, with the reason, for a camera that cannot run as configured.
    /// </summary>
    internal static CameraSettings? Parse(CameraAnalysis camera, out string? problem)
    {
        problem = null;
        try
        {
            (MotionSource source, bool always) = Wake(camera);
            int sensitivity = camera.MotionSensitivity == 0 ? 50 : camera.MotionSensitivity;

            // A control host from before the event threshold sends no value: its motion events keep the wake threshold.
            int eventSensitivity = camera.MotionEventSensitivity == 0 ? sensitivity : camera.MotionEventSensitivity;
            int rate = camera.RateFps == 0 ? 5 : camera.RateFps;
            float minScore = camera.MinScore == 0 ? 0.5f : (float)camera.MinScore;
            if (sensitivity is < 1 or > 100 || eventSensitivity is < 1 or > 100 || rate is < 1 or > 10 || minScore is < 0.3f or > 0.85f || camera.MinBoxHeight is < 0 or > 30
                || camera.WeakFloor != 0 && camera.WeakFloor is < 0.1 or > 0.3 || camera.MotionLookbackSeconds is < 0 or > 3 || double.IsNaN(camera.MotionLookbackSeconds))
            {
                throw new ArgumentException("A number is out of its range (motion_sensitivity 1-100, motion_event_sensitivity 1-100, rate_fps 1-10, min_score 0.3-0.85, min_box_height 0-30, weak_floor 0 or 0.1-0.3, motion_lookback_seconds 0-3).");
            }

            var zones = new List<ZoneSpec>(camera.Zones.Count);
            foreach (Zone zone in camera.Zones)
            {
                // The kinds named by what they do, and the older names a configuration file may still hold.
                if (!(ZoneKinds.IsZone(zone.Kind) || ZoneKinds.IsObjectMask(zone.Kind) || ZoneKinds.IsMotionMask(zone.Kind)) || zone.MinBoxHeight is < 0 or > 30)
                {
                    throw new ArgumentException($"The zone {zone.Id} has kind {zone.Kind} or a minimum height out of 0-30.");
                }

                var shape = new Polygon([.. zone.Points.Select(p => (p.X, p.Y))]);
                zones.Add(new ZoneSpec(zone.Id, zone.Kind, shape, [.. zone.Labels], zone.MinBoxHeight == 0 ? null : (float)(zone.MinBoxHeight / 100)));
            }

            return new CameraSettings(camera.CameraId, source, sensitivity, eventSensitivity, rate, [.. camera.Labels], minScore, (float)(camera.MinBoxHeight / 100), zones, camera.Ptz, always, (float)camera.WeakFloor, camera.MotionLookbackSeconds);
        }
        catch (ArgumentException error)
        {
            problem = error.Message;
            return null;
        }
    }

    /// <summary>
    /// What wakes the camera's detector. A control host that sends <c>detection.wake</c> sets at least one of the wake fields: always (alone)
    /// runs the detector all the time, and the box measures its motion then only when <c>measure_motion</c> says so; otherwise the box's
    /// motion and the triggers (camera events, sound) make server, camera or both. One from before it sets none, and its
    /// <c>motion_source</c> decides.
    /// </summary>
    private static (MotionSource Source, bool Always) Wake(CameraAnalysis camera)
    {
        bool triggers = camera.WakeCameraEvents || camera.WakeSound;
        if (camera.WakeAlways)
        {
            if (camera.WakeMotion || triggers)
            {
                throw new ArgumentException("wake_always comes alone: it cannot be set with wake_motion, wake_camera_events or wake_sound.");
            }

            return (camera.MeasureMotion ? MotionSource.Server : MotionSource.Camera, true);
        }

        if (camera.WakeMotion || triggers)
        {
            return (camera.WakeMotion && triggers ? MotionSource.Both : camera.WakeMotion ? MotionSource.Server : MotionSource.Camera, false);
        }

        return (camera.MotionSource switch
        {
            "" or "server" => MotionSource.Server,
            "camera" => MotionSource.Camera,
            "both" => MotionSource.Both,
            _ => throw new ArgumentException($"motion_source {camera.MotionSource} is not server, camera or both."),
        }, false);
    }

    private static HardwareDecode Hardware(string value) => value switch
    {
        "software" => HardwareDecode.Software,
        "vaapi" => HardwareDecode.Vaapi,
        _ => HardwareDecode.Auto,
    };

    private (List<CameraRunner> Stopped, List<Restart> Restarts) ApplyCameras(AnalysisConfiguration configuration, ApplyAnalysisReply reply)
    {
        var wanted = new Dictionary<string, (CameraSettings Settings, CameraAnalysis Source)>(StringComparer.Ordinal);
        var cameras = new List<(string Camera, string State, int Rate)>();
        foreach (CameraAnalysis camera in configuration.Cameras)
        {
            if (!camera.Detector)
            {
                cameras.Add((camera.CameraId, "off", camera.RateFps));
                continue;
            }

            if (Parse(camera, out string? problem) is { } settings)
            {
                wanted[camera.CameraId] = (settings, camera);
                cameras.Add((camera.CameraId, _decoders is null ? _decoderProblem : "starting", settings.RateFps));
            }
            else
            {
                reply.RefusedCameras.Add(camera.CameraId);
                cameras.Add((camera.CameraId, "refused: " + problem, camera.RateFps));
                AiLog.CameraRefused(_logger, camera.CameraId, problem ?? string.Empty);
            }
        }

        HardwareDecode hardware = Hardware(configuration.HwDecode);
        var stopped = new List<CameraRunner>();
        var restarts = new List<Restart>();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _siteId = configuration.SiteId;
            _cameras = cameras;
            bool redecode = hardware != _hardware;
            _hardware = hardware;
            foreach ((string id, CameraRunner runner) in _runners.ToList())
            {
                if (!wanted.ContainsKey(id))
                {
                    _runners.Remove(id);
                    _applied.Remove(id);
                    stopped.Add(runner);
                }
            }

            _feed.SetCameras(wanted.Keys);
            foreach ((string id, (CameraSettings settings, CameraAnalysis source)) in wanted)
            {
                if (_runners.TryGetValue(id, out CameraRunner? running))
                {
                    // A camera's feed has one reader: another decode path changes a healthy runner's decoder in place. One whose
                    // decoding failed has ended its run, so it is started again on its feed, after it is gone.
                    if (redecode && _decoders is not null && running.Failed)
                    {
                        _runners.Remove(id);
                        _applied.Remove(id);
                        restarts.Add(new Restart(running, settings, source.Clone()));
                        continue;
                    }

                    if (redecode && _decoders is not null)
                    {
                        running.ReplaceDecoder(_decoders(id, hardware));
                    }

                    // Whether skipped frames are reported changes nothing of the analysis: the tracks go on.
                    running.RecheckSkipped = source.RecheckSkipped;
                    if (!SameAnalysis(source, _applied[id]))
                    {
                        running.Configure(settings);
                    }

                    _applied[id] = source.Clone();
                }
                else if (_decoders is not null && _feed.Feed(id) is { } feed)
                {
                    CameraRunner runner = Start(settings, feed, _decoders(id, hardware));
                    runner.RecheckSkipped = source.RecheckSkipped;
                    _runners[id] = runner;
                    _applied[id] = source.Clone();
                }
            }
        }

        if (stopped.Count > 0 || wanted.Count > 0)
        {
            AiLog.CamerasApplied(_logger, wanted.Count, stopped.Count, reply.RefusedCameras.Count);
        }

        return (stopped, restarts);
    }

    private static bool SameAnalysis(CameraAnalysis a, CameraAnalysis b)
    {
        if (a.RecheckSkipped == b.RecheckSkipped)
        {
            return a.Equals(b);
        }

        CameraAnalysis other = b.Clone();
        other.RecheckSkipped = a.RecheckSkipped;
        return a.Equals(other);
    }

    private void StartAgain(List<Restart> restarts)
    {
        foreach (Restart restart in restarts)
        {
            // Its thread has ended already; this joins it, so the feed has no reader before the new runner reads it.
            restart.Old.Dispose();
            lock (_gate)
            {
                string id = restart.Settings.CameraId;
                if (!_disposed && _decoders is not null && !_runners.ContainsKey(id) && _feed.Feed(id) is { } feed)
                {
                    _runners[id] = Start(restart.Settings, feed, _decoders(id, _hardware), restart.Old.Format);
                    _runners[id].RecheckSkipped = restart.Source.RecheckSkipped;
                    _applied[id] = restart.Source;
                }
            }
        }
    }

    // Under the gate.
    private CameraRunner Start(CameraSettings settings, IAnalysisFeed feed, IDecoder decoder, StreamFormat? format = null)
    {
        var runner = new CameraRunner(
            settings, feed, decoder, _worker, _results, _encoders(),
            () => Interlocked.Increment(ref _trackNumbers),
            TrackPrefix,
            () => Interlocked.Increment(ref _order),
            _analysisWidth,
            _decoderMetrics, _time, _logger, format, _feed.Buffer(settings.CameraId), PipelineTrace);
        if (_ptz.TryGetValue(settings.CameraId, out PtzCommandState ptz))
        {
            runner.SetPtz(ptz.AtHome, ptz.Moving, ptz.OwnMove);
        }

        runner.Start();
        return runner;
    }

    private string TrackPrefix()
    {
        lock (_gate)
        {
            return _siteId + ":" + StartId;
        }
    }

    private async Task ApplyModelAsync(string model, ApplyAnalysisReply reply)
    {
        if (model.Length == 0)
        {
            // No name pushed: the registry's default runs, and the status names it. With no default, the status says no model.
            model = _factory.DefaultModel ?? string.Empty;
            AiLog.NoModelNamed(_logger, model.Length > 0 ? model : "none");
            if (model.Length == 0)
            {
                return;
            }
        }

        // A refused name is not tried again (each try ends every live track) until another name is pushed, or the registry is read
        // again (a model sent or taken away): the file it lacked may have come.
        if (model == _refusedModel && _refusedGeneration == _factory.Generation && _worker.Status.Model != model)
        {
            reply.RefusedModel = model;
            return;
        }

        if (model == _requestedModel)
        {
            return;
        }

        long generation = _factory.Generation;
        Task<string?> switched = _worker.UseModelAsync(model, EndAllTracks);
        string? refusal;
        try
        {
            refusal = await switched.WaitAsync(SwitchWait, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Not known to be in force: reported as failed. The load may still finish; the status then names the model, and the
            // cameras then decode at its width rather than waiting for the next push.
            refusal = $"The switch to {model} did not finish within {SwitchWait.TotalSeconds} s.";
            AiLog.ModelRefused(_logger, model, refusal);
            _ = switched.ContinueWith(_ => FollowModelWidth(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        if (refusal is null)
        {
            _requestedModel = model;
            _refusedModel = string.Empty;
        }
        else
        {
            _refusedModel = model;
            _refusedGeneration = generation;
            reply.RefusedModel = model;
        }
    }

    /// <summary>
    /// The owner's ruling: the analysis width is the input width of the model in force (its registry entry), or of the registry's
    /// default before one is named; with no entry known, the stream's own width up to <see cref="UnknownModelWidth"/>.
    /// </summary>
    private int WidthOf(string? model) => _factory.Known.FirstOrDefault(entry => entry.Name == model)?.InputWidth ?? UnknownModelWidth;

    // After a model switch to another input width, every camera decodes at the new one from its next unit; its tracks stay. The
    // model is the worker's own, which an idle unload keeps the name of: a switch that timed out and finished later counts.
    private void FollowModelWidth()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            string model = _worker.Status.Model is { Length: > 0 } loaded ? loaded : _requestedModel.Length > 0 ? _requestedModel : _factory.DefaultModel ?? string.Empty;
            int width = WidthOf(model);
            if (width == _analysisWidth)
            {
                return;
            }

            _analysisWidth = width;
            foreach (CameraRunner runner in _runners.Values)
            {
                runner.SetAnalysisWidth(width);
            }
        }
    }

    // The worker's thread, between two inferences: every camera ends its live tracks before the new model's first detections.
    private void EndAllTracks()
    {
        lock (_gate)
        {
            foreach (CameraRunner runner in _runners.Values)
            {
                runner.EndTracks();
            }
        }
    }

    private List<Measurement<long>> ObserveTooSmall()
    {
        lock (_gate)
        {
            return [.. _runners.Values.Select(runner => new Measurement<long>(runner.TooSmall, new KeyValuePair<string, object?>("camera", runner.CameraId)))];
        }
    }

    /// <summary>Of <see cref="ShedFramesTotal"/>, the skips the second look caused (<see cref="LatestFrameSlot.ShedByRecheck"/>): what the background pace halves at.</summary>
    public long ShedByRecheckTotal
    {
        get
        {
            lock (_gate)
            {
                return _runners.Values.Sum(runner => runner.Slot.ShedByRecheck);
            }
        }
    }

    /// <summary>
    /// Of <see cref="ShedFramesTotal"/>, the skips taken while a module's background work computed (<see cref="LatestFrameSlot.ShedByModuleWork"/>): what the
    /// background pace halves at beside the second look's own.
    /// </summary>
    public long ShedByModuleWorkTotal
    {
        get
        {
            lock (_gate)
            {
                return _runners.Values.Sum(runner => runner.Slot.ShedByModuleWork);
            }
        }
    }

    /// <summary>Every frame the running cameras' slots replaced before the worker took it: the detector's busy skips so far.</summary>
    public long ShedFramesTotal
    {
        get
        {
            lock (_gate)
            {
                return _runners.Values.Sum(runner => runner.Slot.Shed);
            }
        }
    }

    private List<Measurement<long>> ObserveShed()
    {
        lock (_gate)
        {
            return [.. _runners.Values.Select(runner => new Measurement<long>(runner.Slot.Shed, new KeyValuePair<string, object?>("camera", runner.CameraId)))];
        }
    }

    // Q8: "this box can analyse about N cameras", from the running cameras' mean decode and inference costs. 0 until both are measured.
    private static int Capacity(List<CameraAnalysisStatus> running)
    {
        List<CameraAnalysisStatus> decoding = [.. running.Where(s => s.DecodeMsPerFrame > 0 && s.DecodedFps > 0)];
        List<CameraAnalysisStatus> inferring = [.. running.Where(s => s.InferenceMs > 0)];
        if (decoding.Count == 0 || inferring.Count == 0)
        {
            return 0;
        }

        // One worker: its sustained rate is one inference per mean inference time.
        double inferencesPerSecond = 1000 / inferring.Average(s => s.InferenceMs);
        int rate = (int)Math.Round(running.Average(s => s.RateInForce));
        return CapacityEstimate.Cameras(Environment.ProcessorCount, decoding.Average(s => s.DecodeMsPerFrame), decoding.Average(s => s.DecodedFps), inferencesPerSecond, rate);
    }

    // Q5, D11: the advice to lower a camera's sub stream, in the camera's status and logged once each time a camera comes to need it.
    private void Advise(List<CameraAnalysisStatus> running)
    {
        lock (_gate)
        {
            foreach (CameraAnalysisStatus status in running)
            {
                status.LowerSubFpsAdvised = DecodeAdvice.SuggestLowerSubFps(status.DecodeMsPerFrame, status.DecodedFps, Environment.ProcessorCount, running.Count);
                if (!status.LowerSubFpsAdvised)
                {
                    _advised.Remove(status.CameraId);
                }
                else if (_advised.Add(status.CameraId))
                {
                    AiLog.LowerSubStreamFps(_logger, status.CameraId, status.DecodedFps, status.DecodeMsPerFrame);
                }
            }

            _advised.IntersectWith(running.Select(s => s.CameraId));
        }
    }

    private sealed record Restart(CameraRunner Old, CameraSettings Settings, CameraAnalysis Source);

    private readonly record struct PtzCommandState(bool AtHome, bool Moving, bool OwnMove);
}
