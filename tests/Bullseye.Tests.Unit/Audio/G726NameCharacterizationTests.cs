using Bullseye.Media.Audio;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;

namespace Bullseye.Tests.Unit.Audio;

/// <summary>
/// Pins what each place that reads a G.726 codec name answered before the four copies of that reading became one. Two of
/// them took only the exact names an <see cref="AudioFormat"/> carries (<c>G726-16</c> to <c>G726-40</c>); the other two
/// parsed the name without regard to case and took leading zeros. Each table row is the answer every one of them gives.
/// </summary>
public class G726NameCharacterizationTests
{
    public static TheoryData<string, int, int> Names => new()
    {
        // name, exact reading, parsing reading
        { "G726-16", 2, 2 },
        { "G726-24", 3, 3 },
        { "G726-32", 4, 4 },
        { "G726-40", 5, 5 },
        { "G726", 0, 0 },
        { "AAL2-G726-32", 0, 0 },
        { "g726-32", 0, 4 },
        { "G726-48", 0, 0 },
        { string.Empty, 0, 0 },
        { "G726-032", 0, 4 },
        { " G726-32", 0, 0 },
        { "G726-32 ", 0, 0 },
        { "G726-+32", 0, 0 },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void The_transcoder_reads_only_the_exact_names(string name, int exact, int parsed)
    {
        _ = parsed;
        Assert.Equal(exact, TranscoderBits(name));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_mp4_track_takes_only_the_exact_names(string name, int exact, int parsed)
    {
        _ = parsed;
        Assert.Equal(exact, Mp4Bits(name));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_rtsp_depacketizer_parses_the_name(string name, int exact, int parsed)
    {
        _ = exact;
        Assert.Equal(parsed, RtspBits(name));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_recording_silence_parses_the_name(string name, int exact, int parsed)
    {
        _ = exact;
        Assert.Equal(parsed, SilenceBits(name));
    }

    [Fact]
    public void The_transcoder_reads_no_name_as_zero_and_the_rtsp_depacketizer_refuses_it()
    {
        Assert.Equal(0, TranscoderBits(null!));
        Assert.Throws<ArgumentNullException>(() => RtspBits(null!));
    }

    [Theory]
    [InlineData(2, "G726-16")]
    [InlineData(3, "G726-24")]
    [InlineData(4, "G726-32")]
    [InlineData(5, "G726-40")]
    public void A_g726_track_read_back_from_a_file_names_its_rate(int bits, string name)
    {
        Assert.Equal(bits, Mp4Bits(name));
        Assert.Equal(name, Mp4ReadBackName(name));
    }

    private static int TranscoderBits(string name) => AudioCodecs.G726Bits(name);

    private static int RtspBits(string name) => G726Depacketizer.BitsPerSample(name);

    /// <summary>Whether the track takes the name, and the code-word size it writes and reads back.</summary>
    private static int Mp4Bits(string name)
    {
        AudioTrackConfiguration configuration;
        try
        {
            configuration = new AudioTrackConfiguration(new AudioFormat(name, 8000, 1, ReadOnlyMemory<byte>.Empty));
        }
        catch (ArgumentException)
        {
            return 0;
        }

        string readBack = ReadBack(configuration);
        return int.Parse(readBack.AsSpan("G726-".Length), System.Globalization.CultureInfo.InvariantCulture) / 8;
    }

    private static string Mp4ReadBackName(string name) =>
        ReadBack(new AudioTrackConfiguration(new AudioFormat(name, 8000, 1, ReadOnlyMemory<byte>.Empty)));

    private static string ReadBack(AudioTrackConfiguration configuration)
    {
        using var stream = new MemoryStream(MuxedInitSegment.AudioOnly(configuration));
        return AudioFragmentReader.Read(stream, new MediaTime(0)).Format.Codec;
    }

    /// <summary>The code-word size of the recording's silent G.726 frame (20 ms, 160 words); 0 when it has none for the name.</summary>
    private static int SilenceBits(string name)
    {
        AudioSilenceFill fill;
        try
        {
            fill = new AudioSilenceFill(new AudioFormat(name, 8000, 1, ReadOnlyMemory<byte>.Empty));
        }
        catch (NotSupportedException)
        {
            return 0;
        }

        Assert.Equal(160, fill.FrameSamples);
        AudioUnit frame = Assert.Single(fill.Frames(0, 160 * MediaTime.ClockRate / 8000, nearest: false));
        return frame.Data.Length * 8 / 160;
    }
}
