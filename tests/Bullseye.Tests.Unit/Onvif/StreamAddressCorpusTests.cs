using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Onvif;

/// <summary>
/// The stream addresses that real ONVIF cameras return, by vendor (hosts from the documentation range, logins
/// made up), and what the box does with each: record it as it is, take the login out and keep it apart
///, or refuse it. Every refusal here is one a person would agree with: the login sits where
/// nothing can tell it from the rest of the address.
/// </summary>
public class StreamAddressCorpusTests
{
    private static readonly Uri Device = new("https://192.0.2.7:443/onvif/device_service");

    public static TheoryData<string, string, string, string> Usable_as_is => new()
    {
        // Dahua and its OEMs (Amcrest, Lorex).
        { "Dahua", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", "main stream" },
        { "Dahua", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=1&unicast=true&proto=Onvif", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=1&unicast=true&proto=Onvif", "sub stream" },
        { "Dahua", "rtsp://192.0.2.7:554/cam/playback?channel=1&starttime=2026_10_22_10_00_00&endtime=2026_10_22_10_05_00", "rtsp://192.0.2.7:554/cam/playback?channel=1&starttime=2026_10_22_10_00_00&endtime=2026_10_22_10_05_00", "playback form" },
        { "Dahua", "rtsp://192.168.1.108:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", "its own LAN address behind an HTTPS device service: the host the server reached it on is kept" },
        { "Dahua", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&authbasic=64", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&authbasic=64", "authbasic as the flag some firmware writes: kept as it is" },
        { "Amcrest", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0", "Amcrest" },
        { "Lorex", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", "Lorex" },

        // Other makers.
        { "Hikvision", "rtsp://192.0.2.7:554/Streaming/Channels/101?transportmode=unicast&profile=Profile_1", "rtsp://192.0.2.7:554/Streaming/Channels/101?transportmode=unicast&profile=Profile_1", "ISAPI main" },
        { "Hikvision", "rtsp://192.0.2.7:554/ISAPI/Streaming/channels/102", "rtsp://192.0.2.7:554/ISAPI/Streaming/channels/102", "ISAPI sub" },
        { "Uniview", "rtsp://192.0.2.7:554/media/video1", "rtsp://192.0.2.7:554/media/video1", "media/video" },
        { "Uniview", "rtsp://192.0.2.7:554/unicast/c1/s0/live", "rtsp://192.0.2.7:554/unicast/c1/s0/live", "unicast form" },
        { "Reolink", "rtsp://192.0.2.7:554/h264Preview_01_main", "rtsp://192.0.2.7:554/h264Preview_01_main", "h264Preview" },
        { "Reolink", "rtsp://192.0.2.7:554/Preview_01_sub", "rtsp://192.0.2.7:554/Preview_01_sub", "Preview" },
        { "Axis", "rtsp://192.0.2.7:554/axis-media/media.amp?videocodec=h264&camera=1", "rtsp://192.0.2.7:554/axis-media/media.amp?videocodec=h264&camera=1", "media.amp" },
        { "Axis", "rtsp://192.0.2.7/axis-media/media.amp?videocodec=h265&resolution=1920x1080&fps=25", "rtsp://192.0.2.7/axis-media/media.amp?videocodec=h265&resolution=1920x1080&fps=25", "media.amp with a resolution" },
        { "Tapo", "rtsp://192.0.2.7:554/stream1", "rtsp://192.0.2.7:554/stream1", "TP-Link Tapo" },
        { "TP-Link", "rtsp://192.0.2.7:554/stream2", "rtsp://192.0.2.7:554/stream2", "TP-Link sub" },
        { "Hanwha", "rtsp://192.0.2.7:558/profile2/media.smp", "rtsp://192.0.2.7:558/profile2/media.smp", "Wisenet" },
        { "Hanwha", "rtsp://192.0.2.7/onvif-media/media.amp?profile=profile_1_h264&sessiontimeout=60&streamtype=unicast", "rtsp://192.0.2.7/onvif-media/media.amp?profile=profile_1_h264&sessiontimeout=60&streamtype=unicast", "onvif-media" },
        { "Milesight", "rtsp://192.0.2.7:554/main", "rtsp://192.0.2.7:554/main", "main" },
        { "Foscam", "rtsp://192.0.2.7:88/videoMain", "rtsp://192.0.2.7:88/videoMain", "videoMain" },
    };

    public static TheoryData<string, string, string, string, string> Usable_with_the_login_taken_out => new()
    {
        // The login in the query, as Dahua firmware that writes it does.
        { "Dahua", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif&user=sim-user&password=sim-password", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif&user=%7Busername%7D&password=%7Bpassword%7D", "sim-user", "sim-password" },
        { "Dahua", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&user=sim-user&password=sim-password&unicast=true&proto=Onvif", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&user=%7Busername%7D&password=%7Bpassword%7D&unicast=true&proto=Onvif", "sim-user", "sim-password" },

        // Dahua's authbasic holding Base64(user:password): taken out, refilled when dialled.
        { "Dahua", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&authbasic=" + Convert.ToBase64String("sim-user:sim-password"u8.ToArray()), "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&authbasic=%7Bauthbasic%7D", "sim-user", "sim-password" },

        // The login before the host.
        { "Dahua", "rtsp://sim-user:sim-password@192.0.2.7:554/cam/realmonitor?channel=1&subtype=0", "rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0", "sim-user", "sim-password" },
        { "Hikvision", "rtsp://sim-user:sim-password@192.0.2.7:554/Streaming/Channels/101", "rtsp://192.0.2.7:554/Streaming/Channels/101", "sim-user", "sim-password" },
        { "Reolink", "rtsp://192.0.2.7:554/h264Preview_01_main?user=sim-user&password=sim-password", "rtsp://192.0.2.7:554/h264Preview_01_main?user=%7Busername%7D&password=%7Bpassword%7D", "sim-user", "sim-password" },
        { "Foscam", "rtsp://192.0.2.7:88/videoMain?usr=sim-user&pwd=sim-password", "rtsp://192.0.2.7:88/videoMain?usr=%7Busername%7D&pwd=%7Bpassword%7D", "sim-user", "sim-password" },

        // The login in the path, as Xiongmai-style cameras write it (values as written, not decoded).
        { "NVT", "rtsp://192.0.2.7:554/user=sim-user_password=sim-password_channel=1_stream=0.sdp?real_stream", "rtsp://192.0.2.7:554/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=0.sdp?real_stream", "sim-user", "sim-password" },
        { "NVT", "rtsp://192.0.2.7:554/user=sim-user&password=sim-password&channel=1&stream=0.sdp?real_stream", "rtsp://192.0.2.7:554/user=%7Busername%7D&password=%7Bpassword%7D&channel=1&stream=0.sdp?real_stream", "sim-user", "sim-password" },
        { "NVT", "rtsp://192.0.2.7:554/user=sim-user;password=sim-password;channel=1;stream=0.sdp?real_stream", "rtsp://192.0.2.7:554/user=%7Busername%7D;password=%7Bpassword%7D;channel=1;stream=0.sdp?real_stream", "sim-user", "sim-password" },
        { "NVT", "rtsp://192.0.2.7:554/user=admin_password=_channel=1_stream=0.sdp?real_stream", "rtsp://192.0.2.7:554/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=0.sdp?real_stream", "admin", string.Empty },
        { "NVT", "rtsp://192.0.2.7:554/user=admin_password=a_b@c%41_channel=1_stream=0.sdp?real_stream", "rtsp://192.0.2.7:554/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=0.sdp?real_stream", "admin", "a_b@c%41" },
    };

    public static TheoryData<string, string, string> Refused => new()
    {
        { "Any", "rtsp://192.0.2.7/live;secret=sim-password/main", "a secret-named parameter in the path that is not a user or password name cannot be told from the rest of the path" },
        { "Any", "rtsp://192.0.2.7/user=a_password=b_channel=1_secret=c", "a second secret in the path beside a login" },
        { "Any", "rtsp://sim-user:sim-password@192.0.2.7/x?user=other&password=other", "two different logins" },
        { "Any", "rtsp://sim-user:12#34@192.0.2.7/x", "a # in a password before the host cuts it short" },
        { "Any", "rtsp://192.0.2.7/user=a_password=%7Bpassword%7D_c=1?pwd=sim-password", "a placeholder the camera wrote itself" },
        { "Any", "http://192.0.2.7/snapshot.jpg", "not an RTSP address" },
    };

    [Theory]
    [MemberData(nameof(Usable_as_is))]
    public void An_address_that_holds_no_login_is_recorded_as_the_camera_wrote_it_on_the_host_the_box_reached_it_on(string vendor, string written, string stored, string shape)
    {
        (Uri address, (string User, string Password)? login) = OnvifCameraReader.TakeLogin(new Uri(written), Device);

        Assert.Equal(stored, address.OriginalString);
        Assert.Null(login);
        Assert.False(SecretRedactor.HoldsLogin(address), $"{vendor} {shape}");
    }

    [Theory]
    [MemberData(nameof(Usable_with_the_login_taken_out))]
    public void An_address_with_a_login_is_kept_with_placeholders_and_the_login_goes_apart(string vendor, string written, string stored, string user, string password)
    {
        (Uri address, (string User, string Password)? login) = OnvifCameraReader.TakeLogin(new Uri(written), Device);

        Assert.Equal(stored, address.OriginalString);
        Assert.Equal((user, password), login);
        Assert.False(SecretRedactor.HoldsLogin(address), vendor);
        Assert.DoesNotContain(string.IsNullOrEmpty(password) ? "\u0001" : password, address.OriginalString, StringComparison.Ordinal);

        // Dialled, the camera gets the address it wrote.
        string dialled = StreamLogin.Fill(address, user, password).OriginalString;
        Assert.Equal(new Uri(written.Replace("sim-user:sim-password@", string.Empty, StringComparison.Ordinal)).OriginalString, dialled);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void An_address_whose_login_cannot_be_told_from_the_rest_of_it_is_refused(string vendor, string written, string why)
    {
        OnvifException error = Assert.Throws<OnvifException>(() => OnvifCameraReader.TakeLogin(new Uri(written), Device));

        Assert.False(string.IsNullOrEmpty(error.Check), $"{vendor}: {why}");
        Assert.DoesNotContain("sim-password", error.Check ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.7", error.Check ?? string.Empty, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("H264", true)]
    [InlineData("h264", true)]
    [InlineData("H.264", true)]
    [InlineData("H.264+", true)]
    [InlineData("H264 High", true)]
    [InlineData("H265", true)]
    [InlineData("H.265", true)]
    [InlineData("H265+", true)]
    [InlineData("HEVC", true)]
    [InlineData("AVC", true)]
    [InlineData("JPEG", false)]
    [InlineData("MPEG4", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_codec_is_recordable_however_the_camera_spells_h264_and_h265(string? encoding, bool recordable)
    {
        Assert.Equal(recordable, OnvifCameraReader.IsRecordable(encoding));
    }
}
