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

        // At least four seconds, then two, at 25 frames a second, give or take the start and the stop.
        IReadOnlyList<WatchedFrame> before = watched.Watch.Before;
        Assert.Equal(1, calls);
        Assert.True(before[0].IsKeyframe);
        Assert.InRange(before.Count, 90, 135);
        Assert.InRange(watched.Watch.After.Count, 35, 65);

        // The request went out two fifths into a GOP of 25 frames: about ten frames after a keyframe.
        int sinceKeyframe = before.Count - 1 - before.ToList().FindLastIndex(frame => frame.IsKeyframe);
        Assert.InRange(sinceKeyframe, 4, 17);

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
    private static async Task<Watched> WatchAsync(Uri address, string user = "nobody-in-particular", string password = "unused-by-open-paths", Action? midway = null)
    {
        var scrubber = new HostScrubber();
        scrubber.AddHost(address.Host, CameraName);

        // No secret is given to the scrubber: that the driver logs no login is its own doing.
        var log = new StringWriter();
        using (var scrubbed = new ScrubbingWriter(log, scrubber))
        {
            using var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Debug)), scrubbed, TimeProvider.System);
            var watcher = new RtspStreamWatcher(Plan, TimeProvider.System, provider.CreateLogger("Bullseye.Media.Ingest.Rtsp"));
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
}
