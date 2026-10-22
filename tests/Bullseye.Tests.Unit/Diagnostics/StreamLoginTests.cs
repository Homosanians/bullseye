using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>A login typed into a stream link: taken out before the host, kept apart with placeholders in the query.</summary>
public class StreamLoginTests
{
    [Theory]
    [InlineData("rtsp://viewer:secret@192.0.2.10:554/main", "rtsp://192.0.2.10:554/main", "viewer", "secret")]
    [InlineData("rtsp://viewer:p@ss:w0rd@192.0.2.10/main", "rtsp://192.0.2.10/main", "viewer", "p@ss:w0rd")]
    [InlineData("rtsp://viewer:p%40ss%3Aw0rd%2F%3F%23@192.0.2.10/main", "rtsp://192.0.2.10/main", "viewer", "p@ss:w0rd/?#")]
    [InlineData("rtsps://vi%20ewer:a+b@cam.lan/main?channel=1", "rtsps://cam.lan/main?channel=1", "vi ewer", "a+b")]
    [InlineData("rtsp://viewer@192.0.2.10/main", "rtsp://192.0.2.10/main", "viewer", "")]
    [InlineData("RTSP://viewer:secret@192.0.2.10", "RTSP://192.0.2.10", "viewer", "secret")]
    public void A_login_before_the_host_is_taken_out_decoded(string typed, string address, string user, string password)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal((address, user, password, true, false, StreamLogin.TakeProblem.None), (taken.Address, taken.UserName, taken.Password, taken.FromUserInfo, taken.FromQuery, taken.Problem));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10/live?user=viewer&password=secret&channel=1", "rtsp://192.0.2.10/live?user=%7Busername%7D&password=%7Bpassword%7D&channel=1", "viewer", "secret")]
    [InlineData("rtsp://192.0.2.10/live?username=viewer&pwd=p%40ss%26w0rd", "rtsp://192.0.2.10/live?username=%7Busername%7D&pwd=%7Bpassword%7D", "viewer", "p@ss&w0rd")]
    [InlineData("rtsp://192.0.2.10/live?PWD=secret&USER=viewer#x", "rtsp://192.0.2.10/live?PWD=%7Bpassword%7D&USER=%7Busername%7D#x", "viewer", "secret")]
    [InlineData("rtsp://192.0.2.10/live?password=secret", "rtsp://192.0.2.10/live?password=%7Bpassword%7D", "", "secret")]
    [InlineData("rtsp://192.0.2.10/live?user=admin", "rtsp://192.0.2.10/live?user=%7Busername%7D", "admin", "")]
    public void A_login_in_the_query_even_a_user_name_alone_is_replaced_by_placeholders(string typed, string address, string user, string password)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal((address, user, password, false, true), (taken.Address, taken.UserName, taken.Password, taken.FromUserInfo, taken.FromQuery));
        Assert.True(StreamLogin.HasPlaceholders(new Uri(taken.Address)));
        Assert.False(SecretRedactor.HoldsLogin(new Uri(taken.Address)));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10/main")]
    [InlineData("rtsp://192.0.2.10/main?channel=1&subtype=0")]
    [InlineData("rtsp://192.0.2.10/main#password=secret")]
    [InlineData("http://viewer:secret@192.0.2.10/main")]
    [InlineData("not a link")]
    public void A_link_without_a_login_before_the_host_or_in_the_query_is_handed_back_as_it_is(string typed)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal((typed, false, false, false), (taken.Address, taken.FromUserInfo, taken.FromQuery, taken.HasLogin));
    }

    [Theory]
    [InlineData("rtsp://viewer:one@192.0.2.10/main?user=viewer&pwd=two")]
    [InlineData("rtsp://192.0.2.10/main?password=a&password=b")]
    [InlineData("rtsp://192.0.2.10/main?user=a&username=b&pwd=x")]
    public void Two_different_logins_in_one_link_conflict(string typed)
    {
        Assert.Equal(StreamLogin.TakeProblem.Conflict, StreamLogin.Take(typed).Problem);
    }

    [Fact]
    public void The_same_login_twice_does_not_conflict()
    {
        Assert.Equal(StreamLogin.TakeProblem.None, StreamLogin.Take("rtsp://viewer:one@192.0.2.10/main?user=viewer&pwd=one").Problem);
    }

    [Theory]
    [InlineData("rtsp://admin:12#34@192.168.1.5/x")]
    [InlineData("rtsp://admin:12/34@192.168.1.5/x")]
    [InlineData("rtsp://cam:ab?cd@192.168.1.5")]
    [InlineData("rtsp://192.168.1.5/x@y")]
    public void A_raw_at_after_the_host_is_refused_and_never_read_with_the_user_name_as_the_host(string typed)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal((StreamLogin.TakeProblem.RawAt, false), (taken.Problem, taken.HasLogin));
        Assert.True(!Uri.TryCreate(typed, UriKind.Absolute, out Uri? parsed) || SecretRedactor.HoldsLogin(parsed));
        string logged = SecretRedactor.RedactAddress(typed);
        Assert.DoesNotContain("12", logged.Replace("192.168.1.5", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("admin", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("ab", logged, StringComparison.Ordinal);
    }

    [Fact]
    public void The_record_of_what_was_taken_prints_no_login()
    {
        Assert.DoesNotContain("secret", StreamLogin.Take("rtsp://viewer:secret@192.0.2.10/main").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_login_is_put_back_where_the_placeholders_are_encoded_only_where_a_query_value_must_be()
    {
        var stored = new Uri("rtsp://192.0.2.10/live?user=%7Busername%7D&pwd=%7Bpassword%7D&channel=1");

        Uri dialled = StreamLogin.Fill(stored, "vi ewer", "p@ss&w0rd=1!");

        Assert.Equal("rtsp://192.0.2.10/live?user=vi%20ewer&pwd=p@ss%26w0rd=1!&channel=1", dialled.OriginalString);
        var plain = new Uri("rtsp://192.0.2.10/main");
        Assert.Same(plain, StreamLogin.Fill(plain, "viewer", "secret"));
    }

    [Theory]
    [InlineData("{password}")]
    [InlineData("%7BPASSWORD%7D")]
    [InlineData("%7Bpassword%7D")]
    [InlineData("{username}")]
    public void A_user_name_that_looks_like_a_placeholder_is_never_read_as_one(string userName)
    {
        var stored = new Uri("rtsp://192.0.2.10/live?user=%7Busername%7D&pwd=%7Bpassword%7D");

        Uri dialled = StreamLogin.Fill(stored, userName, "S3cret!");

        Assert.Equal($"rtsp://192.0.2.10/live?user={StreamLogin.EncodeValue(userName)}&pwd=S3cret!", dialled.OriginalString);
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10/live?user=%7Busername%7D&pwd=%7Bpassword%7D", false)]
    [InlineData("rtsp://192.0.2.10/live?user=%7busername%7d&pwd=%7bpassword%7d", false)]
    [InlineData("rtsp://192.0.2.10/live?pwd=%7Bpassword%7D&password=secret", true)]
    [InlineData("rtsp://192.0.2.10/live?pwd=secret", true)]
    [InlineData("rtsp://viewer:x@192.0.2.10/live?pwd=%7Bpassword%7D", true)]
    [InlineData("rtsp://192.168.1.5/%7Bpassword%7D/main", true)]
    [InlineData("rtsp://192.168.1.5/main?x=%7Bpassword%7D", true)]
    [InlineData("rtsp://192.168.1.5/main?pwd=a%7Bpassword%7D", true)]
    [InlineData("rtsp://192.168.1.5/main?user=%7Bpassword%7D", true)]
    [InlineData("rtsp://192.168.1.5/main#%7Busername%7D", true)]
    public void Only_a_placeholder_as_the_whole_value_of_a_login_pair_of_its_kind_is_not_a_login(string address, bool holdsLogin)
    {
        Assert.Equal(holdsLogin, SecretRedactor.HoldsLogin(new Uri(address)));
    }

    [Fact]
    public void A_stray_placeholder_is_never_filled()
    {
        var stored = new Uri("rtsp://192.168.1.5/%7Bpassword%7D/main?x=%7Bpassword%7D");

        Assert.Same(stored, StreamLogin.Fill(stored, "viewer", "S3cret"));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.1:554/user=admin_password=abc123_channel=1_stream=0.sdp?real_stream", "rtsp://192.0.2.1:554/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=0.sdp?real_stream", "admin", "abc123")]
    [InlineData("rtsp://192.0.2.1:554/user=admin&password=abc123&channel=1&stream=0.sdp?real_stream", "rtsp://192.0.2.1:554/user=%7Busername%7D&password=%7Bpassword%7D&channel=1&stream=0.sdp?real_stream", "admin", "abc123")]
    [InlineData("rtsp://192.0.2.1:554/user=admin;password=abc123;channel=1;stream=0.sdp", "rtsp://192.0.2.1:554/user=%7Busername%7D;password=%7Bpassword%7D;channel=1;stream=0.sdp", "admin", "abc123")]
    [InlineData("rtsp://192.0.2.1:554/user=admin_password=_channel=1_stream=0.sdp?real_stream", "rtsp://192.0.2.1:554/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=0.sdp?real_stream", "admin", "")]
    [InlineData("rtsp://192.0.2.1/usr=admin_pwd=abc123_channel=1", "rtsp://192.0.2.1/usr=%7Busername%7D_pwd=%7Bpassword%7D_channel=1", "admin", "abc123")]
    [InlineData("rtsp://192.0.2.1/user=admin_pass=abc123_channel=1", "rtsp://192.0.2.1/user=%7Busername%7D_pass=%7Bpassword%7D_channel=1", "admin", "abc123")]
    [InlineData("rtsp://192.0.2.1/live;password=abc123/main", "rtsp://192.0.2.1/live;password=%7Bpassword%7D/main", "", "abc123")]
    [InlineData("rtsp://192.0.2.80/live;password=made-up-secret/main", "rtsp://192.0.2.80/live;password=%7Bpassword%7D/main", "", "made-up-secret")]
    [InlineData("rtsp://192.0.2.1/user=admin_password=a_b@c%41_channel=1_stream=0.sdp?real_stream", "rtsp://192.0.2.1/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=0.sdp?real_stream", "admin", "a_b@c%41")]
    public void A_login_in_the_path_is_taken_as_written_and_replaced_by_placeholders(string typed, string address, string user, string password)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal((address, user, password, false, false, true, StreamLogin.TakeProblem.None), (taken.Address, taken.UserName, taken.Password, taken.FromUserInfo, taken.FromQuery, taken.FromPath, taken.Problem));
        var stored = new Uri(taken.Address);
        Assert.True(StreamLogin.HasPlaceholders(stored));
        Assert.False(SecretRedactor.HoldsLogin(stored));
        Assert.True(SecretRedactor.HoldsLogin(new Uri(typed)));
    }

    [Theory]
    [InlineData("admin", "abc123", "rtsp://192.0.2.1:554/user=admin_password=abc123_channel=1_stream=0.sdp?real_stream")]
    [InlineData("admin", "a_b@c%41", "rtsp://192.0.2.1:554/user=admin_password=a_b@c%41_channel=1_stream=0.sdp?real_stream")]
    [InlineData("admin", "p/q?r#s t", "rtsp://192.0.2.1:554/user=admin_password=p%2Fq%3Fr%23s%20t_channel=1_stream=0.sdp?real_stream")]
    public void A_path_login_is_put_back_as_the_camera_expects_it_raw_except_what_would_end_the_path(string user, string password, string dialled)
    {
        var stored = new Uri("rtsp://192.0.2.1:554/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=0.sdp?real_stream");

        Assert.Equal(dialled, StreamLogin.Fill(stored, user, password).OriginalString);
    }

    [Fact]
    public void A_path_login_taken_and_put_back_is_the_address_the_camera_wrote()
    {
        const string Written = "rtsp://192.0.2.1:554/user=admin_password=a_b@c%41_channel=1_stream=0.sdp?real_stream";
        StreamLogin.Taken taken = StreamLogin.Take(Written);

        Assert.Equal(Written, StreamLogin.Fill(new Uri(taken.Address), taken.UserName, taken.Password).OriginalString);
    }

    [Fact]
    public void A_path_login_beside_a_different_login_before_the_host_or_in_the_query_conflicts()
    {
        Assert.Equal(StreamLogin.TakeProblem.Conflict, StreamLogin.Take("rtsp://viewer:one@192.0.2.1/user=admin_password=abc123_channel=1").Problem);
        Assert.Equal(StreamLogin.TakeProblem.Conflict, StreamLogin.Take("rtsp://192.0.2.1/user=admin_password=abc123_channel=1?pwd=other").Problem);
    }

    [Theory]
    [InlineData("rtsp://192.0.2.1/user=1/main")]
    [InlineData("rtsp://192.0.2.1/live/account=5")]
    [InlineData("rtsp://192.0.2.1/axis-media/media.amp?videocodec=h264&camera=1")]
    public void A_user_name_alone_in_the_path_is_not_known_to_be_a_login(string typed)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal((typed, false), (taken.Address, taken.HasLogin));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.1/user=%7Busername%7D_password=%7Bpassword%7D_channel=1", false)]
    [InlineData("rtsp://192.0.2.1/user=admin_password=%7Bpassword%7D_channel=1", false)]
    [InlineData("rtsp://192.0.2.1/user=%7Busername%7D_password=%7Busername%7D_channel=1", true)]
    [InlineData("rtsp://192.0.2.1/user=%7Busername%7D_password=abc123_channel=1", true)]
    [InlineData("rtsp://192.0.2.1/x%7Bpassword%7D/main", true)]
    public void Only_a_placeholder_as_the_whole_value_of_a_path_login_of_its_kind_is_not_a_login(string address, bool holdsLogin)
    {
        Assert.Equal(holdsLogin, SecretRedactor.HoldsLogin(new Uri(address)));
    }

    [Theory]
    [InlineData("rtsp://admin:Ab/c9=@192.0.2.1:554/live", "Ab/c9=")]
    [InlineData("rtsp://admin:x/y=z@192.0.2.1:554/live?channel=1", "x/y=z")]
    [InlineData("rtsp://admin:p@ss/w=rd@192.0.2.1:554/live", "ss/w=rd")]
    public void A_user_info_whose_password_has_a_slash_and_an_equals_sign_is_still_taken_out_whole(string address, string password)
    {
        string redacted = SecretRedactor.RedactAddress(address);

        Assert.DoesNotContain("admin", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain(password, redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("c9", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("y=z", redacted, StringComparison.Ordinal);
        Assert.Contains("192.0.2.1", redacted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rtsp://192.0.2.1:554/user=admin_password=abc123_channel=1_stream=0.sdp?real_stream")]
    [InlineData("rtsp://192.0.2.1:554/user=admin&password=abc123&channel=1&stream=0.sdp")]
    [InlineData("rtsp://192.0.2.1:554/user=admin;password=abc123;channel=1")]
    [InlineData("rtsp://192.0.2.1:554/live;pwd=abc123/main")]
    [InlineData("rtsp://192.0.2.1:554/user=admin_password=a_b@c%41_channel=1_stream=0.sdp")]
    public void The_redactor_prints_neither_the_user_nor_the_password_of_a_path_login(string address)
    {
        string redacted = SecretRedactor.RedactAddress(address);

        Assert.DoesNotContain("abc123", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("a_b@c", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("c%41", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("%41", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("admin", redacted, StringComparison.Ordinal);
        Assert.Contains("***", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void A_real_user_info_ahead_of_the_host_is_cut_even_when_a_path_login_has_an_at_sign()
    {
        string redacted = SecretRedactor.RedactAddress("rtsp://front:hunter2@192.0.2.1:554/user=admin_password=y@z_channel=1");

        Assert.DoesNotContain("front", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("admin", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("y@z", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("z_", redacted, StringComparison.Ordinal);
        Assert.Contains("192.0.2.1", redacted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rtsp://192.0.2.1/user=admin_password=a_b_channel=1_stream=0.sdp", "a_b")]
    [InlineData("rtsp://192.0.2.1/user=admin_password=a_b=c_channel=1_stream=0.sdp", "a_b=c")]
    [InlineData("rtsp://192.0.2.1/user=admin&password=a&b=c&channel=1&stream=0.sdp", "a&b=c")]
    [InlineData("rtsp://192.0.2.1/user=admin;password=a;b=c;channel=1;stream=0.sdp", "a;b=c")]
    [InlineData("rtsp://192.0.2.1/user=admin_password=x_y=z_w=v_channel=1", "x_y=z_w=v")]
    public void Only_a_known_key_ends_a_path_password_so_a_password_with_a_name_equals_in_it_is_taken_whole(string typed, string password)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal(password, taken.Password);
        Assert.DoesNotContain(password.Split(['_', '&', ';'])[^1], taken.Address.Replace("channel=1", string.Empty, StringComparison.Ordinal).Replace("stream=0.sdp", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(typed, StreamLogin.Fill(new Uri(taken.Address), taken.UserName, taken.Password).OriginalString);
        Assert.False(SecretRedactor.HoldsLogin(new Uri(taken.Address)));
    }

    [Fact]
    public void A_flag_authbasic_stays_in_the_address_as_it_is()
    {
        const string Flag = "rtsp://192.0.2.1/cam/realmonitor?channel=1&subtype=0&authbasic=64";
        StreamLogin.Taken taken = StreamLogin.Take(Flag);

        Assert.Equal((Flag, false), (taken.Address, taken.HasLogin));
        Assert.False(SecretRedactor.HoldsLogin(new Uri(Flag)));
    }

    [Fact]
    public void An_authbasic_holding_a_login_is_taken_out_and_refilled_as_base64()
    {
        string written = "rtsp://192.0.2.1/cam/realmonitor?channel=1&subtype=0&authbasic=" + Convert.ToBase64String("sim-user:p@ss:word"u8.ToArray());
        StreamLogin.Taken taken = StreamLogin.Take(written);

        Assert.Equal(("sim-user", "p@ss:word", true), (taken.UserName, taken.Password, taken.FromQuery));
        Assert.Equal("rtsp://192.0.2.1/cam/realmonitor?channel=1&subtype=0&authbasic=%7Bauthbasic%7D", taken.Address);
        Assert.True(SecretRedactor.HoldsLogin(new Uri(written)));
        Assert.False(SecretRedactor.HoldsLogin(new Uri(taken.Address)));
        Assert.Equal(StreamLogin.EncodeValue(Convert.ToBase64String("sim-user:p@ss:word"u8.ToArray())), StreamLogin.Fill(new Uri(taken.Address), "sim-user", "p@ss:word").Query.Split("authbasic=")[1]);
    }

    [Theory]
    [InlineData("c2ltLXVzZXI6c2ltLXBhc3M")]
    [InlineData("c2ltLXVzZXI6c2ltLXBhc3M=")]
    [InlineData("c2ltLXVzZXI6c2ltLXBhc3M%3D")]
    [InlineData("c2ltLXVzZXI6c2ltLXBhc3N-")]
    public void An_authbasic_login_is_taken_out_and_masked_whatever_its_base64_spelling(string value)
    {
        string written = $"rtsp://192.0.2.1/cam/realmonitor?channel=1&authbasic={value}";
        StreamLogin.Taken taken = StreamLogin.Take(written);

        Assert.Equal("sim-user", taken.UserName);
        Assert.StartsWith("sim-pass", taken.Password, StringComparison.Ordinal);
        Assert.True(SecretRedactor.HoldsLogin(new Uri(written)));
        Assert.DoesNotContain("c2ltLXVz", SecretRedactor.RedactAddress(written), StringComparison.Ordinal);
        Assert.Contains("authbasic=***", SecretRedactor.RedactAddress(written), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rtsp://192.0.2.1/x?authbasic=64")]
    [InlineData("rtsp://192.0.2.1/x?authbasic=%7Bauthbasic%7D&channel=1")]
    public void The_authbasic_flag_and_the_placeholder_are_not_masked(string address)
    {
        Assert.Equal(address, SecretRedactor.RedactAddress(address));
    }

    [Fact]
    public void A_user_info_with_a_raw_slash_in_its_password_is_cut_beside_a_path_login_with_an_at_sign()
    {
        string redacted = SecretRedactor.RedactAddress("rtsp://admin:pw/x@192.0.2.1:554/user=front_password=y@z_channel=1");

        Assert.DoesNotContain("admin", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("pw/x", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("front", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("y@z", redacted, StringComparison.Ordinal);
        Assert.Contains("192.0.2.1", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void An_authbasic_beside_a_different_user_conflicts()
    {
        string basic = Convert.ToBase64String("one:two"u8.ToArray());

        Assert.Equal(StreamLogin.TakeProblem.Conflict, StreamLogin.Take($"rtsp://192.0.2.1/x?authbasic={basic}&user=other").Problem);
    }
}
