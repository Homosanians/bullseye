using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class PathCodecTests
{
    [Fact]
    public void Boxes_round_trip_within_one_part_in_sixty_five_thousand()
    {
        var records = new List<(int Ms, Box Box)>
        {
            (0, new Box(0.123456f, 0.234567f, 0.345678f, 0.456789f)),
            (200, new Box(0f, 0f, 1f, 1f)),
            (1400, new Box(0.9f, 0.1f, 0.95f, 0.5f)),
        };

        var read = PathCodec.ReadBoxes(PathCodec.WriteBoxes(records));

        Assert.Equal(records.Count, read.Count);
        for (int i = 0; i < records.Count; i++)
        {
            Assert.Equal(records[i].Ms, read[i].Ms);
            Assert.Equal(records[i].Box.X1, read[i].Box.X1, 1f / 65535f);
            Assert.Equal(records[i].Box.Y1, read[i].Box.Y1, 1f / 65535f);
            Assert.Equal(records[i].Box.X2, read[i].Box.X2, 1f / 65535f);
            Assert.Equal(records[i].Box.Y2, read[i].Box.Y2, 1f / 65535f);
        }
    }

    [Fact]
    public void Ground_points_round_trip_and_the_layout_is_the_documented_one()
    {
        byte[] bytes = PathCodec.WriteGround([(300, 0.5f, 1f)]);

        Assert.Equal(1 + 8, bytes.Length);
        Assert.Equal(1, bytes[0]);
        Assert.Equal(new byte[] { 0x2C, 0x01, 0, 0 }, bytes[1..5]);
        (int ms, float x, float y) = Assert.Single(PathCodec.ReadGround(bytes));
        Assert.Equal(300, ms);
        Assert.Equal(0.5f, x, 1f / 65535f);
        Assert.Equal(1f, y);
    }

    [Fact]
    public void The_recorder_keeps_at_most_one_record_per_two_hundred_milliseconds()
    {
        var recorder = new PathRecorder();

        // A box moving fast every 50 ms for two seconds.
        for (int ms = 0; ms <= 2000; ms += 50)
        {
            float x = ms / 4000f;
            recorder.Add(ms, new Box(x, 0.2f, x + 0.1f, 0.6f));
        }

        var read = PathCodec.ReadBoxes(recorder.Boxes());

        Assert.Equal(11, read.Count);
        for (int i = 1; i < read.Count; i++)
        {
            Assert.True(read[i].Ms - read[i - 1].Ms >= 200);
        }
    }

    [Fact]
    public void A_still_box_is_recorded_only_after_a_second()
    {
        var recorder = new PathRecorder();
        var box = new Box(0.2f, 0.2f, 0.4f, 0.8f);

        for (int ms = 0; ms <= 2500; ms += 100)
        {
            recorder.Add(ms, box);
        }

        Assert.Equal([0, 1000, 2000], PathCodec.ReadBoxes(recorder.Boxes()).Select(r => r.Ms));
        Assert.Equal(3, PathCodec.ReadGround(recorder.Ground()).Count);
    }

    [Fact]
    public void Past_the_cap_the_recorder_halves_and_keeps_the_first_and_last()
    {
        var recorder = new PathRecorder();
        int lastMs = 0;

        for (int i = 0; i <= PathCodec.MaxRecords; i++)
        {
            lastMs = i * 1000;
            recorder.Add(lastMs, new Box(0.1f, 0.1f, 0.2f, 0.5f));
        }

        var read = PathCodec.ReadBoxes(recorder.Boxes());

        Assert.True(read.Count <= (PathCodec.MaxRecords / 2) + 2);
        Assert.Equal(0, read[0].Ms);
        Assert.Equal(lastMs, read[^1].Ms);
    }

    [Fact]
    public void The_codec_never_writes_or_reads_more_than_the_cap()
    {
        var many = Enumerable.Range(0, PathCodec.MaxRecords + 500).Select(i => (i, new Box(0f, 0f, 0.1f, 0.1f))).ToList();

        Assert.Equal(PathCodec.MaxRecords, PathCodec.ReadBoxes(PathCodec.WriteBoxes(many)).Count);
    }

    [Fact]
    public void An_unknown_version_byte_reads_as_empty()
    {
        byte[] bytes = PathCodec.WriteBoxes([(0, new Box(0f, 0f, 0.5f, 0.5f))]);
        bytes[0] = 2;

        Assert.Empty(PathCodec.ReadBoxes(bytes));
        Assert.Empty(PathCodec.ReadGround(bytes));
        Assert.Empty(PathCodec.ReadBoxes([]));
    }

    [Fact]
    public void A_truncated_last_record_is_ignored()
    {
        byte[] bytes = PathCodec.WriteBoxes([(0, new Box(0f, 0f, 0.5f, 0.5f)), (200, new Box(0.1f, 0.1f, 0.6f, 0.6f))]);

        Assert.Single(PathCodec.ReadBoxes(bytes.AsSpan(0, bytes.Length - 3)));
    }
}
