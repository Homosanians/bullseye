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

        Assert.Equal((address, user, password, true, false, false), (taken.Address, taken.UserName, taken.Password, taken.FromUserInfo, taken.FromQuery, taken.Conflict));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10/live?user=viewer&password=secret&channel=1", "rtsp://192.0.2.10/live?user=%7Busername%7D&password=%7Bpassword%7D&channel=1", "viewer", "secret")]
    [InlineData("rtsp://192.0.2.10/live?username=viewer&pwd=p%40ss%26w0rd", "rtsp://192.0.2.10/live?username=%7Busername%7D&pwd=%7Bpassword%7D", "viewer", "p@ss&w0rd")]
    [InlineData("rtsp://192.0.2.10/live?PWD=secret&USER=viewer#x", "rtsp://192.0.2.10/live?PWD=%7Bpassword%7D&USER=%7Busername%7D#x", "viewer", "secret")]
    [InlineData("rtsp://192.0.2.10/live?password=secret", "rtsp://192.0.2.10/live?password=%7Bpassword%7D", "", "secret")]
    public void A_login_in_the_query_is_replaced_by_placeholders(string typed, string address, string user, string password)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal((address, user, password, false, true), (taken.Address, taken.UserName, taken.Password, taken.FromUserInfo, taken.FromQuery));
        Assert.True(StreamLogin.HasPlaceholders(new Uri(taken.Address)));
        Assert.False(SecretRedactor.HoldsLogin(new Uri(taken.Address)));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10/main")]
    [InlineData("rtsp://192.0.2.10/main?channel=1&subtype=0")]
    [InlineData("rtsp://192.0.2.10/main?user=admin")]
    [InlineData("rtsp://192.0.2.10/live;password=secret/main")]
    [InlineData("rtsp://192.0.2.10/main#password=secret")]
    [InlineData("http://viewer:secret@192.0.2.10/main")]
    [InlineData("not a link")]
    public void A_link_without_a_login_before_the_host_or_in_the_query_is_handed_back_as_it_is(string typed)
    {
        StreamLogin.Taken taken = StreamLogin.Take(typed);

        Assert.Equal((typed, false, false), (taken.Address, taken.FromUserInfo, taken.FromQuery));
    }

    [Fact]
    public void A_login_before_the_host_and_another_in_the_query_conflict_and_the_same_one_twice_does_not()
    {
        Assert.True(StreamLogin.Take("rtsp://viewer:one@192.0.2.10/main?user=viewer&pwd=two").Conflict);
        Assert.False(StreamLogin.Take("rtsp://viewer:one@192.0.2.10/main?user=viewer&pwd=one").Conflict);
    }

    [Fact]
    public void The_record_of_what_was_taken_prints_no_login()
    {
        Assert.DoesNotContain("secret", StreamLogin.Take("rtsp://viewer:secret@192.0.2.10/main").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_login_is_put_back_percent_encoded_only_where_the_placeholders_are()
    {
        var stored = new Uri("rtsp://192.0.2.10/live?user=%7Busername%7D&pwd=%7Bpassword%7D&channel=1");

        Uri dialled = StreamLogin.Fill(stored, "vi ewer", "p@ss&w0rd=1");

        Assert.Equal("rtsp://192.0.2.10/live?user=vi%20ewer&pwd=p%40ss%26w0rd%3D1&channel=1", dialled.OriginalString);
        var plain = new Uri("rtsp://192.0.2.10/main");
        Assert.Same(plain, StreamLogin.Fill(plain, "viewer", "secret"));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10/live?user=%7Busername%7D&pwd=%7Bpassword%7D", false)]
    [InlineData("rtsp://192.0.2.10/live?user=%7busername%7d&pwd=%7bpassword%7d", false)]
    [InlineData("rtsp://192.0.2.10/live?pwd=%7Bpassword%7D&password=secret", true)]
    [InlineData("rtsp://192.0.2.10/live?pwd=secret", true)]
    [InlineData("rtsp://viewer:x@192.0.2.10/live?pwd=%7Bpassword%7D", true)]
    public void Only_a_placeholder_is_not_a_login_to_the_one_rule(string address, bool holdsLogin)
    {
        Assert.Equal(holdsLogin, SecretRedactor.HoldsLogin(new Uri(address)));
    }
}
