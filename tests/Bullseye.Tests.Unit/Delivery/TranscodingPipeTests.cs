using Bullseye.Media.Audio;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Audio;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>The transcoding pipe (Phase 1e, Task 8): G.711 and G.726 decoded and encoded to Opus, timed from the camera's frames.</summary>
public class TranscodingPipeTests
{
    internal static readonly AudioFormat Pcma = new(AudioCodecs.Pcma, 8000, 1, ReadOnlyMemory<byte>.Empty);

    internal static readonly MediaTime Start = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.Zero));

    /// <summary>A 1 kHz tone as A-law, in camera frames of <paramref name="frame"/> samples from <paramref name="from"/>.</summary>
    internal static List<AudioUnit> PcmaTone(int seconds, int frame = 160, MediaTime? from = null)
    {
        short[] tone = AudioRig.Tone(8000, 1000, seconds * 8000, 8000);
        var units = new List<AudioUnit>();
        long origin = (from ?? Start).Ticks;
        for (int at = 0; at < tone.Length; at += frame)
        {
            int length = Math.Min(frame, tone.Length - at);
            byte[] codes = new byte[length];
            G711.Encode(AudioCodecs.Pcma, tone.AsSpan(at, length), codes);
            units.Add(new AudioUnit(new MediaTime(origin + ((long)at * MediaTime.ClockRate / 8000)), length, codes));
        }

        return units;
    }

    [Fact]
    public void A_pcma_tone_comes_out_of_the_transcode_at_the_same_frequency()
    {
        using var pipe = new TranscodingPipe(Pcma, AudioTranscodes.NewOpusEncoder);
        List<AudioUnit> output = [.. PcmaTone(1).SelectMany(pipe.Push)];
        short[] pcm = AudioEncoderTests.Decode(output.Select(unit => unit.Data));

        Assert.Equal(("OPUS", 48000, 1), (pipe.Output.Codec, pipe.Output.SampleRate, pipe.Output.Channels));
        Assert.Equal(50, output.Count);
        double at1k = AudioRig.SignalToNoise(pcm.AsSpan(pcm.Length / 2), 48000, 1000);
        double at1500 = AudioRig.SignalToNoise(pcm.AsSpan(pcm.Length / 2), 48000, 1500);
        Assert.True(at1k > 15 && at1500 < 0, $"1 kHz at {at1k:F1} dB, 1.5 kHz at {at1500:F1} dB");
    }

    [Fact]
    public void Frames_are_timed_from_the_camera_s_and_count_on_without_a_hole()
    {
        using var pipe = new TranscodingPipe(Pcma, AudioTranscodes.NewOpusEncoder);

        // 30 ms camera frames: an Opus frame of 20 ms does not line up with them.
        List<AudioUnit> output = [.. PcmaTone(1, frame: 240).SelectMany(pipe.Push)];

        Assert.Equal(Start, output[0].Time);
        for (int i = 1; i < output.Count; i++)
        {
            Assert.Equal(20 * 90, output[i].Time.Ticks - output[i - 1].Time.Ticks);
        }
    }

    [Fact]
    public void A_break_in_the_camera_s_time_starts_the_count_again_at_the_new_frame()
    {
        using var pipe = new TranscodingPipe(Pcma, AudioTranscodes.NewOpusEncoder);
        List<AudioUnit> before = [.. PcmaTone(1, frame: 100).Take(79).SelectMany(pipe.Push)];
        var later = new MediaTime(Start.Ticks + (5 * MediaTime.ClockRate));
        List<AudioUnit> after = [.. PcmaTone(1, frame: 160, from: later).SelectMany(pipe.Push)];

        // The 7.5 ms short of a frame before the break are padded out and sent at their own time; the rest start at the break.
        Assert.Equal(49, before.Count);
        Assert.Equal(before[^1].Time.Ticks + (20 * 90), after[0].Time.Ticks);
        Assert.Equal(later, after[1].Time);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void A_g726_tone_comes_out_of_the_transcode_at_the_same_frequency(int bits)
    {
        var format = new AudioFormat($"G726-{bits * 8}", 8000, 1, ReadOnlyMemory<byte>.Empty);
        byte[] packed = File.ReadAllBytes(AudioRig.Fixture($"tone-1khz-{bits * 8}.g726"));
        using var pipe = new TranscodingPipe(format, AudioTranscodes.NewOpusEncoder);

        // 20 ms packets: 160 code words, whole octets at every rate.
        int packet = 160 * bits / 8;
        var output = new List<AudioUnit>();
        for (int at = 0, n = 0; at + packet <= packed.Length; at += packet, n++)
        {
            output.AddRange(pipe.Push(new AudioUnit(new MediaTime(Start.Ticks + (n * 20 * 90)), 160, packed.AsMemory(at, packet))));
        }

        short[] pcm = AudioEncoderTests.Decode(output.Select(unit => unit.Data));
        Assert.True(output.Count > 10);
        Assert.True(AudioRig.SignalToNoise(pcm.AsSpan(pcm.Length / 2), 48000, 1000) > 10, $"G.726 at {bits} bits lost its tone.");
    }

    [Fact]
    public void What_is_not_decoded_here_is_refused()
    {
        Assert.False(TranscodingPipe.CanDecode(new AudioFormat(AudioCodecs.Aac, 16000, 1, ReadOnlyMemory<byte>.Empty)));
        Assert.False(TranscodingPipe.CanDecode(new AudioFormat("G726-32", 16000, 1, ReadOnlyMemory<byte>.Empty)));
        Assert.True(TranscodingPipe.CanDecode(new AudioFormat(AudioCodecs.Pcmu, 16000, 2, ReadOnlyMemory<byte>.Empty)));
        Assert.Throws<ArgumentException>(() => new TranscodingPipe(new AudioFormat(AudioCodecs.Opus, 48000, 1, ReadOnlyMemory<byte>.Empty), AudioTranscodes.NewOpusEncoder));
    }
}
