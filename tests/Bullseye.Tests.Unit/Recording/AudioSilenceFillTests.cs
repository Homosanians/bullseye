using Bullseye.Media.Audio;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Tests.Unit.Audio;

namespace Bullseye.Tests.Unit.Recording;

public class AudioSilenceFillTests
{
    private static readonly AudioFormat Opus = new("OPUS", 48000, 1, ReadOnlyMemory<byte>.Empty);

    [Theory]
    [InlineData("AAC", 16000, 1024)]
    [InlineData("PCMA", 8000, 160)]
    [InlineData("PCMU", 8000, 160)]
    [InlineData("G726-16", 8000, 160)]
    [InlineData("G726-24", 8000, 160)]
    [InlineData("G726-32", 8000, 160)]
    [InlineData("G726-40", 8000, 160)]
    [InlineData("OPUS", 48000, 960)]
    public void Every_recordable_codec_has_a_silent_frame(string codec, int rate, int samples)
    {
        var fill = new AudioSilenceFill(new AudioFormat(codec, rate, 1, codec == "AAC" ? new byte[] { 0x14, 0x08 } : ReadOnlyMemory<byte>.Empty));

        Assert.Equal(samples, fill.FrameSamples);
        AudioUnit frame = Assert.Single(fill.Frames(0, samples * MediaTime.ClockRate / rate, nearest: true));
        Assert.Equal(samples, frame.Samples);
        Assert.False(frame.Data.IsEmpty);
    }

    [Fact]
    public void A_hole_is_more_than_two_frames_or_more_than_100_ms()
    {
        // AAC at 16 kHz: a frame is 64 ms, so 100 ms is the shorter; G.711 in 20 ms frames: two frames, 40 ms.
        var aac = new AudioSilenceFill(new AudioFormat("AAC", 16000, 1, new byte[] { 0x14, 0x08 }));
        var alaw = new AudioSilenceFill(new AudioFormat("PCMA", 8000, 1, ReadOnlyMemory<byte>.Empty));
        alaw.Saw(new AudioUnit(default, 160, new byte[160]));

        Assert.Equal(9_000, aac.HoleTicks);
        Assert.Equal(3_600, alaw.HoleTicks);
    }

    [Fact]
    public void A_fill_reaching_a_camera_frame_ends_nearest_to_it_and_one_reaching_a_moment_stops_before_it()
    {
        var fill = new AudioSilenceFill(new AudioFormat("AAC", 16000, 1, new byte[] { 0x14, 0x08 }));

        Assert.Equal(2, fill.Frames(0, 5760 + 3000, nearest: true).Count);
        Assert.Single(fill.Frames(0, 5760 + 3000, nearest: false));
        Assert.Equal([0L, 5760L, 11520L], fill.Frames(0, 3 * 5760, nearest: false).Select(unit => unit.Time.Ticks));
    }

    [Fact]
    public void A_codec_without_a_silent_frame_is_refused()
    {
        Assert.Throws<NotSupportedException>(() => new AudioSilenceFill(new AudioFormat("FLAC", 48000, 1, ReadOnlyMemory<byte>.Empty)));
    }

    [Theory]
    [InlineData(3, 24)]
    [InlineData(4, 32)]
    [InlineData(5, 40)]
    public void The_g726_silent_frame_is_the_zero_difference_code_and_decodes_to_silence(int bits, int kilobits)
    {
        byte[] frame = SilentFrames.G726(bits, 160 * 20).ToArray();
        short[] pcm = new short[160 * 20];

        int decoded = new G726Decoder(bits).Decode(frame, pcm);

        Assert.Equal(160 * 20, decoded);
        Assert.All(frame, value => Assert.Equal(0, value));
        Assert.All(pcm, sample => Assert.InRange(sample, -4, 4));
        Assert.Equal(kilobits, bits * 8);
    }

    [Fact]
    public void The_16k_g726_silent_frame_is_the_smallest_steps_and_decodes_to_near_silence()
    {
        byte[] frame = SilentFrames.G726(2, 160 * 20).ToArray();
        short[] pcm = new short[160 * 20];

        new G726Decoder(2).Decode(frame, pcm);

        // 16 kbit/s has no zero code: its smallest steps up and down, far below hearing (-60 dBFS is 33 of 32,768).
        Assert.True(AudioRig.MeanSquare(pcm.AsSpan(800)) < 33.0 * 33.0, $"Mean square {AudioRig.MeanSquare(pcm.AsSpan(800))}.");
    }

    [FfmpegOnPathTheory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void The_g726_silent_frame_decodes_to_silence_in_ffmpeg(int bits)
    {
        byte[] frame = SilentFrames.G726(bits, 160 * 20).ToArray();

        short[] pcm = AudioRig.DecodeWithFfmpeg(frame, "-f", "g726le", "-code_size", bits.ToString(System.Globalization.CultureInfo.InvariantCulture), "-sample_rate", "8000");

        Assert.True(pcm.Length >= 160 * 19);
        Assert.True(AudioRig.MeanSquare(pcm.AsSpan(800)) < 33.0 * 33.0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void The_opus_silent_packet_is_20_ms_for_its_channels(int channels)
    {
        ReadOnlyMemory<byte> packet = SilentFrames.Opus(channels);

        Assert.Equal(3, packet.Length);
        Assert.Equal(SilentFrames.OpusSamples, OpusDepacketizer.SamplesIn(packet.Span));
        Assert.Equal(channels == 2, (packet.Span[0] & 0x04) != 0);
    }

    [FfmpegOnPathFact]
    public void The_opus_silent_packet_decodes_to_silence_in_ffmpeg()
    {
        // In an MP4 of its own: Opus has no raw stream ffmpeg reads.
        var configuration = new AudioTrackConfiguration(Opus);
        uint sequence = 0;
        var writer = new AudioFragmentWriter(configuration, 1, () => ++sequence, default);
        AudioUnit[] units = [.. Enumerable.Range(0, 50).Select(i => new AudioUnit(new MediaTime(i * 1800L), SilentFrames.OpusSamples, SilentFrames.Opus(1)))];
        byte[] file = [.. MuxedInitSegment.AudioOnly(configuration), .. writer.WriteFragment(units).ToArray()];

        short[] pcm = AudioRig.DecodeWithFfmpeg(file, "-f", "mp4");

        Assert.True(pcm.Length > 40_000);
        Assert.All(pcm, sample => Assert.InRange(sample, -2, 2));
    }
}
