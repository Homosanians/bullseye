using System.Collections.Concurrent;
using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;
using Bullseye.Contracts.Ai;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using DomainMotionChange = Bullseye.Ai.Domain.Motion.MotionChange;
using WireMotionChange = Bullseye.Contracts.Ai.MotionChange;
using WireZoneVisit = Bullseye.Contracts.Ai.ZoneVisit;

namespace Bullseye.Ai.Host;

/// <summary>
/// One camera in the AI host: its feed and decoder on a thread of its own (<see cref="CameraDecoding"/>), its pipeline, its
/// latest-frame slot and its best-frame encoder. Everything that touches the pipeline runs on that thread: the frames, the
/// detections the worker hands back, triggers, PTZ states and new settings, the last four through an inbox the thread empties
/// before each frame. A camera whose feed is quiet takes them at its next frame. Results go to the result queue, never blocking.
/// </summary>
public sealed class CameraRunner : IDisposable, IPipelineSink
{
    /// <summary>Server motion samples 5 times a second (D12); fewer decoded frames than this and it misses motion.</summary>
    public const int MinMotionFps = 5;

    private readonly CameraPipeline _pipeline;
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
    private long _lastRateWarning = long.MinValue;
    private readonly HourlyCount _shedHour;
    private bool _paused;

    // The camera's thread: the latest camera trigger, its end and when it came.
    private DateTimeOffset _triggerUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _triggerAt;

    // The camera's thread: the last unit decoded for a PTZ move.
    private DateTimeOffset _wokenUntil = DateTimeOffset.MinValue;

    /// <param name="decoder">The camera's decoder; the runner owns it.</param>
    /// <param name="encoder">The camera's JPEG encoder, owned by the runner; null when FFmpeg is not available (no best-frame picture).</param>
    /// <param name="trackPrefix">D30's <c>&lt;site id&gt;:&lt;start id&gt;</c>, read for each change.</param>
    /// <param name="order">A number rising across every camera, for the worker's oldest-first choice.</param>
    /// <param name="analysisWidth">The model's input width: frames are decoded and scaled to it, never past the stream's own width.</param>
    /// <param name="buffer">The camera's packet buffer, for the seek back on a camera trigger (Q5); null to start at the next keyframe instead.</param>
    public CameraRunner(
        CameraSettings settings, IAnalysisFeed feed, IDecoder decoder, InferenceWorker worker, ResultQueue results, BestFrameEncoder? encoder,
        Func<long> nextTrackNumber, Func<string> trackPrefix, Func<long> order, int analysisWidth, DecoderMetrics metrics, TimeProvider time, ILogger logger,
        StreamFormat? initialFormat = null, PacketBuffer? buffer = null)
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
        _pipeline = new CameraPipeline(settings, nextTrackNumber, this);
        _slot = new LatestFrameSlot(settings.CameraId);
        _shedHour = new HourlyCount(time);
        _decoding = new CameraDecoding(feed, decoder, analysisWidth, metrics, time, logger, OnFrame, OnEnded, initialFormat, DecodeFrom, buffer);
    }

    public string CameraId => _pipeline.CameraId;

    public CameraSettings Settings => _pipeline.Settings;

    public LatestFrameSlot Slot => _slot;

    /// <summary>The camera's decoding ended on an error; the other cameras go on.</summary>
    public bool Failed => _decoding.Failed;

    /// <summary>Detections dropped under the minimum size so far (D27); read by the meter from another thread, a count that may lag a frame.</summary>
    public long TooSmall => _pipeline.TooSmall;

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
    public void Trigger(DateTimeOffset until) => _inbox.Enqueue(new TriggerCommand(until, _time.GetUtcNow()));

    public void SetPtz(bool atHome, bool moving) => _inbox.Enqueue(new PtzCommand(atHome, moving));

    public void Configure(CameraSettings settings) => _inbox.Enqueue(settings);

    /// <summary>Ends the live tracks at the camera's next frame (a model switch: queued before the new model's first detections).</summary>
    public void EndTracks() => _inbox.Enqueue(EndCommand.Instance);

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
                RateInForce = _pipeline.Settings.RateFps,
                ShedFramesHour = _shedHour.Over(shed),
                ShedFramesTotal = shed,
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
        _pipeline.EndAll();
        _encoder?.Dispose();
    }

    void IPipelineSink.Motion(string cameraId, DomainMotionChange change) =>
        _results.Offer(new AnalysisResult { Motion = new WireMotionChange { CameraId = cameraId, Started = change.Started, AtUnixMs = change.At.ToUnixTimeMilliseconds() } });

    void IPipelineSink.Track(TrackReport report) => _results.Offer(new AnalysisResult { Track = ToWire(report, _trackPrefix()) });

    byte[] IPipelineSink.EncodeBestFrame(DecodedFrame frame) => _encoder?.Encode(frame) ?? [];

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

        Drain();
        FrameVerdict verdict = _pipeline.OnDecoded(frame);
        if (verdict.Due)
        {
            _slot.Offer(frame, verdict.Priority, _order());
            _worker.Wake();
        }

        lock (_gate)
        {
            // After a pause the gap to the last frame is the pause, not the stream's rate.
            if (_paused)
            {
                _paused = false;
            }
            else if (_lastFrameAt is { } last && frame.At > last)
            {
                double interval = (frame.At - last).TotalSeconds;
                _frameInterval = _frameInterval <= 0 ? interval : _frameInterval + ((interval - _frameInterval) / 16);
            }

            _lastFrameAt = frame.At;
            _frames++;
            _motion = _pipeline.MotionActive;
            _ptzAway = _pipeline.Ptz.Away;
            _feedState = "open";
            _shedHour.Over(_slot.Shed);
        }

        WarnOfLowRate();
    }

    // The camera's thread, before each unit: whether to decode it, and from when a decoder out of step seeks back. With the
    // camera's own word as its gate (motion_source camera, not always), a unit is decoded only while something needs frames: a trigger not
    // yet expired, a PTZ move, or a live track (the 1 fps floor) until the tracker's remove-after time past the last of those.
    // With server motion (server or both), or always, every unit is.
    private DateTimeOffset? DecodeFrom(EncodedUnit unit)
    {
        if (_stopped)
        {
            return null;
        }

        Drain();
        if (_pipeline.Settings.Always || _pipeline.Settings.MotionSource != MotionSource.Camera)
        {
            return unit.At;
        }

        if (_pipeline.Ptz is { IsPtz: true, Moving: true })
        {
            _wokenUntil = unit.At > _wokenUntil ? unit.At : _wokenUntil;
            return unit.At;
        }

        if (unit.At < _triggerUntil)
        {
            return _triggerAt;
        }

        if (_pipeline.LiveTracks > 0)
        {
            // The 1 fps floor, but only for as long as the tracker would take to see a track go: an object that stays in view is
            // matched on every frame and its track would never end, so the camera would never pause. After that the tracks end.
            DateTimeOffset woken = _triggerUntil > _wokenUntil ? _triggerUntil : _wokenUntil;
            if (unit.At - woken < ByteTracker.DefaultRemoveAfter)
            {
                return unit.At;
            }

            _pipeline.EndAll();
        }

        lock (_gate)
        {
            _paused = true;
        }

        return null;
    }

    // Task 6's ruling: server motion needs 5 decoded frames a second; fewer (a keyframe-only or slow sub stream) leaves it blind
    // with no error. Said at most once a minute per camera.
    private void WarnOfLowRate()
    {
        if (_pipeline.Settings.MotionSource == MotionSource.Camera || _frames < 32 || _frameInterval <= 1.0 / MinMotionFps)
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
        _pipeline.EndAll();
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
            switch (item)
            {
                case SlotFrame frame:
                    _pipeline.OnDetections(frame.Frame, frame.Detections, frame.Model);
                    lock (_gate)
                    {
                        _inferenceMs = _inferenceMs <= 0 ? frame.Elapsed.TotalMilliseconds : _inferenceMs + ((frame.Elapsed.TotalMilliseconds - _inferenceMs) / 16);
                    }

                    _slot.Return(frame);
                    break;
                case TriggerCommand trigger:
                    if (trigger.Until > _triggerUntil)
                    {
                        _triggerUntil = trigger.Until;
                        _triggerAt = trigger.At;
                    }

                    _pipeline.Trigger(trigger.Until);
                    break;
                case PtzCommand ptz:
                    _pipeline.SetPtz(ptz.AtHome, ptz.Moving);
                    break;
                case CameraSettings settings:
                    _pipeline.Configure(settings);
                    break;
                case EndCommand:
                    _pipeline.EndAll();
                    break;
            }
        }
    }

    private sealed record TriggerCommand(DateTimeOffset Until, DateTimeOffset At);

    private sealed record PtzCommand(bool AtHome, bool Moving);

    private sealed class EndCommand
    {
        public static readonly EndCommand Instance = new();
    }
}
