using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Host;

public class HostConfigurationTests
{
    private const string Minimal = """
        {
          "volumeRoot": "/var/lib/bullseye",
          "cameras": [
            { "id": "gate", "streams": [ { "role": "main", "address": "rtsp://192.0.2.10:554/stream1" } ] }
          ]
        }
        """;

    private static readonly Dictionary<string, string> NoAttributes = [];

    /// <summary>The minimal configuration with one thing replaced.</summary>
    private static string With(string old, string replacement)
    {
        Assert.Contains(old, Minimal, StringComparison.Ordinal);
        return Minimal.Replace(old, replacement, StringComparison.Ordinal);
    }

    private static IReadOnlyList<string> ProblemsOf(string json) =>
        Assert.Throws<HostConfigurationException>(() => HostConfiguration.Parse(json)).Problems;

    private static string OnlyProblemOf(string json) => Assert.Single(ProblemsOf(json));

    [Fact]
    public void The_smallest_configuration_gets_the_defaults()
    {
        HostConfiguration configuration = HostConfiguration.Parse(Minimal);

        Assert.Equal("/var/lib/bullseye", configuration.VolumeRoot);
        Assert.Equal(TimeSpan.FromSeconds(60), configuration.SegmentLength);
        Assert.Equal(16 * 1024 * 1024, configuration.GopCacheBytes);
        Assert.Equal(LogLevel.Information, configuration.LogRules.DefaultLevel);
        CameraConfiguration camera = Assert.Single(configuration.Cameras);
        Assert.Equal("gate", camera.Id);
        Assert.Null(camera.CredentialsEnvironment);
        Assert.Equal([new StreamConfiguration(StreamRole.Main, new Uri("rtsp://192.0.2.10:554/stream1"))], camera.Streams);
    }

    [Fact]
    public void Every_setting_is_read()
    {
        HostConfiguration configuration = HostConfiguration.Parse("""
            {
              // Comments and trailing commas are allowed: people edit this file by hand.
              "volumeRoot": "recordings",
              "segmentSeconds": 10,
              "gopCacheBytes": 1048576,
              "logging": {
                "default": "Warning",
                "categories": { "Bullseye.Media.Ingest": "Debug", "Bullseye.Media": "Information" },
                "cameras": { "yard": "Trace" }
              },
              "cameras": [
                {
                  "id": "gate",
                  "credentialsEnv": "BULLSEYE_GATE",
                  "streams": [
                    { "role": "main", "address": "rtsp://192.0.2.10/main" },
                    { "role": "sub", "address": "rtsps://192.0.2.10:322/sub?channel=1&subtype=1", "silenceSeconds": 45 },
                  ]
                },
                { "id": "yard", "streams": [ { "role": "sub", "address": "rtsp://[2001:db8::7]:8554/s" } ] },
              ],
            }
            """);

        Assert.Equal("recordings", configuration.VolumeRoot);
        Assert.Equal(TimeSpan.FromSeconds(10), configuration.SegmentLength);
        Assert.Equal(1_048_576, configuration.GopCacheBytes);
        Assert.Equal(["gate", "yard"], configuration.Cameras.Select(camera => camera.Id));
        Assert.Equal("BULLSEYE_GATE", configuration.Cameras[0].CredentialsEnvironment);
        Assert.Equal([StreamRole.Main, StreamRole.Sub], configuration.Cameras[0].Streams.Select(stream => stream.Role));
        Assert.Equal("rtsps://192.0.2.10:322/sub?channel=1&subtype=1", configuration.Cameras[0].Streams[1].Address.OriginalString);
        Assert.Equal(StreamRole.Sub, Assert.Single(configuration.Cameras[1].Streams).Role);
        Assert.Null(configuration.Cameras[0].Streams[0].SilenceTimeout);
        Assert.Equal(TimeSpan.FromSeconds(45), configuration.Cameras[0].Streams[1].SilenceTimeout);
    }

    [Fact]
    public void A_stream_that_names_no_silence_timeout_leaves_it_to_the_ingest_driver()
    {
        StreamConfiguration stream = Assert.Single(Assert.Single(HostConfiguration.Parse(Minimal).Cameras).Streams);

        Assert.Null(stream.SilenceTimeout);
        Assert.Equal(TimeSpan.FromSeconds(20), Bullseye.Media.Ingest.Rtsp.RtspStreamOptions.DefaultSilenceTimeout);
    }

    [Fact]
    public void Log_rules_are_a_default_a_level_per_category_prefix_and_a_level_per_camera()
    {
        HostConfiguration configuration = HostConfiguration.Parse(With(
            "\"cameras\": [",
            """
            "logging": {
              "default": "Warning",
              "categories": { "Bullseye.Media.Ingest": "Debug" },
              "cameras": { "gate": "Trace" }
            },
            "cameras": [
            """));
        var gate = new Dictionary<string, string> { ["Camera"] = "gate" };
        var yard = new Dictionary<string, string> { ["Camera"] = "yard" };

        Assert.Equal(LogLevel.Warning, configuration.LogRules.MinimumLevel("Bullseye.Media.Recording", NoAttributes));
        Assert.Equal(LogLevel.Debug, configuration.LogRules.MinimumLevel("Bullseye.Media.Ingest.Rtsp", yard));
        Assert.Equal(LogLevel.Trace, configuration.LogRules.MinimumLevel("Bullseye.Media.Ingest.Rtsp", gate));
        Assert.Equal(LogLevel.Trace, configuration.LogRules.MinimumLevel("Bullseye.Media.Recording", gate));
        Assert.Equal(LogLevel.Trace, configuration.LogRules.LowestLevel);
    }

    [Theory]
    [InlineData("rtsp://admin:hunter2-secret@192.0.2.10:554/stream1")]
    [InlineData("rtsp://admin@192.0.2.10:554/stream1")]
    [InlineData("rtsp://:hunter2-secret@192.0.2.10:554/stream1")]
    [InlineData("rtsp://192.0.2.10:554/user=admin&password=hunter2-secret&channel=1.sdp")]
    [InlineData("rtsp://192.0.2.10/user=admin_password=hunter2-secret_channel=1.sdp")]
    [InlineData("rtsp://192.0.2.10/cam/realmonitor?channel=1&user=admin&PWD=hunter2-secret")]
    [InlineData("rtsp://192.0.2.10/stream1#password=hunter2-secret")]
    [InlineData("rtsp://192.0.2.10/stream1?channel=1#user=admin&token=hunter2-secret")]
    [InlineData("rtsp://192.0.2.10/stream1?token=hunter2-secret")]
    [InlineData("rtsp://192.0.2.10/stream1?%70wd=hunter2-secret")]
    [InlineData("rtsp://192.0.2.10/stream1?authorization:hunter2-secret")]
    public void An_address_that_holds_credentials_is_rejected_and_the_message_does_not_repeat_them(string address)
    {
        string problem = OnlyProblemOf(With("rtsp://192.0.2.10:554/stream1", address));

        Assert.Contains("camera 'gate', main", problem, StringComparison.Ordinal);
        Assert.Contains("credentialsEnv", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("admin", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://192.0.2.10/stream1")]
    [InlineData("192.0.2.10/stream1")]
    [InlineData("rtsp://")]
    [InlineData("rtsp://admin:hunter2-secret@")]
    [InlineData("")]
    public void An_address_that_is_not_an_rtsp_address_is_rejected_without_being_repeated(string address)
    {
        string problem = OnlyProblemOf(With("rtsp://192.0.2.10:554/stream1", address));

        Assert.Contains("camera 'gate', main", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"id\": \"gate\"", "\"id\": \"Front Gate\"", "camera id")]
    [InlineData("\"id\": \"gate\", ", "", "camera id")]
    [InlineData("\"role\": \"main\"", "\"role\": \"third\"", "role")]
    [InlineData("\"role\": \"main\", ", "", "role")]
    [InlineData("\"volumeRoot\": \"/var/lib/bullseye\",", "", "volumeRoot")]
    [InlineData("\"/var/lib/bullseye\"", "\" \"", "volumeRoot")]
    [InlineData("\"cameras\": [", "\"segmentSeconds\": 0, \"cameras\": [", "segmentSeconds")]
    [InlineData("\"cameras\": [", "\"segmentSeconds\": -5, \"cameras\": [", "segmentSeconds")]
    [InlineData("\"cameras\": [", "\"segmentSeconds\": 86400, \"cameras\": [", "segmentSeconds")]
    [InlineData("\"cameras\": [", "\"segmentSeconds\": 1, \"cameras\": [", "segmentSeconds")]
    [InlineData("\"cameras\": [", "\"segmentSeconds\": 601, \"cameras\": [", "segmentSeconds")]
    [InlineData("\"cameras\": [", "\"gopCacheBytes\": 0, \"cameras\": [", "gopCacheBytes")]
    [InlineData("\"cameras\": [", "\"logging\": { \"default\": \"Loud\" }, \"cameras\": [", "Loud")]
    [InlineData("\"cameras\": [", "\"logging\": { \"categories\": { \"Bullseye\": \"debug \" } }, \"cameras\": [", "Bullseye")]
    [InlineData("\"cameras\": [", "\"logging\": { \"cameras\": { \"yard\": \"Debug\" } }, \"cameras\": [", "yard")]
    [InlineData("\"role\": \"main\", ", "\"role\": \"main\", \"silenceSeconds\": 0, ", "silenceSeconds")]
    [InlineData("\"role\": \"main\", ", "\"role\": \"main\", \"silenceSeconds\": -3, ", "silenceSeconds")]
    [InlineData("\"role\": \"main\", ", "\"role\": \"main\", \"silenceSeconds\": 3601, ", "silenceSeconds")]
    [InlineData("\"id\": \"gate\"", "\"id\": \"gate\", \"credentialsEnv\": \"bad name\"", "credentialsEnv")]
    [InlineData("\"id\": \"gate\"", "\"id\": \"gate\", \"credentialsEnv\": \"\"", "credentialsEnv")]
    [InlineData("\"streams\": [ {", "\"streams\": [ { \"role\": \"sub\", \"address\": \"rtsp://192.0.2.10/a\" }, { \"role\": \"sub\", \"address\": \"rtsp://192.0.2.10/b\" }, {", "one or two streams")]
    [InlineData("\"streams\": [ {", "\"streams\": [ { \"role\": \"main\", \"address\": \"rtsp://192.0.2.10/a\" }, {", "more than once")]
    public void A_setting_that_is_missing_or_wrong_is_named(string old, string replacement, string expectedInProblem)
    {
        string problem = OnlyProblemOf(With(old, replacement));

        Assert.Contains(expectedInProblem, problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(600)]
    public void A_segment_of_two_seconds_to_ten_minutes_is_accepted(int seconds)
    {
        HostConfiguration configuration = HostConfiguration.Parse(With("\"cameras\": [", $"\"segmentSeconds\": {seconds}, \"cameras\": ["));

        Assert.Equal(TimeSpan.FromSeconds(seconds), configuration.SegmentLength);
    }

    [Theory]
    [InlineData("""{ "volumeRoot": "r" }""")]
    [InlineData("""{ "volumeRoot": "r", "cameras": [] }""")]
    public void A_configuration_without_cameras_is_rejected(string json)
    {
        Assert.Contains("cameras", OnlyProblemOf(json), StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_without_streams_is_rejected()
    {
        string problem = OnlyProblemOf("""{ "volumeRoot": "r", "cameras": [ { "id": "gate", "streams": [] } ] }""");

        Assert.Contains("camera 'gate'", problem, StringComparison.Ordinal);
        Assert.Contains("one or two streams", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_cameras_with_one_id_are_rejected()
    {
        string json = With(
            "{ \"id\": \"gate\"",
            "{ \"id\": \"gate\", \"streams\": [ { \"role\": \"sub\", \"address\": \"rtsp://192.0.2.11/s\" } ] }, { \"id\": \"gate\"");

        Assert.Contains("'gate' is used more than once", OnlyProblemOf(json), StringComparison.Ordinal);
    }

    [Fact]
    public void A_setting_the_host_does_not_know_is_rejected_because_it_is_most_likely_a_typing_error()
    {
        string problem = OnlyProblemOf(With("\"volumeRoot\"", "\"segmentSecond\": 10, \"volumeRoot\""));

        Assert.Contains("segmentSecond", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"volumeRoot\": ")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{ \"volumeRoot\": 5, \"cameras\": [] }")]
    public void Text_that_is_not_a_configuration_is_rejected_as_one_problem(string json)
    {
        Assert.Single(ProblemsOf(json));
    }

    [Fact]
    public void Every_problem_is_reported_at_once()
    {
        IReadOnlyList<string> problems = ProblemsOf("""
            {
              "volumeRoot": "",
              "segmentSeconds": 0,
              "cameras": [
                { "id": "Gate", "streams": [ { "role": "main", "address": "rtsp://u:p@192.0.2.10/a" } ] },
                { "id": "yard", "streams": [] }
              ]
            }
            """);

        Assert.Equal(5, problems.Count);
    }

    [Fact]
    public void The_example_for_the_simulator_records_both_of_its_cameras_and_names_no_real_address()
    {
        HostConfiguration configuration = HostConfiguration.Load(RepositoryFile("tools", "CameraSim", "recorder.example.json"));

        Assert.Equal(["cam1", "cam2"], configuration.Cameras.Select(camera => camera.Id));
        Assert.All(configuration.Cameras, camera =>
        {
            Assert.Equal([StreamRole.Main, StreamRole.Sub], camera.Streams.Select(stream => stream.Role));
            Assert.All(camera.Streams, stream =>
            {
                Assert.Equal("127.0.0.1", stream.Address.Host);
                Assert.Equal(8554, stream.Address.Port);
                Assert.EndsWith(stream.Role == StreamRole.Main ? "/main" : "/sub", stream.Address.AbsolutePath, StringComparison.Ordinal);
                Assert.StartsWith("/" + camera.Id + "/", stream.Address.AbsolutePath, StringComparison.Ordinal);
            });
        });
        Assert.Equal(TimeSpan.FromSeconds(60), configuration.SegmentLength);
        Assert.False(Path.IsPathRooted(configuration.VolumeRoot));

        // The example shows the setting on one stream and says in its comments what it is for.
        Assert.Equal(TimeSpan.FromSeconds(20), configuration.Cameras[0].Streams[0].SilenceTimeout);
        Assert.Contains("silenceSeconds", File.ReadAllText(RepositoryFile("tools", "CameraSim", "recorder.example.json")).Split("\"volumeRoot\": ")[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_configuration_file_that_is_not_there_is_reported_as_a_problem_with_its_path()
    {
        string missing = Path.Combine(Path.GetTempPath(), "bullseye-no-such-" + Guid.NewGuid().ToString("N") + ".json");

        Assert.Contains(missing, OnlyProblemOf(() => HostConfiguration.Load(missing)), StringComparison.Ordinal);
    }

    private static string OnlyProblemOf(Action load) => Assert.Single(Assert.Throws<HostConfigurationException>(load).Problems);

    private static string RepositoryFile(params string[] parts)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine([directory.FullName, .. parts]);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"{string.Join('/', parts)} was not found above the test directory.");
    }
}

public class CameraLoginTests
{
    private static Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
        name => variables.Where(variable => variable.Name == name).Select(variable => variable.Value).FirstOrDefault();

    [Fact]
    public void A_camera_that_names_no_variables_has_no_login()
    {
        CameraLogin login = CameraLogin.Read(null, Environment(("_USER", "x"), ("USER", "y")));

        Assert.Equal(new CameraLogin(null, null, null), login);
    }

    [Fact]
    public void User_name_and_password_come_from_the_two_variables_behind_the_prefix()
    {
        CameraLogin login = CameraLogin.Read("BULLSEYE_GATE", Environment(("BULLSEYE_GATE_USER", "viewer"), ("BULLSEYE_GATE_PASSWORD", "p@ss:/word")));

        Assert.Equal(new CameraLogin("viewer", "p@ss:/word", null), login);
    }

    [Fact]
    public void A_user_without_a_password_variable_logs_in_with_an_empty_password()
    {
        CameraLogin login = CameraLogin.Read("CAM", Environment(("CAM_USER", "viewer")));

        Assert.Equal(new CameraLogin("viewer", string.Empty, null), login);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_missing_or_empty_user_variable_is_a_problem_that_names_the_variable_and_no_value(string? user)
    {
        (string, string)[] variables = user is null ? [("CAM_PASSWORD", "hunter2")] : [("CAM_USER", user), ("CAM_PASSWORD", "hunter2")];

        CameraLogin login = CameraLogin.Read("CAM", Environment(variables));

        Assert.Null(login.UserName);
        Assert.Null(login.Password);
        Assert.Contains("CAM_USER", login.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", login.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Printing_a_login_does_not_show_the_password()
    {
        var login = new CameraLogin("viewer", "hunter2", null);

        Assert.DoesNotContain("hunter2", login.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_file_becomes_the_configuration_the_core_runs_on_with_logins_from_the_environment()
    {
        HostConfiguration file = HostConfiguration.Parse("""
            {
              "volumeRoot": "recordings",
              "segmentSeconds": 10,
              "cameras": [
                { "id": "gate", "credentialsEnv": "SIM_GATE", "streams": [
                  { "role": "main", "address": "rtsp://192.0.2.10/main", "silenceSeconds": 40 },
                  { "role": "sub", "address": "rtsp://192.0.2.10/sub" } ] },
                { "id": "yard", "credentialsEnv": "SIM_YARD", "streams": [ { "role": "main", "address": "rtsp://192.0.2.11/main" } ] }
              ]
            }
            """);
        var environment = new Dictionary<string, string?> { ["SIM_GATE_USER"] = "viewer", ["SIM_GATE_PASSWORD"] = "sim-password" };

        CoreConfiguration core = file.ToCore(name => environment.GetValueOrDefault(name), out IReadOnlyList<(string CameraId, string Problem)> problems);

        Assert.Equal((1L, TimeSpan.FromSeconds(10), 90d), (core.Version, core.SegmentLength, core.SpaceLimitPercent));
        Assert.Equal(("viewer", "sim-password"), (core.Cameras[0].UserName, core.Cameras[0].Password));
        Assert.Equal([TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(20)], core.Cameras[0].Streams.Select(stream => stream.SilenceTimeout));
        Assert.All(core.Cameras.SelectMany(camera => camera.Streams), stream => Assert.True(stream.Recorded));
        Assert.Null(core.Cameras[1].UserName);
        (string cameraId, string problem) = Assert.Single(problems);
        Assert.Equal("yard", cameraId);
        Assert.Contains("SIM_YARD_USER", problem, StringComparison.Ordinal);
    }
}
