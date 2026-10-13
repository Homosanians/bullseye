using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Diagnostics;

public class LogRuleSetTests
{
    private static readonly Dictionary<string, string> NoAttributes = [];
    private static readonly Dictionary<string, string> Gate = new() { ["Camera"] = "gate" };

    [Fact]
    public void Without_rules_the_default_level_applies()
    {
        var rules = new LogRuleSet(LogLevel.Information);

        Assert.True(rules.IsEnabled("Bullseye.Media", LogLevel.Information, NoAttributes));
        Assert.False(rules.IsEnabled("Bullseye.Media", LogLevel.Debug, NoAttributes));
    }

    [Fact]
    public void A_scope_rule_sets_the_level_for_its_component_only()
    {
        var rules = new LogRuleSet(LogLevel.Information, [new LogRule(LogLevel.Debug, CategoryPrefix: "Bullseye.Media.Ingest")]);

        Assert.True(rules.IsEnabled("Bullseye.Media.Ingest.Rtsp", LogLevel.Debug, NoAttributes));
        Assert.False(rules.IsEnabled("Bullseye.Control", LogLevel.Debug, NoAttributes));
    }

    [Fact]
    public void The_longer_category_prefix_wins()
    {
        var rules = new LogRuleSet(
            LogLevel.Information,
            [
                new LogRule(LogLevel.Debug, CategoryPrefix: "Bullseye.Media"),
                new LogRule(LogLevel.Warning, CategoryPrefix: "Bullseye.Media.Ingest"),
            ]);

        Assert.Equal(LogLevel.Warning, rules.MinimumLevel("Bullseye.Media.Ingest.Rtsp", NoAttributes));
        Assert.Equal(LogLevel.Debug, rules.MinimumLevel("Bullseye.Media.Mp4", NoAttributes));
    }

    [Fact]
    public void An_attribute_rule_applies_to_lines_that_carry_the_value()
    {
        var rules = new LogRuleSet(LogLevel.Information, [new LogRule(LogLevel.Trace, AttributeName: "Camera", AttributeValue: "gate")]);

        Assert.True(rules.IsEnabled("Bullseye.Media", LogLevel.Trace, Gate));
        Assert.False(rules.IsEnabled("Bullseye.Media", LogLevel.Trace, new Dictionary<string, string> { ["Camera"] = "yard" }));
        Assert.False(rules.IsEnabled("Bullseye.Media", LogLevel.Trace, NoAttributes));
    }

    [Fact]
    public void An_attribute_rule_beats_a_scope_rule_even_when_it_is_quieter()
    {
        var rules = new LogRuleSet(
            LogLevel.Information,
            [
                new LogRule(LogLevel.Debug, CategoryPrefix: "Bullseye.Media"),
                new LogRule(LogLevel.Error, AttributeName: "Camera", AttributeValue: "gate"),
            ]);

        Assert.Equal(LogLevel.Error, rules.MinimumLevel("Bullseye.Media", Gate));
    }

    [Fact]
    public void The_lowest_level_is_the_most_verbose_any_rule_allows()
    {
        var rules = new LogRuleSet(LogLevel.Warning, [new LogRule(LogLevel.Trace, AttributeName: "Camera", AttributeValue: "gate")]);

        Assert.Equal(LogLevel.Trace, rules.LowestLevel);
    }

    [Fact]
    public void Level_none_is_never_written()
    {
        Assert.False(new LogRuleSet(LogLevel.Trace).IsEnabled("Bullseye", LogLevel.None, NoAttributes));
    }
}

public sealed class RuleConsoleLoggerProviderTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 12, 8, 0, 0, 250, TimeSpan.Zero);

    private readonly StringWriter _output = new();
    private readonly LogRuleSource _source = new(new LogRuleSet(LogLevel.Information));

    public void Dispose() => _output.Dispose();

    private ILogger NewLogger(string category)
    {
        var provider = new RuleConsoleLoggerProvider(_source, _output, new ManualTimeProvider(Now));
        return provider.CreateLogger(category);
    }

    private static void Write(ILogger logger, LogLevel level, string text) =>
        logger.Log(level, default, text, null, static (state, _) => state);

    [Fact]
    public void A_line_has_time_level_category_and_message()
    {
        Write(NewLogger("Bullseye.Test"), LogLevel.Information, "hello");

        Assert.Equal("08:00:00.250 INFO Bullseye.Test: hello" + Environment.NewLine, _output.ToString());
    }

    [Fact]
    public void A_line_below_the_level_is_not_written()
    {
        Write(NewLogger("Bullseye.Test"), LogLevel.Debug, "hidden");

        Assert.Empty(_output.ToString());
    }

    [Fact]
    public void A_scope_attribute_puts_its_lines_under_the_attribute_rule_and_is_printed()
    {
        _source.Current = new LogRuleSet(LogLevel.Warning, [new LogRule(LogLevel.Debug, AttributeName: "Camera", AttributeValue: "gate")]);
        ILogger logger = NewLogger("Bullseye.Test");

        Write(logger, LogLevel.Debug, "outside");
        using (logger.BeginScope(new Dictionary<string, object?> { ["Camera"] = "gate" }))
        {
            Write(logger, LogLevel.Debug, "inside");
        }

        Assert.Equal("08:00:00.250 DBUG Bullseye.Test: inside {Camera=gate}" + Environment.NewLine, _output.ToString());
    }

    [Fact]
    public void Replacing_the_rules_takes_effect_on_the_next_line()
    {
        ILogger logger = NewLogger("Bullseye.Test");
        Write(logger, LogLevel.Debug, "before");

        _source.Current = new LogRuleSet(LogLevel.Debug);
        Write(logger, LogLevel.Debug, "after");

        Assert.Contains("after", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("before", _output.ToString(), StringComparison.Ordinal);
    }
}

public class SecretRedactorTests
{
    [Theory]
    [InlineData("rtsp://admin:s3cret@192.168.1.10:554/Streaming/Channels/101", "rtsp://192.168.1.10:554/Streaming/Channels/101")]
    [InlineData("rtsp://admin@192.168.1.10/live", "rtsp://192.168.1.10/live")]
    [InlineData("http://user:p%40ss@cam.local/onvif/device_service", "http://cam.local/onvif/device_service")]
    [InlineData("rtsp://192.168.1.10/live", "rtsp://192.168.1.10/live")]
    [InlineData("not an address", "not an address")]
    [InlineData("", "")]
    public void Credentials_are_removed_from_addresses(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10:554/user=admin&password=hunter2&channel=1.sdp", "rtsp://192.0.2.10:554/user=***&password=***&channel=1.sdp")]
    [InlineData("rtsp://192.0.2.10/user=admin_password=hunter2_channel=1_stream=0.sdp", "rtsp://192.0.2.10/user=***_password=***_channel=1_stream=0.sdp")]
    [InlineData("rtsp://192.0.2.10/cam/realmonitor?channel=1&subtype=0&Username=admin&PWD=hunter2", "rtsp://192.0.2.10/cam/realmonitor?channel=1&subtype=0&Username=***&PWD=***")]
    [InlineData("rtsp://192.0.2.10/live?usr=admin;passwd=a%26b;x=1", "rtsp://192.0.2.10/live?usr=***;passwd=***;x=1")]
    [InlineData("rtsp://admin:s3cret@192.0.2.10/live?pass=hunter2", "rtsp://192.0.2.10/live?pass=***")]
    [InlineData("rtsp://192.0.2.10/live?password=", "rtsp://192.0.2.10/live?password=***")]
    [InlineData("rtsp://192.0.2.10/live?user=guest&channel=2", "rtsp://192.0.2.10/live?user=guest&channel=2")]
    [InlineData("rtsp://192.0.2.10/bypass=1&compass=north&superuser=x", "rtsp://192.0.2.10/bypass=1&compass=north&superuser=x")]
    [InlineData("could not open rtsp://192.0.2.10/live?password=hunter2 today", "could not open rtsp://192.0.2.10/live?password=*** today")]
    public void A_login_in_the_path_or_query_is_masked_and_the_rest_stays_readable(string address, string expected)
    {
        Assert.Equal(expected, SecretRedactor.RedactAddress(address));
        Assert.Equal(expected != address, SecretRedactor.HoldsPasswordParameter(address));
    }

    [Fact]
    public void A_redacted_address_never_contains_the_password()
    {
        string redacted = SecretRedactor.RedactAddress(new Uri("rtsp://admin:hunter2@10.0.0.5/stream?token=1"));

        Assert.DoesNotContain("hunter2", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("admin", redacted, StringComparison.Ordinal);
    }
}
