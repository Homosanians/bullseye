using System.Collections.Concurrent;
using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Contracts.Ai;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using DomainMotionChange = Bullseye.Ai.Domain.Motion.MotionChange;
using WireMotionChange = Bullseye.Contracts.Ai.MotionChange;
using WireZoneVisit = Bullseye.Contracts.Ai.ZoneVisit;

namespace Bullseye.Ai.Host;

/// <summary>
/// One camera in the AI host: its feed and decoder on a thread of its own (<see cref="CameraDecoding"/>), its pipeline driver
/// (which units are decoded, and the commands in order: <see cref="CameraPipelineDriver"/>), its latest-frame slot and its
/// best-frame encoder. Everything that touches the pipeline runs on that thread: the frames, the detections the worker hands
/// back, triggers, PTZ states and new settings, the last four through an inbox the thread empties before each unit and each
/// frame. A camera whose feed is quiet takes them at its next unit. Results go to the result queue, never blocking.
/// </summary>
public sealed class CameraRunner : IDisposable, IPipelineSink
{
    /// <summary>Server motion samples 5 times a second (D12); fewer decoded frames than this and it misses motion.</summary>
    public const int MinMotionFps = 5;

    private readonly CameraPipelineDriver _driver;
    private readonly LatestFrameSlot _slot;
    private readonly CameraDecoding _decoding;
    private readonly InferenceWorker _worker;
    private readonly ResultQueue _results;
    private readonly BestFrameEncoder? _encoder;
    private readonly Func<string> _trackPrefix;
    private readonly Func<long> _order;
    private readonly ConcurrentQueue<object> _inbox = new();
    private readonly Lock _gate = new();
    private volatile bool _stopped;
    private bool _disposed;
    private DateTimeOffset? _lastFrameAt;
    private double _frameInterval;
    private double _inferenceMs;
    private bool _motion;
    private bool _ptzAway;
    private string _feedState = "waiting";
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private long _frames;
    private long _delivered;
    private long _rateSkipped;
    private double _inferenceMsTotal;
    private long _lastRateWarning = long.MinValue;
    private readonly HourlyCount _shedHour;

    // The camera's thread, then the disposing one once that thread has ended.
    private readonly ShedCoalescer _skipped = new();

    // Frames skipped while a PTZ camera is away or moving (a person on a zone made no event while Fence stayed away): their own spans,
    // marked away, so that the second look runs them as away frames, its zones paused.
    private readonly ShedCoalescer _skippedAway = new();
    private readonly FrameGapMeter _frameGaps = new();
    private DateTimeOffset? _awayAt;
    private volatile bool _recheckSkipped;

    /// <param name="decoder">The camera's decoder; the runner owns it.</param>
    /// <param name="encoder">The camera's JPEG encoder, owned by the runner; null when FFmpeg is not available (no best-frame picture).</param>
    /// <param name="trackPrefix">D30's <c>&lt;site id&gt;:&lt;start id&gt;</c>, read for each change.</param>
    /// <param name="order">A number rising across every camera, for the worker's oldest-first choice.</param>
    /// <param name="analysisWidth">The model's input width: frames are decoded and scaled to it, never past the stream's own width.</param>
    /// <param name="buffer">The camera's packet buffer, for the seek back on a camera trigger (Q5); null to start at the next keyframe instead.</param>
    /// <param name="trace">The pipeline's verdicts' observer: null in live analysis.</param>
    public CameraRunner(
        CameraSettings settings, IAnalysisFeed feed, IDecoder decoder, InferenceWorker worker, ResultQueue results, BestFrameEncoder? encoder,
        Func<long> nextTrackNumber, Func<string> trackPrefix, Func<long> order, int analysisWidth, DecoderMetrics metrics, TimeProvider time, ILogger logger,
        StreamFormat? initialFormat = null, PacketBuffer? buffer = null, IPipelineTrace? trace = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(trackPrefix);
        ArgumentNullException.ThrowIfNull(order);
        _worker = worker;
        _results = results;
        _encoder = encoder;
        _trackPrefix = trackPrefix;
        _order = order;
        _time = time;
        _logger = logger;
        _driver = new CameraPipelineDriver(settings, nextTrackNumber, this, trace);
        _slot = new LatestFrameSlot(settings.CameraId, worker.Rechecks, worker.CausedByRecheck, worker.ModuleWork);
        _shedHour = new HourlyCount(time);
        _decoding = new CameraDecoding(feed, decoder, analysisWidth, metrics, time, logger, OnFrame, OnEnded, initialFormat, DecodeFrom, buffer);
    }

    public string CameraId => _driver.Pipeline.CameraId;

    public CameraSettings Settings => _driver.Pipeline.Settings;

    public LatestFrameSlot Slot => _slot;

    /// <summary>
    /// <c>detection.recheck_skipped</c>: whether the spans of frames the detector had no time for are reported (<see cref="ShedInterval"/>). Changing it
    /// touches neither the tracks nor the pipeline; off, nothing is kept.
    /// </summary>
    public bool RecheckSkipped
    {
        get => _recheckSkipped;
        set => _recheckSkipped = value;
    }

    /// <summary>The camera's pipeline, for the tests.</summary>
    internal CameraPipeline Pipeline => _driver.Pipeline;

    /// <summary>The camera's decoding ended on an error; the other cameras go on.</summary>
    public bool Failed => _decoding.Failed;

    /// <summary>Detections dropped under the minimum size so far (D27); read by the meter from another thread, a count that may lag a frame.</summary>
    public long TooSmall => _driver.Pipeline.TooSmall;

    /// <summary>The camera's decoder's last error (Task 8's N3); null before any.</summary>
    public string? LastDecoderError => _decoding.LastDecoderError;

    /// <summary>The format in force on the camera's feed; a runner started again on the feed opens it first.</summary>
    public StreamFormat? Format => _decoding.Format;

    /// <summary>Another <c>analysis.hw_decode</c>: the camera keeps its feed and tracks, and decodes with <paramref name="decoder"/> from its next unit.</summary>
    public void ReplaceDecoder(IDecoder decoder) => _decoding.ReplaceDecoder(decoder);

    /// <summary>The model's input width changed: the camera decodes at it from its next unit.</summary>
    public void SetAnalysisWidth(int width) => _decoding.SetAnalysisWidth(width);

    public void Start()
    {
        _worker.Add(_slot, Deliver);
        _decoding.Start();
    }

    /// <summary>Units read from the camera's feed so far, decoded or not.</summary>
    internal long UnitsRead => _decoding.UnitsRead;

    /// <summary>Frames the worker has handed back to the camera so far, with their detections.</summary>
    internal long Delivered => Interlocked.Read(ref _delivered);

    /// <summary>
    /// A camera event wakes tier 1 until <paramref name="until"/> (Q5). A camera whose own motion is its gate decodes again from
    /// the newest keyframe at or before the event's arrival, which is when it is taken to have happened: the request has no
    /// time of its own.
    /// </summary>
    public void Trigger(DateTimeOffset until) => _inbox.Enqueue(new DriverCommand.Wake(until, _time.GetUtcNow()));

    /// <param name="ownMove">1k D4: the move is autotrack's own, whose motion <see cref="SetMotion"/> gave: its end keeps the tracks.</param>
    /// <summary>
    /// The camera's last picture as a small grey copy (<see cref="PictureWidth"/> wide), for the box's check that a PTZ command turned it (2026-11-15); a
    /// reply without one before the first frame. Read from any thread.
    /// </summary>
    public PictureReply Picture()
    {
        lock (_pictureGate)
        {
            return _picture ?? new PictureReply();
        }
    }

    /// <summary>The width of <see cref="Picture"/>: about 64 pixels, enough to see a turn, a few kilobytes a call.</summary>
    public const int PictureWidth = 64;

    private readonly Lock _pictureGate = new();
    private PictureReply? _picture;
    private long _pictureMs;

    /// <summary>The camera's thread: a copy of the frame's grey plane at <see cref="PictureWidth"/>, at most five a second.</summary>
    private void KeepPicture(DecodedFrame frame)
    {
        long ms = frame.At.ToUnixTimeMilliseconds();
        if (ms - _pictureMs < 200 && ms >= _pictureMs)
        {
            return;
        }

        Bullseye.Ai.Domain.Frames.GreyPlane grey = frame.Grey;
        if (grey.Width <= 0 || grey.Height <= 0 || grey.Pixels.Length < grey.Width * grey.Height)
        {
            return;
        }

        int width = Math.Min(PictureWidth, grey.Width);
        int height = Math.Max(1, grey.Height * width / grey.Width);
        byte[] small = new byte[width * height];
        ReadOnlySpan<byte> pixels = grey.Pixels.Span;
        for (int y = 0; y < height; y++)
        {
            int y0 = y * grey.Height / height;
            int y1 = Math.Max(y0 + 1, (y + 1) * grey.Height / height);
            for (int x = 0; x < width; x++)
            {
                int x0 = x * grey.Width / width;
                int x1 = Math.Max(x0 + 1, (x + 1) * grey.Width / width);
                int sum = 0;
                for (int yy = y0; yy < y1; yy++)
                {
                    int row = yy * grey.Width;
                    for (int xx = x0; xx < x1; xx++)
                    {
                        sum += pixels[row + xx];
                    }
                }

                small[(y * width) + x] = (byte)(sum / ((y1 - y0) * (x1 - x0)));
            }
        }

        _pictureMs = ms;
        var reply = new PictureReply { Has = true, Width = width, Height = height, Grey = ByteString.CopyFrom(small), AtUnixMs = ms };
        lock (_pictureGate)
        {
            _picture = reply;
        }
    }

    public void SetPtz(bool atHome, bool moving, bool ownMove = false) => _inbox.Enqueue(new DriverCommand.Ptz(atHome, moving, ownMove));

    /// <summary>1k D4: the image motion autotrack's commands should cause, checked by the caller (<see cref="MotionPlan.Check"/>).</summary>
    public void SetMotion(IReadOnlyList<MotionSegment> segments) => _inbox.Enqueue(new DriverCommand.Motion(segments));

    /// <summary>
    /// 1k D2: follow the track at a point. Answered on the camera's thread at its next unit or frame; a runner that has stopped answers
    /// <see cref="FollowTarget.NotRunning"/> at once. The caller bounds the wait, since a quiet feed takes it late.
    /// </summary>
    /// <param name="number">Above 0: follow the track of that number instead (1k Task 11: a filter's start), the point unused.</param>
    public Task<FollowOutcome> FollowAsync(float x, float y, IReadOnlyCollection<string> labels, FollowTicket ticket, long number = 0)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var reply = new TaskCompletionSource<FollowOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_stopped)
        {
            reply.SetResult(FollowOutcome.Refuse(FollowTarget.NotRunning));
            return reply.Task;
        }

        _inbox.Enqueue(new DriverCommand.Follow(x, y, labels, ticket, outcome => reply.TrySetResult(outcome), number));
        return reply.Task;
    }

    /// <summary>1k D2: follow nothing any more.</summary>
    public void StopFollow() => _inbox.Enqueue(DriverCommand.StopFollow.Instance);

    /// <summary>1k D2: the follow request <paramref name="token"/> made goes, its caller having given up on it; any other follow stays.</summary>
    public void UndoFollow(long token) => _inbox.Enqueue(new DriverCommand.UndoFollow(token));

    /// <summary>D30's id of the camera's track numbered <paramref name="number"/>.</summary>
    public string TrackId(long number) => _trackPrefix() + ":" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The number of the camera's track whose D30 id is <paramref name="trackId"/>; 0 when it is not one of this start's (1k Task 11).</summary>
    public long TrackNumber(string trackId)
    {
        ArgumentNullException.ThrowIfNull(trackId);
        string prefix = _trackPrefix() + ":";
        return trackId.StartsWith(prefix, StringComparison.Ordinal)
            && long.TryParse(trackId.AsSpan(prefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long number)
            && number > 0
            ? number
            : 0;
    }

    public void Configure(CameraSettings settings) => _inbox.Enqueue(new DriverCommand.Reconfigure(settings));

    /// <summary>Ends the live tracks at the camera's next frame (a model switch: queued before the new model's first detections).</summary>
    public void EndTracks() => _inbox.Enqueue(DriverCommand.EndTracks.Instance);

    public CameraAnalysisStatus Status()
    {
        long shed = _slot.Shed;
        lock (_gate)
        {
            return new CameraAnalysisStatus
            {
                CameraId = CameraId,
                DecodeMsPerFrame = _decoding.DecodeMsPerFrame,
                InferenceMs = _inferenceMs,
                DecodedFps = _frameInterval > 0 ? 1 / _frameInterval : 0,
                RateInForce = _driver.Pipeline.Settings.RateFps,
                ShedFramesHour = _shedHour.Over(shed),
                ShedFramesTotal = shed,
                LookbackFramesTotal = _slot.Lookbacks,
                AnalysedFramesTotal = Interlocked.Read(ref _delivered),
                RateSkippedFramesTotal = Interlocked.Read(ref _rateSkipped),
                DecodeMsTotal = _decoding.DecodeMsTotal,
                InferenceMsTotal = _inferenceMsTotal,
                FrameGap = DetectorFrameStats.ToWire(_frameGaps.Histogram),
                MotionWakesTotal = _driver.Pipeline.MotionWakes,
                ShadowEarlyTotal = _driver.Pipeline.ShadowConfirm.Early,
                ShadowEarlyMsTotal = _driver.Pipeline.ShadowConfirm.EarlyMsTotal,
                ShadowRescuedTotal = _driver.Pipeline.ShadowConfirm.Rescued,
                Feed = _decoding.Failed ? "decoder failed" : _decoding.LastDecoderError is { } error ? _feedState + "; last decode error: " + error : _feedState,
                Motion = _motion,
                PtzAway = _ptzAway,
                DecodePath = _decoding.DecodePath ?? string.Empty,
            };
        }
    }

    /// <summary>
    /// Stops the camera's thread and waits for it, then, on the caller's thread, uses what the worker had handed back and ends the
    /// live tracks, so their <c>ended</c> changes are queued.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _stopped = true;
        _worker.Remove(_slot);
        _decoding.Dispose();
        Drain();
        Report(_recheckSkipped ? _skipped.Flush() : null, cutAfter: false);
        ReportAway(_recheckSkipped ? _skippedAway.Flush() : null);
        _driver.EndAll();
        _encoder?.Dispose();
    }

    void IPipelineSink.Motion(string cameraId, DomainMotionChange change) =>
        _results.Offer(new AnalysisResult { Motion = new WireMotionChange { CameraId = cameraId, Started = change.Started, AtUnixMs = change.At.ToUnixTimeMilliseconds() } });

    void IPipelineSink.Track(TrackReport report) => _results.Offer(new AnalysisResult { Track = ToWire(report, _trackPrefix()) });

    byte[] IPipelineSink.EncodeBestFrame(DecodedFrame frame) => _encoder?.Encode(frame) ?? [];

    void IPipelineSink.Target(TargetReport report) => _results.Offer(new AnalysisResult { Target = ToWire(report, _trackPrefix()) });

    /// <summary>1k D2: a followed track's box at one step, as the control host gets it.</summary>
    internal static TargetBox ToWire(TargetReport report, string prefix) => new()
    {
        CameraId = report.CameraId,
        TrackId = prefix + ":" + report.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Box = ToWire(report.Box),
        Vx = report.Vx,
        Vy = report.Vy,
        AtUnixMs = report.At.ToUnixTimeMilliseconds(),
        Matched = report.Matched,
        Lost = report.Lost,
        Reason = report.Reason ?? string.Empty,
    };

    internal static FrameBox ToWire(Box box) => new() { X1 = box.X1, Y1 = box.Y1, X2 = box.X2, Y2 = box.Y2 };

    internal static TrackChange ToWire(TrackReport report, string prefix)
    {
        var change = new TrackChange
        {
            CameraId = report.CameraId,
            TrackId = prefix + ":" + report.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Phase = report.Phase switch
            {
                TrackReportPhase.Confirmed => "confirmed",
                TrackReportPhase.Updated => "updated",
                _ => "ended",
            },
            Label = report.Label,
            SubLabel = report.SubLabel ?? string.Empty,
            MaxScore = report.MaxScore,
            StartUnixMs = report.Start.ToUnixTimeMilliseconds(),
            EndUnixMs = report.End?.ToUnixTimeMilliseconds() ?? 0,

            // The arrays are the report's own, made for it and never written again.
            BoxPath = UnsafeByteOperations.UnsafeWrap(report.BoxPath),
            GroundPointPath = UnsafeByteOperations.UnsafeWrap(report.GroundPath),
            BestFrameAtUnixMs = report.BestFrameAt?.ToUnixTimeMilliseconds() ?? 0,
            BestFrameJpeg = report.BestFrameJpeg.Length > 0 ? UnsafeByteOperations.UnsafeWrap(report.BestFrameJpeg) : ByteString.Empty,
            Model = report.Model.Model ?? string.Empty,
            ModelVersion = report.Model.Version ?? string.Empty,
            PtzAway = report.PtzAway,
            Weak = report.Weak,
            LateKept = report.LateKept,
        };
        foreach (Domain.Zones.ZoneVisit visit in report.Zones)
        {
            change.Zones.Add(new WireZoneVisit { ZoneId = visit.ZoneId, InUnixMs = visit.In.ToUnixTimeMilliseconds(), OutUnixMs = visit.Out?.ToUnixTimeMilliseconds() ?? 0 });
        }

        change.EnteredNow.AddRange(report.EnteredNow);
        return change;
    }

    // The camera's thread.
    private void OnFrame(DecodedFrame frame)
    {
        if (_stopped)
        {
            return;
        }

        KeepPicture(frame);
        Drain();
        FrameVerdict verdict = _driver.OnFrame(frame);

        // Server motion woke the detector at this frame: the frames before it go first, oldest first (detection.motion_lookback_seconds).
        IReadOnlyList<DecodedFrame> lookback = _driver.Lookback;
        long wake = _driver.Pipeline.Awake ? _driver.Pipeline.Wakes : 0;
        for (int i = 0; i < lookback.Count; i++)
        {
            _slot.OfferLookback(lookback[i], verdict.Priority, _order(), wake);
        }

        DateTimeOffset? shedAt = null;
        if (verdict.Due)
        {
            _slot.Offer(frame, verdict.Priority, _order(), out shedAt, wake);
        }
        else if (verdict.RateCapped)
        {
            Interlocked.Increment(ref _rateSkipped);
        }

        NoteSkipped(shedAt, frame.At);

        if (verdict.Due || lookback.Count > 0)
        {
            _worker.Wake();
        }

        lock (_gate)
        {
            // After a pause the gap to the last frame is the pause, not the stream's rate.
            if (!_driver.TakePaused() && _lastFrameAt is { } last && frame.At > last)
            {
                double interval = (frame.At - last).TotalSeconds;
                _frameInterval = _frameInterval <= 0 ? interval : _frameInterval + ((interval - _frameInterval) / 16);
            }

            _lastFrameAt = frame.At;
            _frames++;
            _motion = _driver.Pipeline.MotionActive;
            _ptzAway = _driver.Pipeline.Ptz.Away;
            _feedState = "open";
            _shedHour.Over(_slot.Shed);
        }

        WarnOfLowRate();
    }

    // The camera's thread: a frame the detector had no time for joins the camera's open span, and a span gone quiet is reported. While a PTZ camera
    // is away or moving its picture is not the one its zones and masks belong to: the open span ends there, and what is skipped meanwhile goes into an
    // away span of its own, cut on both sides, which the second look runs under the away rules (zones paused), never with the home zones.
    // A frame skipped while a second look runs is reported too, unless the second look caused it (the frame waited while a second-look frame was in
    // the detector): each such span would cost the second look more frames than it took, and its queue would feed itself. The pace halves at those.
    private void NoteSkipped(DateTimeOffset? shedAt, DateTimeOffset now)
    {
        if (!_recheckSkipped)
        {
            _skipped.Flush();
            _skippedAway.Flush();
            return;
        }

        if (_driver.Pipeline.Ptz.Away)
        {
            _awayAt = now;
            Report(_skipped.Flush(), cutAfter: true);
            if (shedAt is { } skipped && !_slot.LastShedByRecheck)
            {
                ReportAway(_skippedAway.Note(skipped));
            }

            ReportAway(_skippedAway.Due(now));
            return;
        }

        // Home again: the trip's span ends here.
        ReportAway(_skippedAway.Flush());
        if (shedAt is { } at && !_slot.LastShedByRecheck && (_awayAt is not { } away || at > away))
        {
            Report(_skipped.Note(at), cutAfter: false);
        }

        Report(_skipped.Due(now), cutAfter: false);
    }

    /// <summary>A span skipped while the camera was away: read on its own, nothing either side of it, and looked at again as away frames.</summary>
    private void ReportAway(ShedSpan? span)
    {
        if (span is { } closed)
        {
            _results.Offer(new AnalysisResult
            {
                Shed = new ShedInterval
                {
                    CameraId = CameraId,
                    FromUnixMs = closed.From.ToUnixTimeMilliseconds(),
                    ToUnixMs = closed.To.ToUnixTimeMilliseconds(),
                    Frames = closed.Frames,
                    CutBefore = true,
                    CutAfter = true,
                    Away = true,
                },
            });
        }
    }

    private void Report(ShedSpan? span, bool cutAfter)
    {
        if (span is { } closed)
        {
            _results.Offer(new AnalysisResult
            {
                Shed = new ShedInterval
                {
                    CameraId = CameraId,
                    FromUnixMs = closed.From.ToUnixTimeMilliseconds(),
                    ToUnixMs = closed.To.ToUnixTimeMilliseconds(),
                    Frames = closed.Frames,
                    CutBefore = _awayAt is { } away && closed.From - away <= ShedCoalescer.ReadAround,
                    CutAfter = cutAfter,
                },
            });
        }
    }

    // The camera's thread, before each unit: what came in the inbox first, then the driver's gate.
    private DateTimeOffset? DecodeFrom(EncodedUnit unit)
    {
        if (_stopped)
        {
            return null;
        }

        Drain();
        return _driver.DecodeFrom(unit.At);
    }

    // Task 6's ruling: server motion needs 5 decoded frames a second; fewer (a keyframe-only or slow sub stream) leaves it blind
    // with no error. Said at most once a minute per camera.
    private void WarnOfLowRate()
    {
        if (_driver.Pipeline.Settings.MotionSource == MotionSource.Camera || _frames < 32 || _frameInterval <= 1.0 / MinMotionFps)
        {
            return;
        }

        long now = _time.GetTimestamp();
        if (_lastRateWarning == long.MinValue || _time.GetElapsedTime(_lastRateWarning, now) >= TimeSpan.FromMinutes(1))
        {
            _lastRateWarning = now;
            AiLog.DecodedRateLow(_logger, CameraId, Math.Round(1 / _frameInterval, 1), MinMotionFps);
        }
    }

    // The camera's thread: the media core ended its feed. The tracks end; more may follow when the camera is added again.
    private void OnEnded(string reason)
    {
        Drain();
        _driver.EndAll();
        _driver.FeedEnded();
        lock (_gate)
        {
            _feedState = "ended: " + reason;
        }
    }

    // The worker's thread.
    private void Deliver(SlotFrame frame, IReadOnlyList<Detection> detections, DetectorIdentity model, TimeSpan elapsed)
    {
        if (_stopped)
        {
            _slot.Return(frame);
            return;
        }

        frame.Detected(detections, model, elapsed);
        _inbox.Enqueue(frame);
        Interlocked.Increment(ref _delivered);
    }

    // The camera's thread (or the disposing one, once that thread has ended).
    private void Drain()
    {
        while (_inbox.TryDequeue(out object? item))
        {
            if (item is SlotFrame frame)
            {
                _driver.OnDetections(frame.Frame, frame.Detections, frame.Model);
                _frameGaps.Note(frame.Wake, frame.Frame.At);
                lock (_gate)
                {
                    _inferenceMs = _inferenceMs <= 0 ? frame.Elapsed.TotalMilliseconds : _inferenceMs + ((frame.Elapsed.TotalMilliseconds - _inferenceMs) / 16);
                    _inferenceMsTotal += frame.Elapsed.TotalMilliseconds;
                }

                _slot.Return(frame);
            }
            else if (item is DriverCommand.Follow follow && _stopped)
            {
                // Stopping: the camera's tracks are about to end (their ended changes, a followed one's lost box), so a follow is not
                // started now. Its caller is told the camera is not running, never of a track whose lost box may reach the control
                // host before the reply.
                follow.Reply(FollowOutcome.Refuse(FollowTarget.NotRunning));
            }
            else if (item is DriverCommand command)
            {
                _driver.Apply(command);
            }
            else
            {
                System.Diagnostics.Debug.Fail("The camera's inbox holds only frames and driver commands, not " + item.GetType().Name + ".");
            }
        }

        // Lookback frames back from the worker (used here, or dropped there): the ring may keep frames again once all are.
        while (_slot.TryTakeLentReturn(out DecodedFrame? back))
        {
            _driver.ReturnLookback(back);
        }
    }
}
