using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Host;

/// <summary>How the pipeline turns the driver's audio frames into the protocol-free units the rest of the media core reads.</summary>
public class AudioUnitMappingTests
{
    private static readonly MediaTime At = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 29, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData("PCMA", 8000, 1, 160, 160)]
    [InlineData("PCMU", 8000, 2, 320, 160)]
    [InlineData("PCMA", 8000, 2, 321, 0)] // not a whole number of samples across the channels
    [InlineData("AAC", 16000, 1, 200, 1024)]
    [InlineData("G726-32", 8000, 1, 80, 160)]
    [InlineData("G726-40", 8000, 1, 100, 160)]
    [InlineData("G726-24", 8000, 1, 61, 0)]
    public void An_audio_frame_becomes_a_unit_as_long_as_its_samples(string codec, int rate, int channels, int bytes, int samples)
    {
        var format = new AudioFormat(codec, rate, channels, ReadOnlyMemory<byte>.Empty);
        byte[] data = new byte[bytes];

        AudioUnit unit = StreamPipeline.ToAudioUnit(new AudioFrame(At, codec, rate, data), format);

        Assert.Equal((At, samples), (unit.Time, unit.Samples));
        Assert.Equal(data, unit.Data.ToArray());
        Assert.False(unit.TimelineBroke);
    }

    [Fact]
    public void An_opus_unit_is_as_long_as_its_packet_says_and_keeps_a_broken_timeline()
    {
        var format = new AudioFormat("OPUS", 48000, 2, OpusDepacketizer.Head(2));
        byte[] packet = [(31 << 3) | 1, 0, 0]; // two CELT frames of 20 ms

        AudioUnit unit = StreamPipeline.ToAudioUnit(new AudioFrame(At, "OPUS", 48000, packet) { TimelineBroke = true }, format);

        Assert.Equal(1920, unit.Samples);
        Assert.True(unit.TimelineBroke);
    }

    [Fact]
    public void A_track_becomes_a_format_with_its_channels_and_configuration()
    {
        byte[] head = OpusDepacketizer.Head(2);

        AudioFormat format = StreamPipeline.ToAudioFormat(new RtspAudioTrack("OPUS", 48000, head) { Channels = 2 });

        Assert.Equal(("OPUS", 48000, 2), (format.Codec, format.SampleRate, format.Channels));
        Assert.Equal(head, format.Configuration.ToArray());
    }
}
