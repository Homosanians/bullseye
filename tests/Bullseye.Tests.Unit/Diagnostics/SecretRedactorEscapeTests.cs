using System.Diagnostics;
using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

public class SecretRedactorEscapeTests
{
    [Theory]
    [InlineData("{\"pwd\":\"a\\\"bsecret\",\"cam\":\"gate\"}", "{\"pwd\":\"***\",\"cam\":\"gate\"}")]
    [InlineData("{\"pwd\":\"a\\\\\",\"cam\":\"gate\"}", "{\"pwd\":\"***\",\"cam\":\"gate\"}")]
    [InlineData("{\"pwd\":\"a\\\\\\\"b\",\"cam\":\"gate\"}", "{\"pwd\":\"***\",\"cam\":\"gate\"}")]
    [InlineData("{\"pwd\":\"abc\\", "{\"pwd\":\"***")]
    [InlineData("{\"url\":\"rtsp://h/live?pwd=a\\\"bsecret\",\"cam\":\"gate\"}", "{\"url\":\"rtsp://h/live?pwd=***\",\"cam\":\"gate\"}")]
    public void A_quote_after_an_odd_number_of_backslashes_does_not_end_a_value(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(text));
    }

    [Fact]
    public void A_long_run_of_escaped_quotes_is_handled_in_linear_time()
    {
        var watch = Stopwatch.StartNew();

        _ = SecretRedactor.RedactAddress("{\"pwd\":\"" + string.Concat(Enumerable.Repeat("\\\"", 150_000)));
        _ = SecretRedactor.RedactAddress("pwd=" + string.Concat(Enumerable.Repeat("a\\\",", 75_000)));
        _ = SecretRedactor.RedactAddress("pwd=\"" + new string('\\', 300_000) + "\"");

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
    }
}
