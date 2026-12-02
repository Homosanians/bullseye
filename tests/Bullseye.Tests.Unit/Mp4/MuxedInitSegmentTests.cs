using System.Buffers.Binary;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Unit.Mp4;

public class MuxedInitSegmentTests
{
    [Fact]
    public void An_aac_init_segment_carries_the_audio_specific_config_from_the_sdp()
    {
        // config=1408 in the SDP's fmtp: AAC-LC, 16 kHz, mono.
        var audio = new AudioTrackConfiguration(new AudioFormat("AAC", 16_000, 1, Convert.FromHexString("1408")));

        byte[] init = MuxedInitSegment.Create(AudioSamples.Video(VideoCodec.H264), audio);

        Mp4Box trak = AudioTrak(init, trackId: 2);
        Assert.Equal(16_000u, trak.Descendant("mdia", "mdhd").U32(12));
        Assert.Equal("soun", System.Text.Encoding.ASCII.GetString(trak.Descendant("mdia", "hdlr").Body, 8, 4));
        Mp4Box entry = SampleEntry(trak);
        Assert.Equal("mp4a", entry.Type);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(entry.Body.AsSpan(16)));
        Assert.Equal(16_000u << 16, BinaryPrimitives.ReadUInt32BigEndian(entry.Body.AsSpan(24)));
        // The DecoderSpecificInfo descriptor (tag 5, two bytes) holds the config as the SDP gave it.
        Assert.Contains("05021408", Convert.ToHexString(entry.Child("esds", skip: 28).Body), StringComparison.Ordinal);
        Assert.Equal("mp4a.40.2", audio.CodecString);

        (AudioFormat format, _) = AudioFragmentReader.Read(new MemoryStream(init), new MediaTime(AudioSamples.Start));
        Assert.Equal(("AAC", 16_000, 1), (format.Codec, format.SampleRate, format.Channels));
        Assert.Equal("1408", Convert.ToHexString(format.Configuration.Span));
    }

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void The_muxed_init_carries_the_same_video_trak_bytes_as_the_video_only_init(VideoCodec codec)
    {
        CodecConfiguration video = AudioSamples.Video(codec);
        byte[] videoOnly = new FragmentedMp4Writer(video).CreateInitSegment().ToArray();

        byte[] muxed = MuxedInitSegment.Create(video, AudioSamples.Configuration("PCMA"));

        IReadOnlyList<Mp4Box> plain = Mp4Box.Parse(videoOnly);
        IReadOnlyList<Mp4Box> both = Mp4Box.Parse(muxed);
        Assert.Equal(plain[0].Body, both[0].Body); // ftyp
        Mp4Box[] plainTraks = [.. plain[1].Children().Where(box => box.Type == "trak")];
        Mp4Box[] bothTraks = [.. both[1].Children().Where(box => box.Type == "trak")];
        Assert.Equal(2, bothTraks.Length);
        Assert.Equal(Assert.Single(plainTraks).Body, bothTraks[0].Body);
        Assert.Equal(3u, both[1].Child("mvhd").U32(96)); // next track id
        Assert.Equal([1u, 2u], both[1].Child("mvex").Children().Select(trex => trex.U32(4)));
    }

    [Theory]
    [InlineData(VideoCodec.H264, "AAC")]
    [InlineData(VideoCodec.H265, "OPUS")]
    [InlineData(VideoCodec.H264, "G726-32")]
    public void Removing_audio_from_a_muxed_init_gives_a_valid_video_only_init(VideoCodec codec, string audioCodec)
    {
        CodecConfiguration video = AudioSamples.Video(codec);
        byte[] videoOnly = new FragmentedMp4Writer(video).CreateInitSegment().ToArray();

        byte[] stripped = MuxedInitSegment.WithoutAudio(MuxedInitSegment.Create(video, AudioSamples.Configuration(audioCodec)));

        // Byte for byte the init the video writer makes, which every reader already plays.
        Assert.Equal(videoOnly, stripped);
        Assert.Equal(videoOnly, MuxedInitSegment.WithoutAudio(videoOnly));
    }

    [Fact]
    public void The_audio_only_init_has_one_sound_track_as_track_1()
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration("OPUS");

        byte[] init = MuxedInitSegment.AudioOnly(audio);

        IReadOnlyList<Mp4Box> boxes = Mp4Box.Parse(init);
        Assert.Equal(["ftyp", "moov"], boxes.Select(box => box.Type));
        Assert.DoesNotContain("avc1", System.Text.Encoding.ASCII.GetString(boxes[0].Body), StringComparison.Ordinal);
        Mp4Box trak = Assert.Single(boxes[1].Children(), box => box.Type == "trak");
        Assert.Equal(1u, trak.Child("tkhd").U32(12));
        Assert.Equal(2u, boxes[1].Child("mvhd").U32(96));
        Assert.Equal(1u, boxes[1].Descendant("mvex", "trex").U32(4));
        (AudioFormat format, _) = AudioFragmentReader.Read(new MemoryStream(init), new MediaTime(AudioSamples.Start));
        Assert.Equal("OPUS", format.Codec);
    }

    [Theory]
    [InlineData("AAC", "mp4a", "mp4a.40.2", 16)]
    [InlineData("OPUS", "Opus", "opus", 16)]
    [InlineData("FLAC", "fLaC", "flac", 16)]
    [InlineData("PCMA", "alaw", "alaw", 16)]
    [InlineData("PCMU", "ulaw", "ulaw", 16)]
    [InlineData("G726-16", "ms\0E", "ms\0E", 2)]
    [InlineData("G726-24", "ms\0E", "ms\0E", 3)]
    [InlineData("G726-32", "ms\0E", "ms\0E", 4)]
    [InlineData("G726-40", "ms\0E", "ms\0E", 5)]
    public void Each_codec_gets_its_sample_entry_and_reads_back_as_the_same_format(string codec, string entryType, string codecString, int sampleSize)
    {
        AudioTrackConfiguration audio = AudioSamples.Configuration(codec);

        byte[] init = MuxedInitSegment.Create(AudioSamples.Video(VideoCodec.H264), audio);

        Mp4Box entry = SampleEntry(AudioTrak(init, trackId: 2));
        Assert.Equal(entryType, entry.Type);
        Assert.Equal(sampleSize, BinaryPrimitives.ReadUInt16BigEndian(entry.Body.AsSpan(18)));
        Assert.Equal(codecString, audio.CodecString);
        (AudioFormat format, _) = AudioFragmentReader.Read(new MemoryStream(init), new MediaTime(AudioSamples.Start));
        Assert.Equal((audio.Format.Codec, audio.Format.SampleRate, audio.Format.Channels), (format.Codec, format.SampleRate, format.Channels));
        Assert.Equal(Convert.ToHexString(audio.Format.Configuration.Span), Convert.ToHexString(format.Configuration.Span));
    }

    [Fact]
    public void An_opus_head_becomes_a_big_endian_dops_whose_input_rate_is_48000()
    {
        // A head that says the encoder took 8 kHz in, with a pre-skip of 312 and a gain of -1.
        byte[] head = [.. "OpusHead"u8, 1, 1, 0x38, 0x01, 0x40, 0x1F, 0, 0, 0xFF, 0xFF, 0];
        var audio = new AudioTrackConfiguration(new AudioFormat("OPUS", 48_000, 1, head));

        Mp4Box dops = SampleEntry(AudioTrak(MuxedInitSegment.AudioOnly(audio), trackId: 1)).Child("dOps", skip: 28);

        // Version 0, one channel, pre-skip 312, input rate 48,000 (Chromium refuses another), gain -1, family 0.
        Assert.Equal("00" + "01" + "0138" + "0000BB80" + "FFFF" + "00", Convert.ToHexString(dops.Body));
    }

    [Theory]
    [InlineData("MP3", 8000, 1)]
    [InlineData("PCMA", 0, 1)]
    [InlineData("PCMA", 8000, 0)]
    [InlineData("OPUS", 16_000, 1)]
    [InlineData("G726-32", 16_000, 1)]
    [InlineData("AAC", 16_000, 1)]
    public void A_format_no_sample_entry_can_carry_is_refused(string codec, int rate, int channels)
    {
        Assert.Throws<ArgumentException>(() => new AudioTrackConfiguration(new AudioFormat(codec, rate, channels, ReadOnlyMemory<byte>.Empty)));
    }

    /// <summary>
    /// The muxed segment through our own writer: two seconds of ffmpeg's test picture and a synthetic AAC tone, laid out as the
    /// segment layout says, read by ffmpeg, decoded, and copied to a plain MP4 with both tracks.
    /// </summary>
    [MediaToolsFact]
    public void Ffmpeg_reads_a_muxed_segment_and_copies_both_tracks()
    {
        string directory = Directory.CreateTempSubdirectory("bullseye-muxed-").FullName;
        try
        {
            long start = AudioSamples.Start;
            List<AccessUnit> video = FfmpegReadBackTests.AccessUnits(VideoCodec.H264, FfmpegReadBackTests.H264Source.Value.AnnexB, start);
            (AudioFormat format, List<byte[]> frames) = AacTone(directory);
            var audio = new AudioTrackConfiguration(format);
            List<AudioUnit> units = [.. frames.Take(31).Select((frame, i) => new AudioUnit(new MediaTime(start + (i * 5760L)), 1024, frame))];

            string file = Path.Combine(directory, "segment.mp4");
            var videoWriter = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(VideoCodec.H264, video[0].Data));
            uint audioSequence = 0;
            var audioWriter = new AudioFragmentWriter(audio, MuxedInitSegment.AudioTrackId, () => ++audioSequence, new MediaTime(start));
            using (FileStream output = File.Create(file))
            {
                output.Write(MuxedInitSegment.Create(videoWriter.Configuration, audio));
                int next = 0;
                foreach (int first in new[] { 0, 25 })
                {
                    List<AccessUnit> group = video.GetRange(first, 25);
                    MediaTime? after = first + 25 < video.Count ? video[first + 25].Time : null;
                    output.Write(videoWriter.WriteFragment(group, after).Span);
                    long end = after?.Ticks ?? long.MaxValue;
                    while (next < units.Count && units[next].Time.Ticks < end)
                    {
                        // About half a second of audio per fragment, written after the video fragment it starts in.
                        int count = Math.Min(8, units.Count - next);
                        output.Write(audioWriter.WriteFragment(units.GetRange(next, count)).Span);
                        next += count;
                    }
                }
            }

            (int exitCode, string streams, string errors) = MediaTools.Run("ffprobe", "-v", "error", "-show_entries", "stream=codec_type,codec_name", "-of", "csv=p=0", file);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            Assert.Equal(["h264,video", "aac,audio"], streams.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            (exitCode, string packets, errors) = MediaTools.Run(
                "ffprobe", "-v", "error", "-select_streams", "a:0", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", file);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            Assert.Equal(units.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), packets.Trim());

            (exitCode, _, errors) = MediaTools.Run("ffmpeg", "-v", "error", "-i", file, "-f", "null", "-");
            Assert.True(exitCode == 0 && errors.Length == 0, errors);

            string copy = Path.Combine(directory, "copy.mp4");
            (exitCode, _, errors) = MediaTools.Run("ffmpeg", "-v", "error", "-i", file, "-map", "0", "-c", "copy", "-y", copy);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            (exitCode, streams, errors) = MediaTools.Run("ffprobe", "-v", "error", "-show_entries", "stream=codec_type", "-of", "csv=p=0", copy);
            Assert.True(exitCode == 0, errors);
            Assert.Equal(["video", "audio"], streams.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A 440 Hz tone from ffmpeg's own AAC encoder, as raw frames without the encoder's priming frame.</summary>
    private static (AudioFormat Format, List<byte[]> Frames) AacTone(string directory)
    {
        string path = Path.Combine(directory, "tone.aac");
        (int exitCode, _, string errors) = MediaTools.Run(
            "ffmpeg", "-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=16000:duration=2.5", "-ac", "1", "-c:a", "aac", "-b:a", "32k", "-f", "adts", "-y", path);
        Assert.True(exitCode == 0, errors);
        byte[] adts = File.ReadAllBytes(path);
        var frames = new List<byte[]>();
        byte[]? config = null;
        for (int at = 0; at + 7 <= adts.Length;)
        {
            Assert.True(adts[at] == 0xFF && (adts[at + 1] & 0xF0) == 0xF0, "Not an ADTS frame.");
            int header = (adts[at + 1] & 1) != 0 ? 7 : 9;
            int profile = (adts[at + 2] >> 6) + 1;
            int rateIndex = (adts[at + 2] >> 2) & 0x0F;
            int channels = ((adts[at + 2] & 1) << 2) | (adts[at + 3] >> 6);
            int length = ((adts[at + 3] & 3) << 11) | (adts[at + 4] << 3) | (adts[at + 5] >> 5);
            config ??= [(byte)((profile << 3) | (rateIndex >> 1)), (byte)(((rateIndex & 1) << 7) | (channels << 3))];
            frames.Add(adts[(at + header)..(at + length)]);
            at += length;
        }

        return (new AudioFormat("AAC", 16_000, 1, config!), frames[1..]);
    }

    private static Mp4Box AudioTrak(byte[] init, uint trackId)
    {
        Mp4Box moov = Mp4Box.Parse(init)[1];
        return Assert.Single(moov.Children(), box => box.Type == "trak" && box.Child("tkhd").U32(12) == trackId);
    }

    private static Mp4Box SampleEntry(Mp4Box trak) =>
        Assert.Single(trak.Descendant("mdia", "minf", "stbl", "stsd").Children(skip: 8));
}
