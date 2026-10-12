using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using static Bullseye.Tests.Unit.Ingest.VideoPayloads;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// The memory a depacketizer holds besides the bytes: one list entry per unit. A flood of
/// the smallest units stays far under the byte cap, so the units are counted too.
/// </summary>
public sealed class VideoDepacketizerBoundsTests
{
    private const int EightMegabytes = 8 * 1024 * 1024;
    private static readonly int Limit = VideoDepacketizer.UnitLimitFor(EightMegabytes);

    /// <summary>
    /// A run that has had its first frame. The floods here are of units too short to say that
    /// they begin a picture, and the first access unit of a session is held to that.
    /// </summary>
    private static DepacketizerRun Started(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec, EightMegabytes) { MeasureOnly = true };
        run.Push(0, marker: true, Nal(codec, Slice, 0x80));
        return run;
    }

    [Fact]
    public void The_unit_limit_is_one_unit_per_kibibyte_of_cap_and_never_under_4096()
    {
        Assert.Equal(4096, VideoDepacketizer.UnitLimitFor(1));
        Assert.Equal(4096, VideoDepacketizer.UnitLimitFor(4 * 1024 * 1024));
        Assert.Equal(8192, VideoDepacketizer.UnitLimitFor(EightMegabytes));
        Assert.Equal(65_536, VideoDepacketizer.UnitLimitFor(64 * 1024 * 1024));
        Assert.Equal(8192, VideoDepacketizer.Create(VideoCodec.H264, false, EightMegabytes, (_, _) => { }).MaxUnits);
        Assert.Equal(4096, VideoDepacketizer.Create(VideoCodec.H265, false, 4000, (_, _) => { }).MaxUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_frame_of_packet_sized_slices_just_under_the_default_cap_is_delivered(VideoCodec codec)
    {
        int cap = new RtspStreamOptions { CameraId = "sim", Role = StreamRole.Main, Address = new Uri("rtsp://camera.test/stream") }.MaxFrameBytes;
        var run = new DepacketizerRun(codec, cap) { MeasureOnly = true };
        byte[] slice = Nal(codec, KeySlice(codec), FirstSlice(1400 - Nal(codec, KeySlice(codec)).Length));
        int slices = cap / slice.Length;

        // An encoder that cuts its slices to fit a packet: the most units a real frame has for its bytes.
        for (int i = 0; i < slices; i++)
        {
            run.Push(1000, marker: i == slices - 1, slice);
        }

        Assert.Equal(EightMegabytes, cap);
        Assert.Equal(5991, slices);
        Assert.Equal(1, run.Depacketizer.CompletedAccessUnits);
        Assert.Equal(slices, run.MostUnitsDelivered);
        Assert.Equal((long)slices * slice.Length, run.LargestDelivered);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);

        // One more slice passes the byte cap, and that is what the frame is thrown away for.
        for (int i = 0; i <= slices; i++)
        {
            run.Push(4600, marker: i == slices, slice);
        }

        Assert.Equal(AccessUnitDiscard.TooLarge, run.Depacketizer.LastDiscard);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_flood_of_the_smallest_units_is_cut_at_the_unit_limit_long_before_the_byte_cap(VideoCodec codec)
    {
        DepacketizerRun run = Started(codec);
        byte[] unit = SmallestSlice(codec);

        // One byte each for H.264, two for H.265, and never a marker or a new timestamp.
        for (int i = 0; i < 300_000; i++)
        {
            run.Push(1000, marker: false, unit);
        }

        Assert.Equal(1, run.Depacketizer.CompletedAccessUnits);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.TooManyUnits, run.Depacketizer.LastDiscard);
        Assert.Equal(0, run.Depacketizer.OversizedAccessUnits);
        Assert.Equal(300_000 - Limit - 1, run.Depacketizer.IgnoredPackets);
        Assert.Equal(Limit * unit.Length, run.MostHeld);
        Assert.InRange(run.MostUnitListCapacity, 1, Limit);
        Assert.InRange(run.MostCapacity, 1, 64 * 1024);

        // What the flood grew is given back when the access unit is thrown away.
        Assert.InRange(run.Depacketizer.UnitListCapacity, 0, VideoDepacketizer.UnitEntriesKept);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void The_smallest_units_packed_into_aggregation_packets_are_cut_at_the_same_limit(VideoCodec codec)
    {
        DepacketizerRun run = Started(codec);
        byte[] packet = Aggregate(codec, [.. Enumerable.Repeat(SmallestSlice(codec), 300)]);

        for (int i = 0; i < 1000; i++)
        {
            run.Push(1000, marker: i % 100 == 99, packet);
        }

        // Thirty thousand units between two markers, ten times over: none of it comes out.
        Assert.Equal(1, run.Depacketizer.CompletedAccessUnits);
        Assert.Equal(AccessUnitDiscard.TooManyUnits, run.Depacketizer.LastDiscard);
        Assert.InRange(run.MostUnitListCapacity, 1, Limit);
        Assert.InRange(run.MostHeld, 1, Limit * SmallestSlice(codec).Length);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void An_access_unit_of_exactly_the_unit_limit_passes_and_one_unit_more_does_not(VideoCodec codec)
    {
        DepacketizerRun run = Started(codec);
        byte[] unit = SmallestSlice(codec);

        for (int i = 0; i < Limit; i++)
        {
            run.Push(1000, marker: i == Limit - 1, unit);
        }

        Assert.Equal(2, run.Depacketizer.CompletedAccessUnits);
        Assert.Equal(Limit, run.MostUnitsDelivered);
        Assert.Equal(Limit * unit.Length, run.LargestDelivered);

        for (int i = 0; i <= Limit; i++)
        {
            run.Push(4600, marker: i == Limit, unit);
        }

        Assert.Equal(2, run.Depacketizer.CompletedAccessUnits);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.TooManyUnits, run.Depacketizer.LastDiscard);
        Assert.Equal(Limit, run.MostUnitListCapacity);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void The_frames_built_from_a_flood_of_the_smallest_slices_stay_small_under_the_default_cap(VideoCodec codec)
    {
        var time = new Bullseye.Tests.Unit.Media.ManualTimeProvider(new DateTimeOffset(2026, 10, 12, 8, 0, 0, TimeSpan.Zero));
        var builder = new VideoAccessUnitBuilder(codec, new StreamTimeline(new UnifiedClock(time)));
        int largestFrame = 0;
        int frames = 0;
        VideoDepacketizer depacketizer = VideoDepacketizer.Create(codec, false, EightMegabytes, (units, timestamp) =>
        {
            if (builder.Build(units, timestamp) is { } built)
            {
                frames++;
                largestFrame = Math.Max(largestFrame, built.Unit.Data.Length);
            }
        });
        byte[] slice = Nal(codec, KeySlice(codec));
        ushort sequence = 0;

        // The session's first frame has to say that it begins a picture; these slices are too short to.
        depacketizer.Push(sequence++, 999_999, true, Nal(codec, KeySlice(codec), 0x80));

        // A marker after as many units as the limit: the largest frames that still come out. Then after a thousand more.
        int tooMany = Limit + 1000;
        for (int i = 1; i <= 20 * Limit; i++)
        {
            depacketizer.Push(sequence++, (uint)((i - 1) / Limit), i % Limit == 0, slice);
        }

        for (int i = 1; i <= 20 * tooMany; i++)
        {
            depacketizer.Push(sequence++, (uint)(1000 + ((i - 1) / tooMany)), i % tooMany == 0, slice);
        }

        // Each unit costs its bytes and a start code; before the limit a frame like this was five times the cap.
        Assert.Equal(21, frames);
        Assert.Equal(Limit * (slice.Length + 4), largestFrame);
        Assert.Equal(20, depacketizer.DiscardedAccessUnits);
        Assert.InRange(depacketizer.UnitListCapacity, 0, Limit);
        Assert.InRange(depacketizer.BufferCapacity, 0, 64 * 1024);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_fragmented_unit_counts_towards_the_unit_limit_from_its_start(VideoCodec codec)
    {
        DepacketizerRun run = Started(codec);
        byte[] unit = SmallestSlice(codec);
        for (int i = 0; i < Limit; i++)
        {
            run.Push(1000, marker: false, unit);
        }

        run.Push(1000, marker: false, Fragment(codec, StartBit, Slice, 1));
        Assert.Equal(AccessUnitDiscard.TooManyUnits, run.Depacketizer.LastDiscard);
        Assert.Equal(0, run.Depacketizer.HeldBytes);

        run.Push(1000, marker: true, Fragment(codec, EndBit, Slice, 2));
        Assert.Equal(1, run.Depacketizer.CompletedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void The_lists_grown_by_one_unusual_access_unit_are_cut_back_by_the_ordinary_one_after_it(VideoCodec codec)
    {
        DepacketizerRun run = Started(codec);
        byte[] unit = SmallestSlice(codec);
        for (int i = 0; i < Limit; i++)
        {
            run.Push(1000, marker: i == Limit - 1, unit);
        }

        Assert.Equal(2, run.Depacketizer.CompletedAccessUnits);
        Assert.Equal(Limit, run.Depacketizer.UnitListCapacity);

        run.Push(4600, marker: false, unit);
        run.Push(4600, marker: true, unit);

        Assert.Equal(3, run.Depacketizer.CompletedAccessUnits);
        Assert.Equal(VideoDepacketizer.UnitEntriesKept, run.Depacketizer.UnitListCapacity);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_stream_whose_pictures_all_have_many_slices_keeps_its_lists(VideoCodec codec)
    {
        DepacketizerRun run = Started(codec);
        byte[] unit = SmallestSlice(codec);
        for (uint frame = 0; frame < 5; frame++)
        {
            for (int i = 0; i < 600; i++)
            {
                run.Push(1000 + (frame * 3600), marker: i == 599, unit);
            }

            // Cutting the lists back after every frame would allocate them anew for every frame.
            Assert.Equal(1024, run.Depacketizer.UnitListCapacity);
        }

        Assert.Equal(6, run.Depacketizer.CompletedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void The_list_handed_over_is_empty_again_once_the_receiver_has_returned(VideoCodec codec)
    {
        IReadOnlyList<ReadOnlyMemory<byte>>? seen = null;
        int unitsSeen = 0;
        bool fail = false;
        VideoDepacketizer depacketizer = VideoDepacketizer.Create(codec, false, 4000, (units, _) =>
        {
            seen = units;
            unitsSeen = units.Count;
            if (fail)
            {
                throw new InvalidOperationException("the consumer failed");
            }
        });

        depacketizer.Push(1, 1000, false, Nal(codec, Slice, 0x81));
        depacketizer.Push(2, 1000, true, Nal(codec, Slice, 2));

        // Nothing keeps the buffer of this access unit reachable through the list after the call.
        Assert.Equal(2, unitsSeen);
        Assert.NotNull(seen);
        Assert.Empty(seen);

        fail = true;
        Assert.Throws<InvalidOperationException>(() => depacketizer.Push(3, 4600, true, Nal(codec, Slice, 3)));
        Assert.Equal(1, unitsSeen);
        Assert.Empty(seen);
    }
}
