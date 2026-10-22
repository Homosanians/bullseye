using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>
/// A leak oracle for the two ways an address reaches a log or a screen: <see cref="StreamAddressShape.Of(string?)"/> and
/// <see cref="SecretRedactor.RedactAddress(string?)"/>. Each input is built from known secrets (a user name, a password, the
/// Base64 of both) written in every shape seen in the reviews, and neither output may hold the secret or any piece of it of
/// three characters or more. Over-redacting is fine; leaking is not.
/// </summary>
public class RedactionLeakTests
{
    private const string Host = "192.0.2.7";

    private static readonly string[] Users = ["qzv4ko", "qzv@4ko"];

    /// <summary>Passwords that may stand before the host: anything a person can type.</summary>
    private static readonly string[] UserInfoPasswords =
    [
        "Yw8jx2m", "Yw8/jx2m", "Yw8?jx2m", "Yw8#jx2m", "Yw8@jx2m", "Yw8@jx2@m", "Yw8%40jx2m", "Yw8/jx=2m", "Yw8?ab=jx2m", "Yw8#ab=jx2m", "Yw8:jx2m",
    ];

    /// <summary>Passwords that may stand in a path or a query: a path login ends at a '/', '?' or '#' by design.</summary>
    private static readonly string[] PathPasswords =
    [
        "Yw8jx2m", "Yw8@jx2m", "Yw8@jx2@m", "Yw8%40jx2m", "Yw8%41jx2m", "Yw8_jx=2m", "Yw8&jx=2m", "Yw8;jx=2m", "Yw8_jx2m", "Yw8%jx2m",
    ];

    private static string Base64(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));

    private static string UrlSafe(string base64) => base64.TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static IEnumerable<object[]> Inputs()
    {
        foreach (string user in Users)
        {
            foreach (string password in UserInfoPasswords)
            {
                yield return Row($"rtsp://{user}:{password}@{Host}:554/live", [user, password]);
                yield return Row($"rtsp://{user}:{password}@{Host}/live?channel=1&subtype=0", [user, password]);
                yield return Row($"rtsp://{user}:{password}@[2001:db8::7]:554/live", [user, password]);
                yield return Row($"log line: camera at rtsp://{user}:{password}@{Host}:554/live failed", [user, password]);
            }

            foreach (string password in PathPasswords)
            {
                yield return Row($"rtsp://{Host}:554/user={user}_password={password}_channel=1_stream=0.sdp?real_stream", [user, password]);
                yield return Row($"rtsp://{Host}:554/user={user}&password={password}&channel=1&stream=0.sdp", [user, password]);
                yield return Row($"rtsp://{Host}:554/user={user};password={password};channel=1;stream=0.sdp", [user, password]);
                yield return Row($"rtsp://{Host}:554/live;pwd={password}/main", [password]);
                yield return Row($"rtsp://{Host}:554/cam/realmonitor?channel=1&user={user}&password={password}&unicast=true", [user, password]);

                // A real user info beside a path login that holds an '@'.
                foreach (string front in UserInfoPasswords)
                {
                    yield return Row($"rtsp://front9:{front}@{Host}:554/user={user}_password={password}_channel=1", ["front9", front, user, password]);
                }
            }
        }

        yield return Row($"rtsp://{Host}/user=qzv4ko@corp7_password=Yw8@jx2m", ["qzv4ko", "corp7", "Yw8", "jx2m"]);
        yield return Row($"rtsp://{Host}/user=admin@corp7_password=x1x@jx9", ["corp7", "jx9"]);
        yield return Row($"rtsp://my_password=Yw8x2m:pw9@{Host}/live", ["Yw8x2m", "pw9"]);
        yield return Row($"rtsp://user=qzv4ko:Yw8jx2m@{Host}/live", ["qzv4ko", "Yw8jx2m"]);

        // A user-info password with a raw '/' followed by key text.
        yield return Row($"rtsp://u9x3:Yw8/pwd=x1x7@{Host}/live", ["u9x3", "Yw8/pwd=x1x7"]);
        yield return Row($"rtsp://u9x3:Yw8/user=k2k4_password=x1x7@{Host}:554/live?channel=1", ["u9x3", "Yw8/user=k2k4_password=x1x7"]);
        yield return Row($"rtsp://u9x3:Yw8/password=x1x7@{Host}:554/user=qzv4ko_password=jx2m6_channel=1", ["u9x3", "Yw8/password=x1x7", "qzv4ko", "jx2m6"]);

        // A query user name with a raw '&' or ';' in it.
        foreach (string user in new[] { "qzv4ko&jx9m=z1x", "qzv4ko;jx9m=z1x", "qzv4ko&jx9m", "qzv4ko;jx9m" })
        {
            yield return Row($"rtsp://{Host}/cam/realmonitor?channel=1&user={user}&password=Yw8jx2m&unicast=true", [user, "Yw8jx2m"]);
        }

        // authbasic: every spelling of Base64 of "user:password", and every way to write the pair.
        string login = Base64("qzv4ko:Yw8@jx2m");
        string[] spellings = [login, login.TrimEnd('='), UrlSafe(login), UrlSafe(Base64("qzv4ko:Yw8jx2m?")), Base64("qzv4ko:Yw8/jx2m")];
        foreach (string basic in spellings)
        {
            string[] secrets = [basic, "qzv4ko", "Yw8@jx2m"];
            yield return Row($"rtsp://{Host}/cam/realmonitor?channel=1&subtype=0&authbasic={basic}", secrets);
            yield return Row($"rtsp://{Host}/cam/realmonitor?authbasic={basic}&channel=1", secrets);
            yield return Row($"rtsp://{Host}/cam/realmonitor?authbasic={Uri.EscapeDataString(basic)}", [basic, Uri.EscapeDataString(basic)]);
            yield return Row($"{{\"url\":\"rtsp://{Host}/x\",\"authbasic\":\"{basic}\"}}", [basic]);
            yield return Row($"authbasic: {basic}", [basic]);
            yield return Row($"authbasic = {basic}", [basic]);
            yield return Row($"AUTHBASIC={basic}", [basic]);
        }
    }

    /// <summary>A line break inside a secret ends a word for the redactor; only the shape is held to it.</summary>
    public static IEnumerable<object[]> Breaks()
    {
        yield return [$"rtsp://{Host}:554/user=qzv4ko_password=Yw8\r\njx2m_channel=1", new[] { "qzv4ko", "Yw8", "jx2m" }];
        yield return [$"rtsp://qzv4ko:Yw8\r\njx2m@{Host}:554/live", new[] { "qzv4ko", "Yw8", "jx2m" }];
        yield return [$"rtsp://{Host}:554/user=qzv4ko_password=Yw8jx2m_channel=1\r\nINJECTED line", new[] { "qzv4ko", "Yw8jx2m" }];
    }

    private static object[] Row(string input, string[] secrets) => [input, secrets];

    /// <summary>Every piece of three characters or more of every secret, except what the address itself says without a secret in it.</summary>
    private static IEnumerable<string> Pieces(string input, string[] secrets)
    {
        string skeleton = secrets.Aggregate(input, (text, secret) => text.Replace(secret, "\u0001", StringComparison.Ordinal));
        foreach (string secret in secrets)
        {
            for (int length = 3; length <= secret.Length; length++)
            {
                for (int start = 0; start + length <= secret.Length; start++)
                {
                    string piece = secret.Substring(start, length);
                    if (!skeleton.Contains(piece, StringComparison.OrdinalIgnoreCase))
                    {
                        yield return piece;
                    }
                }
            }
        }
    }

    private static void AssertNothingLeaks(string where, string input, string output, string[] secrets)
    {
        foreach (string piece in Pieces(input, secrets).Distinct())
        {
            Assert.False(output.Contains(piece, StringComparison.OrdinalIgnoreCase), $"{where} leaks \"{piece}\": {output}");
        }
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void The_shape_of_an_address_holds_no_secret_or_piece_of_one(string input, string[] secrets)
    {
        AssertNothingLeaks("shape", input, StreamAddressShape.Of(input), secrets);
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void A_redacted_address_holds_no_secret_or_piece_of_one(string input, string[] secrets)
    {
        AssertNothingLeaks("redaction", input, SecretRedactor.RedactAddress(input), secrets);
    }

    [Theory]
    [MemberData(nameof(Breaks))]
    public void A_line_break_in_or_after_a_secret_leaks_nothing_through_the_shape_and_is_never_printed(string input, string[] secrets)
    {
        string shape = StreamAddressShape.Of(input);

        AssertNothingLeaks("shape", input, shape, secrets);
        Assert.DoesNotContain('\r', shape);
        Assert.DoesNotContain('\n', shape);
        Assert.DoesNotContain("INJECTED", shape, StringComparison.Ordinal);
    }

    [Fact]
    public void The_oracle_sees_a_leak_when_there_is_one()
    {
        string[] secrets = ["qzv4ko", "Yw8jx2m"];

        Assert.Throws<Xunit.Sdk.FalseException>(() => AssertNothingLeaks("test", "x", "rtsp://host/Yw8jx", secrets));
        Assert.Throws<Xunit.Sdk.FalseException>(() => AssertNothingLeaks("test", "x", "user zv4k", secrets));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&authbasic=")]
    [InlineData("rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&authbasic=64")]
    public void An_empty_or_flag_authbasic_is_no_login(string address)
    {
        Assert.False(StreamLogin.Take(address).HasLogin);
        Assert.False(SecretRedactor.HoldsLogin(new Uri(address)));
        Assert.Equal(address, SecretRedactor.RedactAddress(address));
        Assert.Equal("rtsp://<camera>:554/cam/realmonitor?channel=…&subtype=…&authbasic=…", StreamAddressShape.Of(address));
    }
}
