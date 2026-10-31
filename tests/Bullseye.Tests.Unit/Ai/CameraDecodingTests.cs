using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Host;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Ai;

public sealed class CameraDecodingTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private readonly Meter _meter = new("Bullseye.Ai.Test." + Guid.NewGuid().ToString("N"));

    public void Dispose() => _meter.Dispose();

    private static StreamFormat Format(string codec) => new(codec, 640, 360, new byte[] { 1 }, [new byte[] { 0, 0, 0, 1, 0x67 }]);

    private static FeedItem.Unit Unit(ulong sequence, bool keyframe) => new(new EncodedUnit(sequence, Start.AddMilliseconds(40 * (double)sequence), keyframe, false, new byte[] { (byte)sequence }));

    [Fact]
    public void A_new_format_flushes_and_reopens_the_decoder_and_frames_go_on_with_their_times()
    {
        var feed = new MemoryFeed("cam1");
        var decoder = new FakeDecoder();
        var frames = new List<(DateTimeOffset At, int Width, int Height)>();
        using var done = new ManualResetEventSlim();
        using (var decoding = new CameraDecoding(feed, decoder, 320, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, frame =>
        {
            frames.Add((frame.At, frame.Width, frame.Height));
            if (frames.Count == 3)
            {
                done.Set();
            }
        }))
        {
            decoding.Start();
            feed.Write(new FeedItem.Format(Format(StreamFormat.H264)));
            feed.Write(Unit(1, keyframe: true));
            feed.Write(Unit(2, keyframe: false));
            feed.Write(new FeedItem.Format(Format(StreamFormat.H265)));
            feed.Write(Unit(3, keyframe: false));
            feed.Write(Unit(4, keyframe: true));
            Assert.True(done.Wait(TimeSpan.FromSeconds(10)), $"{frames.Count} frames");
            Assert.Equal(2, decoding.Opens);
        }

        Assert.Equal(["open h264", "decode 1", "decode 2", "flush", "open h265", "decode 3", "decode 4"], decoder.Calls);
        Assert.Equal([(Start.AddMilliseconds(40), 320, 180), (Start.AddMilliseconds(80), 320, 180), (Start.AddMilliseconds(160), 320, 180)], frames);
    }

    [Fact]
    public void Units_before_a_format_and_a_format_that_does_not_open_are_skipped()
    {
        var feed = new MemoryFeed("cam1");
        var decoder = new FakeDecoder();
        int frames = 0;
        using var done = new ManualResetEventSlim();
        using (var decoding = new CameraDecoding(feed, decoder, 320, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, _ =>
        {
            frames++;
            done.Set();
        }))
        {
            decoding.Start();
            feed.Write(Unit(1, keyframe: true));
            feed.Write(new FeedItem.Format(Format("av1")));
            feed.Write(Unit(2, keyframe: true));
            feed.Write(new FeedItem.Format(Format(StreamFormat.H264)));
            feed.Write(Unit(3, keyframe: true));
            Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
        }

        Assert.Equal(1, frames);
        Assert.Equal(["open h264", "decode 3"], decoder.Calls);
    }

    [Fact]
    public void An_exception_in_one_camera_ends_only_that_camera_s_decoding()
    {
        var broken = new MemoryFeed("cam1");
        var working = new MemoryFeed("cam2");
        var brokenDecoder = new FakeDecoder();
        int frames = 0;
        using var second = new ManualResetEventSlim();
        using var failing = new CameraDecoding(broken, brokenDecoder, 320, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, _ => throw new InvalidOperationException("a stage behind onFrame failed"));
        using var going = new CameraDecoding(working, new FakeDecoder(), 320, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, _ =>
        {
            if (Interlocked.Increment(ref frames) == 2)
            {
                second.Set();
            }
        });
        failing.Start();
        going.Start();

        broken.Write(new FeedItem.Format(Format(StreamFormat.H264)));
        broken.Write(Unit(1, keyframe: true));
        working.Write(new FeedItem.Format(Format(StreamFormat.H264)));
        working.Write(Unit(1, keyframe: true));
        Assert.True(SpinWait.SpinUntil(() => failing.Failed, TimeSpan.FromSeconds(10)), "the failing camera did not stop");
        working.Write(Unit(2, keyframe: false));

        Assert.True(second.Wait(TimeSpan.FromSeconds(10)), $"{frames} frames on the other camera");
        Assert.False(going.Failed);
    }

    [Fact]
    public void Disposing_from_the_camera_s_own_thread_stops_it_after_the_frame_and_a_second_start_does_nothing()
    {
        var feed = new MemoryFeed("cam1");
        var decoder = new FakeDecoder();
        CameraDecoding? decoding = null;
        int frames = 0;
        using var stopped = new ManualResetEventSlim();
        decoding = new CameraDecoding(feed, decoder, 320, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, _ =>
        {
            frames++;
            decoding!.Dispose();
            stopped.Set();
        });
        decoding.Start();
        decoding.Start();

        feed.Write(new FeedItem.Format(Format(StreamFormat.H264)));
        feed.Write(Unit(1, keyframe: true));
        feed.Write(Unit(2, keyframe: false));
        Assert.True(stopped.Wait(TimeSpan.FromSeconds(10)));

        // The thread ends after the frame that disposed it, and disposes of the decoder itself.
        Assert.True(SpinWait.SpinUntil(() => decoder.Calls.Count > 0 && Disposed(decoder), TimeSpan.FromSeconds(10)));
        Assert.Equal(1, frames);
        Assert.False(decoding.Failed);
    }

    [Fact]
    public void A_unit_the_decoder_refuses_is_counted_in_the_metrics()
    {
        var feed = new MemoryFeed("cam1");
        long failures = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == _meter && instrument.Name == "bullseye.ai.decode.failures")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref failures, value));
        listener.Start();
        using var done = new ManualResetEventSlim();
        using (var decoding = new CameraDecoding(feed, new FakeDecoder(), 320, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, _ => done.Set()))
        {
            decoding.Start();
            feed.Write(new FeedItem.Format(Format(StreamFormat.H264)));
            feed.Write(new FeedItem.Unit(new EncodedUnit(1, Start, true, false, ReadOnlyMemory<byte>.Empty)));
            feed.Write(Unit(2, keyframe: true));
            Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
        }

        Assert.Equal(1, Interlocked.Read(ref failures));
    }

    private static bool Disposed(FakeDecoder decoder)
    {
        try
        {
            _ = decoder.Decode(new EncodedUnit(99, Start, true, false, new byte[] { 1 }));
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    [Fact]
    public void A_stream_narrower_than_the_analysis_width_is_not_scaled_up()
    {
        var feed = new MemoryFeed("cam1");
        var decoder = new FakeDecoder();
        int width = 0;
        using var done = new ManualResetEventSlim();
        using (var decoding = new CameraDecoding(feed, decoder, 1280, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, frame =>
        {
            width = frame.Width;
            done.Set();
        }))
        {
            decoding.Start();

            // The model takes 1280 px; the stream is 640 wide, and is analysed at its own width.
            feed.Write(new FeedItem.Format(Format(StreamFormat.H264)));
            feed.Write(Unit(1, keyframe: true));
            Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
        }

        Assert.Equal(640, width);
    }

    [Fact]
    public void A_replacement_decoder_given_after_the_run_ended_is_disposed_once()
    {
        var feed = new MemoryFeed("cam1");
        var first = new FakeDecoder();
        var second = new FakeDecoder();
        var decoding = new CameraDecoding(feed, first, 320, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, _ => { });
        decoding.Start();
        feed.Complete();

        // The run has ended (it disposed its decoder); a hw_decode push still hands over a new one.
        Assert.True(SpinWait.SpinUntil(() => first.Disposals == 1, TimeSpan.FromSeconds(10)));
        decoding.ReplaceDecoder(second);
        decoding.Dispose();

        Assert.Equal(1, first.Disposals);
        Assert.Equal(1, second.Disposals);
    }

    [Fact]
    public void A_decoder_error_is_kept_and_said_with_its_camera_at_most_once_a_minute()
    {
        var feed = new MemoryFeed("cam1");
        var decoder = new FakeDecoder();
        using var logs = new ControlHost.CapturedLogs();
        int frames = 0;
        using var done = new ManualResetEventSlim();
        using (var decoding = new CameraDecoding(feed, decoder, 320, new DecoderMetrics(_meter), TimeProvider.System, logs.CreateLogger("test"), _ =>
        {
            if (++frames == 2)
            {
                done.Set();
            }
        }))
        {
            decoding.Start();
            feed.Write(new FeedItem.Format(Format(StreamFormat.H264)));
            feed.Write(Unit(1, keyframe: true));
            feed.Write(new FeedItem.Unit(new EncodedUnit(2, Start, false, false, ReadOnlyMemory<byte>.Empty)));
            feed.Write(new FeedItem.Unit(new EncodedUnit(3, Start, true, false, ReadOnlyMemory<byte>.Empty)));
            feed.Write(Unit(4, keyframe: true));
            Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
            Assert.Contains("unit 3", decoding.LastDecoderError, StringComparison.Ordinal);
        }

        ControlHost.CapturedLogs.Line said = Assert.Single(logs.Lines, l => l.Message.Contains("decode", StringComparison.OrdinalIgnoreCase) && l.Values.Contains("Camera=cam1"));
        Assert.Contains(said.Values, v => v.Contains("unit 2", StringComparison.Ordinal));
    }

    private sealed class MemoryFeed(string cameraId) : IAnalysisFeed
    {
        private readonly Channel<FeedItem> _items = Channel.CreateUnbounded<FeedItem>();

        public string CameraId { get; } = cameraId;

        public void Write(FeedItem item) => _items.Writer.TryWrite(item);

        public void Complete() => _items.Writer.TryComplete();

        public async IAsyncEnumerable<FeedItem> ReadAsync([EnumeratorCancellation] CancellationToken cancellation)
        {
            await foreach (FeedItem item in _items.Reader.ReadAllAsync(cancellation))
            {
                yield return item;
            }
        }
    }
}
