using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Feed;

namespace Bullseye.Tests.Unit.Ai;

public sealed class PacketBufferTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static EncodedUnit Unit(ulong sequence, bool keyframe, int size = 100, bool broke = false)
    {
        byte[] bytes = new byte[size];
        bytes.AsSpan().Fill((byte)sequence);
        return new EncodedUnit(sequence, Start.AddMilliseconds(40 * (double)sequence), keyframe, broke, bytes);
    }

    /// <summary>
    /// Nothing allocated per packet: less than one byte a packet over the run. The smallest object is 24 bytes, so one
    /// allocation per packet, or per a few dozen packets, fails it. A few kilobytes once in a run do not: the runtime's own
    /// work on the test's thread (moving the loops to faster code, which a machine busy with the other tests in parallel
    /// can delay into the measured run) once put 6.5 KB there on the CI runner, a size none of the buffer's own
    /// allocations (a block of 64 KB or more, a grown list) has.
    /// </summary>
    private static void AssertNothingPerPacket(long allocated, int packets) => Assert.InRange(allocated, 0, packets - 1);

    /// <summary>Groups of <paramref name="group"/> packets, a keyframe first, numbered from 1.</summary>
    private static void Feed(PacketBuffer buffer, int groups, int group, int size = 100, ulong from = 1)
    {
        ulong n = from;
        for (int g = 0; g < groups; g++)
        {
            for (int i = 0; i < group; i++)
            {
                buffer.Add(Unit(n++, keyframe: i == 0, size));
            }
        }
    }

    [Fact]
    public void From_a_time_starts_at_the_newest_keyframe_at_or_before_it()
    {
        var buffer = new PacketBuffer();
        Feed(buffer, groups: 3, group: 10);

        // Keyframes at 1, 11 and 21; the buffer keeps the second-newest group on, 11 to 30.
        IReadOnlyList<EncodedUnit> seek = buffer.From(Start.AddMilliseconds(40 * 15));
        IReadOnlyList<EncodedUnit> onKey = buffer.From(Start.AddMilliseconds(40 * 21));
        IReadOnlyList<EncodedUnit> tooEarly = buffer.From(Start.AddMilliseconds(40 * 5));

        Assert.Equal([.. Enumerable.Range(11, 20).Select(n => (ulong)n)], seek.Select(unit => unit.Sequence));
        Assert.Equal(21ul, onKey[0].Sequence);
        Assert.Equal(30ul, onKey[^1].Sequence);
        Assert.Empty(tooEarly);
        Assert.Equal(21ul, buffer.FromNewestKeyframe()[0].Sequence);
        Assert.All(seek, unit => Assert.All(unit.AnnexB.ToArray(), b => Assert.Equal((byte)unit.Sequence, b)));
    }

    [Fact]
    public void Past_its_cap_the_buffer_drops_the_oldest_group_of_pictures()
    {
        var buffer = new PacketBuffer();

        // Two groups of 25 packets of 80 KiB: 4,000 KiB in all, under the cap.
        Feed(buffer, groups: 2, group: 25, size: 80 * 1024);
        Assert.Equal(50, buffer.Count);

        // A longer third group. The first group goes when the third starts (the second is then the second-newest); the second
        // goes once it and the third together pass the cap.
        for (ulong n = 51; n <= 80; n++)
        {
            buffer.Add(Unit(n, keyframe: n == 51, 80 * 1024));
            Assert.True(buffer.Bytes <= PacketBuffer.MaxBytes, $"{buffer.Bytes} bytes held after packet {n}");
            Assert.Equal(n < 77 ? (int)n - 25 : (int)n - 50, buffer.Count);
        }

        // The blocks follow the index: what was dropped is given back.
        Assert.True(buffer.BlockBytes < PacketBuffer.MaxBytes + (2 * PacketBuffer.BlockSize), $"{buffer.BlockBytes} bytes of blocks in use");

        IReadOnlyList<EncodedUnit> held = buffer.FromNewestKeyframe();
        Assert.Equal(51ul, held[0].Sequence);
        Assert.Equal(80ul, held[^1].Sequence);
        Assert.Equal(30, buffer.Count);
    }

    [Fact]
    public void The_buffer_always_starts_at_a_keyframe()
    {
        var buffer = new PacketBuffer();

        // Packets before a first keyframe are not indexed.
        buffer.Add(Unit(1, keyframe: false));
        buffer.Add(Unit(2, keyframe: false));
        Assert.Equal(0, buffer.Count);
        Assert.Empty(buffer.FromNewestKeyframe());

        Feed(buffer, groups: 2, group: 5, from: 3);
        Assert.True(buffer.From(DateTimeOffset.MaxValue)[0].Keyframe);

        // A loss inside a group: nothing is indexed until the next keyframe.
        buffer.Add(Unit(13, keyframe: false, broke: true));
        buffer.Add(Unit(14, keyframe: false));
        Assert.Equal(0, buffer.Count);
        buffer.Add(Unit(15, keyframe: true));
        Assert.Equal(15ul, buffer.From(DateTimeOffset.MaxValue)[0].Sequence);

        // One group alone past the cap goes whole, and the buffer waits for the next keyframe.
        buffer.Clear();
        for (ulong n = 20; n < 120; n++)
        {
            buffer.Add(Unit(n, keyframe: n == 20, 64 * 1024));
            Assert.True(buffer.Count == 0 || buffer.From(DateTimeOffset.MaxValue)[0].Keyframe);
        }

        Assert.True(buffer.Bytes <= PacketBuffer.MaxBytes);
        buffer.Add(Unit(120, keyframe: true));
        Assert.Equal(120ul, Assert.Single(buffer.FromNewestKeyframe()).Sequence);
    }

    [Fact]
    public void A_steady_stream_allocates_nothing_per_packet()
    {
        var buffer = new PacketBuffer();
        EncodedUnit[] units = [.. Enumerable.Range(1, 50).Select(n => Unit((ulong)n, keyframe: n % 25 == 1, n % 25 == 1 ? 30_000 : 2_000))];

        // Warm up: the blocks and the index reach their steady size.
        for (int round = 0; round < 20; round++)
        {
            foreach (EncodedUnit unit in units)
            {
                buffer.Add(unit);
            }
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int round = 0; round < 200; round++)
        {
            foreach (EncodedUnit unit in units)
            {
                buffer.Add(unit);
            }
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        AssertNothingPerPacket(allocated, 200 * units.Length);
    }

    [Fact]
    public void A_steady_stream_handed_on_and_released_allocates_nothing_per_packet()
    {
        var buffer = new PacketBuffer();
        EncodedUnit[] units = [.. Enumerable.Range(1, 50).Select(n => Unit((ulong)n, keyframe: n % 25 == 1, n % 25 == 1 ? 30_000 : 2_000))];
        void Round()
        {
            foreach (EncodedUnit unit in units)
            {
                PacketBuffer.Held held = buffer.Hold(unit, handOn: true);
                buffer.Release(held);
            }
        }

        for (int round = 0; round < 20; round++)
        {
            Round();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int round = 0; round < 200; round++)
        {
            Round();
        }

        AssertNothingPerPacket(GC.GetAllocatedBytesForCurrentThread() - before, 200 * units.Length);
    }

    [Fact]
    public void A_steady_stream_of_long_groups_allocates_nothing_per_packet()
    {
        // 8 s groups at 25 fps of a 1 Mbit/s sub stream: a keyframe of about 100 KB and 199 frames of about 4.5 KB, near 1 MB a
        // group, with sizes that change from group to group. The reader holds the newest 50 packets, as a channel does.
        var buffer = new PacketBuffer();
        var held = new Queue<PacketBuffer.Held>();
        ulong n = 0;
        var random = new Random(8);
        EncodedUnit[] keyframes = [.. Enumerable.Range(0, 7).Select(i => Unit(0, keyframe: true, 100_000 + random.Next(-4_000, 4_000)))];
        EncodedUnit[] frames = [.. Enumerable.Range(0, 37).Select(i => Unit(0, keyframe: false, 4_500 + random.Next(-1_500, 1_500)))];
        Assert.True(keyframes[0].AnnexB.Length + (199 * frames[0].AnnexB.Length) > 512 * 1024);
        void Group(int g)
        {
            for (int i = 0; i < 200; i++)
            {
                EncodedUnit unit = i == 0 ? keyframes[g % keyframes.Length] : frames[(g + i) % frames.Length];
                held.Enqueue(buffer.Hold(unit with { Sequence = ++n }, handOn: true));
                if (held.Count > 50)
                {
                    buffer.Release(held.Dequeue());
                }
            }
        }

        for (int g = 0; g < 20; g++)
        {
            Group(g);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int g = 20; g < 60; g++)
        {
            Group(g);
        }

        AssertNothingPerPacket(GC.GetAllocatedBytesForCurrentThread() - before, 40 * 200);
        Assert.True(buffer.Bytes <= PacketBuffer.MaxBytes);
    }

    [Fact]
    public void A_packet_handed_on_keeps_its_bytes_until_the_reader_releases_it()
    {
        var buffer = new PacketBuffer();
        PacketBuffer.Held first = buffer.Hold(Unit(1, keyframe: true, 40_000), handOn: true);

        // The index moves on far past the first packet, and the cap drops it many times over.
        for (ulong n = 2; n < 400; n++)
        {
            buffer.Add(Unit(n, keyframe: n % 10 == 1, 40_000));
        }

        Assert.All(first.Unit.AnnexB.ToArray(), b => Assert.Equal(1, b));
        Assert.True(buffer.BlockBytes < PacketBuffer.MaxBytes + (4 * PacketBuffer.BlockSize), $"{buffer.BlockBytes} bytes of blocks in use while one packet is held");

        // Once released, its block is reused.
        buffer.Release(first);
        for (ulong n = 400; n < 800; n++)
        {
            buffer.Add(Unit(n, keyframe: n % 10 == 1, 40_000));
        }

        Assert.Contains(first.Unit.AnnexB.ToArray(), b => b != 1);
    }

    [Fact]
    public void Units_from_a_seek_stay_valid_until_the_reader_releases_again()
    {
        var buffer = new PacketBuffer();
        Feed(buffer, groups: 2, group: 10, size: 40_000);
        IReadOnlyList<EncodedUnit> seek = buffer.From(Start.AddMilliseconds(40 * 5));
        Assert.Equal(1ul, seek[0].Sequence);

        // New groups push the seek's units out of the index.
        Feed(buffer, groups: 20, group: 10, size: 40_000, from: 21);

        Assert.All(seek, unit => Assert.All(unit.AnnexB.ToArray(), b => Assert.Equal((byte)unit.Sequence, b)));
    }
}
