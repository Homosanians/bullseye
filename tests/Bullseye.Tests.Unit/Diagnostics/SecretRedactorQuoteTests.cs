using System.Diagnostics;
using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

public class SecretRedactorQuoteTests
{
    [Theory]
    [InlineData("pwd=\"secret", "pwd=\"***")]
    [InlineData("{\"password\":\"hunter2", "{\"password\":\"***")]
    [InlineData("pwd='secret and more", "pwd='*** and more")]
    [InlineData("rtsp://h/live?pwd=a\"b", "rtsp://h/live?pwd=***")]
    [InlineData("rtsp://h/live?pwd=a\"b\"c&d=e", "rtsp://h/live?pwd=***")]
    public void An_unclosed_or_stray_quote_does_not_leak_the_tail_of_a_secret(string text, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(text));
    }

    [Fact]
    public void A_json_line_keeps_the_fields_after_the_address()
    {
        Assert.Equal(
            "{\"url\":\"rtsp://h/live?pwd=***\",\"cam\":\"gate\",\"state\":\"failed\"}",
            SecretRedactor.RedactAddress("{\"url\":\"rtsp://h/live?pwd=x\",\"cam\":\"gate\",\"state\":\"failed\"}"));
        Assert.Equal(
            "[\"rtsp://h/live?token=***\"]",
            SecretRedactor.RedactAddress("[\"rtsp://h/live?token=abc\"]"));
    }

    [Fact]
    public void Many_unclosed_quotes_are_handled_in_linear_time()
    {
        var watch = Stopwatch.StartNew();

        _ = SecretRedactor.RedactAddress(string.Concat(Enumerable.Repeat("pwd=\"a\"b ", 40_000)));
        _ = SecretRedactor.RedactAddress(string.Concat(Enumerable.Repeat("pwd=\"", 60_000)));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
    }
}
