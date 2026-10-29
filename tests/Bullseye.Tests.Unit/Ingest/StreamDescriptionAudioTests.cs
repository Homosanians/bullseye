using System.Text;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class StreamDescriptionAudioTests
{
    private static readonly Uri Address = new("rtsp://camera.test:8554/cam1/main");

    private const string H264Video =
        "m=video 0 RTP/AVP 96\r\n" +
        "a=control:trackID=0\r\n" +
        "a=rtpmap:96 H264/90000\r\n";

    private static StreamDescription Read(string media) =>
        StreamDescription.Read(
            Encoding.UTF8.GetBytes("v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=Stream\r\nc=IN IP4 0.0.0.0\r\nt=0 0\r\n" + H264Video + media),
            Address,
            contentBase: null);

    [Theory]
    [InlineData("", 1)] // sprop-stereo is 0 (mono) when it is not given, whatever the rtpmap says
    [InlineData("a=fmtp:111 sprop-stereo=0\r\n", 1)]
    [InlineData("a=fmtp:111 minptime=10; useinbandfec=1; sprop-stereo=1\r\n", 2)]
    public void An_opus_rtpmap_is_read_as_opus_at_48_kilohertz_with_its_channels(string formatLine, int channels)
    {
        AudioTrackDescription? audio = Read("m=audio 0 RTP/AVP 111\r\na=rtpmap:111 opus/48000/2\r\n" + formatLine + "a=control:trackID=1\r\n").Audio;

        Assert.NotNull(audio);
        Assert.Equal(("OPUS", 111, 48000, channels), (audio.Codec, audio.PayloadType, audio.ClockRate, audio.Channels));
        Assert.True(audio.IsSupported);
        Assert.Empty(audio.AacConfiguration);
    }

    [Theory]
    [InlineData("G726-32", "G726-32")]
    [InlineData("g726-16", "G726-16")]
    [InlineData("G726-24", "G726-24")]
    [InlineData("G726-40", "G726-40")]
    public void A_g726_32_rtpmap_is_read_with_its_bit_rate(string encoding, string codec)
    {
        StreamDescription description = Read($"m=audio 0 RTP/AVP 98\r\na=rtpmap:98 {encoding}/8000\r\na=control:trackID=1\r\n");

        AudioTrackDescription? audio = description.Audio;
        Assert.NotNull(audio);
        Assert.Equal((codec, 98, 8000, 1), (audio.Codec, audio.PayloadType, audio.ClockRate, audio.Channels));
        Assert.True(audio.IsSupported);
        Assert.Empty(description.Skipped);
    }

    [Theory]
    [InlineData("m=audio 0 RTP/AVP 98\r\na=rtpmap:98 AAL2-G726-32/8000\r\n", "unsupported:AAL2-G726-32")] // the other bit packing
    [InlineData("m=audio 0 RTP/AVP 97\r\na=rtpmap:97 MP4A-LATM/16000/1\r\n", "unsupported:MP4A-LATM")]
    [InlineData("m=audio 0 RTP/AVP 18\r\n", "unsupported:G729")] // a fixed payload type with no rtpmap line
    [InlineData("m=audio 0 RTP/AVP 97\r\na=rtpmap:97 MPEG4-GENERIC/16000/1\r\na=fmtp:97 mode=AAC-lbr; config=1408\r\n", "unsupported:MPEG4-GENERIC")]
    public void An_audio_encoding_nobody_reads_is_reported_unsupported_and_not_set_up(string media, string codec)
    {
        StreamDescription description = Read(media);

        AudioTrackDescription? audio = description.Audio;
        Assert.NotNull(audio);
        Assert.Equal(codec, audio.Codec);
        Assert.False(audio.IsSupported);
        Assert.Equal(0, audio.Channels);
        Assert.Single(description.Skipped);
        Assert.NotNull(description.Video);
    }

    [Fact]
    public void A_track_that_can_be_read_is_taken_over_an_earlier_one_that_cannot()
    {
        StreamDescription description = Read(
            "m=audio 0 RTP/AVP 97\r\na=rtpmap:97 MP4A-LATM/16000/1\r\na=control:trackID=1\r\n" +
            "m=audio 0 RTP/AVP 8\r\na=control:trackID=2\r\n");

        Assert.Equal("PCMA", description.Audio?.Codec);
        Assert.Equal("rtsp://camera.test:8554/cam1/main/trackID=2", description.Audio?.Control.OriginalString);
        Assert.Equal(["audio MP4A-LATM"], description.Skipped);
    }

    [Theory]
    [InlineData("1408", 1)] // AAC-LC, 16 kHz, one channel
    [InlineData("1210", 2)] // AAC-LC, 44.1 kHz, two channels
    public void Aac_channels_are_read_from_its_configuration(string configuration, int channels)
    {
        AudioTrackDescription? audio = Read(
            "m=audio 0 RTP/AVP 97\r\na=rtpmap:97 MPEG4-GENERIC/16000\r\n" +
            $"a=fmtp:97 mode=AAC-hbr; sizelength=13; indexlength=3; indexdeltalength=3; config={configuration}\r\n").Audio;

        Assert.NotNull(audio);
        Assert.Equal(("AAC", channels), (audio.Codec, audio.Channels));
    }

    [Fact]
    public void A_stream_with_no_audio_track_reports_an_empty_audio_codec()
    {
        StreamDescription description = Read(string.Empty);

        Assert.Null(description.Audio);
        Assert.Empty(description.Skipped);
    }
}
