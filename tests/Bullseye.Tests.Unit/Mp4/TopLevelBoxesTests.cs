using System.Buffers.Binary;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Unit.Mp4;

public class TopLevelBoxesTests
{
    [Fact]
    public void The_walk_reports_each_fragment_with_its_track_and_skips_free_boxes()
    {
        (byte[] file, long[] starts) = Layout(out _);

        TopLevelBox[] boxes = [.. TopLevelBoxes.Walk(new MemoryStream(file))];

        Assert.Equal(
            [
                ("ftyp", (uint?)null),
                ("moov", null),
                ("moof", 1u),
                ("moof", 2u),
                ("moof", 1u),
                ("moof", 2u),
            ],
            boxes.Select(box => (Name(box.Type), box.TrackId)));
        // Each fragment's size covers its moof and its mdat; the free box between them is not reported.
        Assert.Equal(starts, boxes.Select(box => box.Offset));
        Assert.Equal(file.Length, boxes[^1].Offset + boxes[^1].Size);
        Assert.All(boxes.Where(box => box.Type == TopLevelBoxes.Moof), box =>
        {
            IReadOnlyList<Mp4Box> pair = Mp4Box.Parse(file.AsSpan((int)box.Offset, (int)box.Size));
            Assert.Equal(["moof", "mdat"], pair.Select(b => b.Type));
        });
    }

    [Fact]
    public void The_walk_of_a_growing_file_stops_at_the_last_whole_box()
    {
        (byte[] file, _) = Layout(out _);
        TopLevelBox[] whole = [.. TopLevelBoxes.Walk(new MemoryStream(file))];

        for (int length = 0; length <= file.Length; length++)
        {
            TopLevelBox[] seen = [.. TopLevelBoxes.Walk(new MemoryStream(file, 0, length))];

            // What the walk reports of a cut file is what it reports of the whole one, as far as whole boxes go.
            Assert.Equal(whole.Take(seen.Length), seen);
            Assert.All(seen, box => Assert.True(box.Offset + box.Size <= length));
            int complete = whole.Count(box => box.Offset + box.Size <= length);
            Assert.Equal(complete, seen.Length);
        }
    }

    [Fact]
    public void The_walk_of_a_file_that_grows_while_it_runs_reaches_the_new_boxes()
    {
        (byte[] file, _) = Layout(out int initLength);
        using var stream = new MemoryStream();
        stream.Write(file, 0, initLength);

        using IEnumerator<TopLevelBox> walk = TopLevelBoxes.Walk(stream).GetEnumerator();
        Assert.True(walk.MoveNext());
        Assert.True(walk.MoveNext());
        Assert.Equal(TopLevelBoxes.Moov, walk.Current.Type);
        stream.Seek(0, SeekOrigin.End);
        stream.Write(file, initLength, file.Length - initLength);

        Assert.True(walk.MoveNext());
        Assert.Equal(TopLevelBoxes.Moof, walk.Current.Type);
    }

    [Fact]
    public void A_box_with_a_64_bit_size_is_walked_and_one_sized_to_the_end_of_the_file_is_never_whole()
    {
        byte[] large = new byte[40];
        BinaryPrimitives.WriteUInt32BigEndian(large, 1);
        "mdat"u8.CopyTo(large.AsSpan(4));
        BinaryPrimitives.WriteUInt64BigEndian(large.AsSpan(8), 32);
        BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(32), 0);
        "mdat"u8.CopyTo(large.AsSpan(36));

        TopLevelBox box = Assert.Single(TopLevelBoxes.Walk(new MemoryStream(large)));

        Assert.Equal(new TopLevelBox(0, 32, TopLevelBoxes.Mdat, null), box);
    }

    /// <summary>init, video, audio, free (an expired audio fragment), video, audio; and where each reported box starts.</summary>
    private static (byte[] File, long[] Starts) Layout(out int initLength)
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration("PCMA");
        var origin = new MediaTime(AudioSamples.Start);
        CodecConfiguration video = AudioSamples.Video(VideoCodec.H264);
        var videoWriter = new FragmentedMp4Writer(video);
        uint sequence = 0;
        var audioWriter = new AudioFragmentWriter(audio, MuxedInitSegment.AudioTrackId, () => ++sequence, origin);
        List<AudioUnit> units = AudioSamples.Units(audio, origin.Ticks, 50);
        byte[] init = MuxedInitSegment.Create(video, audio);
        initLength = init.Length;
        byte[] ftyp = init[..(int)BinaryPrimitives.ReadUInt32BigEndian(init)];
        byte[] video1 = videoWriter.WriteFragment([new AccessUnit(origin, true, TestStreams.Keyframe264())], new MediaTime(origin.Ticks + 45_000)).ToArray();
        byte[] audio1 = audioWriter.WriteFragment(units.GetRange(0, 25)).ToArray();
        byte[] expired = audioWriter.WriteFragment(units.GetRange(25, 10)).ToArray();
        byte[] free = new byte[expired.Length];
        BinaryPrimitives.WriteUInt32BigEndian(free, (uint)free.Length);
        "free"u8.CopyTo(free.AsSpan(4));
        byte[] video2 = videoWriter.WriteFragment([new AccessUnit(new MediaTime(origin.Ticks + 45_000), true, TestStreams.Keyframe264())], new MediaTime(origin.Ticks + 90_000)).ToArray();
        byte[] audio2 = audioWriter.WriteFragment(units.GetRange(35, 15)).ToArray();
        byte[] file = [.. init, .. video1, .. audio1, .. free, .. video2, .. audio2];
        long v1 = init.Length;
        long a1 = v1 + video1.Length;
        long v2 = a1 + audio1.Length + free.Length;
        return (file, [0, ftyp.Length, v1, a1, v2, v2 + video2.Length]);
    }

    private static string Name(uint type) =>
        System.Text.Encoding.ASCII.GetString([(byte)(type >> 24), (byte)(type >> 16), (byte)(type >> 8), (byte)type]);
}
