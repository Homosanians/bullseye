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

    private sealed class MemoryFeed(string cameraId) : IAnalysisFeed
    {
        private readonly Channel<FeedItem> _items = Channel.CreateUnbounded<FeedItem>();

        public string CameraId { get; } = cameraId;

        public void Write(FeedItem item) => _items.Writer.TryWrite(item);

        public async IAsyncEnumerable<FeedItem> ReadAsync([EnumeratorCancellation] CancellationToken cancellation)
        {
            await foreach (FeedItem item in _items.Reader.ReadAllAsync(cancellation))
            {
                yield return item;
            }
        }
    }
}
