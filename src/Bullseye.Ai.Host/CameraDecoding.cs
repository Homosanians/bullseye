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
/// The thread is the camera's own, never the thread pool's, so decoding and what <c>onFrame</c> does cannot starve the feed's
/// read loop. A camera that is slow here only fills its own channel, and the feed client drops that camera's packets.
/// </remarks>
public sealed class CameraDecoding : IDisposable
{
    private readonly IAnalysisFeed _feed;
    private readonly IDecoder _decoder;
    private readonly int _analysisWidth;
    private readonly DecoderMetrics _metrics;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Action<DecodedFrame> _onFrame;
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    private bool _open;

    /// <param name="decoder">The camera's decoder; this stage owns it and disposes of it.</param>
    /// <param name="onFrame">Called on the camera's thread with each frame, which is valid until the call returns.</param>
    public CameraDecoding(IAnalysisFeed feed, IDecoder decoder, int analysisWidth, DecoderMetrics metrics, TimeProvider time, ILogger logger, Action<DecodedFrame> onFrame)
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
    }

    /// <summary>Formats opened so far: the first, and one per new format.</summary>
    public int Opens { get; private set; }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_stop.IsCancellationRequested, this);
        _thread ??= new Thread(Run) { IsBackground = true, Name = "decode " + _feed.CameraId };
        _thread.Start();
    }

    /// <summary>Stops the thread and waits for it, then disposes of the decoder.</summary>
    public void Dispose()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        _stop.Cancel();
        if (_thread is not null && _thread != Thread.CurrentThread)
        {
            _thread.Join();
        }

        _decoder.Dispose();
        _stop.Dispose();
    }

    private void Run()
    {
        IAsyncEnumerator<FeedItem> items = _feed.ReadAsync(_stop.Token).GetAsyncEnumerator(_stop.Token);
        try
        {
            // The camera's thread waits for its next item; the wait is the channel's, completed by the feed's read loop.
            while (items.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                Handle(items.Current);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        finally
        {
            items.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private void Handle(FeedItem item)
    {
        switch (item)
        {
            case FeedItem.Format format:
                if (_open)
                {
                    _decoder.Flush();
                }

                try
                {
                    _decoder.Open(format.Value, _analysisWidth);
                    _open = true;
                    Opens++;
                }
                catch (Exception error) when (error is NotSupportedException or InvalidOperationException or ArgumentException)
                {
                    _open = false;
                    AiLog.DecoderOpenFailed(_logger, _feed.CameraId, format.Value.Codec, error.Message);
                }

                break;
            case FeedItem.Unit unit when _open:
                long start = _time.GetTimestamp();
                DecodedFrame? frame = _decoder.Decode(unit.Value);
                _metrics.Record(_feed.CameraId, _time.GetElapsedTime(start), frame is not null);
                if (frame is not null)
                {
                    _onFrame(frame);
                }

                break;
            case FeedItem.Ended when _open:
                _decoder.Flush();
                break;
        }
    }
}
