using System.Net;
using Bullseye.Diagnostics;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>Where a stream is in its life, for the status line. Receiving means a frame of the running session has arrived.</summary>
public enum StreamState
{
    Connecting,
    Receiving,
    Reconnecting,
    Stopped,
}

/// <summary>What every stream pipeline of a core shares.</summary>
public sealed class StreamPipelineServices
{
    public required ISegmentStore Store { get; init; }

    public required VolumeWriter Writer { get; init; }

    public required UnifiedClock Clock { get; init; }

    public required TimeProvider Time { get; init; }

    public required ILoggerFactory Loggers { get; init; }

    public required TimeSpan SegmentLength { get; init; }

    public required long GopCacheBytes { get; init; }

    /// <summary>The memory every stream's write queue shares (<c>storage.write_queue_budget_bytes</c>).</summary>
    public required WriteQueueBudget Budget { get; init; }

    /// <summary>Stands in for the RTSP session in tests; null in the product.</summary>
    public Func<RtspStreamOptions, RtspStreamCallbacks, RtspSessionRunner>? Sessions { get; init; }

    /// <summary>
    /// The meter the core's measurements are on (<see cref="MediaCore.MeterName"/>), for whatever a
    /// pipeline measures. Null when nothing is measured, as in a test that makes a pipeline by hand.
    /// </summary>
    public System.Diagnostics.Metrics.Meter? Meter { get; init; }

    /// <summary>
    /// Where the pipeline's recorder reports its segments; null when nothing keeps an index. The media core
    /// makes one for each pipeline (a sink belongs to one recorder), so services that carry it are not shared.
    /// </summary>
    public SegmentEvents? Events { get; init; }

    /// <summary>The memory the live viewers of every stream of the process share; null for none beyond each viewer's own cap.</summary>
    public LiveMemoryBudget? LiveBudget { get; init; }

    /// <summary>
    /// Which addresses the stream's RTSP session may connect to, judged at every connect after the name is resolved;
    /// null for any. Serve mode gives the rule the control plane's wizard applies (<see cref="CameraAddresses.MayReach"/>).
    /// </summary>
    public Func<IPAddress, bool>? MayConnectTo { get; init; }

    /// <summary>The cameras that have offered Digest, one record for the process (<see cref="MediaCore.DigestOffers"/>); null remembers nothing.</summary>
    public DigestOffers? DigestOffers { get; init; }
}

/// <summary>
/// One stream of one camera, end to end: the RTSP receiver, the GOP cache a live viewer will read
/// from, and the recorder behind its feed. Video goes to the cache and, for a stream that is
/// recorded, to the recorder. Audio is mapped to <see cref="AudioUnit"/>s (<see cref="ToAudioUnit"/>), counted and given to
/// the live listeners' <see cref="AudioHub"/>, and its format goes to the status. A recorded stream whose recorder wants audio
/// (<see cref="StreamRecorder.WantsAudio"/>: <c>recording.audio</c> on, or a segment with audio open) also hands each frame
/// to its feed, behind the video and under the same lock.
/// <para>
/// A stream fails alone. Whatever ends its receiver (a rejected login, a bug) is logged and leaves
/// every other stream as it was; a failing store costs segments and never ends the stream.
/// </para>
/// <para>
/// Its camera, role, address and login are fixed for its life: a change to one of them is another
/// pipeline. Its silence timeout and whether it is recorded may change while it runs
/// (<see cref="Adjust"/>), without a new session.
/// </para>
/// </summary>
public sealed class StreamPipeline
{
    private readonly RtspStreamOptions _options;
    private readonly RtspStreamTimelines _timelines;
    private readonly TimeProvider _time;
    private readonly ILogger _ingestLogger;
    private readonly ILogger _logger;
    private readonly Func<RtspStreamOptions, RtspStreamCallbacks, RtspSessionRunner>? _sessionRunner;

    // Everything said to the feed is said under this lock, so the receive thread and whoever
    // changes or closes the stream never speak at once, and nothing follows the last word. It is
    // held only for as long as queuing one piece of work takes: the receive thread never waits on it for more.
    private readonly Lock _recording = new();
    private bool _recorded;
    private bool _waitingForKeyframe;
    private VideoCodec? _sessionCodec;

    // Whether the session that runs has delivered a video frame yet; the stream is Receiving only once it has.
    private bool _sessionHasFrame;
    private bool _closed;
    private volatile RtspStreamReceiver? _receiver;

    // The session's codec and the picture its first keyframe showed; written on the receive thread, read anywhere, under this lock.
    private readonly Lock _pictureGate = new();

    // Keyframes of the session that did not tell the picture; past MaxPictureTries no more are read. The receive thread's alone.
    private int _pictureFailures;
    private VideoCodec _codec;
    private (string Codec, int Width, int Height)? _picture;
    private (string Codec, AudioFormat? Format) _audio = (string.Empty, null);

    // The audio format of the session that runs; the receive thread's alone.
    private AudioFormat? _sessionAudio;
    private string? _stoppedReason;
    private string? _lastSessionEnd;
    private long _audioFramesReceived;

    // Audio frames the audio path threw on, and whether the session that runs said so already (1).
    private long _audioFramesFaulted;
    private int _audioFaultSaid;

    // Keyframes of the session that runs, counted up to two; the receive thread's alone.
    private int _sessionKeyframes;
    private readonly TaskCompletionSource _measured = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private const long NoFrameYet = long.MinValue;

    private long _silenceTicks;
    private long _framesReceived;
    private long _lastFrameAt = NoFrameYet;
    private long _sessions;
    private int _state = (int)StreamState.Connecting;

    public StreamPipeline(CoreCamera camera, CoreStream stream, StreamPipelineServices services)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(services);

        _timelines = new RtspStreamTimelines(services.Clock) { Policy = stream.Timestamps };
        _time = services.Time;
        _sessionRunner = services.Sessions;
        _logger = services.Loggers.CreateLogger("Bullseye.Media.Host");
        _ingestLogger = services.Loggers.CreateLogger("Bullseye.Media.Ingest.Rtsp");
        _recorded = stream.Recorded;
        _silenceTicks = stream.SilenceTimeout.Ticks;
        _options = new RtspStreamOptions
        {
            CameraId = camera.Id,
            Role = stream.Role,
            Address = stream.Address,
            UserName = camera.UserName,
            Password = camera.Password,
            SilenceTimeout = stream.SilenceTimeout,

            // Asked by the session at every check of its watchdog, so a new timeout needs no new session.
            LiveSilenceTimeout = () => SilenceTimeout,
            MayConnectTo = services.MayConnectTo,
            DigestOffers = services.DigestOffers,
        };

        Hub = new LiveHub(services.GopCacheBytes, budget: services.LiveBudget);
        AudioHub = new AudioHub(services.LiveBudget);
        Recorder = new StreamRecorder(
            camera.Id,
            stream.Role,
            services.Store,
            new StreamRecorderOptions { SegmentLength = services.SegmentLength, Time = services.Time },
            services.Loggers.CreateLogger("Bullseye.Media.Recording"),
            services.Events)
        {
            RecordAudio = stream.RecordAudio,
        };

        // The recorder sees on the writing thread what the camera really sends; a session it cannot follow is ended and read again.
        // Handed off: cancelling the session runs its teardown inline, and the writing thread must never run that.
        Recorder.SessionRestartWanted = () =>
        {
            if (_receiver is { } receiver)
            {
                _ = Task.Run(() => receiver.RestartSession());
            }
        };
        Feed = new RecordingFeed(Recorder, services.Writer.Post, services.Budget, _logger);
        string address = SecretRedactor.RedactAddress(stream.Address);
        string login = camera.UserName is null ? "none" : "given";
        if (stream.Recorded)
        {
            HostLog.StreamConfigured(_logger, CameraId, StreamName, address, login);
        }
        else
        {
            HostLog.StreamConfiguredForLiveOnly(_logger, CameraId, StreamName, address, login);
        }
    }

    public string CameraId => _options.CameraId;

    public StreamRole Role => _options.Role;

    public string StreamName => _options.RoleName;

    /// <summary>
    /// Fans the stream out to its live viewers and holds its GOP cache. A stream that is not recorded feeds it all the
    /// same, and so does every frame the write queue drops: live view does not depend on recording.
    /// </summary>
    public LiveHub Hub { get; }

    /// <summary>The stream's audio for live listeners: every audio frame of a session with audio, recorded or not.</summary>
    public AudioHub AudioHub { get; }

    /// <summary>
    /// The last complete group of pictures and the one in progress of the current stretch of frames that join up. Read it
    /// each time: a new session or a break starts a new one.
    /// </summary>
    public GopCache Cache => Hub.Cache;

    /// <summary>
    /// How long ago, on the pipeline's clock, the newest video frame arrived; null before the first. A live viewer is not
    /// started on a cache this old, which would show "live" over a picture that no longer moves.
    /// </summary>
    public TimeSpan? SinceLastFrame
    {
        get
        {
            long at = Interlocked.Read(ref _lastFrameAt);
            return at == NoFrameYet ? null : _time.GetElapsedTime(at);
        }
    }

    public StreamRecorder Recorder { get; }

    public RecordingFeed Feed { get; }

    /// <summary>Frame rate, GOP and bitrate as measured from the frames of the session that runs; reset at every new session.</summary>
    public StreamMeter Meter { get; } = new();

    /// <summary>The bitrate of the session's audio, measured from its frames as <see cref="Meter"/> measures the video; reset with it.</summary>
    public StreamMeter AudioMeter { get; } = new();

    /// <summary>
    /// Completes once a session has delivered its second keyframe, so its GOP is measured and its picture known if it
    /// can be, or once the stream has ended. Never fails. What the wizard's preview waits for.
    /// </summary>
    public Task Measured => _measured.Task;

    /// <summary>Why the stream stopped for good; null while it runs or when it was stopped on purpose.</summary>
    public string? StoppedReason => Volatile.Read(ref _stoppedReason);

    /// <summary>
    /// How the last session that failed ended, as "Reason: detail", even while the receiver keeps reconnecting; null until one
    /// failed, and again once a later session is set up (its tracks are known, just before PLAY). What the wizard's preview tells the person when no picture came, since a refusal the receiver retries never stops
    /// the stream for good.
    /// </summary>
    public string? LastSessionEnd => Volatile.Read(ref _lastSessionEnd);

    /// <summary>The codec string and picture size of the session's first keyframe that carries them; null until one was seen.</summary>
    public (string Codec, int Width, int Height)? Picture
    {
        get
        {
            lock (_pictureGate)
            {
                return _picture;
            }
        }
    }

    /// <summary>
    /// The audio of the session that runs, or of the last one: its codec (<c>unsupported:</c> and the encoding for a track
    /// the driver cannot read, empty for none) and, for audio that is received, its format.
    /// </summary>
    public (string Codec, AudioFormat? Format) Audio
    {
        get
        {
            lock (_pictureGate)
            {
                return _audio;
            }
        }
    }

    /// <summary>Audio frames received from the camera since the stream was started.</summary>
    public long AudioFramesReceived => Interlocked.Read(ref _audioFramesReceived);

    /// <summary>Audio frames dropped because the audio path threw on them; counted in the stream's dropped audio frames.</summary>
    public long AudioFramesFaulted => Interlocked.Read(ref _audioFramesFaulted);

    /// <summary>The protocol-free format of an audio track the driver set up.</summary>
    public static AudioFormat ToAudioFormat(RtspAudioTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        return new AudioFormat(track.Codec, track.ClockRate, track.Channels, track.Configuration);
    }

    /// <summary>
    /// The protocol-free form of an audio frame the driver delivered: its time, its data as it came, and its length in
    /// samples at the format's rate, which is 0 for a frame whose length cannot be told (a payload of G.711 that is not
    /// a whole number of samples across the channels, an Opus packet whose first byte describes none).
    /// </summary>
    public static AudioUnit ToAudioUnit(AudioFrame frame, AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(format);
        int channels = Math.Max(1, format.Channels);
        int samples = frame.Codec switch
        {
            "PCMA" or "PCMU" => frame.Data.Length % channels == 0 ? frame.Data.Length / channels : 0,
            "AAC" => StreamDescription.AacFrameTicks,
            "OPUS" => OpusDepacketizer.SamplesIn(frame.Data.Span),
            _ => G726Depacketizer.SamplesIn(G726Names.Parse(frame.Codec), frame.Data.Length),
        };
        return new AudioUnit(frame.Time, samples, frame.Data) { TimelineBroke = frame.TimelineBroke };
    }

    /// <summary>False for a stream that is received for live view only: its frames reach the cache and never the recorder.</summary>
    public bool Recorded
    {
        get
        {
            lock (_recording)
            {
                return _recorded;
            }
        }
    }

    /// <summary>How long the stream may deliver no video before its session is ended and connected again.</summary>
    public TimeSpan SilenceTimeout => TimeSpan.FromTicks(Interlocked.Read(ref _silenceTicks));

    /// <summary>What is done about the camera's clock: corrected when it runs at the wrong rate, or stamped by arrival. May be read from any thread.</summary>
    public ClockCorrection ClockCorrection => _timelines.Correction;

    /// <summary>The newest fit of the video clock's rate, for diagnostics; null before the first.</summary>
    public ClockRateFit? ClockFit => _timelines.Video.LastFit;

    /// <summary>The stream's timelines, which outlive its sessions; for tests that stand in for the receive path.</summary>
    internal RtspStreamTimelines Timelines => _timelines;

    public long FramesReceived => Interlocked.Read(ref _framesReceived);

    /// <summary>How many sessions delivered a description after the first one.</summary>
    public long Reconnects => Math.Max(0, Interlocked.Read(ref _sessions) - 1);

    public StreamState State => (StreamState)Volatile.Read(ref _state);

    /// <summary>
    /// Changes what can change without a new session, to what <paramref name="stream"/> says: the
    /// silence timeout, which the running session follows from its next check, and whether the
    /// stream is recorded. Turned off, the recorder writes what it holds and completes its
    /// segment, and the stream goes on being received. Turned on, recording begins at the next
    /// keyframe, with no frame counted as dropped for the wait. Safe from any thread; after
    /// <see cref="Close"/> it does nothing.
    /// </summary>
    public void Adjust(CoreStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(stream.SilenceTimeout, TimeSpan.Zero, nameof(stream));
        Interlocked.Exchange(ref _silenceTicks, stream.SilenceTimeout.Ticks);
        _timelines.Policy = stream.Timestamps;

        // Read by the recorder when its next segment opens: the segment open now keeps what it has.
        Recorder.RecordAudio = stream.RecordAudio;
        lock (_recording)
        {
            if (_closed || _recorded == stream.Recorded)
            {
                return;
            }

            _recorded = stream.Recorded;
            if (!_recorded)
            {
                Feed.Complete();
            }
            else if (_sessionCodec is { } codec)
            {
                // In the middle of a session: the recorder is told of it now, and is given nothing until a keyframe.
                Feed.BeginSession(codec);
                Feed.BeginAudio(_sessionAudio);
                _waitingForKeyframe = true;
            }
        }
    }

    /// <summary>
    /// Receives until cancelled or until the receiver gives up, then has the recorder complete its
    /// segment. Never throws: how the stream ended is the result.
    /// </summary>
    public async Task<RtspSessionEnd> RunAsync(CancellationToken cancellation)
    {
        var callbacks = new RtspStreamCallbacks
        {
            // Each of these runs on the receive thread and only queues: see RecordingFeed.
            Tracks = tracks =>
            {
                lock (_recording)
                {
                    if (_closed)
                    {
                        return;
                    }

                    // Set up is not receiving: the stream is Receiving once a frame of this session arrives.
                    // A session that got this far was not refused: how an earlier one failed no longer says why no picture came.
                    Volatile.Write(ref _lastSessionEnd, null);
                    Interlocked.Increment(ref _sessions);
                    _sessionHasFrame = false;
                    _sessionCodec = tracks.Video;

                    // A new session may bring another codec, picture and pace: what was measured of the last one is forgotten.
                    lock (_pictureGate)
                    {
                        _codec = tracks.Video;
                        _picture = null;
                        _pictureFailures = 0;
                        _sessionAudio = tracks.Audio is { } audio ? ToAudioFormat(audio) : null;
                        _audio = (tracks.Audio?.Codec ?? tracks.UnsupportedAudio ?? string.Empty, _sessionAudio);
                    }

                    Meter.Reset();
                    AudioMeter.Reset();
                    Volatile.Write(ref _audioFaultSaid, 0);
                    _sessionKeyframes = 0;
                    _waitingForKeyframe = false;

                    // Recording first, then live view, which is told of every session whether the stream is recorded or not.
                    if (_recorded)
                    {
                        Feed.BeginSession(tracks.Video);
                        Feed.BeginAudio(_sessionAudio);
                    }

                    Hub.BeginSession(tracks.Video);

                    // The listeners of the session before are ended either way: what comes now does not join up with what they have.
                    if (_sessionAudio is { } sessionAudio)
                    {
                        AudioHub.BeginSession(sessionAudio);
                    }
                    else
                    {
                        AudioHub.EndSession();
                    }
                }
            },
            Video = unit =>
            {
                lock (_recording)
                {
                    if (_closed)
                    {
                        return;
                    }

                    Interlocked.Increment(ref _framesReceived);
                    Interlocked.Exchange(ref _lastFrameAt, _time.GetTimestamp());
                    if (!_sessionHasFrame)
                    {
                        _sessionHasFrame = true;
                        Volatile.Write(ref _state, (int)StreamState.Receiving);
                    }

                    // Recording first. A stream turned on mid-session is given nothing until a keyframe.
                    if (_recorded && _waitingForKeyframe && unit.IsKeyframe)
                    {
                        _waitingForKeyframe = false;
                    }

                    if (_recorded && !_waitingForKeyframe)
                    {
                        Feed.Append(unit);
                    }

                    // Live view and what is measured do not depend on recording: a frame the write queue drops still
                    // reaches the hub, and a stream that is not recorded is still shown and measured. Neither waits.
                    Hub.Publish(unit);
                    Meter.Add(unit);
                    if (unit.IsKeyframe)
                    {
                        LearnPicture(unit);
                        if (_sessionKeyframes < 2 && ++_sessionKeyframes == 2)
                        {
                            _measured.TrySetResult();
                        }
                    }
                }
            },
            Audio = frame =>
            {
                // Audio never costs video: a fault anywhere on this path drops the frame and is counted, never thrown into
                // the receiver, which would end the session, video and all.
                try
                {
                    ReceiveAudio(frame);
                }
#pragma warning disable CA1031 // Any fault of the audio path costs that frame only.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    Interlocked.Increment(ref _audioFramesFaulted);
                    if (Interlocked.Exchange(ref _audioFaultSaid, 1) == 0)
                    {
                        HostLog.AudioFrameFaulted(_logger, error, CameraId, StreamName);
                    }
                }
            },
            SenderReport = report =>
            {
                // The camera's clock for a moment of the video timeline: what lines this stream up with
                // the camera's other one in a viewer's hand-over. Audio's clock is not the picture's.
                lock (_recording)
                {
                    if (_closed)
                    {
                        return;
                    }

                    if (report.Track == RtspTrackKind.Video && report.Time is { } time)
                    {
                        Hub.CameraClock(time, report.NtpTime);
                    }
                }
            },
            SessionEnded = end =>
            {
                if (end.Reason is not (RtspEndReason.Canceled or RtspEndReason.Restarted))
                {
                    Volatile.Write(ref _lastSessionEnd, $"{end.Reason}: {end.Detail}");
                }

                // The camera may stay away for hours: what the recorder holds goes to disk now and the
                // segment is completed, instead of waiting in memory for a session that may never come.
                lock (_recording)
                {
                    if (_closed)
                    {
                        return;
                    }

                    Volatile.Write(ref _state, (int)StreamState.Reconnecting);
                    _sessionCodec = null;
                    if (_recorded)
                    {
                        Feed.Complete();
                    }

                    // Without this, viewers would freeze on the last picture, and a new one would be given it as live.
                    Hub.EndSession();
                    AudioHub.EndSession();
                }
            },
        };

        RtspSessionEnd end;
        try
        {
            RtspStreamReceiver receiver = _sessionRunner is null
                ? new RtspStreamReceiver(_options, _timelines, callbacks, _time, _ingestLogger)
                : new RtspStreamReceiver(_options, _sessionRunner(_options, callbacks), callbacks, _time, _ingestLogger);
            _receiver = receiver;
            end = await receiver.RunAsync(cancellation).ConfigureAwait(false);
            if (end.Reason != RtspEndReason.Canceled)
            {
                Volatile.Write(ref _stoppedReason, $"{end.Reason}: {end.Detail}");
                HostLog.StreamStopped(_logger, CameraId, StreamName, end.Reason, end.Detail);
            }
        }
#pragma warning disable CA1031 // One stream's bug must not take the other streams, or the process, with it.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Volatile.Write(ref _stoppedReason, "Unusable: " + error.GetType().Name);
            HostLog.StreamCrashed(_logger, error, CameraId, StreamName);
            end = new RtspSessionEnd(RtspEndReason.Unusable, 0, error.GetType().Name);
        }

        Close();
        return end;
    }

    /// <summary>
    /// One audio frame of the camera's, on the receive thread: counted, given to the recorder's feed when it wants audio, and
    /// to the audio hub, which never waits. Never logs per frame.
    /// </summary>
    private void ReceiveAudio(AudioFrame frame)
    {
        if (_sessionAudio is { } format && ToAudioUnit(frame, format) is { Samples: > 0 } unit)
        {
            Interlocked.Increment(ref _audioFramesReceived);
            AudioMeter.Add(unit);
            lock (_recording)
            {
                if (_closed)
                {
                    return;
                }

                // Recording first, as for video; a stream turned on mid-session waits for its keyframe for audio too.
                if (_recorded && !_waitingForKeyframe && Recorder.WantsAudio)
                {
                    Feed.AppendAudio(unit);
                }
            }

            AudioHub.Publish(unit);
        }
    }

    /// <summary>
    /// Reads the codec string and the picture size from a keyframe, until one has given them. Called on the receive
    /// thread: a keyframe without its parameter sets says nothing, and must not end the stream by throwing.
    /// </summary>
    private void LearnPicture(AccessUnit unit)
    {
        if (_pictureFailures >= MaxPictureTries)
        {
            return;
        }

        VideoCodec codec;
        lock (_pictureGate)
        {
            if (_picture is not null)
            {
                return;
            }

            codec = _codec;
        }

        try
        {
            CodecConfiguration configuration = CodecConfiguration.FromAnnexB(codec, unit.Data);
            lock (_pictureGate)
            {
                _picture = (configuration.CodecString, configuration.Width, configuration.Height);
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or NotSupportedException)
        {
            // A keyframe without its parameter sets, or with ones that cannot be read: the next one may tell, up to a
            // few. A camera that sends its parameter sets only in the session description never does; then the picture
            // stays unknown for the session, which is said once, from the thread pool, and costs no more throws.
            if (++_pictureFailures == MaxPictureTries)
            {
                (ILogger Logger, string Camera, string Stream, int Tries) state = (_logger, CameraId, StreamName, MaxPictureTries);
                ThreadPool.UnsafeQueueUserWorkItem(
                    static state =>
                    {
                        try
                        {
                            HostLog.PictureUnknown(state.Logger, state.Camera, state.Stream, state.Tries);
                        }
#pragma warning disable CA1031 // There is nobody to tell that telling failed.
                        catch (Exception)
#pragma warning restore CA1031
                        {
                        }
                    },
                    state,
                    preferLocal: false);
            }
        }
    }

    /// <summary>How many keyframes of a session are read for its codec string and picture size before it is given up.</summary>
    internal const int MaxPictureTries = 5;

    /// <summary>
    /// Ends the stream's recording: the recorder writes what it holds and completes its segment, and
    /// whatever the receiver still delivers is ignored. Called when the receiver has ended, and by
    /// the media core for a receiver that did not end in time when its stream is removed or the
    /// process stops. Only the first call does anything.
    /// </summary>
    public void Close()
    {
        lock (_recording)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _measured.TrySetResult();
            Volatile.Write(ref _state, (int)StreamState.Stopped);
            _sessionCodec = null;
            Feed.Complete();

            // Under the lock, so nothing the receiver still delivers can reach the hub after its end. Every viewer is
            // ended as restarted first (a stream restarted for a new configuration is there again at once), then the
            // hub is closed for good.
            Hub.EndSession();
            Hub.Close();
            AudioHub.EndSession();
            AudioHub.Close();
        }
    }
}
