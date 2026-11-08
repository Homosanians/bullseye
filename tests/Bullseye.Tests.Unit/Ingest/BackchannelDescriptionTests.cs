using System.Text;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// Which codec of a backchannel track the talk is sent in. A camera may offer many on one line (a Dahua offers 25, L16 first); the codec
/// and the payload type must be one pair, or the camera reads the voice as another codec and plays noise.
/// </summary>
public sealed class BackchannelDescriptionTests
{
    private static readonly Uri Address = new("rtsp://198.51.100.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif");

    /// <summary>The backchannel a Dahua DH-IPC-PT1239HP-PV describes on its proto=Onvif address.</summary>
    private const string Dahua = """
        v=0
        o=- 2251938202 2251938202 IN IP4 0.0.0.0
        s=Media Server
        c=IN IP4 0.0.0.0
        t=0 0
        a=control:*
        m=video 0 RTP/AVP 98
        a=control:trackID=0
        a=rtpmap:98 H265/90000
        a=recvonly
        m=audio 0 RTP/AVP 8
        a=control:trackID=1
        a=rtpmap:8 PCMA/8000
        a=recvonly
        m=audio 0 RTP/AVP 97 100 101 102 103 8 105 106 108 109 0 115 116 117 118 119 120 121 122 123 110 111 112 113 114
        a=control:trackID=5
        a=rtpmap:97 L16/8000
        a=rtpmap:100 L16/16000
        a=rtpmap:101 L16/32000
        a=rtpmap:102 L16/48000
        a=rtpmap:103 L16/64000
        a=rtpmap:8 PCMA/8000
        a=rtpmap:105 PCMA/16000
        a=rtpmap:106 PCMA/32000
        a=rtpmap:108 PCMA/48000
        a=rtpmap:109 PCMA/64000
        a=rtpmap:0 PCMU/8000
        a=rtpmap:115 PCMU/16000
        a=rtpmap:116 PCMU/32000
        a=rtpmap:117 PCMU/48000
        a=rtpmap:118 PCMU/64000
        a=rtpmap:119 G726-40/8000
        a=rtpmap:120 G726-40/16000
        a=rtpmap:121 G726-40/32000
        a=rtpmap:122 G726-40/48000
        a=rtpmap:123 G726-40/64000
        a=rtpmap:110 MPEG4-GENERIC/8000
        a=rtpmap:111 MPEG4-GENERIC/16000
        a=rtpmap:112 MPEG4-GENERIC/32000
        a=rtpmap:113 MPEG4-GENERIC/48000
        a=rtpmap:114 MPEG4-GENERIC/64000
        a=sendonly
        """;

    [Fact]
    public void A_track_offering_many_codecs_is_talked_to_in_pcma_8000_under_its_own_payload_type()
    {
        AudioTrackDescription? track = StreamDescription.Backchannel(Sdp(Dahua), Address);

        Assert.NotNull(track);
        Assert.Equal(("PCMA", 8, 8000), (track.Codec, track.PayloadType, track.ClockRate));
        Assert.EndsWith("trackID=5", track.Control.OriginalString, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("m=audio 0 RTP/AVP 0 8\r\na=rtpmap:0 PCMU/8000\r\na=rtpmap:8 PCMA/8000", "PCMA", 8, 8000)]
    [InlineData("m=audio 0 RTP/AVP 0\r\na=rtpmap:0 PCMU/8000", "PCMU", 0, 8000)]
    [InlineData("m=audio 0 RTP/AVP 0", "PCMU", 0, 8000)]
    [InlineData("m=audio 0 RTP/AVP 97 0\r\na=rtpmap:97 L16/16000", "PCMU", 0, 8000)]
    [InlineData("m=audio 0 RTP/AVP 96\r\na=rtpmap:96 L16/16000", "L16", 96, 16000)]
    [InlineData("m=audio 0 RTP/AVP 96\r\na=rtpmap:96 PCMA/16000", "PCMA", 96, 16000)]
    public void The_codec_and_its_payload_type_always_go_together(string media, string codec, int payloadType, int clockRate)
    {
        AudioTrackDescription? track = StreamDescription.Backchannel(Sdp($"v=0\r\n{media}\r\na=control:trackID=5\r\na=sendonly\r\n"), Address);

        Assert.NotNull(track);
        Assert.Equal((codec, payloadType, clockRate), (track.Codec, track.PayloadType, track.ClockRate));
    }

    [Theory]
    [InlineData("PCMU", 8000, 0)]
    [InlineData("L16", 16000, 100)]
    [InlineData("PCMA", 16000, 105)]
    public void The_codec_the_voice_is_encoded_in_is_sent_under_its_own_payload_type_when_offered(string codec, int rate, int payloadType)
    {
        AudioTrackDescription? track = StreamDescription.Backchannel(Sdp(Dahua), Address, (codec, rate));

        Assert.NotNull(track);
        Assert.Equal((codec, payloadType, rate), (track.Codec, track.PayloadType, track.ClockRate));
    }

    [Fact]
    public void A_preferred_codec_the_camera_does_not_offer_leaves_the_best_one_it_does()
    {
        AudioTrackDescription? track = StreamDescription.Backchannel(Sdp(Dahua), Address, ("PCMU", 44100));

        Assert.Equal(("PCMA", 8), (track?.Codec, track?.PayloadType));
    }

    [Fact]
    public void A_track_with_only_codecs_the_talk_cannot_send_says_so()
    {
        AudioTrackDescription? track = StreamDescription.Backchannel(Sdp("v=0\r\nm=audio 0 RTP/AVP 110\r\na=rtpmap:110 MPEG4-GENERIC/16000\r\na=sendonly\r\n"), Address);

        Assert.NotNull(track);
        Assert.StartsWith(AudioTrackDescription.UnsupportedPrefix, track.Codec, StringComparison.Ordinal);
    }

    private static ReadOnlyMemory<byte> Sdp(string text) => Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n"));
}
