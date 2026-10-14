using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tools.CameraProbe;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Component;

/// <summary>
/// The camera probe's stream facts, gathered from the simulator with the project's own RTSP
/// driver, and what the driver logs on the way once the probe's scrubber has seen it.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class ProbeStreamWatcherTests
{
    private const string CameraName = "camera 1";
    private const string WrongPassword = "not-the-password";

    /// <summary>Shorter than the probe's own: the simulator sends a keyframe every second.</summary>
    private static readonly StreamWatchPlan Plan = new(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(2));

    public static TheoryData<string> Schemes => ["digest", "basic"];

    [SimulatorFact]
    public async Task An_h264_stream_gives_every_fact_of_the_table()
    {
        Watched watched = await WatchAsync(CameraSim.Address("cam1/main"));

        StreamFacts facts = StreamFactsReader.Read(watched.Watch);
        Assert.Null(watched.Watch.Failure);
        Assert.Equal("h264", facts.VideoCodec);
        Assert.False(string.IsNullOrEmpty(facts.VideoProfile));
        Assert.Equal((1280, 720), (facts.Width, facts.Height));
        Assert.NotNull(facts.FrameRate);
        Assert.InRange(facts.FrameRate.Value, 23, 27);
        Assert.Equal(25, facts.GopFrames);
        Assert.False(facts.HasBFrames);
        Assert.Equal(("pcm_alaw", 8000), (facts.AudioCodec, facts.AudioSampleRate));
    }

    [SimulatorFact]
    public async Task An_h265_stream_gives_every_fact_of_the_table()
    {
        Watched watched = await WatchAsync(CameraSim.Address("cam2/main"));

        StreamFacts facts = StreamFactsReader.Read(watched.Watch);
        Assert.Null(watched.Watch.Failure);
        Assert.Equal(("hevc", "Main"), (facts.VideoCodec, facts.VideoProfile));
        Assert.Equal((1280, 720), (facts.Width, facts.Height));
        Assert.NotNull(facts.FrameRate);
        Assert.InRange(facts.FrameRate.Value, 23, 27);
        Assert.Equal(25, facts.GopFrames);
        Assert.False(facts.HasBFrames);
        Assert.Equal(("aac", 16000), (facts.AudioCodec, facts.AudioSampleRate));
    }

    [SimulatorFact]
    public async Task The_watch_has_two_parts_with_the_callers_request_between_them()
    {
        int calls = 0;

        Watched watched = await WatchAsync(CameraSim.Address("cam1/sub"), midway: () => calls++);

        // How many frames arrive in a stretch of the clock depends on the machine: a simulator on a busy
        // runner falls behind and then sends in bursts. So the two parts are judged by what cannot depend
        // on that: the first begins on a keyframe and holds at least one whole GOP of 25 frames, the second
        // holds something, and the frames' own times rise through the first part and on into the second.
        IReadOnlyList<WatchedFrame> before = watched.Watch.Before;
        IReadOnlyList<WatchedFrame> after = watched.Watch.After;
        Assert.Equal(1, calls);
        Assert.True(before[0].IsKeyframe);
        Assert.True(before.Count >= 25, $"{before.Count} frames before the request. {watched.Log}");
        Assert.True(after.Count >= 1, $"{after.Count} frames after the request. {watched.Log}");
        WatchedFrame[] all = [.. before, .. after];
        Assert.All(
            all.Zip(all.Skip(1)),
            pair => Assert.True(pair.Second.Time.Ticks > pair.First.Time.Ticks, $"Frame times do not rise from the first part into the second. {watched.Log}"));

        // The request waits for a point inside a GOP: when it went out, the last keyframe was less than one
        // GOP back. Where in the GOP is arithmetic on the clock, which KeyframeMathTests checks without one.
        int sinceKeyframe = before.Count - 1 - before.ToList().FindLastIndex(frame => frame.IsKeyframe);
        Assert.InRange(sinceKeyframe, 0, 24);

        // Nobody asked the simulator for a keyframe, so none came early.
        Assert.Equal(
            KeyframeRequestOutcome.NotSeen,
            KeyframeMath.RequestOutcome(
                [.. watched.Watch.Before.Select(frame => frame.IsKeyframe)],
                [.. watched.Watch.After.Select(frame => frame.IsKeyframe)]));
    }

    [SimulatorTheory]
    [MemberData(nameof(Schemes))]
    public async Task A_stream_that_asks_for_a_login_is_read_and_the_log_holds_no_host_and_no_login(string scheme)
    {
        Uri address = Protected(scheme);

        Watched watched = await WatchAsync(address, CameraSim.User, CameraSim.Password);

        StreamFacts facts = StreamFactsReader.Read(watched.Watch);
        Assert.Null(watched.Watch.Failure);
        Assert.Equal("h264", facts.VideoCodec);
        Assert.Equal((640, 360), (facts.Width, facts.Height));

        // The driver did log, at Debug only, and its address came out with the camera's name.
        Assert.Contains("asked for a login", watched.Log, StringComparison.Ordinal);
        Assert.Contains($"Connecting to rtsp://{CameraName}/secure/main", watched.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(" INFO ", watched.Log, StringComparison.Ordinal);
        AssertNothingLeaked(watched.Log, address, CameraSim.Password);
    }

    [SimulatorTheory]
    [MemberData(nameof(Schemes))]
    public async Task A_rejected_login_is_a_failure_of_the_watch_and_leaks_nothing(string scheme)
    {
        Uri address = Protected(scheme);

        Watched watched = await WatchAsync(address, CameraSim.User, WrongPassword);

        Assert.Equal(RtspEndReason.AuthenticationFailed, watched.Watch.Failure);
        Assert.Empty(watched.Watch.Before);
        Assert.Contains("rejected the login", watched.Log, StringComparison.Ordinal);
        AssertNothingLeaked(watched.Log, address, WrongPassword);
        AssertNothingLeaked(watched.Watch.FailureDetail, address, WrongPassword);
    }

    [SimulatorTheory]
    [MemberData(nameof(Schemes))]
    public async Task At_the_default_level_a_rejected_login_makes_the_driver_write_nothing(string scheme)
    {
        // The driver reports it at Warning with the stream's address. The probe says it in its own words.
        Watched watched = await WatchAsync(Protected(scheme), CameraSim.User, WrongPassword, level: LogLevel.Warning);

        Assert.Equal(RtspEndReason.AuthenticationFailed, watched.Watch.Failure);
        Assert.Equal(string.Empty, watched.Log);
    }

    [SimulatorTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_whole_run_whose_stream_login_is_rejected_prints_no_address_at_the_default_or_the_verbose_level(bool verbose)
    {
        Uri stream = Protected("digest");
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var seams = new ProbeSeams
        {
            Discover = (_, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([]),
            AskLogin = () => new ProbeLogin(CameraSim.User, WrongPassword),
            OpenCamera = (_, _, _) => new CameraWithOneStream(stream),
            WatchStreams = loggers => new RtspStreamWatcher(Plan, TimeProvider.System, loggers.CreateLogger("Bullseye.Media.Ingest.Rtsp")),
        };
        string[] arguments = verbose ? ["--verbose", stream.Host] : [stream.Host];

        int exitCode = await new ProbeRun(ProbeOptions.Parse(arguments), seams, output, error).RunAsync(CancellationToken.None);

        string printed = error.ToString() + output;
        Assert.Equal(1, exitCode);
        Assert.Contains("the camera rejected the login for the stream {Camera=1}", printed, StringComparison.Ordinal);
        Assert.Contains("| could not probe: the camera rejected the login for the stream |", printed, StringComparison.Ordinal);
        Assert.DoesNotContain("rtsp://", printed, StringComparison.Ordinal);
        Assert.DoesNotContain("secure/main", printed, StringComparison.Ordinal);
        AssertNothingLeaked(printed, stream, WrongPassword);
    }

    [SimulatorFact]
    public async Task A_port_nothing_listens_on_is_a_failure_of_the_watch_and_leaks_nothing()
    {
        // The simulator's host, on the discard port, which nothing here listens on.
        var address = new UriBuilder(CameraSim.Address("cam1/main")) { Port = 9 }.Uri;

        Watched watched = await WatchAsync(address);

        Assert.NotNull(watched.Watch.Failure);
        Assert.NotEqual(RtspEndReason.AuthenticationFailed, watched.Watch.Failure);
        AssertNothingLeaked(watched.Log, address, CameraSim.Password);
    }

    private static Uri Protected(string scheme) =>
        scheme == "digest" ? CameraSim.Address("secure/main") : CameraSim.BasicAddress("secure/main");

    private static void AssertNothingLeaked(string text, Uri address, string password)
    {
        Assert.DoesNotContain(address.Host, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(password, text, StringComparison.Ordinal);
        Assert.DoesNotContain(CameraSim.User, text, StringComparison.Ordinal);
    }

    /// <summary>Watches as the probe does, with everything the driver logs written through the probe's scrubbing writer.</summary>
    private static async Task<Watched> WatchAsync(
        Uri address,
        string user = "nobody-in-particular",
        string password = "unused-by-open-paths",
        Action? midway = null,
        LogLevel level = LogLevel.Debug)
    {
        var scrubber = new HostScrubber();
        scrubber.AddHost(address.Host, CameraName);

        // No secret is given to the scrubber: that the driver logs no login is its own doing.
        var log = new StringWriter();
        using (var scrubbed = new ScrubbingWriter(log, scrubber))
        {
            using var console = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(level)), scrubbed, TimeProvider.System);
            using var guarded = new GuardedLoggerProvider(console, scrubber, "Bullseye.Tools.CameraProbe");
            using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(guarded));
            var watcher = new RtspStreamWatcher(Plan, TimeProvider.System, loggers.CreateLogger("Bullseye.Media.Ingest.Rtsp"));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));

            StreamWatch watch = await watcher.WatchAsync(
                new StreamTarget("1", StreamRole.Main, address, new ProbeLogin(user, password)),
                _ =>
                {
                    midway?.Invoke();
                    return Task.CompletedTask;
                },
                limit.Token);

            scrubbed.Flush();
            return new Watched(watch, log.ToString());
        }
    }

    private sealed record Watched(StreamWatch Watch, string Log);

    /// <summary>The ONVIF side of a camera with one profile whose stream is the simulator's.</summary>
    private sealed class CameraWithOneStream(Uri stream) : ICameraSession
    {
        public Task<DeviceInformation> LogInAsync(CancellationToken cancellation) =>
            Task.FromResult(new DeviceInformation("Simulated", "Camera", "1"));

        public Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<MediaProfile>>([new MediaProfile("p1", "main", "H264", 640, 360)]);

        public Task<Uri> GetStreamUriAsync(string profileToken, CancellationToken cancellation) => Task.FromResult(stream);

        public Task<IReadOnlyList<EncoderOptions>> GetEncoderOptionsAsync(string profileToken, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<EncoderOptions>>([]);

        public Task<bool> RequestKeyframeAsync(string profileToken, CancellationToken cancellation) => Task.FromResult(false);

        public void Dispose()
        {
        }
    }
}
