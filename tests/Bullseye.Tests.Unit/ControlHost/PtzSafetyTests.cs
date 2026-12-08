using System.Collections.Concurrent;
using System.Diagnostics;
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
/// gives way; reads are coalesced; sessions are swept. The camera's side is recorded, and faults can be put into it.
/// </summary>
public class PtzSafetyTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Base = "api/v1/devices/gate/ptz/";

    /// <summary>What reached the simulated camera, in order, and which requests to fail as an unreachable camera does.</summary>
    private sealed class Tape
    {
        public ConcurrentQueue<string> Bodies { get; } = new();

        public Func<string, bool>? Fail { get; set; }

        /// <summary>For a request to hang: a task the camera does not answer before, whatever the caller does (it ignores cancellation, as a hung camera does).</summary>
        public Func<string, Task?>? Hang { get; set; }

        /// <summary>True: a hanging request ends when the caller gives up on it, as a real connection does.</summary>
        public bool HonorCancellation { get; set; }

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
            if (tape.Hang?.Invoke(body) is { } hang)
            {
                await hang.WaitAsync(tape.HonorCancellation ? cancellationToken : CancellationToken.None);
            }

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

        // The host keeps a clock the tests move: a stop that waited out the shortest move on it would wait for ever.
        MinMove = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        Nudge = TimeSpan.FromMilliseconds(200),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,
        SessionIdle = TimeSpan.FromSeconds(5),
    };

    private static async Task<Rig> RigAsync(SimulatedCamera camera, Tape? tape = null, PtzOptions? options = null, Action<IServiceCollection>? more = null)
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
            more?.Invoke(services);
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
    public async Task A_move_the_camera_could_not_be_sent_is_followed_by_a_stop()
    {
        var tape = new Tape { Fail = body => body.Contains("<ContinuousMove", StringComparison.Ordinal) };
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);

        JsonElement problem = await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:camera-unreachable", problem.GetProperty("type").GetString());
        await WaitForAsync(() => rig.Camera.Count("Stop") >= 1, "a move that failed was not followed by a stop");
    }

    [Fact]
    public async Task A_person_who_signs_out_leaves_no_camera_moving_and_no_lease()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        Assert.NotNull(rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate"));

        using HttpResponseMessage response = await rig.Client.DeleteAsync("api/v1/session");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await WaitForAsync(() => rig.Camera.Count("Stop") == 1, "no stop was sent after the sign-out");
        await WaitForAsync(() => rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate") is null, "the lease was not let go");
    }

    private sealed class ThrowingSessionEnds : IPtzSessionEnds
    {
        public void SessionEnded(string userId) => throw new InvalidOperationException("boom");

        public Task CameraDeletingAsync(string cameraId) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_sign_out_succeeds_whatever_the_ptz_hook_does()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, more: services =>
        {
            services.RemoveAll<IPtzSessionEnds>();
            services.AddSingleton<IPtzSessionEnds>(new ThrowingSessionEnds());
        });

        using HttpResponseMessage response = await rig.Client.DeleteAsync("api/v1/session");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains("A stop could not be sent to device -: InvalidOperationException", rig.Host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deleted_cameras_watchdog_is_forgotten()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        Assert.Equal(1, service.WatchedCameras);

        rig.Host.Services.GetRequiredService<CameraStore>().Delete("gate");
        await rig.Host.Services.GetRequiredService<PtzIdleHome>().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, service.WatchedCameras);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await Task.Delay(100);
        Assert.Equal(0, rig.Camera.Count("Stop"));
    }

    // ---- the background tick never dies and one hung camera does not hold the others

    // ---- a multi-step action waits for the one in progress, a little

    [Fact]
    public async Task A_second_multi_step_action_waits_for_the_first_and_then_goes_on()
    {
        var options = new PtzOptions { MinInterval = TimeSpan.Zero, MinMove = TimeSpan.Zero, VerifyPoll = TimeSpan.FromMilliseconds(15), VerifyAttempts = 80, IdleHomeTimer = false, ReadInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromSeconds(10), SessionIdle = TimeSpan.FromSeconds(5) };
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { MoveTime = TimeSpan.FromMilliseconds(600) } }, options: options);
        await rig.Client.GetAsync(Base + "presets");

        Task<HttpResponseMessage> first = rig.Client.PostAsJsonAsync(Base + "presets/slot:1/go", new { });
        await Task.Delay(150);
        Task<HttpResponseMessage> second = rig.Client.PostAsJsonAsync(Base + "presets/slot:2/go", new { });

        Assert.Equal(HttpStatusCode.OK, (await first.WaitAsync(TimeSpan.FromSeconds(20))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.WaitAsync(TimeSpan.FromSeconds(20))).StatusCode);
    }

    [Fact]
    public async Task A_camera_that_says_idle_for_a_moment_before_it_sets_off_for_a_preset_is_found_there()
    {
        // It answers GotoPreset and reports IDLE where it was for 150 ms, then travels for 150 ms: the first IDLE is not where it ends up.
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { StartDelay = TimeSpan.FromMilliseconds(150) } });
        await rig.Client.GetAsync(Base + "presets");

        JsonElement went = await PostAsync(rig, "presets/slot:1/go");

        Assert.True(went.GetProperty("verified").GetBoolean(), went.GetProperty("note").GetString());
    }

    [Fact]
    public async Task A_preset_travel_behind_an_action_that_does_not_yield_is_turned_away_with_409_after_the_wait()
    {
        // A person's steps, centrings and preset travels are latest wins among themselves; only an action that must not be cut
        // short (a save, the test) still turns them away.
        var options = new PtzOptions { MinInterval = TimeSpan.Zero, MinMove = TimeSpan.Zero, VerifyPoll = TimeSpan.FromMilliseconds(15), VerifyAttempts = 200, IdleHomeTimer = false, ReadInterval = TimeSpan.Zero, ScriptWait = TimeSpan.FromMilliseconds(300), SessionIdle = TimeSpan.FromSeconds(5) };
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, options: options);
        await rig.Client.GetAsync(Base + "presets");
        using PtzScriptHandle saving = await rig.Host.Services.GetRequiredService<PtzService>().ActorForTests("gate").BeginScriptAsync(CancellationToken.None);

        using HttpResponseMessage second = await rig.Client.PostAsJsonAsync(Base + "presets/slot:2/go", new { });
        JsonElement body = JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("Another PTZ action is running on this camera", body.GetProperty("title").GetString());
        Assert.Equal("action", body.GetProperty("heldBy").GetString());
    }

    // ---- the camera's actor: a lost client, a sign-out, a delete

    [Fact]
    public async Task A_client_that_is_lost_leaves_the_camera_stopped_when_the_moves_time_is_up()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        // The move's time is its timeout and a quarter of a second.
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(750));
        await Task.Delay(150);
        Assert.Equal(0, rig.Camera.Count("Stop"));
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(500));

        await WaitForAsync(() => rig.Camera.Count("Stop") == 1, "a camera was left moving by a client that is lost");
        rig.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await Task.Delay(150);
        Assert.Equal(1, rig.Camera.Count("Stop"));
    }

    [Fact]
    public async Task Every_move_puts_the_deadline_back()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(600));
        await Task.Delay(100);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(500));
        await Task.Delay(150);
        Assert.Equal(0, rig.Camera.Count("Stop"));
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(500));

        await WaitForAsync(() => rig.Camera.Count("Stop") == 1, "no stop after the last move");
    }

    [Fact]
    public async Task A_person_who_stops_is_not_stopped_again()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        await PostAsync(rig, "stop");
        int stops = rig.Camera.Count("Stop");

        rig.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await Task.Delay(200);

        Assert.Equal(1, stops);
        Assert.Equal(stops, rig.Camera.Count("Stop"));
    }

    [Fact]
    public async Task A_sign_out_lets_the_lease_go_at_once_even_when_the_camera_does_not_answer_the_stop()
    {
        var hang = new TaskCompletionSource();
        var tape = new Tape { HonorCancellation = true, Hang = body => body.Contains("<Stop ", StringComparison.Ordinal) ? hang.Task : null };
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        using HttpResponseMessage response = await rig.Client.DeleteAsync("api/v1/session");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await WaitForAsync(() => rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate") is null, "the lease was kept by a camera that does not answer");
        hang.SetResult();
    }

    [Fact]
    public async Task A_sign_out_over_three_cameras_one_of_which_hangs_stops_the_other_two_at_once()
    {
        var tapes = new Dictionary<int, Tape> { [8581] = new Tape(), [8582] = new Tape(), [8583] = new Tape() };
        var hang = new TaskCompletionSource();
        tapes[8581].HonorCancellation = true;
        tapes[8581].Hang = body => body.Contains("<Stop ", StringComparison.Ordinal) ? hang.Task : null;
        var responder = new OnvifResponder(SimulatedCamera.PtzFull, TimeProvider.System);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => address => new Recorder(tapes[address.Port], new SimulatedCameraHandler(responder)));
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(new PtzOptions { IdleHomeTimer = false, ReadInterval = TimeSpan.Zero, SessionIdle = TimeSpan.FromSeconds(5), MinInterval = TimeSpan.Zero, MinMove = TimeSpan.Zero });
        });
        await using ControlHostFixture owned = host;
        await host.SignInAsync();
        CameraStore store = host.Services.GetRequiredService<CameraStore>();
        string[] ids = ["gate", "yard", "shed"];
        for (int i = 0; i < 3; i++)
        {
            store.Add(
                new CameraRecord(ids[i], ids[i], "CameraSim", "PTZ", "192.0.2.10", new Uri($"http://192.0.2.10:{8581 + i}/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
                new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), null));
        }

        PtzService service = host.Services.GetRequiredService<PtzService>();
        var person = PtzHolder.Session("someone");
        foreach (string id in ids)
        {
            await service.MoveAsync(id, person, 1, 0, 0, TimeSpan.FromMilliseconds(500), CancellationToken.None);
        }

        service.SessionEnded("someone");

        await WaitForAsync(() => tapes[8582].Count("Stop") == 1 && tapes[8583].Count("Stop") == 1, "the cameras that answer were held back by the one that does not");
        PtzLeases leases = host.Services.GetRequiredService<PtzLeases>();
        Assert.All(ids, id => Assert.Null(leases.Current(id)));
        hang.SetResult();
    }

    [Fact]
    public async Task Deleting_a_camera_sends_it_a_last_stop_if_it_may_be_moving()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        using HttpResponseMessage response = await rig.Client.DeleteAsync("api/v1/devices/gate");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, rig.Camera.Count("Stop"));
        Assert.Equal(0, rig.Host.Services.GetRequiredService<PtzService>().WatchedCameras);
    }

    [Fact]
    public async Task A_camera_whose_loop_ended_has_a_last_stop_sent_and_the_next_command_goes_to_a_new_actor()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        PtzCameraActor dying = service.ActorForTests("gate");

        dying.KillLoop();
        await dying.LoopEnded.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(dying.IsDead);
        Assert.Equal(1, rig.Camera.Count("Stop"));
        await PostAsync(rig, "move", new { pan = -1, timeoutMs = 500 });
        PtzCameraActor replacement = service.ActorForTests("gate");
        Assert.NotSame(dying, replacement);
        Assert.False(replacement.IsDead);
        await PostAsync(rig, "stop");
        Assert.Equal(2, rig.Camera.Count("Stop"));
    }

    [Fact]
    public async Task No_actor_is_made_for_a_camera_that_was_deleted_or_after_shutdown()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        using HttpResponseMessage response = await rig.Client.DeleteAsync("api/v1/devices/gate");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        PtzProblemException gone = Assert.Throws<PtzProblemException>(() => service.ActorForTests("gate"));
        Assert.Equal(404, gone.Status);
        Assert.Equal(0, service.WatchedCameras);

        await service.ShutdownAsync();
        PtzProblemException closed = Assert.Throws<PtzProblemException>(() => service.ActorForTests("gate"));
        Assert.Equal(503, closed.Status);
        Assert.Equal(0, service.WatchedCameras);
    }

    [Fact]
    public async Task A_camera_that_is_being_deleted_gets_no_new_actor_while_it_is_still_in_the_store()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        await service.CameraDeletingAsync("gate");

        PtzProblemException gone = Assert.Throws<PtzProblemException>(() => service.ActorForTests("gate"));
        Assert.Equal(404, gone.Status);
    }

    [Fact]
    public async Task Stopping_the_host_waits_for_the_last_stop_of_a_camera_that_may_be_moving()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });

        await rig.Host.StopAsync();

        Assert.Equal(1, rig.Camera.Count("Stop"));
        Assert.Equal(0, rig.Host.Services.GetRequiredService<PtzService>().WatchedCameras);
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

    // ---- a failed test takes away what turns the camera (2026-12-08; until then the controls stayed)

    [Fact]
    public async Task A_camera_whose_test_found_it_could_not_move_is_offered_nothing_that_turns_it_and_keeps_its_test()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        rig.Host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", PtzSelfTestDecision.Decide(
            new PtzSelfTestFacts { ContinuousAccepted = false },
            rig.Host.Time.GetUtcNow()) with
        {
            Node = new PtzNodeFacts { ContinuousPanTilt = true, ContinuousZoom = true, RelativePanTilt = true },
        });

        JsonElement caps = JsonDocument.Parse(await rig.Client.GetStringAsync(Base + "capabilities")).RootElement;

        Assert.False(caps.GetProperty("canMove").GetBoolean());
        Assert.True(caps.GetProperty("notSeenToMove").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("move").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("zoom").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("center").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("nudge").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("follow").GetBoolean());

        // The test stays, to find it moving another time, and so do its presets and the switch.
        Assert.True(caps.GetProperty("offer").GetProperty("selfTest").GetBoolean());
        Assert.True(caps.GetProperty("offer").GetProperty("presets").GetBoolean());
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
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, options: new PtzOptions { MinInterval = TimeSpan.Zero, MinMove = TimeSpan.Zero, IdleHomeTimer = false, SessionIdle = TimeSpan.FromSeconds(5) });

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

    // ---- what a camera's node lists is kept, so the controls show at once

    /// <summary>How long each request of the slow camera takes to be answered: a Dahua PTZ camera we tested takes about this.</summary>
    private static readonly TimeSpan SlowCall = TimeSpan.FromMilliseconds(400);

    private static async Task<string> CapabilitiesTextAsync(Rig rig)
    {
        using HttpResponseMessage response = await rig.Client.GetAsync(Base + "capabilities");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Opening_the_view_again_after_the_cameras_session_is_gone_answers_from_what_was_read_without_waiting_for_the_camera()
    {
        var tape = new Tape { Hang = _ => Task.Delay(SlowCall) };
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);
        var clock = Stopwatch.StartNew();
        string first = await CapabilitiesTextAsync(rig);
        TimeSpan cold = clock.Elapsed;
        int calls = tape.Bodies.Count;

        // An idle hour later: the session and what its opening found are gone (the owner's case: the controls came 5 to 10 seconds after the picture).
        // Every request to the camera is now held until the end of the test: a read that waited for it would not answer.
        rig.Host.Services.GetRequiredService<PtzSessions>().Invalidate("gate");
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tape.Hang = _ => held.Task;
        clock.Restart();
        string second = await CapabilitiesTextAsync(rig).WaitAsync(TimeSpan.FromSeconds(5));
        TimeSpan again = clock.Elapsed;
        held.SetResult();

        output.WriteLine($"First read: {cold.TotalMilliseconds:F0} ms ({calls} camera requests at {SlowCall.TotalMilliseconds:F0} ms). Read after the session was gone: {again.TotalMilliseconds:F0} ms.");
        Assert.Equal(first, second);
        Assert.NotNull(rig.Host.Services.GetRequiredService<PtzStore>().Capabilities("gate")!.NodeReadAt);
    }

    private static PtzCapabilities WrongNode(PtzCapabilities record, Rig rig) => record with
    {
        // Facts the simulated camera does not have (it zooms, and holds more than one preset), read long ago.
        Node = new PtzNodeFacts { ContinuousPanTilt = true, MaxPresets = 1 },
        NodeReadAt = rig.Host.Time.GetUtcNow() - TimeSpan.FromDays(30),
    };

    private static int Refreshes(Rig rig) =>
        rig.Host.Logs.Text.Split('\n').Count(line => line.Contains("read again in the background (has PTZ", StringComparison.Ordinal));

    [Fact]
    public async Task A_node_read_long_ago_is_read_again_once_in_the_background_and_the_next_read_shows_it()
    {
        var tape = new Tape();
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        store.SaveCapabilities("gate", WrongNode(PtzCapabilities.Untested, rig));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tape.Hang = _ => held.Task;

        // Two openings of the view while the camera is slow: both are answered at once, from what is kept.
        using JsonDocument first = JsonDocument.Parse(await CapabilitiesTextAsync(rig).WaitAsync(TimeSpan.FromSeconds(5)));
        using JsonDocument second = JsonDocument.Parse(await CapabilitiesTextAsync(rig).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(first.RootElement.GetProperty("offer").GetProperty("zoom").GetBoolean());
        Assert.False(second.RootElement.GetProperty("offer").GetProperty("zoom").GetBoolean());

        held.SetResult();
        await WaitForAsync(() => store.Capabilities("gate")!.Node!.MaxPresets != 1, "the node was not read again");
        await WaitForAsync(() => Refreshes(rig) == 1, "the read again was not logged");
        using JsonDocument third = JsonDocument.Parse(await CapabilitiesTextAsync(rig));

        Assert.True(third.RootElement.GetProperty("offer").GetProperty("zoom").GetBoolean());
        Assert.Equal(rig.Host.Time.GetUtcNow(), store.Capabilities("gate")!.NodeReadAt);
        await Task.Delay(100);
        Assert.Equal(1, Refreshes(rig));
        output.WriteLine($"Camera requests: {string.Join(", ", tape.Calls)}");
    }

    [Fact]
    public async Task Reading_a_tested_cameras_node_again_changes_its_node_and_never_its_test_results()
    {
        var tape = new Tape();
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        PtzCapabilities tested = new PtzCapabilities
        {
            CanMove = true,
            CanReportPosition = true,
            TestedAt = rig.Host.Time.GetUtcNow() - TimeSpan.FromDays(40),
            Reasons = new Dictionary<string, string>(StringComparer.Ordinal) { ["canSavePreset"] = "Saving a preset was not tried." },
            LeftoverTestPreset = "7",
        };
        store.SaveCapabilities("gate", WrongNode(tested, rig));

        await CapabilitiesTextAsync(rig);
        await WaitForAsync(() => store.Capabilities("gate")!.Node!.MaxPresets != 1, "the node was not read again");

        PtzCapabilities after = store.Capabilities("gate")!;
        Assert.Equal(tested.TestedAt, after.TestedAt);
        Assert.Equal((tested.CanMove, tested.CanReportPosition, tested.CanAbsolute, tested.CanSavePreset, tested.CanRemovePreset, tested.HomeWorks), (after.CanMove, after.CanReportPosition, after.CanAbsolute, after.CanSavePreset, after.CanRemovePreset, after.HomeWorks));
        Assert.Equal(tested.Reasons, after.Reasons);
        Assert.Equal("7", after.LeftoverTestPreset);
        Assert.True(after.Node!.ContinuousZoom);
    }

    [Fact]
    public async Task A_node_read_lately_is_not_read_again()
    {
        var tape = new Tape();
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        store.SaveCapabilities("gate", WrongNode(PtzCapabilities.Untested, rig) with { NodeReadAt = rig.Host.Time.GetUtcNow() - TimeSpan.FromDays(1) });

        await CapabilitiesTextAsync(rig);
        await Task.Delay(200);

        Assert.Equal(1, store.Capabilities("gate")!.Node!.MaxPresets);
        Assert.Equal(0, Refreshes(rig));
    }

    [Fact]
    public async Task A_read_again_that_the_camera_fails_is_caught_and_the_view_is_still_answered_from_what_is_kept()
    {
        var tape = new Tape { Fail = _ => true };
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, tape);
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        store.SaveCapabilities("gate", WrongNode(PtzCapabilities.Untested, rig));

        await CapabilitiesTextAsync(rig);
        await WaitForAsync(() => rig.Host.Logs.Text.Contains("could not be read again in the background", StringComparison.Ordinal), "the failed read again was not logged");
        using JsonDocument next = JsonDocument.Parse(await CapabilitiesTextAsync(rig));

        Assert.True(next.RootElement.GetProperty("hasPtz").GetBoolean());
        Assert.False(next.RootElement.GetProperty("offer").GetProperty("zoom").GetBoolean());
        Assert.Equal(1, store.Capabilities("gate")!.Node!.MaxPresets);
        Assert.Equal(0, Refreshes(rig));
    }

    [Fact]
    public async Task A_test_result_saved_after_the_read_again_looked_at_the_record_is_kept_when_the_node_is_written()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        store.SaveCapabilities("gate", WrongNode(PtzCapabilities.Untested, rig));

        // The read again looks at the record (untested), then a self-test saves its result, then the read again writes the node it read.
        PtzCapabilities seen = store.Capabilities("gate")!;
        PtzCapabilities tested = PtzSelfTestDecision.Decide(new PtzSelfTestFacts { ContinuousAccepted = true, StatusReadable = true, PositionChangedAfterNudge = true }, rig.Host.Time.GetUtcNow());
        store.SaveCapabilities("gate", tested with { Node = new PtzNodeFacts { ContinuousPanTilt = true, MaxPresets = 5 } });
        var fresh = new PtzNodeFacts { ContinuousPanTilt = true, ContinuousZoom = true, MaxPresets = 8 };
        Assert.True(store.SaveNode("gate", fresh, rig.Host.Time.GetUtcNow(), onlyIfMissing: false));

        PtzCapabilities after = store.Capabilities("gate")!;
        Assert.False(seen.Tested);
        Assert.Equal(tested.TestedAt, after.TestedAt);
        Assert.Equal((tested.CanMove, tested.CanReportPosition), (after.CanMove, after.CanReportPosition));
        Assert.Equal(fresh, after.Node);
        Assert.False(store.SaveNode("gate", new PtzNodeFacts(), rig.Host.Time.GetUtcNow(), onlyIfMissing: true));
        Assert.False(store.SaveNode("nowhere", fresh, rig.Host.Time.GetUtcNow(), onlyIfMissing: false));
    }

    [Fact]
    public async Task Sessions_that_were_idle_too_long_are_closed_by_the_sweep()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));
        using var sessions = new PtzSessions((_, _) => Task.FromResult<OpenedPtz?>(new OpenedPtz(new GateFake(), null)), time, new PtzOptions { SessionIdle = TimeSpan.FromSeconds(60) });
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
