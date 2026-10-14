using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// Hands one stream's sessions and frames from its receive thread to the thread that writes.
/// The ingest driver's callbacks must return at once and must never throw (a callback that
/// throws ends the stream for good), so nothing here touches the store or the recorder on the
/// calling thread: each call queues a piece of work and returns.
/// <para>
/// The frames waiting to be written are capped in bytes. When the writer falls behind and the cap
/// is reached, frames are dropped and counted up to the next keyframe that fits, and the recorder
/// is told the stream broke there, so it starts a new segment and the hole shows in the gap
/// checker. A group of pictures is never thinned out: one missing frame would spoil the rest of it.
/// </para>
/// <para>
/// Threading: <see cref="BeginSession"/>, <see cref="Append"/> and <see cref="Complete"/> are called
/// from one thread at a time: the receive thread, or whoever changes or closes the stream, which
/// <see cref="StreamPipeline"/> keeps apart with a lock. The queued work runs on the writing thread.
/// The counters may be read from any thread.
/// </para>
/// </summary>
public sealed class RecordingFeed
{
    private readonly Func<Action, bool> _post;
    private readonly long _maxQueuedBytes;
    private readonly ILogger _logger;
    private readonly string _camera;
    private readonly string _stream;
    private bool _dropping;
    private long _queuedBytes;
    private long _framesDropped;
    private long _faults;

    /// <param name="recorder">The stream's recorder. Only the queued work touches it.</param>
    /// <param name="post">Queues work for the writing thread; false when that thread takes no more.</param>
    /// <param name="maxQueuedBytes">The most frame bytes that may wait for the writing thread.</param>
    /// <param name="logger">Lines about this stream.</param>
    public RecordingFeed(StreamRecorder recorder, Func<Action, bool> post, long maxQueuedBytes, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxQueuedBytes);
        Recorder = recorder;
        _post = post;
        _maxQueuedBytes = maxQueuedBytes;
        _logger = logger;
        _camera = recorder.CameraId;
        _stream = recorder.Stream == StreamRole.Main ? "main" : "sub";
    }

    public StreamRecorder Recorder { get; }

    /// <summary>Bytes of frames queued and not written yet.</summary>
    public long QueuedBytes => Interlocked.Read(ref _queuedBytes);

    /// <summary>Frames that never got into the recorder: the writer was behind or had stopped, or the recorder threw while taking one.</summary>
    public long FramesDropped => Interlocked.Read(ref _framesDropped);

    /// <summary>How many times the recorder threw something that was not a storage failure.</summary>
    public long Faults => Interlocked.Read(ref _faults);

    /// <summary>A new ingest session begins: the recorder ends its segment and waits for the session's keyframe.</summary>
    public void BeginSession(VideoCodec codec) => _post(() => Guarded(() => Recorder.BeginSession(codec), framesInHand: 0));

    public void Append(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        int bytes = unit.Data.Length;
        bool fits = Interlocked.Read(ref _queuedBytes) + bytes <= _maxQueuedBytes;
        if (_dropping)
        {
            if (!unit.IsKeyframe || !fits)
            {
                Interlocked.Increment(ref _framesDropped);
                return;
            }

            // Frames are missing before this keyframe: the recorder must not join it to what it has.
            // The session itself goes on, so the recorder keeps its parameter sets and its pace.
            _dropping = false;
            _post(() => Guarded(Recorder.FramesLost, framesInHand: 0));
        }
        else if (!fits)
        {
            _dropping = true;
            Interlocked.Increment(ref _framesDropped);
            HostLog.WriterBehind(_logger, _camera, _stream, _maxQueuedBytes);
            return;
        }

        Interlocked.Add(ref _queuedBytes, bytes);
        bool queued = _post(() =>
        {
            try
            {
                Guarded(() => Recorder.Append(unit), framesInHand: 1);
            }
            finally
            {
                Interlocked.Add(ref _queuedBytes, -bytes);
            }
        });

        if (!queued)
        {
            Interlocked.Add(ref _queuedBytes, -bytes);
            Interlocked.Increment(ref _framesDropped);
        }
    }

    /// <summary>The stream stops, for good or until the camera is back: the recorder writes what it holds and completes its segment.</summary>
    public void Complete() => _post(() => Guarded(Recorder.Complete, framesInHand: 0));

    /// <param name="work">What to do with the recorder.</param>
    /// <param name="framesInHand">How many frames the work is handing to the recorder; they are counted as dropped when it throws.</param>
    private void Guarded(Action work, int framesInHand)
    {
        try
        {
            work();
        }
#pragma warning disable CA1031 // A bug in recording one stream must cost that stream a segment, not stop the writing thread.
        catch (Exception error)
#pragma warning restore CA1031
        {
            // The recorder counted the frames it held; the one it was being given never got in.
            Interlocked.Add(ref _framesDropped, framesInHand);
            long faults = Interlocked.Increment(ref _faults);
            if (faults == 1 || faults % 1000 == 0)
            {
                HostLog.RecorderFault(_logger, error, _camera, _stream, faults);
            }

            Reset();
        }
    }

    /// <summary>After a fault the recorder may hold half of something; starting over at the next keyframe is always sound.</summary>
    private void Reset()
    {
        try
        {
            Recorder.FramesLost();
        }
#pragma warning disable CA1031 // Already reported once above; the next keyframe tries again.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
