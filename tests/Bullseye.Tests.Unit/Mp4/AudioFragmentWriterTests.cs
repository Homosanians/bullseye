using System.Runtime.InteropServices;
using Bullseye.Media.Audio;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Audio;

namespace Bullseye.Tests.Unit.Mp4;

public class AudioFragmentWriterTests
{
    /// <summary>
    /// Pins the big-endian bit order of stored G.726 against a decoder that is not ours: the fixtures' 1 kHz tone, in
    /// RFC 3551 packing as a camera sends it, goes through the writer, and ffmpeg's decoder must give the tone back
    /// at the source's level. The wrong packing also decodes without an error, but some 3 dB low.
    /// </summary>
    [MediaToolsFact]
    public void Ffmpeg_decodes_a_g726_track_to_the_same_tone()
    {
        const double SourceAmplitude = 32767 / 8.0;
        string directory = Directory.CreateTempSubdirectory("bullseye-g726-").FullName;
        try
        {
            AudioTrackConfiguration audio = AudioSamples.Configuration("G726-32");
            var origin = new MediaTime(AudioSamples.Start);
            byte[] packed = File.ReadAllBytes(AudioRig.Fixture("tone-1khz-32.g726"));
            // 20 ms frames: 160 code words of 4 bits, 80 bytes each.
            List<AudioUnit> units = [.. packed.Chunk(80).Select((frame, i) => new AudioUnit(new MediaTime(origin.Ticks + (i * 1800L)), 160, frame))];
            uint sequence = 0;
            var writer = new AudioFragmentWriter(audio, 1, () => ++sequence, origin);
            string file = Path.Combine(directory, "g726.mp4");
            using (FileStream output = File.Create(file))
            {
                output.Write(MuxedInitSegment.AudioOnly(audio));
                foreach (AudioUnit[] fragment in units.Chunk(25))
                {
                    output.Write(writer.WriteFragment(fragment).Span);
                }
            }

            string raw = Path.Combine(directory, "decoded.s16");
            (int exitCode, _, string errors) = MediaTools.Run("ffmpeg", "-v", "error", "-i", file, "-f", "s16le", "-ac", "1", "-ar", "8000", "-y", raw);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            short[] pcm = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(raw)).ToArray();
            Assert.Equal(8000, pcm.Length);

            // Past the decoder's first 100 ms, whole cycles of the tone.
            ReadOnlySpan<short> steady = pcm.AsSpan(800, 7200);
            double level = 10 * Math.Log10(Goertzel.Power(steady, 8000, 1000) / (SourceAmplitude * SourceAmplitude / 2));
            Assert.True(Math.Abs(level) < 1, $"The tone is {level:F2} dB from the source's level.");
            Assert.True(AudioRig.SignalToNoise(steady, 8000, 1000) > 25, "The decoded tone is buried in noise.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void An_audio_fragment_without_a_data_offset_is_refused_by_the_reader()
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration("PCMA");
        var origin = new MediaTime(AudioSamples.Start);
        byte[] fragment = new AudioFragmentWriter(audio, 1, () => 1, origin).WriteFragment(AudioSamples.Units(audio, origin.Ticks, 2)).ToArray();
        int trun = fragment.AsSpan().IndexOf("trun"u8);
        fragment[trun + 7] &= 0xFE; // clear data-offset-present

        IEnumerable<AudioUnit> units = AudioFragmentReader.Read(new MemoryStream([.. MuxedInitSegment.AudioOnly(audio), .. fragment]), origin).Units;

        Assert.Throws<InvalidDataException>(() => units.ToList());
    }

    [Fact]
    public void An_audio_fragment_has_one_traf_with_default_base_is_moof_and_its_own_tfdt()
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration("PCMA");
        var origin = new MediaTime(AudioSamples.Start);
        uint sequence = 40;
        var writer = new AudioFragmentWriter(audio, MuxedInitSegment.AudioTrackId, () => ++sequence, origin);
        // Three 20 ms frames starting 1 s after the origin.
        List<AudioUnit> units = AudioSamples.Units(audio, origin.Ticks + 90_000, 3);

        byte[] fragment = writer.WriteFragment(units).ToArray();

        IReadOnlyList<Mp4Box> boxes = Mp4Box.Parse(fragment);
        Assert.Equal(["moof", "mdat"], boxes.Select(box => box.Type));
        Mp4Box moof = boxes[0];
        Assert.Equal(["mfhd", "traf"], moof.Children().Select(box => box.Type));
        Assert.Equal(41u, moof.Child("mfhd").U32(4));
        Mp4Box traf = moof.Child("traf");
        Assert.Equal(["tfhd", "tfdt", "trun"], traf.Children().Select(box => box.Type));
        Mp4Box tfhd = traf.Child("tfhd");
        Assert.Equal(0x020000u, tfhd.Flags); // default-base-is-moof, nothing else
        Assert.Equal(2u, tfhd.U32(4));
        Mp4Box tfdt = traf.Child("tfdt");
        Assert.Equal(1, tfdt.Version);
        Assert.Equal(8000ul, tfdt.U64(4)); // one second at the sample rate
        Mp4Box trun = traf.Child("trun");
        Assert.Equal(0x701u, trun.Flags);
        Assert.Equal(3u, trun.U32(4));
        Assert.Equal((uint)moof.Size + 8, trun.U32(8)); // data offset from the moof's first byte
        Assert.All(Enumerable.Range(0, 3), i =>
        {
            Assert.Equal(160u, trun.U32(12 + (i * 12)));
            Assert.Equal(160u, trun.U32(16 + (i * 12)));
            Assert.Equal(0x02000000u, trun.U32(20 + (i * 12)));
        });
        Assert.Equal(units.SelectMany(unit => unit.Data.ToArray()), boxes[1].Body);
        Assert.Equal(new MediaTime(origin.Ticks + 90_000 + (3 * 1800)), writer.End);
    }

    [Theory]
    [InlineData("AAC")]
    [InlineData("OPUS")]
    [InlineData("FLAC")]
    [InlineData("PCMA")]
    [InlineData("PCMU")]
    [InlineData("G726-16")]
    [InlineData("G726-24")]
    [InlineData("G726-32")]
    [InlineData("G726-40")]
    public void Writing_then_reading_gives_back_every_sample_on_the_unified_timeline(string codec)
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration(codec);
        var origin = new MediaTime(AudioSamples.Start);
        // A segment as the recorder lays it out: video fragments with the audio fragments between them.
        List<AudioUnit> units = AudioSamples.Units(audio, origin.Ticks + 450, 60);
        byte[] segment = AudioSamples.Segment(audio, origin, units, unitsPerFragment: 25);

        (AudioFormat format, IEnumerable<AudioUnit> read) = AudioFragmentReader.Read(new MemoryStream(segment), origin);

        Assert.Equal(codec, format.Codec);
        AudioUnit[] back = [.. read];
        Assert.Equal(units.Select(unit => unit.Time), back.Select(unit => unit.Time));
        Assert.Equal(units.Select(unit => unit.Samples), back.Select(unit => unit.Samples));
        Assert.All(units.Zip(back), pair => Assert.Equal(pair.First.Data.ToArray(), pair.Second.Data.ToArray()));
        Assert.DoesNotContain(back, unit => unit.TimelineBroke);
    }

    [Fact]
    public void A_time_jump_starts_a_new_fragment_and_never_writes_a_negative_duration()
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration("PCMU");
        var origin = new MediaTime(AudioSamples.Start);
        uint sequence = 0;
        var writer = new AudioFragmentWriter(audio, 1, () => ++sequence, origin);
        long t = origin.Ticks + 18_000;
        List<AudioUnit> units =
        [
            .. AudioSamples.Units(audio, t, 3),
            // A 2 s hole in the camera's audio.
            .. AudioSamples.Units(audio, t + (5 * 1800) + 180_000, 2),
            // The timeline steps back 1 s and says so.
            .. AudioSamples.Units(audio, t + 90_000, 2).Select((unit, i) => unit with { TimelineBroke = i == 0 }),
            // Set from the clock again, though only a few ticks off where counting would have put it.
            .. AudioSamples.Units(audio, t + 90_000 + (2 * 1800), 1).Select(unit => unit with { TimelineBroke = true }),
        ];

        byte[] bytes = writer.WriteFragment(units).ToArray();

        IReadOnlyList<Mp4Box> boxes = Mp4Box.Parse(bytes);
        Assert.Equal(["moof", "mdat", "moof", "mdat", "moof", "mdat", "moof", "mdat"], boxes.Select(box => box.Type));
        Mp4Box[] trafs = [.. boxes.Where(box => box.Type == "moof").Select(moof => moof.Child("traf"))];
        Assert.Equal([1u, 2u, 3u, 4u], boxes.Where(box => box.Type == "moof").Select(moof => moof.Child("mfhd").U32(4)));
        Assert.Equal([1600ul, 1600 + 800 + 16_000, 1600 + 8000, 1600 + 8000 + 320], trafs.Select(traf => traf.Child("tfdt").U64(4)));
        Assert.Equal([3u, 2u, 2u, 1u], trafs.Select(traf => traf.Child("trun").U32(4)));
        Assert.All(trafs, traf =>
        {
            Mp4Box trun = traf.Child("trun");
            Assert.All(Enumerable.Range(0, (int)trun.U32(4)), i => Assert.Equal(160u, trun.U32(12 + (i * 12))));
        });

        // Read back: every unit where it was, and each jump in the file flagged as a break. The last fragment
        // starts where the one before it ended, so nothing in the file tells it from a plain continuation.
        byte[] file = [.. MuxedInitSegment.AudioOnly(audio), .. bytes];
        AudioUnit[] back = [.. AudioFragmentReader.Read(new MemoryStream(file), origin).Units];
        Assert.Equal(units.Select(unit => unit.Time), back.Select(unit => unit.Time));
        Assert.Equal([3, 5], Enumerable.Range(0, back.Length).Where(i => back[i].TimelineBroke));
    }

    [Fact]
    public void A_unit_a_few_ticks_off_stays_in_the_same_fragment()
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration("PCMA");
        var writer = new AudioFragmentWriter(audio, 2, () => 1, new MediaTime(AudioSamples.Start));
        List<AudioUnit> units = AudioSamples.Units(audio, AudioSamples.Start, 4);
        units[2] = units[2] with { Time = new MediaTime(units[2].Time.Ticks + 400) };

        IReadOnlyList<Mp4Box> boxes = Mp4Box.Parse(writer.WriteFragment(units).Span);

        Assert.Equal(["moof", "mdat"], boxes.Select(box => box.Type));
    }

    [Fact]
    public void A_unit_before_the_origin_or_without_samples_is_refused_and_takes_no_sequence_number()
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration("PCMA");
        int taken = 0;
        var writer = new AudioFragmentWriter(audio, 2, () => (uint)++taken, new MediaTime(AudioSamples.Start));
        List<AudioUnit> early = AudioSamples.Units(audio, AudioSamples.Start - 1800, 2);
        List<AudioUnit> empty = [AudioSamples.Units(audio, AudioSamples.Start, 1)[0] with { Samples = 0 }];

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(early));
        Assert.Throws<ArgumentException>(() => writer.WriteFragment(empty));
        Assert.Throws<ArgumentException>(() => writer.WriteFragment([]));

        Assert.Equal(0, taken);
        Assert.Null(writer.End);
    }

    [Theory]
    [InlineData("G726-32", "2143", "1234")] // code words 1, 2, 3, 4
    [InlineData("G726-16", "E4", "1B")] // code words 0, 1, 2, 3
    [InlineData("G726-24", "D1581F", "29CBB8")] // code words 1 to 7, then 0
    [InlineData("G726-40", "E1C3235405", "0FE0712AA0")] // code words 1, 31, 16, 7, 2, 10, 21, 0
    public void G726_code_words_are_stored_in_big_endian_bit_order(string codec, string rfc3551, string stored)
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration(codec);
        var writer = new AudioFragmentWriter(audio, 1, () => 1, new MediaTime(AudioSamples.Start));
        byte[] data = Convert.FromHexString(rfc3551);
        int samples = data.Length * 8 / AudioSamples.G726Bits(codec);

        byte[] fragment = writer.WriteFragment([new AudioUnit(new MediaTime(AudioSamples.Start), samples, data)]).ToArray();

        Assert.Equal(stored, Convert.ToHexString(Mp4Box.Parse(fragment)[1].Body));
        AudioUnit back = Assert.Single(AudioFragmentReader.Read(new MemoryStream([.. MuxedInitSegment.AudioOnly(audio), .. fragment]), new MediaTime(AudioSamples.Start)).Units);
        Assert.Equal(rfc3551, Convert.ToHexString(back.Data.Span));
    }
}

/// <summary>Synthetic audio for the MP4 tests: a format per codec, frames of 20 ms or one AAC frame, and segments.</summary>
internal static class AudioSamples
{
    /// <summary>2026-10-29 08:00 UTC on the unified clock.</summary>
    public static readonly long Start = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 29, 8, 0, 0, TimeSpan.Zero)).Ticks;

    // A FLAC STREAMINFO block with its header: 160-sample blocks, 8 kHz, mono, 16 bits.
    private static readonly byte[] StreamInfo = Convert.FromHexString("80000022" + "00A000A0" + "000000000000" + "01F400F000000000" + new string('0', 32));

    public static CodecConfiguration Video(VideoCodec codec) =>
        CodecConfiguration.FromAnnexB(codec, codec == VideoCodec.H264 ? TestStreams.Keyframe264() : TestStreams.Keyframe265());

    public static AudioTrackConfiguration Configuration(string codec) => new(codec switch
    {
        "AAC" => new AudioFormat("AAC", 16_000, 1, Convert.FromHexString("1408")),
        "OPUS" => new AudioFormat("OPUS", 48_000, 1, OpusHead()),
        "FLAC" => new AudioFormat("FLAC", 8000, 1, StreamInfo),
        _ => new AudioFormat(codec, 8000, 1, ReadOnlyMemory<byte>.Empty),
    });

    public static int G726Bits(string codec) => int.Parse(codec.AsSpan(5), System.Globalization.CultureInfo.InvariantCulture) / 8;

    /// <summary>Frames back to back from <paramref name="start"/>, each with its own made-up bytes.</summary>
    public static List<AudioUnit> Units(AudioTrackConfiguration audio, long start, int count)
    {
        AudioFormat format = audio.Format;
        int samples = format.Codec switch
        {
            "AAC" => 1024,
            "OPUS" => 960,
            _ => 160,
        };
        int bytes = format.Codec.StartsWith("G726", StringComparison.Ordinal) ? samples * G726Bits(format.Codec) / 8 : 160;
        long ticks = (long)samples * MediaTime.ClockRate / format.SampleRate;
        return [.. Enumerable.Range(0, count).Select(i => new AudioUnit(
            new MediaTime(start + (i * ticks)),
            samples,
            Enumerable.Range(0, bytes).Select(b => (byte)((i * 31) + (b * 7))).ToArray()))];
    }

    /// <summary>
    /// A muxed segment: the two-track init, then a one-frame video fragment each 0.5 s with the audio fragments
    /// that start before the next one written after it, as the segment layout lays them out.
    /// </summary>
    public static byte[] Segment(AudioTrackConfiguration audio, MediaTime origin, List<AudioUnit> units, int unitsPerFragment)
    {
        CodecConfiguration video = Video(VideoCodec.H264);
        var videoWriter = new FragmentedMp4Writer(video);
        uint audioSequence = 0;
        var audioWriter = new AudioFragmentWriter(audio, MuxedInitSegment.AudioTrackId, () => ++audioSequence, origin);
        using var file = new MemoryStream();
        file.Write(MuxedInitSegment.Create(video, audio));
        int next = 0;
        for (long at = origin.Ticks; next < units.Count; at += 45_000)
        {
            file.Write(videoWriter.WriteFragment([new AccessUnit(new MediaTime(at), true, TestStreams.Keyframe264())], new MediaTime(at + 45_000)).Span);
            while (next < units.Count && units[next].Time.Ticks < at + 45_000)
            {
                int count = Math.Min(unitsPerFragment, units.Count - next);
                file.Write(audioWriter.WriteFragment(units.GetRange(next, count)).Span);
                next += count;
            }
        }

        return file.ToArray();
    }

    private static byte[] OpusHead() => [.. "OpusHead"u8, 1, 1, 0, 0, 0x80, 0xBB, 0, 0, 0, 0, 0];
}
