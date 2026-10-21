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
    [InlineData("rtsp://192.0.2.10/live;password=secret/main")]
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
}
