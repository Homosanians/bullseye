using System.Diagnostics;
using System.Diagnostics.Metrics;
using Bullseye.Media.Audio;
using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Delivery;

/// <summary>
/// The live transcodes: one for each camera, stream and target, made when its first listener comes and shared by
/// every later one, stopped <see cref="StopAfterLastListener"/> after its last listener left.
/// <para>
/// A transcode is one task on the thread pool, never the stream's receive thread: it listens to the stream's
/// <see cref="AudioHub"/> as any listener does (from the start of the hub's backlog, so a listener that starts in the
/// backlog has its audio), puts each camera frame through a <see cref="TranscodingPipe"/>, and publishes what comes out
/// into an <see cref="AudioHub"/> of its own. Each listener subscribes to that hub from its own start, through its
/// lease, and is served by <see cref="AudioSession"/> with a <see cref="PassThroughAudioPipe"/> of the output format,
/// whose silence fills gaps as for any camera audio.
/// </para>
/// <para>
/// A transcode ends when the stream's audio session ends (its listeners are told <see cref="LiveEnd.Restarted"/> and
/// connect again), when it falls behind the stream, and when its encoder throws (its listeners end, nothing else does).
/// An ended transcode leaves the registry; the next listener makes a new one. Every start and stop is logged with the
/// camera, the stream, the codec and the reason.
/// </para>
/// </summary>
public sealed partial class AudioTranscodes : IDisposable
{
    /// <summary>How long a transcode with no listener keeps running, so a listener that comes back soon finds it.</summary>
    public static readonly TimeSpan StopAfterLastListener = TimeSpan.FromSeconds(10);

    /// <summary>The only target: Opus (the audio comparison's pick, through Concentus).</summary>
    public const string Opus = "opus";

    private readonly Func<int, int, IAudioEncoder> _newEncoder;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly UpDownCounter<long> _running;
    private readonly Histogram<double> _frameSeconds;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Camera, StreamRole Stream, string Target), Transcode> _transcodes = [];
    private bool _disposed;

    /// <param name="newEncoder">Makes an encoder for PCM at the given rate and channel count.</param>
    /// <param name="time">Times the stop after the last listener, and each frame's transcode.</param>
    /// <param name="logger">Each start and stop.</param>
    /// <param name="meter">
    /// <c>bullseye.audio.transcodes</c> (transcodes running) and <c>bullseye.audio.transcode.seconds</c> (the time one
    /// camera frame takes).
    /// </param>
    public AudioTranscodes(Func<int, int, IAudioEncoder> newEncoder, TimeProvider time, ILogger<AudioTranscodes> logger, Meter meter)
    {
        ArgumentNullException.ThrowIfNull(newEncoder);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(meter);
        _newEncoder = newEncoder;
        _time = time;
        _logger = logger;
        _running = meter.CreateUpDownCounter<long>("bullseye.audio.transcodes", unit: "{transcode}", description: "Live audio transcodes running now.");
        _frameSeconds = meter.CreateHistogram<double>("bullseye.audio.transcode.seconds", unit: "s", description: "How long the transcode of one camera audio frame took.");
    }

    /// <summary>The Opus encoder the audio comparison picked, for PCM at the given rate and channel count.</summary>
    public static IAudioEncoder NewOpusEncoder(int sampleRate, int channels) => new OpusEncoderAdapter(sampleRate, channels);

    /// <summary>How many transcodes run now.</summary>
    public int Running
    {
        get
        {
            lock (_gate)
            {
                return _transcodes.Count;
            }
        }
    }

    /// <summary>
    /// The transcodes of (camera, stream) that run now on <paramref name="source"/>, for the stats overlay; each listens to
    /// that hub as one listener of its own. A transcode of a hub the stream has since replaced is not listed.
    /// </summary>
    public IReadOnlyList<AudioTranscodeStats> Stats(string camera, StreamRole stream, AudioHub source)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(source);
        List<Transcode> running;
        lock (_gate)
        {
            running = [.. _transcodes.Values.Where(each => each.Key.Camera == camera && each.Key.Stream == stream && ReferenceEquals(each.Source, source))];
        }

        long now = _time.GetTimestamp();
        return [.. running.OrderBy(each => each.Key.Target, StringComparer.Ordinal).Select(each => each.Read(now))];
    }

    /// <summary>Whether camera audio in <paramref name="input"/> is transcoded to <paramref name="target"/> (an MSE codec string).</summary>
    public static bool CanTranscode(AudioFormat input, string target)
    {
        ArgumentNullException.ThrowIfNull(input);
        return target == Opus && TranscodingPipe.CanDecode(input);
    }

    /// <summary>
    /// The one transcode for (camera, stream, target), made on first use and shared. Null when the stream has no audio
    /// now, or its hub has no room for one more listener. The lease is the listener's: disposing it lets go of the
    /// transcode, which stops <see cref="StopAfterLastListener"/> after its last lease went.
    /// </summary>
    /// <param name="camera">The camera's id.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="source">The stream's audio.</param>
    /// <param name="input">The stream's audio format now: a transcode of another format is not shared, but replaced.</param>
    /// <param name="target">The MSE codec string to transcode to: see <see cref="CanTranscode"/>.</param>
    /// <exception cref="NotSupportedException">The format is not transcoded to the target.</exception>
    public IAudioPipeLease? Acquire(string camera, StreamRole stream, AudioHub source, AudioFormat input, string target)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(target);
        if (!CanTranscode(input, target))
        {
            throw new NotSupportedException($"{input.Codec} audio is not transcoded to {target}.");
        }

        var key = (camera, stream, target);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_transcodes.TryGetValue(key, out Transcode? running))
            {
                if (ReferenceEquals(running.Source, source) && SegmentViews.SameFormat(running.Input, input) && running.TryLease() is { } lease)
                {
                    return lease;
                }

                // The camera's format changed, or the stream was made anew: the old transcode ends with its source's session,
                // and is no longer shared.
                _transcodes.Remove(key);
            }

            // From the start of what the hub keeps (its last 10 s), so a listener that starts in the backlog has its audio.
            AudioSubscription? feed = source.Subscribe(DateTimeOffset.UnixEpoch);
            if (feed is null)
            {
                return null;
            }

            TranscodingPipe pipe;
            try
            {
                pipe = new TranscodingPipe(feed.Format, _newEncoder);
            }
            catch
            {
                feed.Dispose();
                throw;
            }

            var transcode = new Transcode(this, key, source, feed, pipe);
            _transcodes[key] = transcode;
            IAudioPipeLease first = transcode.TryLease()!;
            _running.Add(1);
            string streamName = Name(stream);
            TranscodeStarted(_logger, camera, streamName, pipe.Input.Codec, target, "a listener came");
            transcode.Start();
            return first;
        }
    }

    /// <summary>Stops every transcode; their listeners end as <see cref="LiveEnd.Closed"/>.</summary>
    public void Dispose()
    {
        List<Transcode> all;
        lock (_gate)
        {
            _disposed = true;
            all = [.. _transcodes.Values];
            _transcodes.Clear();
        }

        foreach (Transcode transcode in all)
        {
            transcode.Stop("the media core stops");
        }
    }

    private static string Name(StreamRole stream) => stream == StreamRole.Sub ? "sub" : "main";

    /// <summary>Takes the transcode out of the registry, if it is still the one there.</summary>
    private void Forget(Transcode transcode)
    {
        lock (_gate)
        {
            if (_transcodes.TryGetValue(transcode.Key, out Transcode? current) && ReferenceEquals(current, transcode))
            {
                _transcodes.Remove(transcode.Key);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Audio transcode of {Camera} {Stream} from {Codec} to {Target} started: {Reason}")]
    private static partial void TranscodeStarted(ILogger logger, string camera, string stream, string codec, string target, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Audio transcode of {Camera} {Stream} from {Codec} to {Target} stopped: {Reason}")]
    private static partial void TranscodeStopped(ILogger logger, string camera, string stream, string codec, string target, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Audio transcode of {Camera} {Stream} from {Codec} to {Target} stopped: {Reason}")]
    private static partial void TranscodeFailed(ILogger logger, Exception error, string camera, string stream, string codec, string target, string reason);

    /// <summary>One running transcode: its feed from the stream, its pipe, its own hub, and the leases on it.</summary>
    private sealed class Transcode : IDisposable
    {
        private readonly AudioTranscodes _owner;
        private readonly AudioSubscription _feed;
        private readonly TranscodingPipe _pipe;
        private readonly AudioHub _output = new(budget: null);
        private readonly CancellationTokenSource _stopping = new();
        private readonly TaskCompletionSource _primed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private Task _run = Task.CompletedTask;
        private ITimer? _idle;
        private readonly long _startedAt;
        private int _leases;
        private bool _ended;
        private string? _stopReason;
        private long _encodeTicks;
        private long _bytesMade;
        private long _samplesMade;

        public Transcode(AudioTranscodes owner, (string Camera, StreamRole Stream, string Target) key, AudioHub source, AudioSubscription feed, TranscodingPipe pipe)
        {
            Source = source;
            _owner = owner;
            Key = key;
            _feed = feed;
            _pipe = pipe;
            Input = feed.Format;
            _startedAt = owner._time.GetTimestamp();
            _output.BeginSession(pipe.Output);
        }

        /// <summary>What it made and cost up to <paramref name="now"/> (a timestamp of the owner's clock), and its listeners.</summary>
        public AudioTranscodeStats Read(long now)
        {
            int listeners;
            lock (_gate)
            {
                listeners = _leases;
            }

            long bytes = Interlocked.Read(ref _bytesMade);
            long samples = Interlocked.Read(ref _samplesMade);
            AudioFormat output = Output;
            double? bitsPerSecond = samples > 0 && output.SampleRate > 0 ? bytes * 8.0 * output.SampleRate / samples : null;
            return new AudioTranscodeStats(
                Key.Target,
                output.SampleRate,
                output.Channels,
                bitsPerSecond,
                listeners,
                TimeSpan.FromTicks(Interlocked.Read(ref _encodeTicks)),
                _owner._time.GetElapsedTime(_startedAt, now));
        }

        public (string Camera, StreamRole Stream, string Target) Key { get; }

        /// <summary>The stream's audio hub it listens to.</summary>
        public AudioHub Source { get; }

        public AudioFormat Input { get; }

        public AudioFormat Output => _pipe.Output;

        /// <summary>Ends when the transcode has stopped and let go of everything.</summary>
        public Task Completion => _run;

        public void Start() => _run = Task.Run(RunAsync);

        /// <summary>A new lease, or null once the transcode has ended or is stopping.</summary>
        public Lease? TryLease()
        {
            lock (_gate)
            {
                if (_ended)
                {
                    return null;
                }

                _leases++;
                _idle?.Dispose();
                _idle = null;
                return new Lease(this);
            }
        }

        public void Release()
        {
            lock (_gate)
            {
                if (--_leases > 0 || _ended)
                {
                    return;
                }

                _idle?.Dispose();
                _idle = _owner._time.CreateTimer(_ => StopIfIdle(), null, StopAfterLastListener, Timeout.InfiniteTimeSpan);
            }
        }

        public void Stop(string reason) => Stop(reason, onlyIfIdle: false);

        /// <summary>
        /// Ends the transcode. With <paramref name="onlyIfIdle"/>, only while no lease holds it: the count is checked and the
        /// transcode ended under one lock, so a lease taken just before the stop keeps it running, and one taken after finds it ended.
        /// </summary>
        private void Stop(string reason, bool onlyIfIdle)
        {
            lock (_gate)
            {
                if (_ended || (onlyIfIdle && _leases > 0))
                {
                    return;
                }

                _ended = true;
                _stopReason = reason;
                _idle?.Dispose();
                _idle = null;
            }

            _owner.Forget(this);
            try
            {
                _stopping.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It ended on its own meanwhile.
            }
        }

        private void StopIfIdle() => Stop($"no listener for {StopAfterLastListener.TotalSeconds:0} s", onlyIfIdle: true);

        private async Task RunAsync()
        {
            string reason;
            Exception? fault = null;
            LiveEnd end = LiveEnd.None;
            try
            {
                foreach (AudioUnit unit in _feed.Backlog)
                {
                    Encode(unit);
                }

                _feed.ReleaseBacklog();

                // The stream's backlog is in the output hub: a listener subscribes now and is handed it as its own backlog,
                // not as frames it would have to take within the hub's 2 s before being cut.
                _primed.TrySetResult();
                while (await _feed.Frames.WaitToReadAsync(_stopping.Token).ConfigureAwait(false))
                {
                    while (_feed.Frames.TryRead(out AudioUnit? unit))
                    {
                        _feed.Taken(unit);
                        Encode(unit);
                    }
                }

                end = _feed.End;
                reason = end switch
                {
                    LiveEnd.Restarted => "the stream's audio restarted",
                    LiveEnd.TooSlow => "it fell behind the stream",
                    _ => "the stream's audio ended",
                };
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                reason = _stopReason ?? "stopped";
            }
#pragma warning disable CA1031 // A transcode's fault ends its listeners and nothing else.
            catch (Exception error)
#pragma warning restore CA1031
            {
                fault = error;
                reason = "the transcode failed";
            }

            lock (_gate)
            {
                _ended = true;
                _idle?.Dispose();
                _idle = null;
            }

            _owner.Forget(this);
            _primed.TrySetResult();
            if (end == LiveEnd.Restarted)
            {
                // The listeners connect again, and find the stream's new session.
                _output.EndSession();
            }

            _output.Close();
            _feed.Dispose();
            _pipe.Dispose();
            Dispose();
            _owner._running.Add(-1);
            (string camera, StreamRole stream, string target) = Key;
            string streamName = Name(stream);
            if (fault is null)
            {
                TranscodeStopped(_owner._logger, camera, streamName, Input.Codec, target, reason);
            }
            else
            {
                TranscodeFailed(_owner._logger, fault, camera, streamName, Input.Codec, target, reason);
            }
        }

        private void Encode(AudioUnit unit)
        {
            long started = _owner._time.GetTimestamp();
            IReadOnlyList<AudioUnit> units = _pipe.Push(unit);
            TimeSpan took = _owner._time.GetElapsedTime(started);
            _owner._frameSeconds.Record(took.TotalSeconds);
            Interlocked.Add(ref _encodeTicks, took.Ticks);
            foreach (AudioUnit encoded in units)
            {
                Interlocked.Add(ref _bytesMade, encoded.Data.Length);
                Interlocked.Add(ref _samplesMade, encoded.Samples);
                _output.Publish(encoded);
            }
        }

        public async ValueTask<AudioSubscription?> SubscribeAsync(DateTimeOffset from, CancellationToken cancellationToken)
        {
            await _primed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return _output.Subscribe(from);
        }

        /// <summary>Called once, by the transcode's own task as it ends.</summary>
        public void Dispose() => _stopping.Dispose();
    }

    /// <summary>One listener's hold on a transcode.</summary>
    private sealed class Lease(Transcode transcode) : IAudioPipeLease
    {
        private int _disposed;

        public IAudioPipe Pipe { get; } = new PassThroughAudioPipe(transcode.Output);

        public Task Completion => transcode.Completion;

        public ValueTask<AudioSubscription?> SubscribeAsync(DateTimeOffset from, CancellationToken cancellationToken = default) => transcode.SubscribeAsync(from, cancellationToken);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                transcode.Release();
            }
        }
    }
}

/// <summary>
/// One running transcode, for the stats overlay: its target (an MSE codec string) and the format it makes, the bits per
/// second it made since it started (null before its first frame), the listeners that hold it (0 while it waits to stop),
/// the time its encoder took and how long it has run, both since it started.
/// </summary>
public sealed record AudioTranscodeStats(string Target, int SampleRate, int Channels, double? BitsPerSecond, int Listeners, TimeSpan Cpu, TimeSpan Running);

/// <summary>
/// A listener's hold on a shared live transcode (<see cref="AudioTranscodes.Acquire"/>): its place in the transcoded
/// audio, and the pipe the session sends it through. Disposing it lets go of the transcode.
/// </summary>
public interface IAudioPipeLease : IDisposable
{
    /// <summary>The pipe for <see cref="AudioSession"/>: the transcoded audio as it is, and its codec's silence.</summary>
    IAudioPipe Pipe { get; }

    /// <summary>Ends when the transcode has stopped, for whatever reason.</summary>
    Task Completion { get; }

    /// <summary>
    /// The listener's place in the transcoded audio from <paramref name="from"/>, once the transcode has made the stream's
    /// backlog (so the listener is handed it as its backlog); null when the transcode has ended or has no room.
    /// </summary>
    ValueTask<AudioSubscription?> SubscribeAsync(DateTimeOffset from, CancellationToken cancellationToken = default);
}
