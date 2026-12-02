using Bullseye.Control.Onvif;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tools.CameraProbe;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>
/// Runs the whole probe against a camera that is not there. The fakes are as careless as
/// real libraries and cameras are: they put the host, the full address and even the login
/// into their log lines and error messages. None of it may reach an output.
/// </summary>
public class ProbeRunPrivacyTests
{
    private const string Host = "192.0.2.10";

    /// <summary>The host the camera names in its stream address: cameras behind NAT name one of their own.</summary>
    private const string StreamHost = "192.0.2.77";
    private const string User = "userb-the-installer";
    private const string Password = "Zx81-kettle-drum";
    private const string Leak = $"rtsp://{User}:{Password}@{Host}:554/Streaming/Channels/101 ({Host}:554), also {StreamHost}";

    /// <summary>Where the fake camera goes wrong.</summary>
    public enum Trouble
    {
        None,
        LoginRefused,
        LoginCrashes,
        LoginTimesOut,
        ProfilesRefused,
        StreamAddressRefused,
        StreamRefused,
        StreamLoginRejected,
        WatcherCrashes,
        KeyframeRequestCrashes,
    }

    public static TheoryData<Trouble> EveryTrouble => [.. Enum.GetValues<Trouble>()];

    [Theory]
    [MemberData(nameof(EveryTrouble))]
    public async Task Without_show_hosts_no_line_holds_the_address_the_user_name_or_the_password(Trouble trouble)
    {
        Outcome outcome = await RunAsync(trouble, "--verbose", "--debug-camera", "1", Host);

        Assert.All(outcome.Lines, line =>
        {
            Assert.DoesNotContain(Host, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(StreamHost, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(User, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Password, line, StringComparison.OrdinalIgnoreCase);
        });

        // The run did print: the camera by its index, the careless lines themselves, and both tables.
        Assert.Contains(outcome.ErrorLines, line => line.Contains("[camera 1] logging in", StringComparison.Ordinal));
        Assert.Contains(outcome.ErrorLines, line => line.Contains("careless", StringComparison.Ordinal) && line.Contains("{Camera=1}", StringComparison.Ordinal));
        Assert.Equal(2, outcome.OutputLines.Count(line => line.StartsWith("| Camera | Stream |", StringComparison.Ordinal)));
        Assert.Equal(trouble == Trouble.None ? 0 : 1, outcome.ExitCode);
    }

    [Theory]
    [MemberData(nameof(EveryTrouble))]
    public async Task With_show_hosts_only_the_mapping_line_holds_the_host(Trouble trouble)
    {
        Outcome outcome = await RunAsync(trouble, "--verbose", "--show-hosts", "--debug-camera", "1", Host);

        string mapping = Assert.Single(outcome.Lines, line => line.Contains(Host, StringComparison.OrdinalIgnoreCase));
        Assert.Equal($"camera 1 = {Host}", mapping.Trim());
        Assert.Contains(mapping, outcome.ErrorLines);
        Assert.All(outcome.Lines, line =>
        {
            Assert.DoesNotContain(StreamHost, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(User, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Password, line, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task The_mapping_comes_once_and_before_any_camera_is_spoken_to()
    {
        Outcome outcome = await RunAsync(Trouble.None, "--show-hosts", Host);

        int mapping = outcome.ErrorLines.FindIndex(line => line.Contains($"camera 1 = {Host}", StringComparison.Ordinal));
        int login = outcome.ErrorLines.FindIndex(line => line.Contains("logging in", StringComparison.Ordinal));
        Assert.True(mapping >= 0 && mapping < login, string.Join('\n', outcome.ErrorLines));
        Assert.Equal(-1, outcome.ErrorLines.FindIndex(mapping + 1, line => line.Contains(Host, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_discovered_camera_is_listed_by_index_vendor_and_model_only()
    {
        Outcome outcome = await RunAsync(Trouble.None);

        Assert.Contains(outcome.ErrorLines, line => line.Contains("camera 1", StringComparison.Ordinal) && line.Contains("Acme Dome-4", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Lines, line => line.Contains(Host, StringComparison.Ordinal));
        Assert.Equal(0, outcome.ExitCode);
    }

    [Fact]
    public async Task Progress_names_the_vendor_and_model_once_the_camera_has_said_them()
    {
        Outcome outcome = await RunAsync(Trouble.None, Host);

        Assert.Contains(outcome.ErrorLines, line => line.StartsWith("[camera 1] Acme Dome-4: 2 profile(s)", StringComparison.Ordinal));
        Assert.Contains(outcome.OutputLines, line => line.StartsWith("| Acme Dome-4 | main | h264 High | 640x360 | 25 fps | 25 frames (1 s) | none | pcm_alaw 8000 Hz |", StringComparison.Ordinal));
        Assert.Contains(outcome.OutputLines, line => line.StartsWith("| Acme Dome-4 | main | H264 | 640x360 | 1-25 | 1-100 | 64-4096 | accepted, none seen |", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1")]
    [InlineData(Host)]
    public async Task Debug_camera_takes_the_index_or_the_host(string selector)
    {
        Outcome quiet = await RunAsync(Trouble.None, Host);
        Outcome loud = await RunAsync(Trouble.None, "--debug-camera", selector, Host);

        Assert.DoesNotContain(quiet.ErrorLines, line => line.Contains(" DBUG ", StringComparison.Ordinal));
        Assert.Contains(loud.ErrorLines, line => line.Contains(" DBUG ", StringComparison.Ordinal) && line.Contains("{Camera=1}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_debug_camera_value_that_names_no_camera_is_reported_without_repeating_it()
    {
        Outcome outcome = await RunAsync(Trouble.None, "--debug-camera", "attic.example", Host);

        Assert.Contains(outcome.ErrorLines, line => line.Contains("--debug-camera", StringComparison.Ordinal) && line.Contains("no camera", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("attic.example", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stream_address_is_logged_at_debug_only_and_without_its_host_or_login()
    {
        Outcome verbose = await RunAsync(Trouble.None, "--verbose", Host);
        Outcome debug = await RunAsync(Trouble.None, "--debug-camera", "1", Host);

        Assert.DoesNotContain(verbose.ErrorLines, line => line.Contains("Bullseye.Tools.CameraProbe", StringComparison.Ordinal) && line.Contains("rtsp://", StringComparison.Ordinal));
        string address = Assert.Single(debug.ErrorLines, line => line.Contains("Bullseye.Tools.CameraProbe", StringComparison.Ordinal) && line.Contains("/Streaming/Channels/101", StringComparison.Ordinal));
        Assert.Contains(" DBUG ", address, StringComparison.Ordinal);
        Assert.Contains("rtsp://camera 1/Streaming/Channels/101?token=***", address, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_login_reaches_the_stream_watcher_beside_the_address_and_never_inside_it()
    {
        Outcome outcome = await RunAsync(Trouble.None, Host);

        Assert.NotEmpty(outcome.Targets);
        Assert.All(outcome.Targets, target =>
        {
            Assert.Equal(string.Empty, target.Address.UserInfo);
            Assert.Equal(Host, target.Address.Host);
            Assert.Equal(User, target.Login.UserName);
            Assert.Equal(Password, target.Login.Password);
            Assert.Equal("1", target.CameraId);
        });
    }

    [Fact]
    public void A_login_never_prints_its_password()
    {
        var login = new ProbeLogin(User, Password);

        Assert.DoesNotContain(Password, login.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Password, $"{new StreamTarget("1", StreamRole.Main, new Uri($"rtsp://{Host}/live"), login)}", StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_address_that_cannot_be_read_is_named_by_its_position()
    {
        Outcome outcome = await RunAsync(Trouble.None, Host, "http://[not an address");

        Assert.Equal(2, outcome.ExitCode);
        Assert.Contains(outcome.ErrorLines, line => line.Contains("address 2", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("not an address", StringComparison.Ordinal));
    }

    private static async Task<Outcome> RunAsync(Trouble trouble, params string[] arguments)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var targets = new List<StreamTarget>();
        var seams = new ProbeSeams
        {
            Discover = (_, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>(
                [new DiscoveredDevice(new Uri($"http://{Host}/onvif/device_service"), "Acme", "Dome-4")]),
            AskLogin = () => new ProbeLogin(User, Password),
            OpenCamera = (_, _, loggers) => new CarelessCamera(trouble, loggers.CreateLogger("Fake.Camera")),
            WatchStreams = loggers => new CarelessWatcher(trouble, loggers.CreateLogger("Fake.Watcher"), targets),
        };

        int exitCode = await new ProbeRun(ProbeOptions.Parse(arguments), seams, output, error).RunAsync(CancellationToken.None);

        return new Outcome(exitCode, Lines(output), Lines(error), targets);
    }

    private static List<string> Lines(StringWriter writer) =>
        [.. writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    private static void Say(ILogger logger, LogLevel level, string text) =>
        logger.Log(level, default, text, null, static (state, _) => state);

    private sealed record Outcome(int ExitCode, List<string> OutputLines, List<string> ErrorLines, List<StreamTarget> Targets)
    {
        public IEnumerable<string> Lines => OutputLines.Concat(ErrorLines);
    }

    private sealed class CarelessCamera(Trouble trouble, ILogger logger) : ICameraSession
    {
        public Task<DeviceInformation> LogInAsync(CancellationToken cancellation)
        {
            Say(logger, LogLevel.Debug, $"careless debug line about {Leak}");
            Say(logger, LogLevel.Information, $"careless line about {Leak}");
            Say(logger, LogLevel.Warning, $"careless warning about {Leak}");
            return trouble switch
            {
                Trouble.LoginRefused => throw Refusal(),
                Trouble.LoginCrashes => throw new InvalidOperationException($"Unexpected reply from {Leak}", new IOException(Leak)),
                Trouble.LoginTimesOut => throw new TaskCanceledException($"The request to {Leak} timed out"),
                _ => Task.FromResult(new DeviceInformation("Acme", "Dome-4", "1.0")),
            };
        }

        public Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(CancellationToken cancellation) =>
            trouble == Trouble.ProfilesRefused
                ? throw Refusal()
                : Task.FromResult<IReadOnlyList<MediaProfile>>(
                [
                    new MediaProfile("p1", "main", "H264", 640, 360),
                    new MediaProfile("p2", "snapshot", "JPEG", 640, 360),
                ]);

        public Task<Uri> GetStreamUriAsync(string profileToken, CancellationToken cancellation) =>
            trouble == Trouble.StreamAddressRefused
                ? throw Refusal()
                : Task.FromResult(new Uri($"rtsp://{User}:{Password}@{StreamHost}:554/Streaming/Channels/101?token=abc123"));

        public Task<IReadOnlyList<EncoderOptions>> GetEncoderOptionsAsync(string profileToken, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<EncoderOptions>>([new EncoderOptions("H264", [new Resolution(640, 360)], "1-25", "1-100", "64-4096")]);

        public Task<bool> RequestKeyframeAsync(string profileToken, CancellationToken cancellation) =>
            trouble == Trouble.KeyframeRequestCrashes
                ? throw new InvalidOperationException($"Unexpected reply from {Leak}")
                : Task.FromResult(true);

        public void Dispose()
        {
        }

        /// <summary>The message of the real client when the camera cannot be reached.</summary>
        private static OnvifException Refusal() =>
            new($"Could not reach http://{Host}/onvif/device_service: Connection refused ({Host}:80)", new HttpRequestException($"Connection refused ({Host}:80)"));
    }

    private sealed class CarelessWatcher(Trouble trouble, ILogger logger, List<StreamTarget> targets) : IStreamWatcher
    {
        public async Task<StreamWatch> WatchAsync(StreamTarget target, Func<CancellationToken, Task>? midway, CancellationToken cancellation)
        {
            targets.Add(target);
            using IDisposable? scope = logger.BeginScope(new Dictionary<string, object?> { ["Camera"] = target.CameraId });
            Say(logger, LogLevel.Information, $"careless line: connecting to {Leak}");
            Say(logger, LogLevel.Error, $"careless error about {Leak}");

            switch (trouble)
            {
                case Trouble.StreamRefused:
                    return new StreamWatch { Failure = RtspEndReason.Refused, FailureDetail = $"DESCRIBE answered 404 for {Leak}" };
                case Trouble.StreamLoginRejected:
                    return new StreamWatch { Failure = RtspEndReason.AuthenticationFailed, FailureDetail = $"the camera rejected {User} at {Leak}" };
                case Trouble.WatcherCrashes:
                    throw new IOException($"Unable to read from {Leak}");
            }

            if (midway is not null)
            {
                await midway(cancellation);
            }

            WatchedFrame[] frames = [.. Enumerable.Range(0, 200).Select(i => new WatchedFrame(new MediaTime(i * 3600L), i % 25 == 0))];
            return new StreamWatch
            {
                Video = VideoCodec.H264,
                FirstKeyframe = TestStreams.Keyframe264(),
                AudioCodec = "PCMA",
                AudioClockRate = 8000,
                Before = frames[..120],
                After = frames[120..],
            };
        }
    }
}
