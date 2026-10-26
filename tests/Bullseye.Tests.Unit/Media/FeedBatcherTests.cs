using Bullseye.Media.Host;
using Google.Protobuf;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Media;

public class FeedBatcherTests
{
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 26, 8, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Packets_of_several_cameras_go_into_one_batch_in_order_per_camera()
    {
        var batcher = new FeedBatcher(_time);
        Lane gate = new Lane("gate").Packets(1, 10, size: 100);
        Lane yard = new Lane("yard").Packets(1, 10, size: 100);

        batcher.Fill([gate, yard]);
        Wire.FeedBatch batch = batcher.Take(out IReadOnlyList<(FeedLane Lane, FeedItem Item)> taken)!;

        Assert.Equal(20, batch.Packets.Count);
        Assert.Equal(20, taken.Count);
        foreach (string camera in (string[])["gate", "yard"])
        {
            Assert.Equal([.. Enumerable.Range(1, 10).Select(n => (ulong)n)], batch.Packets.Where(packet => packet.CameraId == camera).Select(packet => packet.Sequence));
        }

        // Taken in turns, not one camera whole and then the other: the second camera's first packet is among the first few.
        Assert.Contains(batch.Packets.Take(FeedBatcher.ItemsPerTurn + 1), packet => packet.CameraId == "yard");
        Assert.True(batcher.IsEmpty);
    }

    [Fact]
    public void A_batch_is_flushed_after_fifteen_milliseconds_or_at_its_size_limit()
    {
        var batcher = new FeedBatcher(_time);
        Assert.False(batcher.IsDue);

        batcher.Fill([new Lane("gate").Packets(1, 1, size: 1000)]);
        Assert.False(batcher.IsDue);
        _time.Advance(TimeSpan.FromMilliseconds(14));
        Assert.False(batcher.IsDue);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(batcher.IsDue);
        Assert.Equal(15, FeedBatcher.FlushInterval.TotalMilliseconds);
        Assert.Single(batcher.Take(out _)!.Packets);

        // 300 packets of 1 KiB: the batch stops taking at 256 KiB and is due at once; the rest wait in the lane.
        Lane big = new Lane("gate").Packets(2, 301, size: 1024);
        batcher.Fill([big]);
        Assert.True(batcher.IsFull);
        Assert.True(batcher.IsDue);
        Wire.FeedBatch full = batcher.Take(out _)!;
        Assert.Equal(FeedBatcher.MaxBytes / 1024, full.Packets.Count);
        Assert.Equal(300 - full.Packets.Count, big.Left);
    }

    [Fact]
    public void A_codec_change_is_sent_before_the_first_packet_of_the_new_configuration()
    {
        var batcher = new FeedBatcher(_time);
        Lane gate = new Lane("gate").Codec(from: 1).Packets(1, 3, size: 10).Codec(from: 4).Packets(4, 6, size: 10);

        batcher.Fill([gate]);
        Wire.FeedBatch first = batcher.Take(out _)!;
        batcher.Fill([gate]);
        Wire.FeedBatch second = batcher.Take(out _)!;

        // Each batch holds the codec its packets decode with, and no packet of the camera under another one.
        Assert.Equal([1UL], first.Codecs.Select(codec => codec.FromSequence));
        Assert.Equal([1UL, 2, 3], first.Packets.Select(packet => packet.Sequence));
        Assert.Equal([4UL], second.Codecs.Select(codec => codec.FromSequence));
        Assert.Equal([4UL, 5, 6], second.Packets.Select(packet => packet.Sequence));
    }

    [Fact]
    public void An_end_from_no_lane_goes_into_the_next_batch()
    {
        var batcher = new FeedBatcher(_time);

        batcher.Add(new Wire.FeedEnded { CameraId = "gate", Reason = "refused" });

        Assert.Equal("refused", Assert.Single(batcher.Take(out _)!.Ended).Reason);
        Assert.Null(batcher.Take(out _));
    }

    /// <summary>A camera's lane over a list of items made up front.</summary>
    private sealed class Lane(string camera) : FeedLane
    {
        private readonly Queue<FeedItem> _items = new();

        public override string CameraId => camera;

        public int Left => _items.Count;

        public Lane Packets(int from, int to, int size)
        {
            for (int sequence = from; sequence <= to; sequence++)
            {
                _items.Enqueue(new FeedItem { Packet = new Wire.FeedPacket { CameraId = camera, Sequence = (ulong)sequence, Data = ByteString.CopyFrom(new byte[size]) } });
            }

            return this;
        }

        public Lane Codec(int from)
        {
            _items.Enqueue(new FeedItem { Codec = new Wire.FeedCodec { CameraId = camera, Codec = "h264", FromSequence = (ulong)from } });
            return this;
        }

        public override bool TryPeek(out FeedItem item) => _items.TryPeek(out item!);

        public override void Advance() => _items.Dequeue();
    }
}
