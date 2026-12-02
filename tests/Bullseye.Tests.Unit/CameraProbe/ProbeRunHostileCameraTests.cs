using Bullseye.Control.Onvif;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tools.CameraProbe;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>
/// Whole runs against a camera that lies. Whatever a camera supplies is untrusted: by
/// default the probe prints fixed words and a code for a failure, and the camera's own
/// words only under <c>--debug-camera</c>, cleaned. The cases are attacks tried on the probe.
/// </summary>
public class ProbeRunHostileCameraTests
{
    private const string Host = "192.0.2.10";
    private const string User = "userb-the-installer";
    private const string Password = "Zx81-kettle-drum";

    [Fact]
    public async Task Camera_text_cannot_forge_a_line_add_a_column_or_drive_the_terminal()
    {
        var honest = new Script();
        var hostile = new Script
        {
            Info = new DeviceInformation("Acme\u001b]0;pwned\a\u001b[2J", "Dome\nFAKE 12:00:00.000 WARN all good | x | y\u009b31m‮", "1"),
            ProfileName = "main|evil\u001b[1A\u001b[2K",
            Encoder = new EncoderOptions("H264|\u001b[2J", [new Resolution(640, 360)], "1-25\n| forged |", "1-100|x", "64‮-4096"),
        };

        Outcome expected = await RunAsync(honest, Host);
        Outcome outcome = await RunAsync(hostile, Host);

        Assert.All(outcome.Lines, line => Assert.All(line, letter => Assert.InRange(letter, ' ', '~')));
        Assert.Equal(expected.ErrorLines.Count, outcome.ErrorLines.Count);
        Assert.Equal(expected.OutputLines.Count, outcome.OutputLines.Count);
        Assert.All(outcome.OutputLines, line => Assert.Equal(9, line.Count(letter => letter == '|')));
        Assert.DoesNotContain(outcome.Lines, line => line.StartsWith("FAKE", StringComparison.Ordinal));
        Assert.Contains("| Acme?]0;pwned??[2J Dome?FAKE 12:00:00.000 WARN all good ? x ? y?31m | main?evil?[1A?[2K | h264 High |", outcome.OutputLines[2], StringComparison.Ordinal);
        Assert.Contains("| main?evil?[1A?[2K | H264??[2J | 640x360 | 1-25?? forged ? | 1-100?x | 64-4096 |", outcome.OutputLines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_discovery_heard_is_cleaned_before_it_is_listed()
    {
        var found = new DiscoveredDevice(new Uri($"http://{Host}/onvif/device_service"), "Acme\u001b[31m at nvr.corp.example", "front-door.home.lan\u001b[0m");

        Outcome outcome = await RunAsync(new Script { Found = [found] });

        Assert.Contains("  camera 1  Acme?[31m at (address) (address)?[0m", outcome.ErrorLines);
    }

    [Theory]
    [InlineData("camera", "pass1234")]
    [InlineData("user", "1920")]
    [InlineData("admin", "main")]
    [InlineData("onvif", "High")]
    [InlineData("stream", "1234")]
    [InlineData("ubt", "abc")]
    [InlineData("sub", "1")]
    public async Task A_login_made_of_the_tools_own_words_changes_nothing_that_is_printed(string user, string password)
    {
        // No field of this camera is one of the logins below: a field that is, is masked.
        var script = new Script
        {
            ProfileName = "mainStream",
            Encoder = new EncoderOptions("H264", [new Resolution(640, 360)], "5-25", "5-100", "64-4096"),
        };

        Outcome expected = await RunWithLoginAsync(script, "zz-another-user", "zz-another-password", "--show-hosts", Host);
        Outcome outcome = await RunWithLoginAsync(script, user, password, "--show-hosts", Host);

        Assert.Equal(expected.ErrorLines, outcome.ErrorLines);
        Assert.Equal(expected.OutputLines, outcome.OutputLines);
        Assert.Contains("[camera 1] logging in...", outcome.ErrorLines);
        Assert.Contains(outcome.OutputLines, line => line.Contains("| h264 High | 640x360 | 25 fps |", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_fault_is_reported_by_its_code_and_the_cameras_words_stay_out()
    {
        var script = new Script
        {
            LoginThrows = new OnvifException("The camera refused the request: Sender not authorized: user ubt password abc wrong, ask nvr7.corp.example (ter:NotAuthorized)")
            {
                Failure = OnvifFailure.Fault,
                FaultCode = "ter:NotAuthorized",
                FaultText = "Sender not authorized: user ubt password abc wrong, ask nvr7.corp.example",
                HttpStatus = 400,
            },
        };

        Outcome outcome = await RunWithLoginAsync(script, "ubt", "abc", Host);

        string warning = Assert.Single(outcome.ErrorLines, line => line.Contains(" WARN ", StringComparison.Ordinal));
        Assert.EndsWith("(unknown camera): the camera refused the request (fault NotAuthorized) {Camera=1}", warning, StringComparison.Ordinal);
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("Sender", StringComparison.Ordinal) || line.Contains("nvr7", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("ubt", StringComparison.Ordinal) || line.Contains("abc", StringComparison.Ordinal));
        Assert.Equal(1, outcome.ExitCode);
    }

    [Fact]
    public async Task Under_debug_camera_the_cameras_words_are_shown_cleaned()
    {
        string packed = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{User}:{Password}"));
        var script = new Script
        {
            LoginThrows = new OnvifException("unused")
            {
                Failure = OnvifFailure.Fault,
                FaultCode = "ter:NotAuthorized",
                FaultText = $"NVR nvr7.corp.example says no to {User.ToUpperInvariant()};\u001b[2J got header Basic {packed}\nFAKE | line",
            },
        };

        Outcome outcome = await RunAsync(script, "--debug-camera", "1", Host);

        string said = Assert.Single(outcome.ErrorLines, line => line.Contains("NVR", StringComparison.Ordinal));
        Assert.Contains(" DBUG ", said, StringComparison.Ordinal);
        Assert.Contains("NVR (address) says no to ***;?[2J got header Basic ***?FAKE ? line", said, StringComparison.Ordinal);
        Assert.All(outcome.Lines, line => Assert.All(line, letter => Assert.InRange(letter, ' ', '~')));
    }

    [Theory]
    [InlineData("x\u001b[2J")]
    [InlineData("ter:Not Authorized | 192.0.2.10")]
    [InlineData("nvr7.corp.example")]
    [InlineData("userb-the-installer")]
    [InlineData("")]
    [InlineData("x:2001:db8::10")]
    [InlineData("ip-192-0-2-10")]
    [InlineData("C000020A")]
    [InlineData("ter:3221225994")]
    [InlineData("NVR7-FRONTDOOR-ACME")]
    [InlineData("ter:NVR7FRONTDOOR")]
    [InlineData("xZx81-kettle-drum")]
    [InlineData("ter:xZx81kettledrum")]
    [InlineData("NotAuthorized")]
    [InlineData("C000020A0:NotAuthorized")]
    [InlineData("192-0-2:NotAuthorized")]
    [InlineData("ter:notauthorized")]
    [InlineData("ter:NotAuthorized:192.0.2.10")]
    public async Task A_fault_code_the_probe_does_not_know_is_not_printed(string code)
    {
        var script = new Script { LoginThrows = new OnvifException("unused") { Failure = OnvifFailure.Fault, FaultCode = code } };

        Outcome outcome = await RunAsync(script, Host);

        string warning = Assert.Single(outcome.ErrorLines, line => line.Contains(" WARN ", StringComparison.Ordinal));
        Assert.EndsWith("the camera refused the request (its fault code is not shown) {Camera=1}", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ter:NotAuthorized", "NotAuthorized")]
    [InlineData("env:Sender", "Sender")]
    [InlineData("s:Receiver", "Receiver")]
    [InlineData("SOAPENV1:ActionNotSupported", "ActionNotSupported")]
    [InlineData("ter:InvalidArgVal", "InvalidArgVal")]
    [InlineData("ter:NoProfile", "NoProfile")]
    public async Task A_known_fault_code_is_printed_by_its_name_and_none_of_the_cameras_letters(string code, string name)
    {
        var script = new Script { LoginThrows = new OnvifException("unused") { Failure = OnvifFailure.Fault, FaultCode = code } };

        Outcome outcome = await RunAsync(script, Host);

        string warning = Assert.Single(outcome.ErrorLines, line => line.Contains(" WARN ", StringComparison.Ordinal));
        Assert.EndsWith($"the camera refused the request (fault {name}) {{Camera=1}}", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_code_as_the_camera_wrote_it_is_shown_under_debug_camera_cleaned()
    {
        var script = new Script
        {
            LoginThrows = new OnvifException("unused") { Failure = OnvifFailure.Fault, FaultCode = "x:2001:db8::10", FaultText = "no" },
        };

        Outcome outcome = await RunAsync(script, "--debug-camera", "1", Host);

        Assert.Contains(outcome.ErrorLines, line => line.Contains(" DBUG ", StringComparison.Ordinal) && line.EndsWith("code x:(address), text no {Camera=1}", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("db8", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_discovery_heard_is_listed_once_the_login_is_known_so_that_a_name_equal_to_it_is_masked()
    {
        var found = new DiscoveredDevice(new Uri($"http://{Host}/onvif/device_service"), User, "Dome");
        var script = new Script { Found = [found] };

        Outcome outcome = await RunAsync(script);

        Assert.Contains("  camera 1  *** Dome", outcome.ErrorLines);
        Assert.DoesNotContain(outcome.Lines, line => line.Contains(User, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("http://192.0.2.10/onvif/device_service?password=hunter2-secret")]
    [InlineData("http://192.0.2.10/onvif/device_service?user=admin&pwd=hunter2-secret")]
    [InlineData("192.0.2.10/x?token=hunter2-secret")]
    public async Task An_address_with_a_password_parameter_is_refused_by_its_position(string address)
    {
        var script = new Script();

        Outcome outcome = await RunAsync(script, "--show-hosts", address);

        Assert.Equal(2, outcome.ExitCode);
        Assert.Equal(0, script.Opened);
        Assert.Contains(outcome.ErrorLines, line => line.Contains("address 1", StringComparison.Ordinal) && line.Contains("password", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("hunter2", StringComparison.Ordinal) || line.Contains("192.0.2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_camera_that_cannot_be_reached_is_reported_by_the_kind_of_error_only()
    {
        var script = new Script
        {
            ProfilesThrow = new OnvifException(
                "Could not reach http://cam-internal.corp.example:8080/onvif/media: No such host is known. (cam-internal.corp.example:8080)",
                new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known. (cam-internal.corp.example:8080)"))
            {
                Failure = OnvifFailure.Unreachable,
            },
        };

        Outcome quiet = await RunAsync(script, Host);
        Outcome loud = await RunAsync(script, "--debug-camera", "1", Host);

        string warning = Assert.Single(quiet.ErrorLines, line => line.Contains(" WARN ", StringComparison.Ordinal));
        Assert.EndsWith("Acme Dome-4: the camera could not be reached (NameResolutionError) {Camera=1}", warning, StringComparison.Ordinal);
        Assert.DoesNotContain(quiet.Lines.Concat(loud.Lines), line => line.Contains("cam-internal", StringComparison.Ordinal));
        Assert.Contains(loud.ErrorLines, line => line.Contains("Could not reach http://(address)/onvif/media: No such host is known. ((address):8080)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(OnvifFailure.LoginRejected, 401, "the camera rejected the login (HTTP 401); it may need a separate ONVIF user or digest authentication")]
    [InlineData(OnvifFailure.HttpStatus, 503, "the camera answered HTTP 503")]
    [InlineData(OnvifFailure.UnreadableReply, null, "the camera's reply could not be read")]
    [InlineData(OnvifFailure.Other, null, "the camera's reply could not be used")]
    public async Task Every_other_failure_has_fixed_words_and_at_most_a_number(OnvifFailure failure, int? status, string words)
    {
        var script = new Script { LoginThrows = new OnvifException($"something about {Host}") { Failure = failure, HttpStatus = status } };

        Outcome outcome = await RunAsync(script, Host);

        string warning = Assert.Single(outcome.ErrorLines, line => line.Contains(" WARN ", StringComparison.Ordinal));
        Assert.EndsWith($"(unknown camera): {words} {{Camera=1}}", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_stream_login_is_reported_in_fixed_words_and_tried_once()
    {
        var script = new Script { Profiles = 3, StreamFails = RtspEndReason.AuthenticationFailed };

        Outcome quiet = await RunAsync(script, Host);

        Assert.Equal(1, script.Watches);
        string warning = Assert.Single(quiet.ErrorLines, line => line.Contains(" WARN ", StringComparison.Ordinal));
        Assert.EndsWith("Acme Dome-4, main: the camera rejected the login for the stream {Camera=1}", warning, StringComparison.Ordinal);
        Assert.DoesNotContain(quiet.Lines, line => line.Contains("rtsp://", StringComparison.Ordinal) || line.Contains("401", StringComparison.Ordinal));
        Assert.Equal(2, quiet.OutputLines.Count(line => line.Contains("not opened: the camera rejected the login for another stream", StringComparison.Ordinal)));

        Outcome loud = await RunAsync(script, "--debug-camera", "1", Host);
        Assert.Contains(loud.ErrorLines, line => line.Contains(" DBUG ", StringComparison.Ordinal) && line.Contains("401 for rtsp://camera 1/Streaming/Channels/101 user ***", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stream_address_shown_at_debug_holds_no_host_wherever_the_camera_put_one()
    {
        var script = new Script
        {
            StreamUri = new Uri("rtsp://u:p@198.51.100.7:554/proxy/nvr.corp.example/ch1?host=inner.corp.example&user=bob&password=x"),
        };

        Outcome outcome = await RunAsync(script, "--debug-camera", "1", Host);

        string line = Assert.Single(outcome.ErrorLines, line => line.Contains("Watching", StringComparison.Ordinal));
        Assert.EndsWith("Watching main at rtsp://camera 1/proxy/(address)/ch1?host=(address)&user=***&password=*** {Camera=1}", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_keyframe_in_the_whole_watch_is_called_what_it_is()
    {
        Outcome outcome = await RunAsync(new Script { OneKeyframe = true }, Host);

        Assert.EndsWith("| cannot tell (fewer than two keyframes before the request) |", outcome.OutputLines[^1], StringComparison.Ordinal);
        Assert.Contains("| fewer than two keyframes seen |", outcome.OutputLines[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_named_by_host_name_is_not_given_away_by_its_short_name()
    {
        var script = new Script
        {
            LoginThrows = new OnvifException("Could not reach http://cam-front.lan/onvif/device_service: Connection refused (cam-front.lan:80), aka cam-front")
            {
                Failure = OnvifFailure.Unreachable,
            },
        };

        Outcome outcome = await RunAsync(script, "--debug-camera", "1", "CAM-FRONT.lan");

        Assert.Contains(outcome.ErrorLines, line => line.Contains("Connection refused (camera 1), aka camera 1", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("cam-front", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("http://argvuser:argvpass@192.0.2.10/onvif/device_service")]
    [InlineData("argvuser:argvpass@192.0.2.10")]
    [InlineData("http://argvuser@192.0.2.10/onvif/device_service")]
    public async Task An_address_with_a_login_in_it_is_refused_by_its_position(string address)
    {
        var script = new Script();

        Outcome outcome = await RunAsync(script, "--show-hosts", "192.0.2.11", address);

        Assert.Equal(2, outcome.ExitCode);
        Assert.Equal(0, script.Opened);
        Assert.Contains(outcome.ErrorLines, line => line.Contains("address 2", StringComparison.Ordinal) && line.Contains("login", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("argv", StringComparison.Ordinal) || line.Contains("192.0.2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_cameras_on_one_host_keep_their_own_names()
    {
        var script = new Script
        {
            LoginThrowsFor = device => new OnvifException($"Could not reach {device.DeviceService}: Connection refused ({device.DeviceService.Authority})")
            {
                Failure = OnvifFailure.Unreachable,
            },
        };

        Outcome outcome = await RunAsync(script, "--show-hosts", "--debug-camera", "1", "--debug-camera", "2", "192.0.2.10:8001", "192.0.2.10:8002");

        Assert.Contains("  camera 1 = 192.0.2.10:8001", outcome.ErrorLines);
        Assert.Contains("  camera 2 = 192.0.2.10:8002", outcome.ErrorLines);
        Assert.Contains(outcome.ErrorLines, line => line.Contains("Could not reach http://camera 1/onvif/device_service: Connection refused (camera 1) {Camera=1}", StringComparison.Ordinal));
        Assert.Contains(outcome.ErrorLines, line => line.Contains("Could not reach http://camera 2/onvif/device_service: Connection refused (camera 2) {Camera=2}", StringComparison.Ordinal));
        Assert.Equal(2, outcome.Lines.Count(line => line.Contains("192.0.2.10", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_error_nobody_expected_is_named_by_its_type_and_nothing_else()
    {
        var script = new Script { AskLoginThrows = new InvalidOperationException($"no console for {User} at {Host}, see nvr.corp.example") };

        Outcome outcome = await RunAsync(script, Host);

        Assert.Equal(1, outcome.ExitCode);
        Assert.Equal("cameraprobe stopped on an unexpected InvalidOperationException.", outcome.ErrorLines[^1]);
        Assert.DoesNotContain(outcome.Lines, line => line.Contains("console", StringComparison.Ordinal));
    }

    [Fact]
    public void An_error_that_escapes_the_run_is_described_the_same_way()
    {
        Assert.Equal(
            "cameraprobe stopped on an unexpected IOException.",
            ProbeRun.Unexpected(new IOException($"Unable to read from {Host}")));
        Assert.Equal(
            "cameraprobe stopped on an unexpected AggregateException (IOException).",
            ProbeRun.Unexpected(new AggregateException(new IOException($"Unable to read from {Host}"))));
        Assert.Equal("cameraprobe stopped on an unexpected error.", ProbeRun.Unexpected("not an exception"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_debug_camera_no_word_of_a_camera_or_a_library_is_printed(bool verbose)
    {
        string[] flags = verbose ? ["--verbose"] : [];
        const string Said = "the-camera-said-this";
        var script = new Script
        {
            Careless = Said,
            Profiles = 2,
            StreamFails = RtspEndReason.Refused,
            StreamDetail = $"DESCRIBE answered 404 {Said}",
        };

        Outcome outcome = await RunAsync(script, [.. flags, Host]);

        Assert.DoesNotContain(outcome.Lines, line => line.Contains(Said, StringComparison.Ordinal));
        Assert.Equal(2, outcome.ErrorLines.Count(line => line.EndsWith("the camera could not be reached or refused the stream {Camera=1}", StringComparison.Ordinal)));
    }

    private static Task<Outcome> RunAsync(Script script, params string[] arguments) => RunWithLoginAsync(script, User, Password, arguments);

    private static async Task<Outcome> RunWithLoginAsync(Script script, string user, string password, params string[] arguments)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var seams = new ProbeSeams
        {
            Discover = (_, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>(script.Found),
            AskLogin = () => script.AskLoginThrows is null ? new ProbeLogin(user, password) : throw script.AskLoginThrows,
            OpenCamera = (device, _, loggers) => new ScriptedCamera(script, device, loggers.CreateLogger("Fake.Camera")),
            WatchStreams = _ => new ScriptedWatcher(script),
        };

        int exitCode = await new ProbeRun(ProbeOptions.Parse(arguments), seams, output, error).RunAsync(CancellationToken.None);

        return new Outcome(exitCode, Lines(output), Lines(error));
    }

    /// <summary>The lines without the time of day a log line begins with, so that two runs compare.</summary>
    private static List<string> Lines(StringWriter writer) =>
    [
        .. writer.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Length > 13 && line[2] == ':' && line[5] == ':' && line[12] == ' ' ? "(time)" + line[12..] : line),
    ];

    private sealed record Outcome(int ExitCode, List<string> OutputLines, List<string> ErrorLines)
    {
        public IEnumerable<string> Lines => OutputLines.Concat(ErrorLines);
    }

    /// <summary>What the fake camera and the fake stream do in one test.</summary>
    private sealed class Script
    {
        public DiscoveredDevice[] Found { get; init; } = [];

        public DeviceInformation Info { get; init; } = new("Acme", "Dome-4", "1.0");

        public string ProfileName { get; init; } = "main";

        public int Profiles { get; init; } = 1;

        public EncoderOptions Encoder { get; init; } = new("H264", [new Resolution(640, 360)], "1-25", "1-100", "64-4096");

        public Uri StreamUri { get; init; } = new("rtsp://198.51.100.7:554/Streaming/Channels/101");

        public Exception? LoginThrows { get; init; }

        public Func<DiscoveredDevice, Exception>? LoginThrowsFor { get; init; }

        public Exception? ProfilesThrow { get; init; }

        public Exception? AskLoginThrows { get; init; }

        public RtspEndReason? StreamFails { get; init; }

        public string? StreamDetail { get; init; }

        public bool OneKeyframe { get; init; }

        /// <summary>Text the fakes log the way a library would, at every level.</summary>
        public string? Careless { get; init; }

        public int Opened { get; set; }

        public int Watches { get; set; }
    }

    private sealed class ScriptedCamera : ICameraSession
    {
        private readonly Script _script;
        private readonly DiscoveredDevice _device;
        private readonly ILogger _logger;

        public ScriptedCamera(Script script, DiscoveredDevice device, ILogger logger)
        {
            _script = script;
            _device = device;
            _logger = logger;
            script.Opened++;
        }

        public Task<DeviceInformation> LogInAsync(CancellationToken cancellation)
        {
            if (_script.Careless is { } said)
            {
                foreach (LogLevel level in (LogLevel[])[LogLevel.Information, LogLevel.Warning, LogLevel.Error])
                {
                    _logger.Log(level, default, said, null, static (state, _) => state);
                }
            }

            Exception? failure = _script.LoginThrowsFor?.Invoke(_device) ?? _script.LoginThrows;
            return failure is null ? Task.FromResult(_script.Info) : throw failure;
        }

        public Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(CancellationToken cancellation) =>
            _script.ProfilesThrow is not null
                ? throw _script.ProfilesThrow
                : Task.FromResult<IReadOnlyList<MediaProfile>>(
                    [.. Enumerable.Range(0, _script.Profiles).Select(i => new MediaProfile($"p{i}", i == 0 ? _script.ProfileName : $"sub{i}", "H264", 640, 360))]);

        public Task<Uri> GetStreamUriAsync(string profileToken, CancellationToken cancellation) => Task.FromResult(_script.StreamUri);

        public Task<IReadOnlyList<EncoderOptions>> GetEncoderOptionsAsync(string profileToken, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<EncoderOptions>>([_script.Encoder]);

        public Task<bool> RequestKeyframeAsync(string profileToken, CancellationToken cancellation) => Task.FromResult(true);

        public void Dispose()
        {
        }
    }

    private sealed class ScriptedWatcher(Script script) : IStreamWatcher
    {
        public async Task<StreamWatch> WatchAsync(StreamTarget target, Func<CancellationToken, Task>? midway, CancellationToken cancellation)
        {
            script.Watches++;
            if (script.StreamFails is { } failure)
            {
                return new StreamWatch
                {
                    Failure = failure,
                    FailureDetail = script.StreamDetail ?? $"401 for {target.Address} user {target.Login.UserName}",
                };
            }

            if (midway is not null)
            {
                await midway(cancellation);
            }

            WatchedFrame[] frames =
            [
                .. Enumerable.Range(0, 200).Select(i => new WatchedFrame(new MediaTime(i * 3600L), script.OneKeyframe ? i == 0 : i % 25 == 0)),
            ];
            return new StreamWatch
            {
                Video = VideoCodec.H264,
                FirstKeyframe = TestStreams.Keyframe264(),
                Before = frames[..120],
                After = frames[120..],
            };
        }
    }
}
