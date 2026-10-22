using Bullseye.Diagnostics;
using Bullseye.Media.Ingest.Rtsp;
using Rtsp.Messages;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>An address with a login in its path goes onto the wire as it is written, and nothing in it can end the request line.</summary>
public class RawUriTests
{
    private static readonly Uri Stored = new($"rtsp://192.0.2.1:554/user={StreamLogin.UserPlaceholder}_password={StreamLogin.PasswordPlaceholder}_channel=1_stream=0.sdp?real_stream");

    [Theory]
    [InlineData("rtsp://192.0.2.1/a\r\nb")]
    [InlineData("rtsp://192.0.2.1/a\nb")]
    [InlineData("rtsp://192.0.2.1/a b")]
    [InlineData("rtsp://192.0.2.1/a\tb")]
    [InlineData("rtsp://192.0.2.1/a\u007Fb")]
    public void A_space_or_control_character_in_the_address_is_refused(string text)
    {
        Assert.Throws<ArgumentException>(() => new RawUri(text));
    }

    [Fact]
    public void A_line_break_in_a_password_is_filled_encoded_and_the_address_is_accepted()
    {
        Uri filled = StreamLogin.Fill(Stored, "viewer", "a\r\nb");

        Assert.Equal("rtsp://192.0.2.1:554/user=viewer_password=a%0D%0Ab_channel=1_stream=0.sdp?real_stream", filled.OriginalString);
        Assert.Equal(filled.OriginalString, new RawUri(filled.OriginalString).ToString());
    }

    [Theory]
    [InlineData("a_b@c%41")]
    [InlineData("50%off")]
    public void The_text_the_digest_signs_is_the_text_of_the_request_line(string password)
    {
        var address = new RawUri(StreamLogin.Fill(Stored, "viewer", password).OriginalString);
        var request = new RtspRequestDescribe { RtspUri = address };

        // The session signs request.RtspUri.ToString() (Authorize); the library writes the same call into the request line.
        using var wire = new MemoryStream();
        request.SendTo(wire);
        string sent = System.Text.Encoding.ASCII.GetString(wire.ToArray());
        Assert.StartsWith("DESCRIBE " + address.ToString() + " RTSP/1.0", sent, StringComparison.Ordinal);
        Assert.Equal($"rtsp://192.0.2.1:554/user=viewer_password={password}_channel=1_stream=0.sdp?real_stream", request.RtspUri!.ToString());
    }
}
