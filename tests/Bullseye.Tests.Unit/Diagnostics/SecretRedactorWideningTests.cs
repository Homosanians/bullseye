using System.Diagnostics;
using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

public class SecretRedactorWideningTests
{
    [Theory]
    [InlineData("pw")]
    [InlineData("psw")]
    [InlineData("pswd")]
    [InlineData("passphrase")]
    [InlineData("secret")]
    [InlineData("token")]
    [InlineData("key")]
    [InlineData("auth")]
    [InlineData("authorization")]
    [InlineData("PassPhrase")]
    [InlineData("TOKEN")]
    public void The_wider_set_of_names_is_masked_in_a_query(string name)
    {
        Assert.Equal(
            $"rtsp://192.0.2.10/live?{name}=***",
            SecretRedactor.RedactAddress($"rtsp://192.0.2.10/live?{name}=hunter2"));
        Assert.True(SecretRedactor.HoldsPasswordParameter($"rtsp://192.0.2.10/live?{name}=hunter2"));
    }

    [Theory]
    [InlineData("rtsp://h/live?userpassword=hunter2", "rtsp://h/live?userpassword=***")]
    [InlineData("rtsp://h/live?adminPwd=hunter2", "rtsp://h/live?adminPwd=***")]
    [InlineData("rtsp://h/live?camPasswd=hunter2", "rtsp://h/live?camPasswd=***")]
    [InlineData("rtsp://h/live?userpass=1", "rtsp://h/live?userpass=***")]
    [InlineData("rtsp://h/live?monkey=1", "rtsp://h/live?monkey=1")]
    [InlineData("rtsp://h/live?author=1&keyboard=2&tokens=3&secrets=4", "rtsp://h/live?author=1&keyboard=2&tokens=3&secrets=4")]
    [InlineData("rtsp://h/live?authority=1", "rtsp://h/live?authority=1")]
    public void A_name_that_merely_contains_a_word_is_masked_only_when_it_ends_in_password_passwd_or_pwd(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
        Assert.Equal(expected != address, SecretRedactor.HoldsPasswordParameter(address));
    }

    [Theory]
    [InlineData("rtsp://h/live?token:hunter2", "rtsp://h/live?token:***")]
    [InlineData("rtsp://h/live?x=1&pwd:hunter2", "rtsp://h/live?x=1&pwd:***")]
    [InlineData("login failed, password:hunter2 for cam", "login failed, password:*** for cam")]
    [InlineData("rtsp://h/pwd:hunter2/stream", "rtsp://h/pwd:***/stream")]
    public void A_name_and_value_may_be_joined_by_a_colon(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
    }

    [Theory]
    [InlineData("a colon with nothing after it: key: not a secret", "a colon with nothing after it: key: not a secret")]
    [InlineData("rtsp://auth:554/live", "rtsp://auth:554/live")]
    [InlineData("rtsp://key:554/live", "rtsp://key:554/live")]
    [InlineData("see key://x and auth://y", "see key://x and auth://y")]
    public void A_colon_that_is_not_followed_by_a_value_or_that_sits_in_the_host_is_left_alone(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(text));
        Assert.False(SecretRedactor.HoldsPasswordParameter(text));
    }

    [Fact]
    public void An_authorization_header_is_masked_with_its_scheme_to_the_end_of_the_line()
    {
        Assert.Equal(
            "sent Authorization: ***\nnext line",
            SecretRedactor.RedactAddress("sent Authorization: Bearer abc.def\nnext line"));
        Assert.Equal(
            "Authorization:***\r\nx",
            SecretRedactor.RedactAddress("Authorization:Digest username=\"a\", response=\"b\"\r\nx"));
    }

    [Theory]
    [InlineData("rtsp://h/live?pass%77ord=hunter2", "rtsp://h/live?pass%77ord=***")]
    [InlineData("rtsp://h/live?%70wd=hunter2", "rtsp://h/live?%70wd=***")]
    [InlineData("rtsp://h/live?%54oken%3Dhunter2", "rtsp://h/live?%54oken%3D***")]
    [InlineData("rtsp://h/live?user%70assword=hunter2", "rtsp://h/live?user%70assword=***")]
    [InlineData("rtsp://h/a%20b?c=%7E&%70wd=hunter2", "rtsp://h/a%20b?c=%7E&%70wd=***")]
    [InlineData("rtsp://h/live?pwd=a%26b%2Fc", "rtsp://h/live?pwd=***")]
    public void A_percent_encoded_name_is_found_and_the_text_outside_the_mask_is_kept_as_written(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
        Assert.True(SecretRedactor.HoldsPasswordParameter(address));
    }

    [Fact]
    public void Percent_encoding_outside_the_mask_is_never_undone()
    {
        Assert.Equal(
            "rtsp://h/a%2Fb%7Ec?x=%41%26&pwd=***",
            SecretRedactor.RedactAddress("rtsp://u:p@h/a%2Fb%7Ec?x=%41%26&pwd=1"));
        Assert.Equal(
            "rtsp://h/a%2Fb?x=%41&pwd=***",
            SecretRedactor.RedactAddress(new Uri("rtsp://u:p@h/a%2Fb?x=%41&pwd=1")));
    }

    [Theory]
    [InlineData("rtsp://h/live?pwd=ab&cd=ef&x=1", "rtsp://h/live?pwd=***")]
    [InlineData("rtsp://h/live?a=1&pwd=x&b=2", "rtsp://h/live?a=1&pwd=***")]
    [InlineData("rtsp://h/live?pwd=a/b?c", "rtsp://h/live?pwd=***")]
    [InlineData("rtsp://h/live?pwd=a#b", "rtsp://h/live?pwd=***#b")]
    [InlineData("rtsp://h/live?pwd=ab;x=1", "rtsp://h/live?pwd=***")]
    [InlineData("rtsp://h/live?pwd=pa;ss=word", "rtsp://h/live?pwd=***")]
    [InlineData("rtsp://h/live?pwd=a;b&c", "rtsp://h/live?pwd=***")]
    [InlineData("failed: rtsp://h/live?pwd=ab&cd next words", "failed: rtsp://h/live?pwd=*** next words")]
    public void In_a_query_a_password_runs_to_the_end_of_the_query(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
    }

    [Theory]
    [InlineData("rtsp://h/pwd=ab/stream1", "rtsp://h/pwd=***/stream1")]
    [InlineData("rtsp://h/pwd=a&b/stream1", "rtsp://h/pwd=***/stream1")]
    [InlineData("rtsp://h/pwd=a;b?x=1", "rtsp://h/pwd=***?x=1")]
    [InlineData("rtsp://h/pwd=a&b=c/stream1", "rtsp://h/pwd=***&b=c/stream1")]
    [InlineData("rtsp://h/pwd=ab#frag", "rtsp://h/pwd=***#frag")]
    public void In_a_path_a_password_runs_to_the_end_of_the_segment_unless_another_parameter_follows(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
    }

    [Theory]
    [InlineData("rtsp://h/live#pwd=abc", "rtsp://h/live#pwd=***")]
    [InlineData("rtsp://h/live?x=1#token=abc&y=2", "rtsp://h/live?x=1#token=***")]
    [InlineData("rtsp://h/live#a=1&key=abc/def", "rtsp://h/live#a=1&key=***")]
    public void A_fragment_is_treated_like_a_query(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
        Assert.True(SecretRedactor.HoldsPasswordParameter(address));
    }

    [Theory]
    [InlineData("rtsp://h/live?first_pass=2", "rtsp://h/live?first_pass=***")]
    [InlineData("rtsp://h/live?x-password=1", "rtsp://h/live?x-password=***")]
    [InlineData("rtsp://h/live?api-key=1&b=2", "rtsp://h/live?api-key=***")]
    [InlineData("rtsp://h/live?compass=1&bypass=2", "rtsp://h/live?compass=1&bypass=2")]
    public void A_name_after_a_hyphen_underscore_or_digit_counts_as_a_whole_name_and_is_masked(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
    }

    [Fact]
    public void Masking_twice_changes_nothing()
    {
        string[] samples =
        [
            "rtsp://u:p@h/user=admin&password=x&channel=1.sdp",
            "rtsp://h/live?%70wd=a&b#token=c",
            "Authorization: Bearer abc",
            "rtsp://h/pwd=***/x",
        ];

        foreach (string sample in samples)
        {
            string once = SecretRedactor.RedactAddress(sample);
            Assert.Equal(once, SecretRedactor.RedactAddress(once));
        }
    }

    [Fact]
    public void A_user_name_next_to_a_wider_password_name_is_masked_as_well()
    {
        Assert.Equal(
            "rtsp://h/live?user=***&token=***",
            SecretRedactor.RedactAddress("rtsp://h/live?user=admin&token=abc"));
    }

    [Fact]
    public void A_password_with_an_at_sign_is_removed_with_the_rest_of_the_user_info()
    {
        Assert.Equal("rtsp://h:554/live", SecretRedactor.RedactAddress("rtsp://admin:p@ss@h:554/live"));
    }

    public static TheoryData<string> HostileTexts() =>
    [
        new string('a', 300_000),
        new string('a', 300_000) + "=",
        string.Concat(Enumerable.Repeat("pwd=", 75_000)),
        "rtsp://h/" + string.Concat(Enumerable.Repeat("&pwd=", 60_000)),
        "rtsp://h/?" + string.Concat(Enumerable.Repeat("a&pwd=", 50_000)),
        string.Concat(Enumerable.Repeat("%70wd%3D", 37_500)),
        string.Concat(Enumerable.Repeat("://", 100_000)),
        string.Concat(Enumerable.Repeat("://x@", 60_000)),
        string.Concat(Enumerable.Repeat("user=_", 50_000)),
        "user=" + string.Concat(Enumerable.Repeat("_a", 150_000)),
        "pwd=1 " + string.Concat(Enumerable.Repeat("token:a ", 37_000)),
        string.Concat(Enumerable.Repeat("password", 37_500)),
        string.Concat(Enumerable.Repeat("?#", 150_000)) + "pwd=x",
    ];

    [Theory]
    [MemberData(nameof(HostileTexts))]
    public void A_hostile_text_of_300_kilobytes_is_handled_quickly(string text)
    {
        var watch = Stopwatch.StartNew();

        string redacted = SecretRedactor.RedactAddress(text);
        _ = SecretRedactor.HoldsPasswordParameter(text);

        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
        Assert.True(redacted.Length <= text.Length + 1_000_000);
    }

    [Fact]
    public void A_hostile_text_is_still_masked()
    {
        string text = "rtsp://h/live?" + new string('x', 150_000) + "&pwd=hunter2" + new string('y', 150_000);

        string redacted = SecretRedactor.RedactAddress(text);

        Assert.DoesNotContain("hunter2", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("yyyy", redacted, StringComparison.Ordinal);
    }
}
