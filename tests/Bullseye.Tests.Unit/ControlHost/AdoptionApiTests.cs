using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The wizard through the API, against simulated cameras: 192.0.2.61 is cam1, 192.0.2.62 the
/// single-stream camera, 192.0.2.63 the no-name camera with a JPEG profile, 192.0.2.64 one that
/// puts its login in the path of its stream address, 192.0.2.65 one that never answers; anything
/// else is unreachable. A stream address with "dead" in it does not connect in the media core.
/// </summary>
public class AdoptionApiTests
{
    private const string Password = "sim-password";

    /// <summary>A camera that writes its login into the path of its stream addresses.</summary>
    private static readonly SimulatedCamera LoginInPath = SimulatedCamera.Cam1 with
    {
        Profiles = [new SimulatedProfile("main", "Main stream", "H264", 1280, 720, 25, "live;secret=sim-password/main")],
    };

    internal sealed class Cameras
    {
        public int Connections;

        public TaskCompletionSource SilentAsked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<DiscoveredDevice> Discovered { get; } = [];

        /// <summary>What each name resolves to; a name not listed resolves to nothing.</summary>
        public Dictionary<string, IPAddress[]> Names { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cam.lan"] = [IPAddress.Parse("192.168.1.5")],
            ["cam1.lan"] = [IPAddress.Parse("192.168.1.61")],
            ["127.0.0.1.nip.io"] = [IPAddress.Loopback],
            ["localhost.localdomain"] = [IPAddress.Loopback, IPAddress.IPv6Loopback],
            ["metadata.example"] = [IPAddress.Parse("169.254.169.254")],
            ["mixed.lan"] = [IPAddress.Parse("192.168.1.5"), IPAddress.Loopback],
        };
    }

    internal static async Task<(ControlHostFixture Host, Cameras Cameras)> HostWithCamerasAsync(bool signIn = true)
    {
        var cameras = new Cameras();
        ControlHostFixture? host = null;
        host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton<CameraDiscovery>(_ => (_, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([.. cameras.Discovered]));
            services.AddSingleton<HostResolver>(_ => (name, _) => Task.FromResult(cameras.Names.TryGetValue(name, out IPAddress[]? addresses) ? addresses : []));
            services.AddSingleton<OnvifConnector>(_ => deviceService =>
            {
                Interlocked.Increment(ref cameras.Connections);
                return deviceService.Host switch
                {
                    "192.0.2.61" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, host!.Time)),
                    "192.0.2.62" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Secure, host!.Time)),
                    "192.0.2.63" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.NoName, host!.Time)),
                    "192.0.2.64" => new SimulatedCameraHandler(new OnvifResponder(LoginInPath, host!.Time)),
                    "192.0.2.65" => new SilentHandler(cameras.SilentAsked),
                    "192.0.2.66" => new HugeHandler(),
                    "192.0.2.67" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.SameLoginInLink, host!.Time)),
                    "192.0.2.68" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.OtherLoginInLink, host!.Time)),
                    "192.0.2.69" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.PlaceholderInLink, host!.Time)),

                    // The clock tests (Task 34): a camera that refuses to be set, and one whose clock is 12 s ahead.
                    "192.0.2.70" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1 with { RefuseClockSet = true }, host!.Time)),
                    "192.0.2.71" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1 with { ClockOffset = TimeSpan.FromSeconds(12) }, host!.Time)),
                    string other when CameraReadDiagnosisTests.Cameras.TryGetValue(other, out SimulatedCamera? shaped) => new SimulatedCameraHandler(new OnvifResponder(shaped, host!.Time)),
                    "cam1.lan" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, host!.Time)),
                    "mixed.lan" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, host!.Time)),
                    "nowhere.lan" => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, host!.Time)),
                    _ => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, host!.Time)) { Unreachable = true },
                };
            });
        });
        if (signIn)
        {
            await host.SignInAsync();
        }

        host.Media.Preview = request => new Wire.PreviewReply
        {
            Streams =
            {
                request.Streams.Select(stream => new Wire.PreviewStream
                {
                    Role = stream.Role,
                    Connected = !stream.Address.Contains("dead", StringComparison.Ordinal),
                    Codec = stream.Address.Contains("dead", StringComparison.Ordinal) ? string.Empty : "avc1.64001F",
                    Width = 1280,
                    Height = 720,
                    FramesPerSecond = 25,
                    GopSeconds = 1,
                    BitsPerSecond = stream.Role == Wire.StreamRole.Main ? 2_000_000 : 300_000,
                    Problem = stream.Address.Contains("dead", StringComparison.Ordinal) ? "The stream could not be opened." : string.Empty,
                }),
            },
        };
        return (host, cameras);
    }

    private static async Task<ControlHostFixture> HostAsync() => (await HostWithCamerasAsync()).Host;

    internal static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(method, "api/v1/" + path) { Content = body is null ? null : JsonContent.Create(body) };
        using HttpResponseMessage response = await client.SendAsync(request, cancellation);
        string text = await response.Content.ReadAsStringAsync(cancellation);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), text);
    }

    private static async Task<JsonElement> LoggedInAsync(ControlHostFixture host, string address = "192.0.2.61")
    {
        (HttpStatusCode probed, JsonElement camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address });
        Assert.Equal(HttpStatusCode.OK, probed);
        (HttpStatusCode status, JsonElement adoption, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = Password });
        Assert.Equal(HttpStatusCode.Created, status);
        return adoption;
    }

    private static string IdOf(JsonElement adoption) => adoption.GetProperty("id").GetString()!;

    private static AdoptionService Adoptions(ControlHostFixture host) => host.Services.GetRequiredService<AdoptionService>();

    /// <summary>Tests and confirms the adoption of the camera at this address; returns the stored camera's id.</summary>
    private static async Task<string> AdoptAsync(ControlHostFixture host, string address)
    {
        string id = IdOf(await LoggedInAsync(host, address));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Status);
        (HttpStatusCode status, JsonElement device, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");
        Assert.Equal(HttpStatusCode.Created, status);
        return device.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task A_camera_whose_clock_is_12_seconds_out_is_set_from_the_box_before_it_is_stored()
    {
        await using ControlHostFixture host = await HostAsync();

        string camera = await AdoptAsync(host, "192.0.2.71");

        (HttpStatusCode status, JsonElement clock, _) = await SendAsync(host.Client, HttpMethod.Get, $"devices/{camera}/clock");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("box", "in-sync", 0L), (clock.GetProperty("mode").GetString(), clock.GetProperty("state").GetString(), clock.GetProperty("offsetMs").GetInt64()));
        Assert.Equal(host.Time.GetUtcNow(), clock.GetProperty("lastSetAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task A_camera_that_refuses_its_clock_is_adopted_all_the_same_and_raises_the_refused_alert()
    {
        await using ControlHostFixture host = await HostAsync();

        string camera = await AdoptAsync(host, "192.0.2.70");

        Assert.NotNull(host.Services.GetRequiredService<CameraStore>().Find(camera));
        (_, JsonElement health, _) = await SendAsync(host.Client, HttpMethod.Get, "health");
        JsonElement alert = Assert.Single(health.GetProperty("alerts").EnumerateArray(), item => item.GetProperty("kind").GetString() == "camera-clock-refused");
        Assert.Equal(camera, alert.GetProperty("cameraId").GetString());
    }

    [Fact]
    public async Task With_the_clock_setting_off_the_adoption_reads_the_camera_and_writes_nothing()
    {
        await using ControlHostFixture host = await HostAsync();
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new Bullseye.Control.Domain.Settings.SettingsLayer { ClockSync = Bullseye.Control.Domain.Settings.ClockSyncMode.Off }).IsSaved);

        string camera = await AdoptAsync(host, "192.0.2.71");

        (_, JsonElement clock, _) = await SendAsync(host.Client, HttpMethod.Get, $"devices/{camera}/clock");
        Assert.Equal(("off", "drifting", 12_000L, JsonValueKind.Null), (clock.GetProperty("mode").GetString(), clock.GetProperty("state").GetString(), clock.GetProperty("offsetMs").GetInt64(), clock.GetProperty("lastSetAt").ValueKind));
    }

    [Fact]
    public async Task Confirming_an_adoption_is_audited_with_the_camera()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string id = IdOf(await LoggedInAsync(host));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Status);
        (HttpStatusCode status, JsonElement device, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm", new { name = "Front door 9" });
        Assert.Equal(HttpStatusCode.Created, status);

        IReadOnlyList<Bullseye.Control.Host.Store.StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Bullseye.Control.Host.Store.StoredAudit added = Assert.Single(rows, row => row.Action == "device_added");
        Assert.Equal(("admin added Front door 9.", device.GetProperty("id").GetString()), (added.Description, added.CameraId));
    }

    [Theory]
    [InlineData("Front door 2", HttpStatusCode.Created, "Front door 2")]
    [InlineData("  Front door 3  ", HttpStatusCode.Created, "Front door 3")]
    [InlineData("", HttpStatusCode.UnprocessableEntity, null)]
    public async Task A_name_sent_with_the_confirmation_is_the_name_the_camera_is_stored_under(string name, HttpStatusCode expected, string? stored)
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Status);

        (HttpStatusCode status, JsonElement device, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm", new { name });

        Assert.Equal(expected, status);
        if (stored is not null)
        {
            Assert.Equal(stored, device.GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task A_camera_is_found_by_address_logged_in_to_tested_and_becomes_a_recording_device()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.61" });
        Assert.Equal(HttpStatusCode.OK, status);

        // A camera says who it is only after the login; until then it is known by its address.
        Assert.Equal(("192.0.2.61", "ONVIF camera", "192.0.2.61"), (camera.GetProperty("name").GetString(), camera.GetProperty("model").GetString(), camera.GetProperty("address").GetString()));

        JsonElement adoption = await LoggedInAsync(host);
        string id = IdOf(adoption);
        Assert.Equal(["main", "sub"], adoption.GetProperty("profiles").EnumerateArray().Select(profile => profile.GetProperty("token").GetString()));
        Assert.Equal(("H264", 1280, 25), (adoption.GetProperty("profiles")[0].GetProperty("codec").GetString(), adoption.GetProperty("profiles")[0].GetProperty("width").GetInt32(), adoption.GetProperty("profiles")[0].GetProperty("frameRate").GetInt32()));
        Assert.Equal(("main", "sub"), (adoption.GetProperty("roles").GetProperty("mainProfileToken").GetString(), adoption.GetProperty("roles").GetProperty("subProfileToken").GetString()));
        Assert.Equal(("CameraSim H264 Dual", "CameraSim H264 Dual"), (adoption.GetProperty("camera").GetProperty("name").GetString(), adoption.GetProperty("camera").GetProperty("model").GetString()));

        (status, JsonElement refused, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:adoption-not-tested"), (status, refused.GetProperty("type").GetString()));

        (status, JsonElement test, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(test.GetProperty("passed").GetBoolean());
        Assert.Equal(("main", true, "avc1.64001F", 2000d), (test.GetProperty("streams")[0].GetProperty("role").GetString(), test.GetProperty("streams")[0].GetProperty("connected").GetBoolean(), test.GetProperty("streams")[0].GetProperty("codec").GetString(), test.GetProperty("streams")[0].GetProperty("bitrateKbps").GetDouble()));
        Assert.Equal("sub", test.GetProperty("streams")[1].GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.Null, test.GetProperty("streams")[0].GetProperty("problem").ValueKind);
        Assert.Equal((2_000_000 + 300_000) / 8 * 86_400L, test.GetProperty("storageBytesPerDay").GetInt64());
        Assert.Single(host.Media.Previews);

        // The preview lives as long as the adoption, with the camera's login, and the cleaned addresses.
        Wire.PreviewRequest sent = host.Media.PreviewRequests[^1];
        Assert.Equal(("viewer", Password, (int)AdoptionService.Lifetime.TotalSeconds), (sent.UserName, sent.Password, sent.LifetimeSeconds));
        Assert.True(sent.WaitSeconds < AdoptionService.TestLimit.TotalSeconds);
        Assert.Equal(["rtsp://192.0.2.61:8554/cam1/main", "rtsp://192.0.2.61:8554/cam1/sub"], sent.Streams.Select(stream => stream.Address));

        using var confirm = new HttpRequestMessage(HttpMethod.Post, $"api/v1/adoptions/{id}/confirm");
        using HttpResponseMessage confirmed = await host.Client.SendAsync(confirm);
        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        Assert.Equal(new Uri(host.Client.BaseAddress!, "api/v1/devices/camerasim-h264-dual"), new Uri(new Uri(host.Client.BaseAddress!, $"api/v1/adoptions/{id}/confirm"), confirmed.Headers.Location!));
        JsonElement device = JsonDocument.Parse(await confirmed.Content.ReadAsStringAsync()).RootElement.Clone();
        Assert.Equal(("camerasim-h264-dual", "CameraSim H264 Dual", "192.0.2.61"), (device.GetProperty("id").GetString(), device.GetProperty("name").GetString(), device.GetProperty("address").GetString()));
        CameraStore store = host.Services.GetRequiredService<CameraStore>();
        CameraSecret secret = store.Secret("camerasim-h264-dual");
        Assert.Equal(("viewer", Password, new Uri("rtsp://192.0.2.61:8554/cam1/main"), new Uri("rtsp://192.0.2.61:8554/cam1/sub")), (secret.UserName, secret.Password, secret.MainAddress, secret.SubAddress));
        CameraRecord record = store.Find("camerasim-h264-dual")!;
        Assert.Equal((new Uri("http://192.0.2.61/onvif/device_service"), "main", "sub"), (record.DeviceService, record.MainProfile, record.SubProfile));
        Assert.Empty(host.Media.Previews);
        Assert.Equal(0, Adoptions(host).Open);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Cameras.Any(camera => camera.Id == "camerasim-h264-dual"));
        Assert.Equal(2, pushed.Cameras.Single().Streams.Count);
    }

    [Fact]
    public async Task A_refused_camera_login_is_a_422_with_its_own_type_and_the_usual_causes()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, JsonElement camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.61" });

        (HttpStatusCode status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = "a-wrong-password" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-login-refused"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(3, problem.GetProperty("hints").GetArrayLength());
        Assert.DoesNotContain("a-wrong-password", text, StringComparison.Ordinal);
        // Only what the problem says, not its random traceId, which holds "401" about once in a hundred runs.
        string said = string.Join(" ", new[] { problem.GetProperty("title").GetString(), problem.TryGetProperty("detail", out JsonElement detail) ? detail.GetString() : null }.Concat(problem.GetProperty("hints").EnumerateArray().Select(hint => hint.GetString())));
        Assert.DoesNotContain("401", said, StringComparison.Ordinal);
        Assert.False(problem.TryGetProperty("errors", out _));
        Assert.Equal(0, Adoptions(host).Open);
    }

    [Fact]
    public async Task An_address_nothing_answers_at_is_a_422_camera_unreachable_and_garbage_is_a_validation_problem()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.99" });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-unreachable"), (status, problem.GetProperty("type").GetString()));
        Assert.DoesNotContain("192.0.2.99", text, StringComparison.Ordinal);

        foreach (string address in (string[])["", "has space", "http://user:pass@192.0.2.61/", "192.0.2.61/onvif?x=1", "user@192.0.2.61", new string('a', 300)])
        {
            (status, problem, text) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address });
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:validation", "address"), (status, problem.GetProperty("type").GetString(), problem.GetProperty("errors")[0].GetProperty("path").GetString()));
            Assert.DoesNotContain("pass@", text, StringComparison.Ordinal);
        }

        (status, problem, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "address"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:8080")]
    [InlineData("localhost")]
    [InlineData("LOCALHOST.")]
    [InlineData("cam.localhost")]
    [InlineData("169.254.169.254")]
    [InlineData("[::1]")]
    [InlineData("[::ffff:127.0.0.1]")]
    [InlineData("[fe80::1]")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("100.64.0.1")]
    [InlineData("8.8.8.8")]
    public async Task An_address_that_is_not_a_camera_on_the_local_network_is_refused_before_anything_is_sent(string address)
    {
        (ControlHostFixture host, Cameras cameras) = await HostWithCamerasAsync();
        await using ControlHostFixture owned = host;

        (HttpStatusCode status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:validation", "address"), (status, problem.GetProperty("type").GetString(), problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.DoesNotContain(address.Trim('[', ']'), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, cameras.Connections);
    }

    [Theory]
    [InlineData("rtsp://169.254.169.254./x", null, "mainAddress")]
    [InlineData("rtsp://127.0.0.1./x", null, "mainAddress")]
    [InlineData("rtsp://127.0.0.1.nip.io/x", null, "mainAddress")]
    [InlineData("rtsp://localhost.localdomain/x", null, "mainAddress")]
    [InlineData("rtsp://metadata.example/latest", null, "mainAddress")]
    [InlineData("rtsp://mixed.lan/main", null, "mainAddress")]
    [InlineData("rtsp://nowhere.lan/main", null, "mainAddress")]
    [InlineData("rtsp://cam.lan/main", "rtsp://127.0.0.1.nip.io/sub", "subAddress")]
    public async Task A_stream_address_by_hand_whose_name_or_any_of_its_addresses_is_off_the_local_network_is_refused_and_never_reaches_the_recorder(string main, string? sub, string path)
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = main, subAddress = sub, username = "", password = "" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, path), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Single(problem.GetProperty("errors").EnumerateArray());
        Assert.DoesNotContain("://", text, StringComparison.Ordinal);
        Assert.Equal(0, Adoptions(host).Open);
        Assert.Equal(0, host.Media.PreviewCalls);
    }

    [Fact]
    public async Task A_stream_address_by_hand_whose_name_resolves_to_the_local_network_is_taken()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement adoption, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = "rtsp://cam.lan./main", subAddress = "rtsp://cam.lan/sub", username = "", password = "" });

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("cam.lan.", adoption.GetProperty("camera").GetProperty("address").GetString());
    }

    [Fact]
    public async Task A_name_that_does_not_resolve_in_time_is_refused_by_the_injected_clock()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ControlHostFixture? started = null;
        started = await ControlHostFixture.StartAsync(services => services.AddSingleton<HostResolver>(_ => async (_, cancellation) =>
        {
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellation);
            return [];
        }));
        await using ControlHostFixture host = started;
        await host.SignInAsync();

        Task<(HttpStatusCode Status, JsonElement Body, string Text)> start = SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = "rtsp://slow.lan/main", subAddress = (string?)null, username = "", password = "" });
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(start.IsCompleted);
        host.Time.Advance(CameraNetwork.ResolveLimit);

        (HttpStatusCode status, JsonElement problem, _) = await start.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "mainAddress"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
    }

    [Theory]
    [InlineData("rtsp://127.0.0.1/main", null, "mainAddress")]
    [InlineData("rtsp://localhost:8554/main", null, "mainAddress")]
    [InlineData("rtsp://169.254.169.254/latest", null, "mainAddress")]
    [InlineData("rtsp://192.0.2.80/main", "rtsp://[::1]/sub", "subAddress")]
    public async Task A_stream_address_by_hand_off_the_local_network_is_refused(string main, string? sub, string path)
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = main, subAddress = sub, username = "", password = "" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, path), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Equal(0, Adoptions(host).Open);
    }

    [Fact]
    public async Task No_answer_and_no_log_line_of_the_wizard_holds_the_camera_password_or_a_stream_address()
    {
        await using ControlHostFixture host = await HostAsync();
        var seen = new List<string>();
        (_, JsonElement camera, string probed) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.61" });
        seen.Add(probed);
        seen.Add((await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = "a-wrong-password" })).Text);
        seen.Add((await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Linked cam", mainAddress = "rtsp://user:typed-secret@192.0.2.80/main", subAddress = "rtsp://192.0.2.80/sub?password=typed-secret", username = "", password = "" })).Text);
        seen.Add((await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = "rtsp://192.0.2.80/live;password=typed-secret/main", subAddress = (string?)null, username = "", password = "" })).Text);
        string manual = (await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Older cam", mainAddress = "rtsp://192.0.2.81/main?channel=1", subAddress = (string?)null, username = "someone", password = "another-typed-secret" })).Text;
        seen.Add(manual);
        seen.Add((await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{JsonDocument.Parse(manual).RootElement.GetProperty("id").GetString()}/test")).Text);

        JsonElement adoption = await LoggedInAsync(host);
        string id = IdOf(adoption);
        seen.Add(adoption.GetRawText());
        seen.Add((await SendAsync(host.Client, HttpMethod.Put, $"adoptions/{id}/roles", new { mainProfileToken = "main", subProfileToken = "sub" })).Text);
        seen.Add((await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Text);
        seen.Add((await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm")).Text);
        seen.Add((await SendAsync(host.Client, HttpMethod.Get, "devices")).Text);
        seen.Add(host.Logs.Text);

        Assert.All(seen, text =>
        {
            Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
            Assert.DoesNotContain("a-wrong-password", text, StringComparison.Ordinal);
            Assert.DoesNotContain("typed-secret", text, StringComparison.Ordinal);
            Assert.DoesNotContain("rtsp://192.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Old cam", text, StringComparison.Ordinal);
        });

        // Not silent either: the wizard's own lines are there, by adoption id.
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains($"Adoption {id} began", StringComparison.Ordinal));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("Camera camerasim-h264-dual was adopted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_login_in_a_link_is_taken_out_sealed_like_a_typed_one_and_is_in_no_row_log_or_answer()
    {
        await using ControlHostFixture host = await HostAsync();
        const string Secret = "p@ss:w0rd-in-a-link";
        var seen = new List<string>();

        // Before the host with '@' and ':' as typed; in the query percent-encoded. One login, twice.
        (HttpStatusCode status, JsonElement adoption, string text) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new
        {
            name = "Linked cam",
            mainAddress = $"rtsp://viewer:{Secret}@192.0.2.80/main",
            subAddress = $"rtsp://192.0.2.80/sub?user=viewer&pwd={Uri.EscapeDataString(Secret)}",
            username = "",
            password = "",
        });
        Assert.Equal(HttpStatusCode.Created, status);
        seen.Add(text);

        PendingAdoption pending = Adoptions(host).Find(IdOf(adoption))!;
        Assert.Equal(("viewer", Secret), (pending.UserName, pending.Password));
        Assert.Equal(
            ["rtsp://192.0.2.80/main", "rtsp://192.0.2.80/sub?user=%7Busername%7D&pwd=%7Bpassword%7D"],
            pending.Profiles.Select(profile => profile.Address.OriginalString));

        seen.Add((await SendAsync(host.Client, HttpMethod.Put, $"adoptions/{IdOf(adoption)}/roles", new { mainProfileToken = "manual-main", subProfileToken = "manual-sub" })).Text);
        seen.Add((await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{IdOf(adoption)}/test")).Text);
        (status, _, text) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{IdOf(adoption)}/confirm");
        Assert.Equal(HttpStatusCode.Created, status);
        seen.Add(text);
        seen.Add((await SendAsync(host.Client, HttpMethod.Get, "devices")).Text);

        // The recorder is given the login apart from the addresses, as for a typed one.
        Wire.CameraSettings pushed = (await host.Media.AppliedAsync(desired => desired.Cameras.Count == 1)).Cameras.Single();
        Assert.Equal(("viewer", Secret), (pushed.UserName, pushed.Password));
        Assert.All(pushed.Streams, stream => Assert.DoesNotContain("w0rd", stream.Address, StringComparison.Ordinal));
        Assert.Null(Bullseye.Media.Host.CoreRules.ProblemOf(new Bullseye.Media.Host.CoreCamera(
            "linked-cam",
            pushed.UserName,
            pushed.Password,
            [.. pushed.Streams.Select(stream => new Bullseye.Media.Host.CoreStream(stream.Role == Wire.StreamRole.Main ? Bullseye.Media.Domain.StreamRole.Main : Bullseye.Media.Domain.StreamRole.Sub, new Uri(stream.Address), TimeSpan.FromSeconds(20), true))],
            Bullseye.Media.Host.CoreConfiguration.DefaultRetention)));

        seen.Add(host.Logs.Text);
        // Every file of the box's data: the database, its journal and the keys. The lock file is held open and empty.
        foreach (string file in Directory.EnumerateFiles(host.DataDirectory, "*", SearchOption.AllDirectories).Where(file => !file.EndsWith(".lock", StringComparison.Ordinal)))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            seen.Add(await reader.ReadToEndAsync());
        }

        Assert.All(seen, seenText =>
        {
            Assert.DoesNotContain("w0rd", seenText, StringComparison.Ordinal);
            Assert.DoesNotContain(Uri.EscapeDataString(Secret), seenText, StringComparison.Ordinal);
            Assert.DoesNotContain(Encoding.Latin1.GetString(Encoding.Unicode.GetBytes("w0rd")), seenText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task An_onvif_stream_address_with_the_onvif_login_in_it_has_it_taken_out_and_keeps_nothing_more()
    {
        await using ControlHostFixture host = await HostAsync();

        PendingAdoption adoption = Adoptions(host).Find(IdOf(await LoggedInAsync(host, "192.0.2.67")))!;

        Assert.All(adoption.Profiles, profile => Assert.Equal(string.Empty, profile.Address.UserInfo));
        Assert.Null(adoption.StreamLogin);
        Assert.Equal(("viewer", Password), (adoption.StreamUserName, adoption.StreamPassword));
    }

    [Fact]
    public async Task An_onvif_stream_address_with_another_login_keeps_it_as_the_streams_own_sealed_and_never_shown()
    {
        (ControlHostFixture host, _) = await HostWithCamerasAsync();
        await using ControlHostFixture owned = host;
        var dialled = new List<(string User, string Password)>();
        Func<Wire.PreviewRequest, Wire.PreviewReply> answer = host.Media.Preview;
        host.Media.Preview = request =>
        {
            lock (dialled)
            {
                dialled.Add((request.UserName, request.Password));
            }

            return answer(request);
        };
        var seen = new List<string>();

        JsonElement started = await LoggedInAsync(host, "192.0.2.68");
        seen.Add(started.GetRawText());
        string id = IdOf(started);
        PendingAdoption adoption = Adoptions(host).Find(id)!;
        Assert.Equal(("streamer", "stream&pass"), (adoption.StreamUserName, adoption.StreamPassword));
        Assert.Equal(("viewer", Password), (adoption.UserName, adoption.Password));
        Assert.All(adoption.Profiles, profile => Assert.EndsWith("?user=%7Busername%7D&pwd=%7Bpassword%7D", profile.Address.OriginalString, StringComparison.Ordinal));

        seen.Add((await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Text);
        Assert.Equal(("streamer", "stream&pass"), Assert.Single(dialled));
        (HttpStatusCode status, _, string confirmed) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");
        Assert.Equal(HttpStatusCode.Created, status);
        seen.Add(confirmed);
        seen.Add((await SendAsync(host.Client, HttpMethod.Get, "devices")).Text);

        // The recorder dials the streams with their own login; the ONVIF login stays sealed beside it.
        Wire.CameraSettings pushed = (await host.Media.AppliedAsync(desired => desired.Cameras.Count == 1)).Cameras.Single();
        Assert.Equal(("streamer", "stream&pass"), (pushed.UserName, pushed.Password));
        CameraSecret secret = host.Services.GetRequiredService<CameraStore>().ListWithSecrets().Single().Secret!;
        Assert.Equal(("viewer", Password, "streamer", "stream&pass"), (secret.UserName, secret.Password, secret.StreamUserName, secret.StreamPassword));

        seen.Add(host.Logs.Text);
        Assert.All(seen, text =>
        {
            Assert.DoesNotContain("stream&pass", text, StringComparison.Ordinal);
            Assert.DoesNotContain("stream%26pass", text, StringComparison.Ordinal);
            Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task An_onvif_stream_address_that_names_a_placeholder_itself_is_refused()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, JsonElement camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.69" });

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = Password });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-login-in-address"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(0, Adoptions(host).Open);
    }

    [Theory]
    [InlineData("rtsp://viewer:first-secret@192.0.2.80/main", "rtsp://192.0.2.80/sub?user=viewer&pwd=second-secret", "", "", "subAddress")]
    [InlineData("rtsp://viewer:first-secret@192.0.2.80/main", null, "viewer", "second-secret", "mainAddress")]
    [InlineData("rtsp://viewer:first-secret@192.0.2.80/main?user=viewer&pwd=second-secret", null, "", "", "mainAddress")]
    [InlineData("rtsp://192.0.2.80/main?user=%7Busername%7D&pwd=%7Bpassword%7D", null, "", "", "mainAddress")]
    public async Task Two_different_logins_in_the_links_and_fields_or_a_place_for_one_without_it_are_refused(string main, string? sub, string username, string password, string path)
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Linked cam", mainAddress = main, subAddress = sub, username, password });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, path), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.DoesNotContain("-secret", text, StringComparison.Ordinal);
        Assert.Equal(0, Adoptions(host).Open);
    }

    [Fact]
    public async Task An_adoption_nobody_confirms_is_forgotten_after_fifteen_minutes()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        Assert.Single(host.Media.Previews);
        AdoptionPreview preview = Adoptions(host).Preview(id)!.Value;

        host.Time.Advance(AdoptionService.Lifetime - TimeSpan.FromSeconds(1));
        Assert.Equal(1, Adoptions(host).Open);
        host.Time.Advance(TimeSpan.FromSeconds(2));

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");
        Assert.Equal((HttpStatusCode.NotFound, "urn:bullseye:problem:not-found"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(0, Adoptions(host).Open);
        Assert.Empty(host.Media.Previews);
        Assert.True(preview.Ended.IsCancellationRequested);
        Assert.Null(Adoptions(host).Preview(id));
        Assert.Null(Adoptions(host).PreviewOf(id));
    }

    [Fact]
    public async Task A_recorder_that_previews_as_many_cameras_as_it_may_makes_the_test_a_409_and_a_later_test_runs()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        Func<Wire.PreviewRequest, Wire.PreviewReply> measure = host.Media.Preview;
        host.Media.Preview = _ => throw new MediaRefusedException("Too many cameras are being previewed; close another wizard and try again.") { LimitReached = true };

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(Problems.PreviewsBusy, problem.GetProperty("type").GetString());
        host.Media.Preview = measure;
        (HttpStatusCode again, JsonElement test, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        Assert.Equal(HttpStatusCode.OK, again);
        Assert.True(test.GetProperty("passed").GetBoolean());
    }

    [Fact]
    public async Task Cancelling_forgets_the_adoption_at_once_ends_its_preview_and_a_second_cancel_is_404()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        AdoptionPreview preview = Adoptions(host).Preview(id)!.Value;
        Assert.Equal("p" + id, Adoptions(host).PreviewOf(id));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host.Client, HttpMethod.Delete, $"adoptions/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host.Client, HttpMethod.Delete, $"adoptions/{id}")).Status);
        Assert.Equal(0, Adoptions(host).Open);
        Assert.True(preview.Ended.IsCancellationRequested);
        Assert.Contains("p" + id, host.Media.StoppedPreviews);
        Assert.Empty(host.Media.Previews);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host.Client, HttpMethod.Put, $"adoptions/{id}/roles", new { mainProfileToken = "main", subProfileToken = "sub" })).Status);
    }

    [Fact]
    public async Task A_camera_that_is_already_adopted_is_refused_and_no_longer_discovered()
    {
        (ControlHostFixture host, Cameras cameras) = await HostWithCamerasAsync();
        await using ControlHostFixture owned = host;
        cameras.Discovered.Add(new DiscoveredDevice(new Uri("http://192.0.2.61/onvif/device_service"), "Sim cam1", "H264 Dual"));
        cameras.Discovered.Add(new DiscoveredDevice(new Uri("http://192.0.2.61:8582/onvif/device_service"), "Sim cam2", "H265 Dual"));
        string id = IdOf(await LoggedInAsync(host));
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.61" });
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:camera-exists"), (status, problem.GetProperty("type").GetString()));

        // Judged by host and port: a second camera behind the same address on another port is another camera.
        (_, JsonElement found, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/cameras");
        Assert.Equal(["Sim cam2"], found.GetProperty("items").EnumerateArray().Select(camera => camera.GetProperty("name").GetString()));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.61:8582" })).Status);
    }

    [Fact]
    public async Task Discovery_lists_only_cameras_on_the_local_network_that_can_be_stored_and_their_ids_adopt_them()
    {
        (ControlHostFixture host, Cameras cameras) = await HostWithCamerasAsync();
        await using ControlHostFixture owned = host;
        cameras.Discovered.Add(new DiscoveredDevice(new Uri("http://192.0.2.61/onvif/device_service"), "Sim\u0007 cam1‮", "H264 Dual"));
        cameras.Discovered.Add(new DiscoveredDevice(new Uri("http://169.254.169.254/latest/meta-data"), "Metadata", null));
        cameras.Discovered.Add(new DiscoveredDevice(new Uri("http://127.0.0.1:8080/onvif/device_service"), "Loopback", null));
        cameras.Discovered.Add(new DiscoveredDevice(new Uri("http://someone:secret@192.0.2.62/onvif/device_service"), "With a login", null));
        cameras.Discovered.Add(new DiscoveredDevice(new Uri("http://192.0.2.62/onvif/device_service?token=1"), "With a query", null));
        cameras.Discovered.Add(new DiscoveredDevice(new Uri("rtsp://192.0.2.62/onvif/device_service"), "Not http", null));

        (HttpStatusCode status, JsonElement found, string text) = await SendAsync(host.Client, HttpMethod.Get, "discovery/cameras");

        Assert.Equal(HttpStatusCode.OK, status);
        JsonElement only = Assert.Single(found.GetProperty("items").EnumerateArray());
        Assert.Equal(("Sim cam1", "H264 Dual", "192.0.2.61"), (only.GetProperty("name").GetString(), only.GetProperty("model").GetString(), only.GetProperty("address").GetString()));
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
        Assert.Equal(0, cameras.Connections);

        // The discovered name is the camera's name; the id from discovery adopts it.
        (status, JsonElement adoption, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = only.GetProperty("id").GetString(), username = "viewer", password = Password });
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("Sim cam1", adoption.GetProperty("camera").GetProperty("name").GetString());

        // An id that was never handed out names nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = "found-0000000000000000", username = "viewer", password = Password })).Status);
    }

    [Fact]
    public async Task A_found_camera_can_be_adopted_by_its_id_for_half_an_hour()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, JsonElement camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.61" });
        host.Time.Advance(DiscoveryCache.Kept + TimeSpan.FromSeconds(1));

        (HttpStatusCode status, _, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = Password });

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task A_camera_with_one_stream_uses_it_as_main_and_sub_and_is_stored_with_one_address()
    {
        await using ControlHostFixture host = await HostAsync();
        JsonElement adoption = await LoggedInAsync(host, "192.0.2.62");
        string id = IdOf(adoption);
        Assert.Equal(("main", "main"), (adoption.GetProperty("roles").GetProperty("mainProfileToken").GetString(), adoption.GetProperty("roles").GetProperty("subProfileToken").GetString()));

        (_, JsonElement test, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        (HttpStatusCode confirmed, _, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");

        Assert.Equal(HttpStatusCode.Created, confirmed);
        Assert.Equal(1, test.GetProperty("streams").GetArrayLength());
        Assert.Equal(2_000_000 / 8 * 86_400L, test.GetProperty("storageBytesPerDay").GetInt64());
        Assert.Single(host.Media.PreviewRequests[^1].Streams);
        CameraStore store = host.Services.GetRequiredService<CameraStore>();
        Assert.Null(store.Secret("camerasim-h264-single").SubAddress);
        Assert.Equal(("main", null), (store.Find("camerasim-h264-single")!.MainProfile, store.Find("camerasim-h264-single")!.SubProfile));
    }

    [Fact]
    public async Task A_snapshot_profile_is_not_offered_and_does_not_become_the_sub_stream()
    {
        await using ControlHostFixture host = await HostAsync();

        JsonElement adoption = await LoggedInAsync(host, "192.0.2.63");

        Assert.Equal(["mainStream", "subStream"], adoption.GetProperty("profiles").EnumerateArray().Select(profile => profile.GetProperty("token").GetString()));
        Assert.Equal(("mainStream", "subStream"), (adoption.GetProperty("roles").GetProperty("mainProfileToken").GetString(), adoption.GetProperty("roles").GetProperty("subProfileToken").GetString()));
    }

    [Fact]
    public async Task A_camera_that_puts_its_login_in_the_stream_address_path_is_its_own_problem()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, JsonElement camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.64" });

        (HttpStatusCode status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = Password });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-login-in-address"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(Bullseye.Control.Host.Api.AdoptionApi.LoginInAddressDetail, problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("by hand", problem.GetProperty("detail").GetString()!, StringComparison.Ordinal);
        JsonElement profile = problem.GetProperty("profiles")[0];
        Assert.Equal(("main", "LoginInAddress"), (profile.GetProperty("token").GetString(), profile.GetProperty("reason").GetString()));
        Assert.Contains("password parameter `secret`", profile.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Contains("rtsp://<camera>/live;secret=…/main", profile.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.Equal(0, Adoptions(host).Open);
    }

    [Fact]
    public async Task A_camera_that_does_not_answer_is_given_up_on_by_the_injected_clock()
    {
        (ControlHostFixture host, Cameras cameras) = await HostWithCamerasAsync();
        await using ControlHostFixture owned = host;

        Task<(HttpStatusCode Status, JsonElement Body, string Text)> probe = SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.65" });
        await cameras.SilentAsked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(probe.IsCompleted);

        // The known ports are asked a few at a time, each given its limit on the injected clock.
        for (int round = 0; round < 200 && !probe.IsCompleted; round++)
        {
            host.Time.Advance(OnvifCameraReader.PortLimit);
            await Task.WhenAny(probe, Task.Delay(TimeSpan.FromMilliseconds(50)));
        }

        (HttpStatusCode status, JsonElement problem, _) = await probe.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-unreachable"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(OnvifPorts.Known.Count, problem.GetProperty("tried").GetArrayLength());
        Assert.StartsWith("Nothing answered on 80, 8080, 8000, 8899, 2020, 5000, 6688, 10080, 443 and 8443 (10 ports).", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_without_onvif_is_added_by_its_stream_addresses_and_a_failed_test_keeps_it_from_recording()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = "rtsp://192.0.2.80/live;password=secret/main", subAddress = (string?)null, username = "", password = "" });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "mainAddress"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);

        using var manual = new HttpRequestMessage(HttpMethod.Post, "api/v1/adoptions/manual") { Content = JsonContent.Create(new { name = "Old cam", mainAddress = "rtsp://192.0.2.80/dead", subAddress = (string?)null, username = "", password = "" }) };
        using HttpResponseMessage created = await host.Client.SendAsync(manual);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonElement adoption = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.Clone();
        Assert.Equal(new Uri(host.Client.BaseAddress!, $"api/v1/adoptions/{IdOf(adoption)}"), new Uri(new Uri(host.Client.BaseAddress!, "api/v1/adoptions/manual"), created.Headers.Location!));
        Assert.Equal(JsonValueKind.Null, adoption.GetProperty("profiles")[0].GetProperty("codec").ValueKind);
        Assert.Equal(("manual", "Old cam", "192.0.2.80"), (adoption.GetProperty("camera").GetProperty("id").GetString(), adoption.GetProperty("camera").GetProperty("name").GetString(), adoption.GetProperty("camera").GetProperty("address").GetString()));
        Assert.Equal(("manual-main", "manual-main"), (adoption.GetProperty("roles").GetProperty("mainProfileToken").GetString(), adoption.GetProperty("roles").GetProperty("subProfileToken").GetString()));
        string id = IdOf(adoption);

        (status, JsonElement test, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(test.GetProperty("passed").GetBoolean());
        Assert.False(test.GetProperty("streams")[0].GetProperty("connected").GetBoolean());
        Assert.Equal("The stream could not be opened.", test.GetProperty("streams")[0].GetProperty("problem").GetString());
        Assert.Equal(JsonValueKind.Null, test.GetProperty("storageBytesPerDay").ValueKind);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm")).Status);
    }

    [Fact]
    public async Task A_camera_by_hand_with_two_streams_and_a_login_records_both_under_its_name()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpStatusCode status, JsonElement adoption, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = " Old cam ", mainAddress = "rtsp://192.0.2.80/main?channel=1&subtype=0", subAddress = "rtsp://192.0.2.80/sub", username = "someone", password = "made-up" });
        Assert.Equal(HttpStatusCode.Created, status);
        string id = IdOf(adoption);
        Assert.Equal(("manual-main", "manual-sub"), (adoption.GetProperty("roles").GetProperty("mainProfileToken").GetString(), adoption.GetProperty("roles").GetProperty("subProfileToken").GetString()));

        Assert.True((await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Body.GetProperty("passed").GetBoolean());
        (status, JsonElement device, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");

        Assert.Equal((HttpStatusCode.Created, "old-cam", "Old cam", "Added by address"), (status, device.GetProperty("id").GetString(), device.GetProperty("name").GetString(), device.GetProperty("model").GetString()));
        CameraStore store = host.Services.GetRequiredService<CameraStore>();
        CameraSecret secret = store.Secret("old-cam");
        Assert.Equal(("someone", "made-up", "rtsp://192.0.2.80/main?channel=1&subtype=0", "rtsp://192.0.2.80/sub"), (secret.UserName, secret.Password, secret.MainAddress.OriginalString, secret.SubAddress!.OriginalString));
        Assert.Equal((null, null, null), (store.Find("old-cam")!.DeviceService, store.Find("old-cam")!.MainProfile, store.Find("old-cam")!.SubProfile));

        // The same camera by hand a second time is refused.
        (status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Again", mainAddress = "rtsp://192.0.2.80/main?channel=1&subtype=0", subAddress = (string?)null, username = "", password = "" });
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:camera-exists"), (status, problem.GetProperty("type").GetString()));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.80/main?password=made-up-secret", null)]
    [InlineData("rtsp://192.0.2.80/main?user=admin&pwd=made-up-secret", "rtsp://192.0.2.80/main?user=%7Busername%7D&pwd=%7Bpassword%7D")]
    [InlineData("rtsp://192.0.2.80/live;password=made-up-secret/main", null)]
    [InlineData("rtsp://192.0.2.80/user=admin&password=made-up-secret&channel=1.sdp", "rtsp://192.0.2.80/user=%7Busername%7D&password=%7Bpassword%7D&channel=1.sdp")]
    [InlineData("rtsp://192.0.2.80/user=admin_secret=made-up-secret_channel=1.sdp", null)]
    [InlineData("rtsp://192.0.2.80/main#password=made-up-secret", null)]
    [InlineData("rtsp://admin:made-up-secret@192.0.2.80/main", "rtsp://192.0.2.80/main")]
    [InlineData("rtsp://192.0.2.80/main?channel=1&subtype=0", "rtsp://192.0.2.80/main?channel=1&subtype=0")]
    [InlineData("rtsp://192.0.2.80/Streaming/Channels/101", "rtsp://192.0.2.80/Streaming/Channels/101")]
    public async Task The_wizard_takes_a_stream_address_by_hand_exactly_when_the_recorder_would_record_what_it_stores(string address, string? stored)
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement body, string text) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = address, subAddress = (string?)null, username = "", password = "" });

        Assert.DoesNotContain("made-up-secret", text, StringComparison.Ordinal);
        if (stored is null)
        {
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "mainAddress"), (status, body.GetProperty("errors")[0].GetProperty("path").GetString()));
            Assert.Contains("login fields", body.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
            return;
        }

        Assert.Equal(HttpStatusCode.Created, status);
        PendingAdoption adoption = Adoptions(host).Find(IdOf(body))!;
        Uri kept = adoption.Profiles[0].Address;
        Assert.Equal(stored, kept.OriginalString);
        var camera = new Bullseye.Media.Host.CoreCamera("gate", adoption.UserName.Length == 0 ? null : adoption.UserName, adoption.UserName.Length == 0 ? null : adoption.Password, [new Bullseye.Media.Host.CoreStream(Bullseye.Media.Domain.StreamRole.Main, kept, TimeSpan.FromSeconds(20), true)], Bullseye.Media.Host.CoreConfiguration.DefaultRetention);
        Assert.Null(Bullseye.Media.Host.CoreRules.ProblemOf(camera));
        if (address.Contains("made-up-secret", StringComparison.Ordinal))
        {
            Assert.Equal(("admin", "made-up-secret"), (adoption.UserName, adoption.Password));
        }
    }

    [Theory]
    [InlineData("", "name")]
    [InlineData("   ", "name")]
    [InlineData("A name far longer than sixty-four characters, which the page does not allow either", "name")]
    [InlineData("Line\nbreak", "name")]
    public async Task A_name_by_hand_that_cannot_be_one_is_refused_at_its_field(string name, string path)
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name, mainAddress = "rtsp://192.0.2.80/main", subAddress = (string?)null, username = "", password = "" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, path), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
    }

    [Theory]
    [InlineData("mainAddress")]
    [InlineData("subAddress")]
    public async Task A_manual_camera_with_an_rtsps_address_is_refused_with_a_plain_reason(string field)
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new
        {
            name = "Old cam",
            mainAddress = field == "mainAddress" ? "rtsps://192.0.2.20/stream1" : "rtsp://192.0.2.20/stream1",
            subAddress = field == "subAddress" ? "rtsps://192.0.2.20/stream2" : (string?)null,
            username = "",
            password = "",
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        JsonElement error = Assert.Single(problem.GetProperty("errors").EnumerateArray());
        Assert.Equal((field, "RTSPS streams are not supported yet; use rtsp://."), (error.GetProperty("path").GetString(), error.GetProperty("message").GetString()));
        Assert.DoesNotContain("192.0.2.20", text, StringComparison.Ordinal);
        Assert.Equal(0, Adoptions(host).Open);
    }

    [Fact]
    public async Task The_fields_by_hand_are_refused_each_at_its_own_path_and_a_password_needs_a_user_name()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "", mainAddress = "http://192.0.2.80/main", subAddress = "rtsp://", username = "", password = "" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(["name", "mainAddress", "subAddress"], problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));

        (status, problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = "rtsp://192.0.2.80/main", subAddress = (string?)null, username = "", password = "made-up" });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "username"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
    }

    [Fact]
    public async Task A_name_by_hand_whose_id_was_a_deleted_cameras_is_refused_at_its_field()
    {
        await using ControlHostFixture host = await HostAsync();
        MediaLinkTests.AddCamera(host, "old-cam");
        host.Services.GetRequiredService<CameraStore>().Delete("old-cam");

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = "rtsp://192.0.2.80/main", subAddress = (string?)null, username = "", password = "" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "name"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Contains("deleted camera", problem.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_onvif_camera_whose_id_is_taken_or_retired_gets_the_next_free_one()
    {
        await using ControlHostFixture host = await HostAsync();
        CameraStore store = host.Services.GetRequiredService<CameraStore>();
        MediaLinkTests.AddCamera(host, "camerasim-h264-dual");
        MediaLinkTests.AddCamera(host, "camerasim-h264-dual-2");
        store.Delete("camerasim-h264-dual-2");
        string id = IdOf(await LoggedInAsync(host));
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        (HttpStatusCode status, JsonElement device, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");

        Assert.Equal((HttpStatusCode.Created, "camerasim-h264-dual-3"), (status, device.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Two_confirmations_at_once_make_one_camera()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        (HttpStatusCode Status, JsonElement Body, string Text)[] answers = await Task.WhenAll(
            SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm"),
            SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm"));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.NotFound], answers.Select(answer => answer.Status).Order());
        Assert.Single(host.Services.GetRequiredService<CameraStore>().List());
    }

    [Fact]
    public async Task Other_roles_void_the_test_the_same_roles_keep_it_and_an_unknown_token_is_refused()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Put, $"adoptions/{id}/roles", new { mainProfileToken = "main", subProfileToken = "nothing" });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "mainProfileToken"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(host.Client, HttpMethod.Put, $"adoptions/{id}/roles", new { })).Status);

        (status, JsonElement same, _) = await SendAsync(host.Client, HttpMethod.Put, $"adoptions/{id}/roles", new { mainProfileToken = "main", subProfileToken = "sub" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("sub", same.GetProperty("roles").GetProperty("subProfileToken").GetString());

        (status, JsonElement other, _) = await SendAsync(host.Client, HttpMethod.Put, $"adoptions/{id}/roles", new { mainProfileToken = "main", subProfileToken = "main" });
        Assert.Equal(("main", "main"), (other.GetProperty("roles").GetProperty("mainProfileToken").GetString(), other.GetProperty("roles").GetProperty("subProfileToken").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm")).Status);

        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        Assert.Single(host.Media.PreviewRequests[^1].Streams);
        (status, _, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Null(host.Services.GetRequiredService<CameraStore>().Secret("camerasim-h264-dual").SubAddress);
    }

    [Fact]
    public async Task Two_tests_at_once_are_one_run_against_the_camera_and_both_get_its_answer()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.HoldPreview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<(HttpStatusCode Status, JsonElement Body, string Text)> first = SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        await host.Media.PreviewBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Task<(HttpStatusCode Status, JsonElement Body, string Text)> second = SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        await WaitUntilAsync(() => Waiters(host, id) == 2);
        host.Media.HoldPreview.SetResult();

        (HttpStatusCode Status, JsonElement Body, string Text)[] answers = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.All(answers, answer => Assert.True(answer.Body.GetProperty("passed").GetBoolean()));
        Assert.Equal(1, host.Media.PreviewCalls);

        // A test asked for after a run finished is a new run.
        host.Media.HoldPreview = null;
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        Assert.Equal(2, host.Media.PreviewCalls);
    }

    [Fact]
    public async Task A_test_that_runs_when_the_roles_change_is_given_up_for_a_run_of_the_new_roles()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.HoldPreview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<(HttpStatusCode Status, JsonElement Body, string Text)> test = SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        await host.Media.PreviewBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));
        host.Media.ExpectPreview();

        await SendAsync(host.Client, HttpMethod.Put, $"adoptions/{id}/roles", new { mainProfileToken = "sub", subProfileToken = "sub" });
        await host.Media.PreviewBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));
        host.Media.HoldPreview.SetResult();

        (HttpStatusCode status, JsonElement body, _) = await test.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, body.GetProperty("streams").GetArrayLength());
        Assert.Equal((2, 1), (host.Media.PreviewCalls, host.Media.PreviewsCancelled));
        Assert.Equal(["rtsp://192.0.2.61:8554/cam1/sub"], host.Media.PreviewRequests[^1].Streams.Select(stream => stream.Address));
        Assert.True(body.GetProperty("passed").GetBoolean(), body.GetRawText());
        var confirmed = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm");
        Assert.True(confirmed.Status == HttpStatusCode.Created, confirmed.Text);
    }

    [Fact]
    public async Task An_answer_that_comes_after_the_roles_changed_is_not_given_and_the_new_roles_are_tested()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        Func<Wire.PreviewRequest, Wire.PreviewReply> measure = host.Media.Preview;
        int calls = 0;
        host.Media.Preview = request =>
        {
            // The roles change while the media core measures: after the run decided to ask it, before it answered.
            if (Interlocked.Increment(ref calls) == 1)
            {
                Assert.True(Adoptions(host).AssignRoles(Adoptions(host).Find(id)!, "sub", "sub"));
            }

            return measure(request);
        };

        (HttpStatusCode status, JsonElement test, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, test.GetProperty("streams").GetArrayLength());
        Assert.Equal(2, host.Media.PreviewCalls);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm")).Status);
    }

    [Fact]
    public async Task An_adoption_forgotten_while_its_preview_starts_answers_404_and_its_preview_is_stopped_after_the_start()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        Func<Wire.PreviewRequest, Wire.PreviewReply> measure = host.Media.Preview;
        host.Media.Preview = request =>
        {
            Assert.True(Adoptions(host).Forget(id, "a test forgot it"));
            return measure(request);
        };

        (HttpStatusCode status, _, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        Assert.Equal(HttpStatusCode.NotFound, status);
        await WaitUntilAsync(() => StoppedCount(host, "p" + id) == 2);
        Assert.Empty(host.Media.Previews);
    }

    private static int StoppedCount(ControlHostFixture host, string preview) => host.Media.TimesStopped(preview);

    [Fact]
    public async Task A_test_is_cancelled_when_the_adoption_is_cancelled_and_answers_404()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.HoldPreview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<(HttpStatusCode Status, JsonElement Body, string Text)> test = SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        await host.Media.PreviewBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host.Client, HttpMethod.Delete, $"adoptions/{id}")).Status);

        Assert.Equal(HttpStatusCode.NotFound, (await test.WaitAsync(TimeSpan.FromSeconds(30))).Status);
        await WaitUntilAsync(() => host.Media.PreviewsCancelled == 1);
        Assert.Contains("p" + id, host.Media.StoppedPreviews);
    }

    [Fact]
    public async Task A_test_whose_client_goes_away_is_cancelled_and_the_next_one_runs_anew()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.HoldPreview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var leave = new CancellationTokenSource();
        Task<(HttpStatusCode Status, JsonElement Body, string Text)> test = SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test", cancellation: leave.Token);
        await host.Media.PreviewBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await leave.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => test.WaitAsync(TimeSpan.FromSeconds(30)));
        await WaitUntilAsync(() => host.Media.PreviewsCancelled == 1);
        host.Media.HoldPreview = null;
        Assert.True((await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test")).Body.GetProperty("passed").GetBoolean());
        Assert.Equal(2, host.Media.PreviewCalls);
        Assert.Equal(1, Adoptions(host).Open);
    }

    [Fact]
    public async Task A_test_the_media_core_does_not_finish_in_time_is_a_503()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.HoldPreview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<(HttpStatusCode Status, JsonElement Body, string Text)> test = SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");
        await host.Media.PreviewBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));
        host.Time.Advance(AdoptionService.TestLimit - TimeSpan.FromSeconds(1));
        Assert.False(test.IsCompleted);

        host.Time.Advance(TimeSpan.FromSeconds(1));

        (HttpStatusCode status, JsonElement problem, _) = await test.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "urn:bullseye:problem:media-core-unavailable"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/confirm")).Status);
    }

    [Fact]
    public async Task While_the_media_core_is_down_the_test_says_so_with_a_503()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.Down = true;

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "urn:bullseye:problem:media-core-unavailable"), (status, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task A_stream_the_reply_does_not_mention_or_that_brought_no_picture_did_not_connect()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.Preview = _ => new Wire.PreviewReply
        {
            Streams =
            {
                new Wire.PreviewStream { Role = Wire.StreamRole.Unspecified, Connected = true, Codec = "avc1.64001F" },
                new Wire.PreviewStream { Role = Wire.StreamRole.Main, Connected = true, Codec = string.Empty, Problem = "No keyframe\u0007 arrived.\u202E" },
            },
        };

        (_, JsonElement test, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        Assert.False(test.GetProperty("passed").GetBoolean());
        Assert.Equal(["main", "sub"], test.GetProperty("streams").EnumerateArray().Select(stream => stream.GetProperty("role").GetString()));
        Assert.All(test.GetProperty("streams").EnumerateArray(), stream => Assert.False(stream.GetProperty("connected").GetBoolean()));
        Assert.Equal("No keyframe arrived.", test.GetProperty("streams")[0].GetProperty("problem").GetString());
        Assert.Equal("The recorder did not report on this stream.", test.GetProperty("streams")[1].GetProperty("problem").GetString());
        Assert.Equal(JsonValueKind.Null, test.GetProperty("storageBytesPerDay").ValueKind);
    }

    [Theory]
    [InlineData("Could not open rtsp://u:pw@10.0.0.1/x?password=pw")]
    [InlineData("Login u@pw refused")]
    [InlineData("password=pw was refused")]
    [InlineData("192.0.2.61 did not answer")]
    [InlineData("Login viewer:sim-password refused")]
    [InlineData("Wrong password sim-password")]
    [InlineData("Camera fd00::5 refused")]
    [InlineData("192.168.1.99 did not answer.")]
    public async Task A_problem_the_recorder_words_with_an_address_or_a_login_in_it_is_replaced_by_a_fixed_sentence(string said)
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.Preview = request => new Wire.PreviewReply { Streams = { request.Streams.Select(stream => new Wire.PreviewStream { Role = stream.Role, Problem = said }) } };

        (_, JsonElement test, string text) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        Assert.All(test.GetProperty("streams").EnumerateArray(), stream => Assert.Equal(AdoptionService.ProblemText, stream.GetProperty("problem").GetString()));
        Assert.DoesNotContain("pw", text, StringComparison.Ordinal);
        Assert.DoesNotContain("://", text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.61", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_preview_the_recorder_refuses_whole_answers_a_fixed_sentence_not_its_reason()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.Preview = _ => throw new Bullseye.Control.Host.Media.MediaRefusedException("The address rtsp://u:pw@192.0.2.61/x is bad");

        (HttpStatusCode status, JsonElement test, string text) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(test.GetProperty("passed").GetBoolean());
        Assert.All(test.GetProperty("streams").EnumerateArray(), stream => Assert.Equal(AdoptionService.RefusedText, stream.GetProperty("problem").GetString()));
        Assert.DoesNotContain("pw", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stream_whose_bitrate_was_not_measured_leaves_the_estimate_unknown()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = IdOf(await LoggedInAsync(host));
        host.Media.Preview = request => new Wire.PreviewReply
        {
            Streams = { request.Streams.Select(stream => stream.Role == Wire.StreamRole.Main ? new Wire.PreviewStream { Role = stream.Role, Connected = true, Codec = "hvc1.1.6.L150.90", BitsPerSecond = 4_000_000 } : new Wire.PreviewStream { Role = stream.Role, Connected = true, Codec = "avc1.64001E" }) },
        };

        (_, JsonElement test, _) = await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{id}/test");

        Assert.True(test.GetProperty("passed").GetBoolean());
        Assert.Equal(("hvc1.1.6.L150.90", JsonValueKind.Null), (test.GetProperty("streams")[0].GetProperty("codec").GetString(), test.GetProperty("streams")[1].GetProperty("bitrateKbps").ValueKind));
        Assert.Equal(JsonValueKind.Null, test.GetProperty("storageBytesPerDay").ValueKind);
        Assert.Equal(JsonValueKind.Null, test.GetProperty("streams")[1].GetProperty("width").ValueKind);
    }

    [Fact]
    public async Task The_wizard_needs_a_session_and_takes_json_only()
    {
        (ControlHostFixture host, Cameras cameras) = await HostWithCamerasAsync(signIn: false);
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.61" })).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host.Client, HttpMethod.Get, "discovery/cameras")).Status);
        Assert.Equal(0, cameras.Connections);

        await host.SignInAsync();
        using var form = new HttpRequestMessage(HttpMethod.Post, "api/v1/adoptions/manual") { Content = new StringContent("name=x", Encoding.UTF8, "application/x-www-form-urlencoded") };
        using HttpResponseMessage response = await host.Client.SendAsync(form);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Abandoned_adoptions_beyond_the_limit_push_out_the_oldest()
    {
        await using ControlHostFixture host = await HostAsync();
        var ids = new List<string>();
        for (int index = 0; index < AdoptionService.MaxOpen + 1; index++)
        {
            (_, JsonElement adoption, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = $"Cam {index}", mainAddress = $"rtsp://192.0.2.80/{index}", subAddress = (string?)null, username = "", password = "" });
            ids.Add(IdOf(adoption));
            host.Time.Advance(TimeSpan.FromMilliseconds(10));
        }

        Assert.Equal(AdoptionService.MaxOpen, Adoptions(host).Open);
        Assert.Null(Adoptions(host).Find(ids[0]));
        Assert.NotNull(Adoptions(host).Find(ids[^1]));
    }

    private static int Waiters(ControlHostFixture host, string id)
    {
        PendingAdoption adoption = Adoptions(host).Find(id)!;
        lock (adoption.Gate)
        {
            return adoption.Run?.Waiters ?? 0;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!condition())
        {
            await Task.Delay(10, bound.Token);
        }
    }

    [Fact]
    public async Task A_reply_larger_than_a_camera_writes_is_not_read_and_the_camera_counts_as_unreachable()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.66" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-unreachable"), (status, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task An_adoption_lets_go_of_its_login_and_addresses_when_it_is_cancelled_expires_is_confirmed_or_the_host_stops()
    {
        await using ControlHostFixture host = await HostAsync();
        AdoptionService adoptions = Adoptions(host);

        PendingAdoption cancelled = adoptions.Find(IdOf(await LoggedInAsync(host)))!;
        Assert.Equal("viewer", cancelled.UserName);
        await SendAsync(host.Client, HttpMethod.Delete, $"adoptions/{cancelled.Id}");
        LetGo(cancelled);

        PendingAdoption expired = adoptions.Find(IdOf((await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Old cam", mainAddress = "rtsp://192.0.2.80/main", subAddress = "rtsp://192.0.2.80/sub", username = "someone", password = "made-up" })).Body))!;
        host.Time.Advance(AdoptionService.Lifetime + TimeSpan.FromSeconds(1));
        LetGo(expired);

        PendingAdoption confirmed = adoptions.Find(IdOf(await LoggedInAsync(host, "192.0.2.62")))!;
        await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{confirmed.Id}/test");
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(host.Client, HttpMethod.Post, $"adoptions/{confirmed.Id}/confirm")).Status);
        LetGo(confirmed);

        PendingAdoption stopped = adoptions.Find(IdOf((await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "Older cam", mainAddress = "rtsp://192.0.2.81/main", subAddress = (string?)null, username = "someone", password = "made-up" })).Body))!;
        adoptions.Dispose();
        LetGo(stopped);

        // A confirmation after the shutdown finds nothing, and does not trip over a disposed gate.
        await Assert.ThrowsAsync<AdoptionGoneException>(() => adoptions.ConfirmAsync(stopped.Id, CancellationToken.None));
        Assert.Equal(0, adoptions.Open);

        static void LetGo(PendingAdoption adoption)
        {
            Assert.Throws<InvalidOperationException>(() => adoption.UserName);
            Assert.Throws<InvalidOperationException>(() => adoption.Password);
            Assert.All(adoption.Profiles, profile => Assert.Throws<InvalidOperationException>(() => profile.Address));
        }
    }

    [Fact]
    public async Task Every_field_by_hand_that_is_wrong_is_reported_at_once_with_the_login()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name = "", mainAddress = "http://192.0.2.80/main", subAddress = (string?)null, username = "", password = "made-up" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(["name", "mainAddress", "username"], problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
    }

    [Theory]
    [InlineData("Gate\u202E")]
    [InlineData("\u200EGate")]
    [InlineData("Ga\u200Bte")]
    public async Task A_name_by_hand_with_a_format_character_is_refused(string escaped)
    {
        await using ControlHostFixture host = await HostAsync();
        string name = System.Text.RegularExpressions.Regex.Unescape(escaped);

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions/manual", new { name, mainAddress = "rtsp://192.0.2.80/main", subAddress = (string?)null, username = "", password = "" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "name"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
    }

    [Theory]
    [InlineData("cam1.lan", HttpStatusCode.Created, null)]
    [InlineData("mixed.lan", HttpStatusCode.UnprocessableEntity, "The camera is not on a local network")]
    [InlineData("nowhere.lan", HttpStatusCode.UnprocessableEntity, "The camera's name does not resolve")]
    public async Task An_onvif_camera_found_by_name_is_adopted_only_when_every_address_of_the_name_is_local(string name, HttpStatusCode expected, string? title)
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpStatusCode probed, JsonElement camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = name });
        Assert.Equal(HttpStatusCode.OK, probed);

        (HttpStatusCode status, JsonElement body, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = Password });

        Assert.Equal(expected, status);
        if (title is not null)
        {
            Assert.Equal(("urn:bullseye:problem:camera-unreachable", title), (body.GetProperty("type").GetString(), body.GetProperty("title").GetString()));
            Assert.Equal(0, Adoptions(host).Open);
        }
    }

    /// <summary>A camera whose answer is far larger than any ONVIF reply.</summary>
    private sealed class HugeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[(2 * CameraNetwork.MaxReplyBytes) + 1]) });
    }

    /// <summary>A camera that takes the request and never answers it, until the caller gives up.</summary>
    private sealed class SilentHandler(TaskCompletionSource asked) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Not reached.");
        }
    }
}
