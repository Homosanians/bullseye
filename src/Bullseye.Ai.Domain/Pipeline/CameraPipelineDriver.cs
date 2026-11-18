using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// One camera's pipeline and what decides around it: which units are decoded at all, and the commands that reach it between
/// frames (detections, camera events, PTZ states, settings, the end of its tracks), applied in the order they came. It reads
/// no clock: a camera event brings the time it arrived. Not thread-safe: its owner calls it from one thread.
/// </summary>
public sealed class CameraPipelineDriver
{
    // The latest camera event: when its wake ends, and when it came.
    private DateTimeOffset _triggerUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _triggerAt;

    // The last unit decoded for a PTZ move.
    private DateTimeOffset _wokenUntil = DateTimeOffset.MinValue;

    private readonly IPipelineTrace? _trace;

    private bool _paused;

    /// <param name="trace">The verdicts' observer, the pipeline's too; null in live analysis.</param>
    public CameraPipelineDriver(CameraSettings settings, Func<long> nextTrackNumber, IPipelineSink sink, IPipelineTrace? trace = null)
    {
        Pipeline = new CameraPipeline(settings, nextTrackNumber, sink, trace);
        _trace = trace;
    }

    /// <summary>
    /// The pipeline the driver runs. Its owner reads it (settings, motion, PTZ, counts) for its status, and that is all: frames,
    /// detections and commands go through the driver.
    /// </summary>
    public CameraPipeline Pipeline { get; }

    /// <summary>
    /// Before each unit: whether to decode it (null: skip it), and from when a decoder out of step seeks back. With the camera's
    /// own word as its gate (motion source camera, not always), a unit is decoded only while something needs frames: a camera
    /// event not yet expired (from the event's arrival), a PTZ move, a followed track (1k D3), or a live track (the 1 fps floor) until the tracker's
    /// remove-after time past the last of those; then the tracks end. With server motion (server or both), or always, every
    /// unit is.
    /// </summary>
    public DateTimeOffset? DecodeFrom(DateTimeOffset unitAt)
    {
        DateTimeOffset? from = Gate(unitAt);
        _trace?.Decode(unitAt, from is not null);
        return from;
    }

    private DateTimeOffset? Gate(DateTimeOffset unitAt)
    {
        if (Pipeline.Settings.Always || Pipeline.Settings.MotionSource != MotionSource.Camera)
        {
            return unitAt;
        }

        // A PTZ move, or 1k D3: a followed camera, whose target must be seen at every step.
        if (Pipeline.Ptz is { IsPtz: true, Moving: true } || Pipeline.Followed is not null)
        {
            _wokenUntil = unitAt > _wokenUntil ? unitAt : _wokenUntil;
            return unitAt;
        }

        if (unitAt < _triggerUntil)
        {
            return _triggerAt;
        }

        if (Pipeline.LiveTracks > 0)
        {
            // The 1 fps floor, but only for as long as the tracker would take to see a track go: an object that stays in view is
            // matched on every frame and its track would never end, so the camera would never pause. After that the tracks end.
            DateTimeOffset woken = _triggerUntil > _wokenUntil ? _triggerUntil : _wokenUntil;
            if (unitAt - woken < ByteTracker.DefaultRemoveAfter)
            {
                return unitAt;
            }

            EndAll();
        }

        _paused = true;
        Pipeline.AnalysisStopped();
        return null;
    }

    /// <summary>Whether a unit was skipped since the last call; clears it. After a pause the gap to the last frame is the pause, not the stream's rate.</summary>
    public bool TakePaused()
    {
        bool paused = _paused;
        _paused = false;
        return paused;
    }

    /// <summary>A decoded frame through the pipeline: whether it is due for detection, and at what priority.</summary>
    public FrameVerdict OnFrame(DecodedFrame frame) => Pipeline.OnDecoded(frame);

    /// <summary>
    /// The frames from before a server-motion wake (<c>detection.motion_lookback_seconds</c>), lent at the frame that woke the
    /// detector (<see cref="CameraPipeline.Lookback"/>): they go to the detector before that frame, oldest first, at its verdict's
    /// priority, and each comes back through <see cref="ReturnLookback"/> once its detections are used. Empty at other frames.
    /// </summary>
    public IReadOnlyList<DecodedFrame> Lookback => Pipeline.Lookback;

    /// <summary>The detector is done with a lookback frame (its detections used, or dropped): it goes back to the ring that lent it.</summary>
    public void ReturnLookback(DecodedFrame frame) => Pipeline.ReturnLookback(frame);

    /// <summary>A frame's detections, as <see cref="DriverCommand.Detections"/> without the command.</summary>
    public void OnDetections(DecodedFrame frame, IReadOnlyList<Detection.Detection> found, DetectorIdentity model) =>
        Pipeline.OnDetections(frame, found, model);

    /// <summary>Ends every live track now (the feed ended, the camera stopped, a model switch).</summary>
    public void EndAll() => Pipeline.EndAll();

    /// <summary>The camera's feed ended: the time until frames come again is no part of a wake.</summary>
    public void FeedEnded() => Pipeline.AnalysisStopped();

    public void Apply(DriverCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command)
        {
            case DriverCommand.Detections detections:
                OnDetections(detections.Frame, detections.Found, detections.Model);
                break;
            case DriverCommand.Wake wake:
                if (wake.Until > _triggerUntil)
                {
                    _triggerUntil = wake.Until;
                    _triggerAt = wake.ArrivedAt;
                }

                Pipeline.Trigger(wake.Until);
                break;
            case DriverCommand.Ptz ptz:
                Pipeline.SetPtz(ptz.AtHome, ptz.Moving, ptz.OwnMove);
                break;
            case DriverCommand.Motion motion:
                Pipeline.SetMotion(motion.Segments);
                break;
            case DriverCommand.Follow follow:
                // A request its caller gave up on is never picked: nobody would be told of the follow.
                follow.Reply(follow.Ticket.TryTake()
                    ? follow.Number > 0
                        ? Pipeline.FollowTrack(follow.Number, follow.Labels, follow.Ticket.Token)
                        : Pipeline.Follow(follow.X, follow.Y, follow.Labels, follow.Ticket.Token)
                    : FollowOutcome.Refuse(FollowTarget.NotRunning));
                break;
            case DriverCommand.UndoFollow undo:
                Pipeline.UndoFollow(undo.Token);
                break;
            case DriverCommand.StopFollow:
                Pipeline.StopFollow();
                break;
            case DriverCommand.Reconfigure reconfigure:
                Pipeline.Configure(reconfigure.Settings);
                break;
            case DriverCommand.EndTracks:
                EndAll();
                break;
        }
    }
}

/// <summary>What reaches a camera's pipeline between frames; <see cref="CameraPipelineDriver.Apply"/> takes them in order.</summary>
public abstract record DriverCommand
{
    private DriverCommand()
    {
    }

    /// <summary>The detector's boxes for a frame the pipeline offered.</summary>
    public sealed record Detections(DecodedFrame Frame, IReadOnlyList<Detection.Detection> Found, DetectorIdentity Model) : DriverCommand;

    /// <summary>A camera event wakes tier 1 until <see cref="Until"/>; a camera gated by its own motion decodes from <see cref="ArrivedAt"/>.</summary>
    public sealed record Wake(DateTimeOffset Until, DateTimeOffset ArrivedAt) : DriverCommand;

    /// <summary>Where a PTZ camera is (D26); <see cref="OwnMove"/>: the move is autotrack's own (1k D4).</summary>
    public sealed record Ptz(bool AtHome, bool Moving, bool OwnMove = false) : DriverCommand;

    /// <summary>1k D4: the image motion autotrack's commands should cause; checked where it entered (<see cref="MotionPlan.Check"/>).</summary>
    public sealed record Motion(IReadOnlyList<MotionSegment> Segments) : DriverCommand;

    /// <summary>
    /// 1k D2: follow the track at a point, unless <see cref="Ticket"/>'s caller gave up first; <see cref="Reply"/> gets what came of it, on
    /// the pipeline's thread.
    /// </summary>
    /// <param name="Number">Above 0: follow the track of that number (1k Task 11), X and Y unused.</param>
    public sealed record Follow(float X, float Y, IReadOnlyCollection<string> Labels, FollowTicket Ticket, Action<FollowOutcome> Reply, long Number = 0) : DriverCommand;

    /// <summary>1k D2: the request with this token was taken after its caller gave up: its follow goes (<see cref="CameraPipeline.UndoFollow"/>).</summary>
    public sealed record UndoFollow(long Token) : DriverCommand;

    /// <summary>1k D2: follow nothing any more.</summary>
    public sealed record StopFollow : DriverCommand
    {
        public static StopFollow Instance { get; } = new();
    }

    /// <summary>Changed settings for the camera; its live tracks end.</summary>
    public sealed record Reconfigure(CameraSettings Settings) : DriverCommand;

    /// <summary>Ends the live tracks (a model switch).</summary>
    public sealed record EndTracks : DriverCommand
    {
        public static EndTracks Instance { get; } = new();
    }
}
