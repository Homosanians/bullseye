using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Feed;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// One camera's decode stage: it reads the camera's <see cref="IAnalysisFeed"/> on a thread of its own and hands each decoded frame
/// on. A new format flushes the decoder and opens it again. One decoder per camera. Task 10a puts motion and the detector's slot
/// behind <c>onFrame</c>.
/// </summary>
/// <remarks>
/// <para>
/// The thread is the camera's own, never the thread pool's, so decoding and what <c>onFrame</c> does cannot starve the feed's
/// read loop. A camera that is slow here only fills its own channel, and the feed client drops that camera's packets.
/// </para>
/// <para>
/// The thread owns the decoder: it disposes of it when it ends. An exception from the decoder or from <c>onFrame</c> ends this
/// camera's decoding only, with one log line; the other cameras and the process go on.
/// </para>
/// </remarks>
public sealed class CameraDecoding : IDisposable
{
    private readonly IAnalysisFeed _feed;
    private static readonly TimeSpan ErrorLogEvery = TimeSpan.FromMinutes(1);

    private IDecoder _decoder;
    private IDecoder? _replacement;
    private StreamFormat? _format;
    private string? _lastError;
    private long _lastErrorLog = long.MinValue;
    private int _analysisWidth;
    private int _openedWidth;
    private readonly DecoderMetrics _metrics;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Action<DecodedFrame> _onFrame;
    private readonly Action<string>? _onEnded;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private Thread? _thread;
    private bool _open;
    private bool _disposed;
    private long _failures;
    private double _decodeMs;

    /// <param name="decoder">The camera's decoder; this stage owns it and disposes of it.</param>
    /// <param name="onFrame">Called on the camera's thread with each frame, which is valid until the call returns.</param>
    /// <param name="onEnded">Called on the camera's thread when the media core ends the camera's feed, with its reason.</param>
    /// <param name="initialFormat">The format in force on the feed already (a camera started again on its feed): opened first, since the feed sends it only once.</param>
    public CameraDecoding(IAnalysisFeed feed, IDecoder decoder, int analysisWidth, DecoderMetrics metrics, TimeProvider time, ILogger logger, Action<DecodedFrame> onFrame, Action<string>? onEnded = null, StreamFormat? initialFormat = null)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(onFrame);
        _feed = feed;
        _decoder = decoder;
        _analysisWidth = analysisWidth;
        _metrics = metrics;
        _time = time;
        _logger = logger;
        _onFrame = onFrame;
        _onEnded = onEnded;
        _format = initialFormat;
    }

    /// <summary>Formats opened so far: the first, and one per new format.</summary>
    public int Opens { get; private set; }

    /// <summary>The camera's decoding ended on an exception (logged); it does not start again by itself.</summary>
    public bool Failed { get; private set; }

    /// <summary>The decoder's last error, kept from the unit it failed on (Task 8's N3); null before any.</summary>
    public string? LastDecoderError => Volatile.Read(ref _lastError);

    /// <summary>The format in force on the feed, for a stage started again on it; null before the first.</summary>
    public StreamFormat? Format => Volatile.Read(ref _format);

    /// <summary>
    /// The model's input width changed (a model switch): the camera's thread opens the decoder again at it before its next item,
    /// from the next keyframe. A stream narrower than it stays at its own width.
    /// </summary>
    public void SetAnalysisWidth(int width)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        Volatile.Write(ref _analysisWidth, width);
    }

    /// <summary>
    /// A new decoder for the camera (another <c>analysis.hw_decode</c>): the camera's thread takes it before its next item, opens it
    /// with the format in force, and disposes of the old one. The feed and its one reader stay as they are.
    /// </summary>
    public void ReplaceDecoder(IDecoder decoder)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        lock (_gate)
        {
            if (_disposed)
            {
                decoder.Dispose();
                return;
            }

            // Under the gate, so a Dispose begun later finds it after its join. If the run has already ended, nothing else takes
            // it: Dispose does. Exchange gives each decoder one owner.
            Interlocked.Exchange(ref _replacement, decoder)?.Dispose();
        }
    }

    /// <summary>The decode time per unit, a running average (one part in 16 for each new unit), in milliseconds.</summary>
    public double DecodeMsPerFrame => Volatile.Read(ref _decodeMs);

    /// <summary>Starts the camera's thread. A second call does nothing.</summary>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
            {
                return;
            }

            _thread = new Thread(Run) { IsBackground = true, Name = "decode " + _feed.CameraId };
            _thread.Start();
        }
    }

    /// <summary>
    /// Stops the thread and waits for it; the thread disposes of the decoder as it ends. Called from the camera's own thread (from
    /// <c>onFrame</c>), it only asks the thread to stop, which it does once the current frame's call returns.
    /// </summary>
    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            thread = _thread;
        }

        _stop.Cancel();
        if (thread is null)
        {
            // Never started: nothing else holds the decoder.
            _decoder.Dispose();
            Interlocked.Exchange(ref _replacement, null)?.Dispose();
            _stop.Dispose();
        }
        else if (thread != Thread.CurrentThread)
        {
            thread.Join();
            Interlocked.Exchange(ref _replacement, null)?.Dispose();
            _stop.Dispose();
        }

        // From the camera's own thread the token is still in use below this call; it is left to the collector.
    }

    private void Run()
    {
        IAsyncEnumerator<FeedItem> items = _feed.ReadAsync(_stop.Token).GetAsyncEnumerator(_stop.Token);
        try
        {
            if (_format is { } inForce)
            {
                Open(inForce);
            }

            // The camera's thread waits for its next item; the wait is the channel's, completed by the feed's read loop.
            while (items.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                Handle(items.Current);
                if (_stop.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Stopped.
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Failed = true;
            AiLog.DecodingFailed(_logger, _feed.CameraId, error.GetType().Name, error.Message);
        }
        finally
        {
            try
            {
                items.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                _decoder.Dispose();
                Interlocked.Exchange(ref _replacement, null)?.Dispose();
            }
        }
    }

    private void Handle(FeedItem item)
    {
        if (Interlocked.Exchange(ref _replacement, null) is { } next)
        {
            _decoder.Dispose();
            _decoder = next;
            _failures = next.Failures;
            _open = false;
            if (_format is { } current)
            {
                Open(current);
            }
        }
        else if (_open && _format is { } inForce && WidthFor(inForce) != _openedWidth)
        {
            _decoder.Flush();
            Open(inForce);
        }

        switch (item)
        {
            case FeedItem.Format format:
                if (_open)
                {
                    _decoder.Flush();
                }

                Volatile.Write(ref _format, format.Value);
                Open(format.Value);
                break;
            case FeedItem.Unit unit when _open:
                long start = _time.GetTimestamp();
                DecodedFrame? frame = _decoder.Decode(unit.Value);
                long failures = _decoder.Failures;
                TimeSpan elapsed = _time.GetElapsedTime(start);
                _metrics.Record(_feed.CameraId, elapsed, frame is not null, failures - _failures);
                Volatile.Write(ref _decodeMs, _decodeMs + ((elapsed.TotalMilliseconds - _decodeMs) / 16));
                if (failures > _failures && _decoder.LastError is { } error)
                {
                    Said(error, failures);
                }

                _failures = failures;
                if (frame is not null)
                {
                    _onFrame(frame);
                }

                break;
            case FeedItem.Ended ended:
                if (_open)
                {
                    _decoder.Flush();
                }

                _onEnded?.Invoke(ended.Reason);
                break;
        }
    }

    private void Open(StreamFormat format)
    {
        try
        {
            int width = WidthFor(format);
            _decoder.Open(format, width);
            _openedWidth = width;
            _open = true;
            Opens++;
        }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            _open = false;
            AiLog.DecoderOpenFailed(_logger, _feed.CameraId, format.Codec, error.Message);
        }
    }

    // The model's input width, never past the stream's own: a picture is scaled down to the model, never up.
    private int WidthFor(StreamFormat format) => Math.Min(Volatile.Read(ref _analysisWidth), format.Width);

    // Task 8's N3: the decoder's last error is kept for the status, and said at most once a minute per camera.
    private void Said(string error, long failures)
    {
        Volatile.Write(ref _lastError, error);
        long now = _time.GetTimestamp();
        if (_lastErrorLog == long.MinValue || _time.GetElapsedTime(_lastErrorLog, now) >= ErrorLogEvery)
        {
            _lastErrorLog = now;
            AiLog.DecoderUnitFailed(_logger, _feed.CameraId, failures, error);
        }
    }
}
