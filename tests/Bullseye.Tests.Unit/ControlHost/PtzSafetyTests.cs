using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A lost client never leaves a camera moving; a stop is the camera's last word; the self-test keeps what it learned; the box's own move home
/// gives way; reads are coalesced; sessions are swept (fix round 1 of Task 65). The camera's side is recorded, and faults can be put into it.
/// </summary>
public class PtzSafetyTests
{
    private const string Base = "api/v1/devices/gate/ptz/";

    /// <summary>What reached the simulated camera, in order, and which requests to fail as an unreachable camera does.</summary>
    private sealed class Tape
    {
        public ConcurrentQueue<string> Bodies { get; } = new();

        public Func<string, bool>? Fail { get; set; }

        public int Count(string call) => Bodies.Count(body => body.Contains("<" + call + " ", StringComparison.Ordinal) || body.Contains("<" + call + ">", StringComparison.Ordinal));

        public string[] Calls => [.. Bodies.Select(Name)];

        private static string Name(string body)
        {
            int start = body.IndexOf("<s:Body>", StringComparison.Ordinal) + "<s:Body>".Length;
            int end = body.IndexOfAny([' ', '>', '/'], start + 1);
            return body[(start + 1)..end];
        }
    }

    private sealed class Recorder(Tape tape, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            if (tape.Fail?.Invoke(body) == true)
            {
                throw new HttpRequestException("Connection refused");
            }

            tape.Bodies.Enqueue(body);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record Rig(ControlHostFixture Host, OnvifResponder Responder, Tape Camera) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static PtzOptions Fast() => new()
    {
        MinInterval = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        Nudge = TimeSpan.FromMilliseconds(200),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,
        SessionIdle = TimeSpan.FromSeconds(5),
    };

    private static async Task<Rig> RigAsync(SimulatedCamera camera, Tape? tape = null, PtzOptions? options = null)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        tape ??= new Tape();
        PtzOptions used = options ?? Fast();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new Recorder(tape, new SimulatedCameraHandler(responder)));
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(used);
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", camera.Manufacturer, camera.Model, "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        return new Rig(host, responder, tape);
    }

    private static async Task<JsonElement> PostAsync(Rig rig, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await rig.Client.PostAsJsonAsync(Base + path, body ?? new { });
        Assert.True(expected == response.StatusCode, $"{(int)response.StatusCode}: {string.Join(" | ", rig.Host.Logs.Text.Split((char)10).Where(line => line.Contains("xception", StringComparison.Ordinal)).Take(3))}");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private static async Task WaitForAsync(Func<bool> condition, string what)
    {
        for (int i = 0; i < 300 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), what);
    }

    private static async Task<PtzStatus> StatusAsync(OnvifResponder responder)
    {
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), new Uri("http://192.0.2.10:8581/onvif/device_service"), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", "sim-password");
        using OnvifPtz ptz = (await client.OpenPtzAsync("main", CancellationToken.None))!;
        return await ptz.GetStatusAsync(CancellationToken.None);
    }

    // ---- the stop watchdog

    [Fact]
    public async Task A_camera_is_told_to_stop_a_little_after_the_moves_own_timeout_when_no_newer_move_came()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(749));
        await Task.Delay(150);
        Assert.Equal(0, rig.Camera.Count("Stop"));
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(1));

        await WaitForAsync(() => rig.Camera.Count("Stop") == 1, "the watchdog sent no stop");
    }

    [Fact]
    public async Task Every_move_puts_the_watchdog_back()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(600));
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(500));
        await Task.Delay(150);
        Assert.Equal(0, rig.Camera.Count("Stop"));
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(300));

        await WaitForAsync(() => rig.Camera.Count("Stop") == 1, "the watchdog sent no stop after the last move");
    }

    [Fact]
    public async Task A_stop_of_the_person_ends_the_watchdog_and_a_zoom_has_one_too()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        await PostAsync(rig, "stop");
        int stops = rig.Camera.Count("Stop");

        rig.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await Task.Delay(150);
        Assert.Equal(stops, rig.Camera.Count("Stop"));

        await PostAsync(rig, "zoom", new { velocity = 1, timeoutMs = 400 });
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(650));
        await WaitForAsync(() => rig.Camera.Count("Stop") == stops + 1, "a zoom without a client was not stopped");
    }

    [Fact]
    public async Task A_move_the_camera_could_not_be_sent_is_followed_by_a_stop()
    {
        var tape = new Tape { Fail = body => body.Contains("<ContinuousMove", StringComparison.Ordinal) };
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);

        JsonElement problem = await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:camera-unreachable", problem.GetProperty("type").GetString());
        await WaitForAsync(() => rig.Camera.Count("Stop") >= 1, "a move that failed was not followed by a stop");
    }

    [Fact]
    public async Task A_lease_that_ran_out_has_the_camera_stopped()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        // A centering ends the watchdog of the move, so that only the lease is left to notice.
        await PostAsync(rig, "center", new { x = 0.5, y = 0.5 });
        rig.Host.Time.Advance(TimeSpan.FromSeconds(31));
        await Task.Delay(150);
        Assert.Equal(0, rig.Camera.Count("Stop"));
        await rig.Host.Services.GetRequiredService<PtzIdleHome>().RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, rig.Camera.Count("Stop"));
    }

    [Fact]
    public async Task A_person_who_signs_out_leaves_no_camera_moving_and_no_lease()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        await PostAsync(rig, "center", new { x = 0.5, y = 0.5 });
        Assert.NotNull(rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate"));

        using HttpResponseMessage response = await rig.Client.DeleteAsync("api/v1/session");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, rig.Camera.Count("Stop"));
        Assert.Null(rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate"));
    }

    // ---- a stop is the last word

    [Fact]
    public async Task A_stop_waits_for_the_move_being_sent_and_drops_the_one_that_waits()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));
        var gate = new PtzCommandGate(time, new PtzOptions());
        var release = new TaskCompletionSource();
        var order = new ConcurrentQueue<string>();

        Task<bool> inFlight = gate.RunAsync("gate", async _ =>
        {
            order.Enqueue("move 1 starts");
            await release.Task;
            order.Enqueue("move 1 ends");
        }, CancellationToken.None);
        Task<bool> waiting = gate.RunAsync("gate", _ =>
        {
            order.Enqueue("move 2");
            return Task.CompletedTask;
        }, CancellationToken.None);
        Task stop = gate.RunUrgentAsync("gate", _ =>
        {
            order.Enqueue("stop");
            return Task.CompletedTask;
        }, CancellationToken.None);
        await Task.Delay(100);
        Assert.Equal(["move 1 starts"], order);

        release.SetResult();
        await inFlight;
        await stop;

        Assert.False(await waiting);
        Assert.Equal(["move 1 starts", "move 1 ends", "stop"], order);
    }

    [Fact]
    public async Task A_stop_is_not_held_back_by_a_move_that_failed()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));
        var gate = new PtzCommandGate(time, new PtzOptions());
        var release = new TaskCompletionSource();
        bool stopped = false;
        Task<bool> move = gate.RunAsync("gate", async _ =>
        {
            await release.Task;
            throw new InvalidOperationException();
        }, CancellationToken.None);
        Task stop = gate.RunUrgentAsync("gate", _ =>
        {
            stopped = true;
            return Task.CompletedTask;
        }, CancellationToken.None);

        release.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => move);
        await stop;

        Assert.True(stopped);
    }

    // ---- the self-test keeps what it learned

    [Fact]
    public async Task A_self_test_cut_short_after_the_save_stores_what_it_learned_and_names_the_test_preset_it_left()
    {
        var tape = new Tape();
        tape.Fail = body => tape.Count("SetPreset") > 0 && (body.Contains("<GetPresets", StringComparison.Ordinal) || body.Contains("<RemovePreset", StringComparison.Ordinal));
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);

        JsonElement result = await PostAsync(rig, "self-test", new { consent = true });

        JsonElement caps = result.GetProperty("capabilities");
        Assert.True(caps.GetProperty("tested").GetBoolean());
        Assert.True(caps.GetProperty("canMove").GetBoolean());
        Assert.True(caps.GetProperty("canReportPosition").GetBoolean());
        Assert.False(caps.GetProperty("canSavePreset").GetBoolean());
        Assert.Equal("3", caps.GetProperty("leftoverTestPreset").GetString());
        Assert.Contains(result.GetProperty("notes").EnumerateArray(), note => note.GetString()!.Contains("stopped early", StringComparison.Ordinal));
        Assert.Contains(result.GetProperty("notes").EnumerateArray(), note => note.GetString()!.Contains("remains on it", StringComparison.Ordinal));
        PtzCapabilities stored = rig.Host.Services.GetRequiredService<PtzStore>().Capabilities("gate")!;
        Assert.Equal("3", stored.LeftoverTestPreset);
    }

    [Fact]
    public async Task A_self_test_that_cannot_reach_the_camera_at_all_stores_nothing()
    {
        var tape = new Tape { Fail = _ => true };
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);

        await PostAsync(rig, "self-test", new { consent = true }, HttpStatusCode.UnprocessableEntity);

        Assert.Null(rig.Host.Services.GetRequiredService<PtzStore>().Capabilities("gate"));
    }

    [Fact]
    public async Task The_home_step_is_tried_whatever_the_node_claims()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { HomeClaimed = false } });

        JsonElement result = await PostAsync(rig, "self-test", new { consent = true });

        Assert.True(rig.Camera.Count("GotoHomePosition") >= 1);
        JsonElement caps = result.GetProperty("capabilities");
        Assert.False(caps.GetProperty("homeWorks").GetBoolean());
        Assert.Equal("The camera has no home position.", caps.GetProperty("reasons").GetProperty("homeWorks").GetString());
    }

    // ---- the move home gives way

    [Fact]
    public async Task A_person_who_takes_the_camera_during_the_move_home_cancels_it_and_is_not_stopped_by_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { MoveTime = TimeSpan.FromSeconds(3) } });
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        store.SaveCapabilities("gate", PtzSelfTestDecision.Decide(
            new PtzSelfTestFacts
            {
                ContinuousAccepted = true,
                StatusReadable = true,
                PositionChangedAfterNudge = true,
                AbsoluteAccepted = true,
                AbsoluteReached = true,
                HomeClaimed = true,
                HomeAccepted = true,
                HomeReached = true,
            },
            rig.Host.Time.GetUtcNow()) with
        {
            HomePosition = new PtzPoint(0, 0, 0),
            Node = new PtzNodeFacts { ContinuousPanTilt = true, ContinuousZoom = true, RelativePanTilt = true, Absolute = true, HomeClaimed = true, AbsolutePanWidth = 2, AbsoluteZoomWidth = 1 },
        });
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { ["ptz.return_home_after"] = JsonDocument.Parse("5").RootElement });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 400 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        rig.Host.Time.Advance(TimeSpan.FromSeconds(10));
        PtzIdleHome idle = rig.Host.Services.GetRequiredService<PtzIdleHome>();

        Task going = idle.RunOnceAsync(CancellationToken.None);
        await WaitForAsync(() => rig.Camera.Count("GotoHomePosition") == 1, "the move home did not start");
        await WaitForAsync(() => StatusAsync(rig.Responder).GetAwaiter().GetResult().Moving, "the camera did not move");
        await PostAsync(rig, "move", new { tilt = 0.5, timeoutMs = 300 });
        await going.WaitAsync(TimeSpan.FromSeconds(10));

        string[] calls = rig.Camera.Calls;
        int home = Array.LastIndexOf(calls, "GotoHomePosition");
        int stop = Array.LastIndexOf(calls, "Stop");
        int moved = Array.LastIndexOf(calls, "ContinuousMove");
        Assert.True(stop > home, "the camera was not stopped after the move home");
        Assert.True(moved > stop, "the person's move did not come after the stop");
        Assert.Contains("someone took the camera", rig.Host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("was sent home after idle time", rig.Host.Logs.Text, StringComparison.Ordinal);
    }

    // ---- setting home over something that depends on it

    [Fact]
    public async Task Setting_a_home_that_works_over_one_the_return_home_setting_uses_needs_force()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "self-test", new { consent = true });
        rig.Responder.ResetPtz();
        JsonElement first = await PostAsync(rig, "home/set");
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { ["ptz.return_home_after"] = JsonDocument.Parse("30").RootElement });

        JsonElement refused = await PostAsync(rig, "home/set", null, HttpStatusCode.Conflict);
        using HttpResponseMessage forced = await rig.Client.PostAsJsonAsync(Base + "home/set?force=true", new { });

        Assert.True(first.GetProperty("ok").GetBoolean());
        Assert.Equal("urn:bullseye:problem:ptz-preset-in-use", refused.GetProperty("type").GetString());
        Assert.Equal("return-home", refused.GetProperty("uses")[0].GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.OK, forced.StatusCode);
    }

    // ---- reads are coalesced, sessions are swept

    [Fact]
    public async Task Two_reads_of_a_cameras_presets_in_a_moment_are_one_read_of_the_camera_and_a_write_makes_the_next_fresh()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, options: new PtzOptions { MinInterval = TimeSpan.Zero, IdleHomeTimer = false, SessionIdle = TimeSpan.FromSeconds(5) });

        using HttpResponseMessage first = await rig.Client.GetAsync(Base + "presets");
        using HttpResponseMessage second = await rig.Client.GetAsync(Base + "presets");
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1, rig.Camera.Count("GetPresets"));

        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(600));
        using HttpResponseMessage third = await rig.Client.GetAsync(Base + "presets");
        Assert.Equal(2, rig.Camera.Count("GetPresets"));

        using var rename = new HttpRequestMessage(HttpMethod.Patch, Base + "presets/slot:1") { Content = JsonContent.Create(new { name = "Front door" }) };
        using HttpResponseMessage renamed = await rig.Client.SendAsync(rename);
        using HttpResponseMessage fourth = await rig.Client.GetAsync(Base + "presets");
        Assert.True(rig.Camera.Count("GetPresets") >= 3);
        Assert.Contains("Front door", await fourth.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sessions_that_were_idle_too_long_are_closed_by_the_sweep()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));
        using var sessions = new PtzSessions((_, _) => Task.FromResult<OpenedPtz?>(new OpenedPtz(new GateFake(), null)), time, new PtzOptions());
        var target = new PtzTarget(new Uri("http://192.0.2.10/onvif/device_service"), "viewer", "p", "main");
        await sessions.GetAsync("gate", target, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(30));
        await sessions.GetAsync("yard", target, CancellationToken.None);
        Assert.Equal(2, sessions.Open);

        time.Advance(TimeSpan.FromSeconds(40));
        int closed = sessions.Sweep();

        Assert.Equal(1, closed);
        Assert.Equal(1, sessions.Open);
    }

    private sealed class GateFake : IPtz
    {
        public PtzNode Node { get; } = new("node");

        public void Dispose()
        {
        }

        public Task ContinuousMoveAsync(double pan, double tilt, double zoom, TimeSpan timeout, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(bool panTilt, bool zoom, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RelativeMoveAsync(PtzRelativeMove move, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task AbsoluteMoveAsync(PtzPosition position, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<PtzStatus> GetStatusAsync(CancellationToken cancellationToken) => Task.FromResult(new PtzStatus(null, PtzMoveState.Idle, PtzMoveState.Idle));

        public Task<IReadOnlyList<PtzPreset>> GetPresetsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<PtzPreset>>([]);

        public Task GotoPresetAsync(string token, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string?> SetPresetAsync(string? name, string? token, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task RemovePresetAsync(string token, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task GotoHomeAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SetHomeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
