using Bullseye.Diagnostics;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tools.CameraProbe;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>
/// What the probe lets a library log. The events are the RTSP driver's real ones: the
/// driver is not changed for the probe, so the probe has to deal with what it says.
/// </summary>
public sealed class GuardedLoggerTests : IDisposable
{
    private const string Driver = "Bullseye.Media.Ingest.Rtsp";
    private const string Probe = "Bullseye.Tools.CameraProbe";

    private readonly StringWriter _written = new() { NewLine = "\n" };

    public void Dispose() => _written.Dispose();

    private List<string> Lines => [.. _written.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    private ILogger Logger(LogLevel level, string category = Driver, params LogRule[] rules)
    {
        var scrubber = new HostScrubber();
        scrubber.AddHost("192.0.2.10", "camera 1");
        scrubber.SetLogin("userb-the-installer", "Zx81-kettle-drum");
        var console = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(level, rules)), _written, TimeProvider.System);
        ILoggerFactory factory = LoggerFactory.Create(builder => builder
            .SetMinimumLevel(LogLevel.Trace)
            .AddProvider(new GuardedLoggerProvider(console, scrubber, Probe)));
        return factory.CreateLogger(category);
    }

    [Fact]
    public void A_driver_event_that_carries_an_address_is_not_written_at_warning()
    {
        ILogger logger = Logger(LogLevel.Warning);

        IngestLog.AuthenticationFailed(logger, "rtsp://192.0.2.10:554/secure/main");
        IngestLog.Connecting(logger, "rtsp://192.0.2.10:554/secure/main", 1);

        Assert.Empty(Lines);
    }

    [Fact]
    public void At_debug_it_is_written_at_debug_with_the_cameras_name_for_the_host()
    {
        ILogger logger = Logger(LogLevel.Debug);

        IngestLog.AuthenticationFailed(logger, "rtsp://192.0.2.10:554/secure/main");

        string line = Assert.Single(Lines);
        Assert.Contains(" DBUG ", line, StringComparison.Ordinal);
        Assert.EndsWith("The camera rejected the login for rtsp://camera 1/secure/main; will not retry until the settings change", line, StringComparison.Ordinal);
    }

    [Fact]
    public void An_event_of_numbers_and_names_of_the_code_keeps_its_level_and_its_formats()
    {
        ILogger logger = Logger(LogLevel.Warning);

        IngestLog.NoKeyframe(logger, 5);
        IngestLog.TimelineJumped(logger, RtspTrackKind.Video, 12.5, 7, 3);

        Assert.Equal(2, Lines.Count);
        Assert.EndsWith(" WARN Bullseye.Media.Ingest.Rtsp: The session ended with no keyframe: 5 frame(s) were dropped while waiting for one", Lines[0], StringComparison.Ordinal);
        Assert.EndsWith(" WARN Bullseye.Media.Ingest.Rtsp: The Video timeline jumped: re-anchored 12.5 ms from the clock at RTP timestamp 7. 3 such line(s) since the last one were not logged", Lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_format_in_the_template_is_honoured()
    {
        ILogger logger = Logger(LogLevel.Debug);

        IngestLog.SenderReport(logger, RtspTrackKind.Audio, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), 99);

        Assert.EndsWith("Sender report for Audio: camera clock 2026-01-02T03:04:05.0000000+00:00 at RTP timestamp 99", Assert.Single(Lines), StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_camera_said_is_shown_at_debug_only_and_cleaned()
    {
        const string Said = "Not Found\u001b[2J at nvr.corp.example | x\nFAKE 12:00:00.000 WARN ok, user userb-the-installer";

        ILogger quiet = Logger(LogLevel.Information);
        IngestLog.Response(quiet, "DESCRIBE", 404, Said);
        IngestLog.SessionEnded(quiet, RtspEndReason.Refused, 0, $"DESCRIBE answered 404 {Said}");
        Assert.Empty(Lines);

        ILogger loud = Logger(LogLevel.Debug);
        IngestLog.Response(loud, "DESCRIBE", 404, Said);

        string line = Assert.Single(Lines);
        Assert.EndsWith("DESCRIBE answered 404 Not Found?[2J at (address) ? x?FAKE 12:00:00.000 WARN ok, user ***", line, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exception_is_named_by_its_type_and_its_words_come_at_debug_only_and_cleaned()
    {
        var error = new IOException("Unable to read from 192.0.2.10:554\n   at Some.Stack(Frame)");

        IngestLog.SessionCrashed(Logger(LogLevel.Warning), error);

        string line = Assert.Single(Lines);
        Assert.EndsWith(" FAIL Bullseye.Media.Ingest.Rtsp: The session failed unexpectedly [IOException]", line, StringComparison.Ordinal);

        _written.GetStringBuilder().Clear();
        IngestLog.SessionCrashed(Logger(LogLevel.Debug), error);

        Assert.Equal(2, Lines.Count);
        Assert.Contains(" DBUG ", Lines[1], StringComparison.Ordinal);
        Assert.EndsWith("IOException: Unable to read from camera 1:554? at Some.Stack(Frame)", Lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_without_a_template_is_untrusted_as_a_whole()
    {
        Logger(LogLevel.Warning).Log(LogLevel.Error, default, "connecting to 192.0.2.10", null, static (state, _) => state);
        Assert.Empty(Lines);

        Logger(LogLevel.Debug).Log(LogLevel.Error, default, "connecting to 192.0.2.10\nFAKE", null, static (state, _) => state);
        Assert.EndsWith(" DBUG Bullseye.Media.Ingest.Rtsp: connecting to camera 1?FAKE", Assert.Single(Lines), StringComparison.Ordinal);
    }

    [Fact]
    public void A_template_without_values_is_only_trusted_from_the_projects_own_libraries()
    {
        // A library that logs a text it built itself hands that text over as the template.
        List<KeyValuePair<string, object?>> state = [new("{OriginalFormat}", "connecting to 192.0.2.10\u001b[2J")];

        Logger(LogLevel.Warning, "Other.Library").Log(LogLevel.Warning, default, state, null, static (_, _) => "unused");
        Assert.Empty(Lines);

        Logger(LogLevel.Debug, "Other.Library").Log(LogLevel.Warning, default, state, null, static (values, _) => (string)values[0].Value!);
        Assert.EndsWith(" DBUG Other.Library: connecting to camera 1?[2J", Assert.Single(Lines), StringComparison.Ordinal);

        _written.GetStringBuilder().Clear();
        List<KeyValuePair<string, object?>> own = [new("{OriginalFormat}", "The session failed unexpectedly")];
        Logger(LogLevel.Warning).Log(LogLevel.Warning, default, own, null, static (_, _) => "unused");
        Assert.EndsWith(" WARN Bullseye.Media.Ingest.Rtsp: The session failed unexpectedly", Assert.Single(Lines), StringComparison.Ordinal);
    }

    [Fact]
    public void The_probes_own_lines_are_written_as_the_probe_composed_them()
    {
        ILogger logger = Logger(LogLevel.Warning, Probe);

        logger.Log(LogLevel.Warning, default, "Acme Dome-4: the camera refused the request (fault ter:NotAuthorized)", null, static (state, _) => state);

        Assert.EndsWith(" WARN Bullseye.Tools.CameraProbe: Acme Dome-4: the camera refused the request (fault ter:NotAuthorized)", Assert.Single(Lines), StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_under_debug_gets_its_lines_and_another_does_not()
    {
        ILogger logger = Logger(LogLevel.Warning, Driver, new LogRule(LogLevel.Debug, AttributeName: "Camera", AttributeValue: "2"));

        using (logger.BeginScope(new Dictionary<string, object?> { ["Camera"] = "1" }))
        {
            IngestLog.Connected(logger, "rtsp://192.0.2.10/a");
        }

        using (logger.BeginScope(new Dictionary<string, object?> { ["Camera"] = "2" }))
        {
            IngestLog.Connected(logger, "rtsp://192.0.2.10/b");
        }

        Assert.EndsWith("Connected to rtsp://camera 1/b {Camera=2}", Assert.Single(Lines), StringComparison.Ordinal);
    }
}
