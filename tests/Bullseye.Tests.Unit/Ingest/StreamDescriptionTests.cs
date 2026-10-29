using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class StreamDescriptionTests
{
    private static readonly Uri Address = new("rtsp://camera.test:8554/cam1/main");

    // SPS 67 42 00 0A, PPS 68 CE 01 in base64.
    private const string H264Video =
        "m=video 0 RTP/AVP 96\r\n" +
        "a=control:trackID=0\r\n" +
        "a=rtpmap:96 H264/90000\r\n" +
        "a=fmtp:96 packetization-mode=1; profile-level-id=42000A; sprop-parameter-sets=Z0IACg==,aM4B\r\n";

    // VPS 40 01 AA, SPS 42 01 BB, PPS 44 01 CC in base64.
    private const string H265Video =
        "m=video 0 RTP/AVP 98\r\n" +
        "a=control:trackID=0\r\n" +
        "a=rtpmap:98 H265/90000\r\n" +
        "a=fmtp:98 sprop-vps=QAGq; sprop-sps=QgG7; sprop-pps=RAHM\r\n";

    private static StreamDescription Read(string media, string? contentBase = null, string sessionLines = "", Uri? address = null) =>
        StreamDescription.Read(
            Encoding.UTF8.GetBytes("v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=Stream\r\nc=IN IP4 0.0.0.0\r\nt=0 0\r\n" + sessionLines + media),
            address ?? Address,
            contentBase);

    private static byte[][] Sets(VideoTrackDescription video) => [.. video.ParameterSets.Select(set => set.ToArray())];

    [Fact]
    public void An_h264_track_is_read_with_its_parameter_sets()
    {
        VideoTrackDescription? video = Read(H264Video).Video;

        Assert.NotNull(video);
        Assert.Equal(VideoCodec.H264, video.Codec);
        Assert.Equal(96, video.PayloadType);
        Assert.Equal([[0x67, 0x42, 0x00, 0x0A], [0x68, 0xCE, 0x01]], Sets(video));
        Assert.False(video.HasDecodingOrderNumbers);
    }

    [Fact]
    public void An_h265_track_is_read_with_vps_sps_and_pps_in_that_order()
    {
        VideoTrackDescription? video = Read(H265Video).Video;

        Assert.NotNull(video);
        Assert.Equal(VideoCodec.H265, video.Codec);
        Assert.Equal(98, video.PayloadType);
        Assert.Equal([[0x40, 0x01, 0xAA], [0x42, 0x01, 0xBB], [0x44, 0x01, 0xCC]], Sets(video));
    }

    [Fact]
    public void A_track_without_parameter_sets_in_the_description_is_still_read()
    {
        VideoTrackDescription? video = Read("m=video 0 RTP/AVP 96\r\na=rtpmap:96 H265/90000\r\na=control:video\r\n").Video;

        Assert.NotNull(video);
        Assert.Empty(video.ParameterSets);
    }

    [Fact]
    public void Parameter_sets_that_are_not_base64_are_left_out()
    {
        VideoTrackDescription? video = Read(
            "m=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\na=fmtp:96 sprop-parameter-sets=***,???\r\n").Video;

        Assert.NotNull(video);
        Assert.Empty(video.ParameterSets);
    }

    [Fact]
    public void H265_decoding_order_numbers_are_noticed()
    {
        VideoTrackDescription? video = Read(
            "m=video 0 RTP/AVP 96\r\na=rtpmap:96 H265/90000\r\na=fmtp:96 sprop-max-don-diff=2\r\n").Video;

        Assert.True(video?.HasDecodingOrderNumbers);
    }

    [Fact]
    public void Decoding_order_numbers_are_noticed_even_when_the_parameter_sets_are_not_base64()
    {
        VideoTrackDescription? video = Read(
            "m=video 0 RTP/AVP 96\r\na=rtpmap:96 H265/90000\r\na=fmtp:96 sprop-vps=***; sprop-max-don-diff=2; sprop-sps\r\n").Video;

        Assert.NotNull(video);
        Assert.True(video.HasDecodingOrderNumbers);
        Assert.Empty(video.ParameterSets);
    }

    [Theory]
    [InlineData("sprop-max-don-diff=many")]
    [InlineData("sprop-max-don-diff=")]
    [InlineData("=;;=;sprop-max-don-diff")]
    [InlineData(";")]
    public void Format_parameters_that_make_no_sense_mean_no_decoding_order_numbers(string parameters)
    {
        VideoTrackDescription? video = Read($"m=video 0 RTP/AVP 96\r\na=rtpmap:96 H265/90000\r\na=fmtp:96 {parameters}\r\n").Video;

        Assert.NotNull(video);
        Assert.False(video.HasDecodingOrderNumbers);
    }

    [Fact]
    public void A_video_codec_the_driver_cannot_pass_through_is_skipped_and_named()
    {
        StreamDescription description = Read("m=video 0 RTP/AVP 26\r\na=rtpmap:26 JPEG/90000\r\n");

        Assert.Null(description.Video);
        Assert.Equal(["video JPEG"], description.Skipped);
    }

    [Fact]
    public void The_first_usable_video_track_wins()
    {
        StreamDescription description = Read("m=video 0 RTP/AVP 26\r\na=rtpmap:26 JPEG/90000\r\n" + H265Video + H264Video);

        Assert.Equal(VideoCodec.H265, description.Video?.Codec);
    }

    [Theory]
    [InlineData("m=audio 0 RTP/AVP 8\r\na=control:trackID=1\r\n", "PCMA", 8, 8000)] // fixed payload type, no rtpmap line
    [InlineData("m=audio 0 RTP/AVP 0\r\na=control:trackID=1\r\n", "PCMU", 0, 8000)]
    [InlineData("m=audio 0 RTP/AVP 8\r\na=rtpmap:8 PCMA/8000\r\n", "PCMA", 8, 8000)]
    [InlineData("m=audio 0 RTP/AVP 97\r\na=rtpmap:97 PCMU/8000/1\r\n", "PCMU", 97, 8000)]
    public void G711_audio_is_read(string media, string codec, int payloadType, int clockRate)
    {
        AudioTrackDescription? audio = Read(H264Video + media).Audio;

        Assert.NotNull(audio);
        Assert.Equal(codec, audio.Codec);
        Assert.Equal(payloadType, audio.PayloadType);
        Assert.Equal(clockRate, audio.ClockRate);
        Assert.Empty(audio.AacConfiguration);
    }

    [Fact]
    public void Aac_audio_is_read_with_its_configuration_and_sample_rate()
    {
        AudioTrackDescription? audio = Read(
            H265Video +
            "m=audio 0 RTP/AVP 97\r\n" +
            "a=rtpmap:97 MPEG4-GENERIC/16000/1\r\n" +
            "a=fmtp:97 streamtype=5; profile-level-id=1; mode=AAC-hbr; sizelength=13; indexlength=3; indexdeltalength=3; config=1408\r\n" +
            "a=control:trackID=1\r\n").Audio;

        Assert.NotNull(audio);
        Assert.Equal("AAC", audio.Codec);
        Assert.Equal(97, audio.PayloadType);
        Assert.Equal(16000, audio.ClockRate);
        Assert.Equal("1408", audio.AacConfiguration);
    }

    [Theory]
    [InlineData("m=audio 0 RTP/AVP 97\r\na=rtpmap:97 MPEG4-GENERIC/16000/1\r\na=fmtp:97 mode=AAC-hbr; config=14x8\r\n")] // not hex
    [InlineData("m=audio 0 RTP/AVP 97\r\na=rtpmap:97 MPEG4-GENERIC/16000/1\r\na=fmtp:97 mode=AAC-lbr; config=1408\r\n")]
    [InlineData("m=audio 0 RTP/AVP 98\r\na=rtpmap:98 G723/8000\r\n")]
    public void Audio_the_driver_cannot_pass_through_is_skipped(string media)
    {
        StreamDescription description = Read(H264Video + media);

        Assert.NotNull(description.Video);
        Assert.False(description.Audio?.IsSupported ?? true);
        Assert.Single(description.Skipped);
    }

    [Fact]
    public void Track_addresses_are_the_request_address_plus_the_control()
    {
        StreamDescription description = Read(H264Video + "m=audio 0 RTP/AVP 8\r\na=control:trackID=1\r\n");

        Assert.Equal("rtsp://camera.test:8554/cam1/main", description.SessionControl.OriginalString);
        Assert.Equal("rtsp://camera.test:8554/cam1/main/trackID=0", description.Video?.Control.OriginalString);
        Assert.Equal("rtsp://camera.test:8554/cam1/main/trackID=1", description.Audio?.Control.OriginalString);
    }

    [Fact]
    public void A_content_base_replaces_the_request_address()
    {
        StreamDescription description = Read(H264Video, contentBase: "rtsp://camera.test:8554/cam1/main/");

        Assert.Equal("rtsp://camera.test:8554/cam1/main/", description.SessionControl.OriginalString);
        Assert.Equal("rtsp://camera.test:8554/cam1/main/trackID=0", description.Video?.Control.OriginalString);
    }

    [Fact]
    public void An_absolute_session_control_replaces_the_content_base()
    {
        StreamDescription description = Read(
            H264Video,
            contentBase: "rtsp://camera.test:8554/other/",
            sessionLines: "a=control:rtsp://camera.test:8554/cam1/main/\r\n");

        Assert.Equal("rtsp://camera.test:8554/cam1/main/", description.SessionControl.OriginalString);
    }

    [Fact]
    public void A_session_control_of_star_changes_nothing()
    {
        StreamDescription description = Read(H264Video, sessionLines: "a=control:*\r\n");

        Assert.Equal("rtsp://camera.test:8554/cam1/main", description.SessionControl.OriginalString);
    }

    [Fact]
    public void An_absolute_track_control_is_used_as_it_is()
    {
        StreamDescription description = Read(
            "m=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\na=control:rtsp://camera.test:8554/elsewhere/track1\r\n");

        Assert.Equal("rtsp://camera.test:8554/elsewhere/track1", description.Video?.Control.OriginalString);
    }

    [Theory]
    // A query string must survive: resolving these like web links would cut it off.
    [InlineData("rtsp://camera.test/cam/realmonitor?channel=1&subtype=0", "trackID=0", "rtsp://camera.test/cam/realmonitor?channel=1&subtype=0/trackID=0")]
    [InlineData("rtsp://camera.test/cam/realmonitor?channel=1&subtype=0/", "trackID=0", "rtsp://camera.test/cam/realmonitor?channel=1&subtype=0/trackID=0")]
    [InlineData("rtsp://camera.test/Streaming/Channels/101?transportmode=unicast", "trackID=1", "rtsp://camera.test/Streaming/Channels/101?transportmode=unicast/trackID=1")]
    [InlineData("rtsp://camera.test/live", "", "rtsp://camera.test/live")]
    [InlineData("rtsp://camera.test/live", "*", "rtsp://camera.test/live")]
    public void A_relative_control_is_appended_as_text(string session, string control, string expected)
    {
        Assert.Equal(expected, StreamDescription.ResolveControl(new Uri(session), control).OriginalString);
    }

    [Fact]
    public void A_description_with_no_media_has_no_tracks()
    {
        StreamDescription description = Read(string.Empty);

        Assert.Null(description.Video);
        Assert.Null(description.Audio);
        Assert.Empty(description.Skipped);
    }
}
