using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// PTZ round 2, from the owner's field report: the first move goes the way the later ones go, a stop is not held behind a slow camera, a command a stop took over
/// is no failure, a person's own tab or test is never "another user", and the move modes of click to move.
/// </summary>
public class PtzRoundTwoTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Base = "api/v1/devices/gate/ptz/";

    private sealed record Rig(ControlHostFixture Host, OnvifResponder Responder, ConcurrentQueue<string> Bodies) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public string[] Calls => [.. Bodies.Select(Name)];

        public ValueTask DisposeAsync() => Host.DisposeAsync();

        private static string Name(string body)
        {
            int start = body.IndexOf("<s:Body>", StringComparison.Ordinal) + "<s:Body>".Length;
            int end = body.IndexOfAny([' ', '>', '/'], start + 1);
            return body[(start + 1)..end];
        }
    }

    private sealed class Recorder(ConcurrentQueue<string> bodies, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            bodies.Enqueue(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            return await base.SendAsync(request, cancellationToken);
        }
    }

    private static PtzOptions Fast() => new()
    {
        MinInterval = TimeSpan.Zero,

        // The host keeps a clock the tests move: a stop that waited out the shortest move, or a new direction that waited out the gap, on it would wait for ever.
        MinMove = TimeSpan.Zero,
        DirectionGap = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,
        SessionIdle = TimeSpan.FromSeconds(5),
    };

    private static async Task<Rig> RigAsync(SimulatedCamera camera, PtzOptions? options = null)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        var bodies = new ConcurrentQueue<string>();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new Recorder(bodies, new SimulatedCameraHandler(responder)));
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(options ?? Fast());
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", camera.Manufacturer, camera.Model, "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        return new Rig(host, responder, bodies);
    }

    private static async Task<JsonElement> PostAsync(Rig rig, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK, string? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Base + path) { Content = JsonContent.Create(body ?? new { }) };
        if (client is not null)
        {
            request.Headers.Add(PtzApi.ClientHeader, client);
        }

        using HttpResponseMessage response = await rig.Client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task<PtzPosition> PositionAsync(OnvifResponder responder)
    {
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), new Uri("http://192.0.2.10:8581/onvif/device_service"), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", "sim-password");
        using OnvifPtz ptz = (await client.OpenPtzAsync("main", CancellationToken.None))!;
        for (int i = 0; i < 200 && (await ptz.GetStatusAsync(CancellationToken.None)).Moving; i++)
        {
            await Task.Delay(10);
        }

        return (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value;
    }

    private static void SetCamera(Rig rig, string path, string json) =>
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { [path] = JsonDocument.Parse(json).RootElement });

    // ---- 1: the first move goes the way the later ones go

    [Fact]
    public async Task The_first_command_after_connecting_goes_left_as_the_later_ones_do_on_a_camera_whose_default_space_is_crossed()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzDefaultCrossed);
        PtzPosition start = await PositionAsync(rig.Responder);

        // The first command, a nudge of Left: a timed continuous move, the same request as a hold (the Dahua went up for the first one).
        JsonElement tap = await PostAsync(rig, "nudge", new { pan = -1 });
        PtzPosition tapped = await PositionAsync(rig.Responder);

        // A later one, Left held: a continuous move.
        await PostAsync(rig, "move", new { pan = -0.5, timeoutMs = 400 });
        await Task.Delay(250);
        await PostAsync(rig, "stop");
        PtzPosition held = await PositionAsync(rig.Responder);

        Assert.Equal("timed", tap.GetProperty("method").GetString());
        Assert.True(tapped.Pan < start.Pan - 0.01, $"the tap did not go left: {start} -> {tapped}");
        Assert.Equal(start.Tilt!.Value, tapped.Tilt!.Value, 0.005);
        Assert.True(held.Pan < tapped.Pan - 0.01, $"the hold did not go left: {tapped} -> {held}");
        Assert.Equal(tapped.Tilt!.Value, held.Tilt!.Value, 0.005);
        Assert.DoesNotContain(rig.Bodies, body => body.Contains("<PanTilt", StringComparison.Ordinal) && !body.Contains("space=", StringComparison.Ordinal) && body.Contains("Move", StringComparison.Ordinal));
    }

    // ---- 5: latest wins, and a stop pre-empts a slow camera

    [Fact]
    public async Task A_stop_goes_out_at_once_while_a_slow_camera_has_not_answered_the_move_and_the_camera_ends_stopped()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzSlowMoves);
        await PostAsync(rig, "move", new { pan = 0.1, timeoutMs = 1000 });

        // The camera takes the move at once and answers two seconds later; the person lets go meanwhile.
        Task<JsonElement> moving = PostAsync(rig, "move", new { pan = 0.6, timeoutMs = 1000 });
        await Task.Delay(150);
        var clock = Stopwatch.StartNew();
        await PostAsync(rig, "stop");
        TimeSpan stopTook = clock.Elapsed;

        // Not a time bound (a loaded machine would make one flaky): the stop was answered while the camera had answered only the first move, not the second.
        int answeredWhenStopped = rig.Responder.LateMovesAnswered;
        JsonElement moved = await moving;
        output.WriteLine($"stop behind a move the camera answers in 2 s: {stopTook.TotalMilliseconds:F0} ms");
        Assert.Equal(1, answeredWhenStopped);
        Assert.Contains("Stop", rig.Calls);
        Assert.True(moved.GetProperty("superseded").GetBoolean());
        Assert.False(rig.Responder.PtzMoving, "the camera was left moving");
    }

    [Fact]
    public async Task A_step_that_a_stop_takes_over_is_answered_as_superseded_and_not_as_a_server_failure()
    {
        // A camera that takes steps only (a nudge of a continuous camera is a timed move, not a step).
        await using Rig rig = await RigAsync(SimulatedCamera.PtzRelativeOnly with { Ptz = new SimulatedPtz { RelativeOnly = true, MoveReplyDelay = TimeSpan.FromSeconds(2) } });

        // The step (a relative move) is answered two seconds late; the stop cancels it meanwhile.
        Task<JsonElement> step = PostAsync(rig, "nudge", new { pan = 1 });
        await Task.Delay(200);
        await PostAsync(rig, "stop");
        JsonElement stepped = await step;

        Assert.False(stepped.GetProperty("ok").GetBoolean());
        Assert.True(stepped.GetProperty("superseded").GetBoolean());
        Assert.DoesNotContain("Trace", stepped.GetProperty("note").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_person_s_move_takes_over_from_their_own_click_to_move_on_a_slow_camera_instead_of_being_told_someone_else_has_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzSlowMoves);

        Task<JsonElement> centring = PostAsync(rig, "center", new { x = 0.9, y = 0.5 });
        await Task.Delay(200);
        JsonElement moved = await PostAsync(rig, "move", new { tilt = 0.4, timeoutMs = 500 });
        JsonElement centred = await centring;

        Assert.True(moved.GetProperty("ok").GetBoolean());
        Assert.True(centred.GetProperty("superseded").GetBoolean());
        await PostAsync(rig, "stop");
    }

    [Theory]
    [InlineData("nudge", "{\"pan\":1}", "{\"pan\":-1}")]
    [InlineData("center", "{\"x\":0.9,\"y\":0.5}", "{\"x\":0.1,\"y\":0.5}")]
    public async Task Two_quick_steps_or_centrings_on_a_slow_camera_are_latest_wins_and_never_a_busy_answer(string path, string first, string second)
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzSlowMoves);

        Task<JsonElement> earlier = PostAsync(rig, path, JsonDocument.Parse(first).RootElement);
        await Task.Delay(200);
        JsonElement later = await PostAsync(rig, path, JsonDocument.Parse(second).RootElement);
        JsonElement taken = await earlier;

        Assert.True(later.GetProperty("ok").GetBoolean());
        Assert.False(later.GetProperty("superseded").GetBoolean());
        Assert.True(taken.GetProperty("superseded").GetBoolean());
    }

    [Fact]
    public async Task A_preset_chosen_while_another_still_travels_takes_over_from_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { MoveTime = TimeSpan.FromSeconds(3) } });

        Task<JsonElement> earlier = PostAsync(rig, "presets/slot:1/go");
        await Task.Delay(300);
        JsonElement later = await PostAsync(rig, "presets/slot:2/go");
        JsonElement taken = await earlier;

        Assert.True(taken.GetProperty("superseded").GetBoolean());
        Assert.False(later.GetProperty("superseded").GetBoolean());
    }

    [Fact]
    public async Task A_preset_travel_that_runs_past_its_own_limit_is_a_timeout_and_not_superseded()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { MoveTime = TimeSpan.FromSeconds(5) } }, new PtzOptions { MinInterval = TimeSpan.Zero, MinMove = TimeSpan.Zero, DirectionGap = TimeSpan.Zero, VerifyPoll = TimeSpan.FromMilliseconds(15), VerifyAttempts = 2000, IdleHomeTimer = false, ReadInterval = TimeSpan.Zero, SessionIdle = TimeSpan.FromSeconds(5) });

        Task<JsonElement> going = PostAsync(rig, "presets/slot:1/go", expected: HttpStatusCode.GatewayTimeout);

        // The camera is on its way: the script, and with it the timer of its limit, began before the travel was sent (a fixed wait raced it under load).
        for (int i = 0; i < 500 && !rig.Responder.PtzMoving; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(rig.Responder.PtzMoving, "the preset travel never reached the camera");

        // The script's limit runs on the host's clock, which the test moves.
        rig.Host.Time.Advance(new PtzOptions().ScriptLimit + TimeSpan.FromSeconds(1));
        JsonElement timedOut = await going;

        Assert.Equal("The camera took too long to finish", timedOut.GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_stop_with_let_go_keeps_a_tap_moving_for_the_minimum_and_a_plain_stop_goes_at_once()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, new PtzOptions { MinInterval = TimeSpan.Zero, DirectionGap = TimeSpan.Zero, MinMove = TimeSpan.FromMilliseconds(400), IdleHomeTimer = false, ReadInterval = TimeSpan.Zero, SessionIdle = TimeSpan.FromSeconds(5) });
        await PostAsync(rig, "move", new { pan = 0.5, timeoutMs = 1000 });

        // A plain stop (an exit): at once, the clock not moved.
        await PostAsync(rig, "stop");

        await PostAsync(rig, "move", new { pan = 0.5, timeoutMs = 1000 });
        Task<JsonElement> letGo = PostAsync(rig, "stop?letGo=true");
        await Task.Delay(300);
        Assert.False(letGo.IsCompleted);
        rig.Host.Time.Advance(TimeSpan.FromMilliseconds(400));
        await letGo.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task The_reserved_client_of_the_test_is_not_taken_from_a_header()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        await PostAsync(rig, "move", new { pan = 0.2, timeoutMs = 300 }, client: PtzHolder.TestClient);

        Assert.Null(rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate")!.Holder.Client);
        await PostAsync(rig, "stop");
    }

    [Fact]
    public async Task Auto_moves_a_camera_and_a_mode_it_lacks_chosen_for_it_is_refused()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzDefaultCrossed);

        JsonElement auto = await PostAsync(rig, "center", new { x = 0.9, y = 0.5 });
        SetCamera(rig, "ptz.move_mode", "\"fov\"");
        await PostAsync(rig, "center", new { x = 0.9, y = 0.5 }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("proportional", auto.GetProperty("method").GetString());
    }

    // ---- 3: the holder is the person and the tab

    [Fact]
    public async Task A_command_names_its_tab_and_the_same_person_s_other_tab_takes_over_without_a_refusal()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzLeases leases = rig.Host.Services.GetRequiredService<PtzLeases>();

        await PostAsync(rig, "move", new { pan = 0.2, timeoutMs = 300 }, client: "tab-a");
        Assert.Equal("tab-a", leases.Current("gate")!.Holder.Client);
        await PostAsync(rig, "move", new { pan = -0.2, timeoutMs = 300 }, client: "tab-b");
        Assert.Equal("tab-b", leases.Current("gate")!.Holder.Client);
        await PostAsync(rig, "stop", client: "tab-b");
    }

    [Fact]
    public async Task The_person_s_own_ptz_test_is_said_as_the_test_and_never_as_another_user()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        rig.Host.Services.GetRequiredService<PtzLeases>().TryAcquire("gate", PtzHolder.Test("someone"), 150, TimeSpan.FromSeconds(30));

        JsonElement refused = await PostAsync(rig, "move", new { pan = 0.2 }, HttpStatusCode.Conflict, client: "tab-a");

        Assert.Equal("test", refused.GetProperty("heldBy").GetString());
        Assert.Equal("The PTZ test is running on this camera", refused.GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_rule_holding_the_camera_is_said_as_a_rule()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        rig.Host.Services.GetRequiredService<PtzLeases>().TryAcquire("gate", PtzHolder.Rule("patrol"), 200, TimeSpan.FromSeconds(30));

        JsonElement refused = await PostAsync(rig, "move", new { pan = 0.2 }, HttpStatusCode.Conflict);

        Assert.Equal("rule", refused.GetProperty("heldBy").GetString());
        Assert.False(refused.GetProperty("sameUser").GetBoolean());
    }

    // ---- 6 and 7: click to move and the move modes

    [Fact]
    public async Task Click_to_move_moves_by_a_share_of_the_view_whatever_the_size_of_the_camera_s_fov_range()
    {
        await using Rig wide = await RigAsync(SimulatedCamera.PtzFull);
        await using Rig small = await RigAsync(SimulatedCamera.PtzSmallFov);
        double Moved(PtzPosition before, PtzPosition after) => after.Pan!.Value - before.Pan!.Value;

        PtzPosition wideStart = await PositionAsync(wide.Responder);
        JsonElement wideCentred = await PostAsync(wide, "center", new { x = 0.75, y = 0.5 });
        double wideMoved = Moved(wideStart, await PositionAsync(wide.Responder));
        PtzPosition smallStart = await PositionAsync(small.Responder);
        await PostAsync(small, "center", new { x = 0.75, y = 0.5 });
        double smallMoved = Moved(smallStart, await PositionAsync(small.Responder));

        Assert.Equal("fov", wideCentred.GetProperty("method").GetString());
        Assert.Contains(wide.Bodies, body => body.Contains("x=\"25\" y=\"0\" space=\"http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationSpaceFov\"", StringComparison.Ordinal));
        Assert.Contains(small.Bodies, body => body.Contains("x=\"0.25\" y=\"0\" space=\"http://www.onvif.org/ver10/tptz/PanTiltSpaces/TranslationSpaceFov\"", StringComparison.Ordinal));
        Assert.True(wideMoved > 0.05);
        Assert.Equal(wideMoved, smallMoved, 0.01);
    }

    [Fact]
    public async Task The_generic_mode_centres_with_a_short_velocity_move_towards_the_point_that_then_stops()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        SetCamera(rig, "ptz.move_mode", "\"generic\"");
        JsonElement centred = await PostAsync(rig, "center", new { x = 0.1, y = 0.5 });
        string pulse = Assert.Single(rig.Bodies, body => body.Contains("<ContinuousMove", StringComparison.Ordinal));

        // The box's stop follows the pulse's length on the host's clock, which the test moves (no wall-clock wait).
        rig.Host.Time.Advance(TimeSpan.FromSeconds(2));
        for (int i = 0; i < 500 && !rig.Calls.Contains("Stop"); i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal("pulse", centred.GetProperty("method").GetString());
        // Left, at the pulse speed, no tilt, for about a second (a click 0.4 of the picture from the middle).
        Assert.Contains($"x=\"-{PtzGeometry.PulseSpeed}\" y=\"0\"", pulse, StringComparison.Ordinal);
        // Rounded up to whole seconds for the camera (a Dahua ignores a fraction); the box's own stop ends it at its length.
        Assert.Contains("<Timeout>PT1S</Timeout>", pulse, StringComparison.Ordinal);
        Assert.Contains("Stop", rig.Calls);
        Assert.DoesNotContain("RelativeMove", rig.Calls);
    }

    // ---- The PTZ timeout brief (2026-10-29): a camera that ignores a timeout with a fraction of a second

    [Fact]
    public async Task A_click_in_the_generic_mode_moves_a_camera_that_takes_only_whole_seconds_with_a_whole_second_timeout()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzWholeSecondTimeouts);
        SetCamera(rig, "ptz.move_mode", "\"generic\"");
        PtzPosition start = await PositionAsync(rig.Responder);

        JsonElement centred = await PostAsync(rig, "center", new { x = 0.9, y = 0.5 });
        // The camera moves on the wall clock until the box's stop, which comes on the host's clock the test moves.
        await Task.Delay(300);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(2));
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal("pulse", centred.GetProperty("method").GetString());
        string pulse = Assert.Single(rig.Bodies, body => body.Contains("<ContinuousMove", StringComparison.Ordinal));
        Assert.Contains("<Timeout>PT1S</Timeout>", pulse, StringComparison.Ordinal);
        Assert.True(after.Pan > start.Pan + 0.01, $"the click did not move the camera right: {start} -> {after}");
    }

    [Fact]
    public async Task A_generic_click_a_camera_takes_without_turning_says_so()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzIgnoresContinuous);
        await PostAsync(rig, "self-test", new { consent = true });
        // Its test could not see it move; it reports where it points, as the Dahua's test found.
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        store.SaveCapabilities("gate", store.Capabilities("gate")! with { CanReportPosition = true });
        SetCamera(rig, "ptz.move_mode", "\"generic\"");

        JsonElement centred = await PostAsync(rig, "center", new { x = 0.9, y = 0.5 });

        Assert.Equal("pulse", centred.GetProperty("method").GetString());
        Assert.False(centred.GetProperty("ok").GetBoolean());
        Assert.Contains("did not turn", centred.GetProperty("note").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_generic_click_a_camera_that_reports_its_position_turns_on_is_seen_to_turn()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzWholeSecondTimeouts);
        await PostAsync(rig, "self-test", new { consent = true });
        SetCamera(rig, "ptz.move_mode", "\"generic\"");

        Task<JsonElement> centring = PostAsync(rig, "center", new { x = 0.9, y = 0.5 });
        // The camera moves on the wall clock until the box's stop, which comes on the host's clock the test moves.
        await Task.Delay(300);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(2));
        JsonElement centred = await centring;

        Assert.True(centred.GetProperty("ok").GetBoolean());
        Assert.True(centred.GetProperty("verified").GetBoolean());
    }

    [Fact]
    public async Task A_tap_moves_a_camera_that_takes_only_whole_seconds_with_a_whole_second_timeout()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzWholeSecondTimeouts);
        PtzPosition start = await PositionAsync(rig.Responder);

        JsonElement tap = await PostAsync(rig, "nudge", new { pan = 1 });
        // The camera moves on the wall clock until the box's stop, which comes on the host's clock the test moves.
        await Task.Delay(300);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(2));
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal("timed", tap.GetProperty("method").GetString());
        string move = Assert.Single(rig.Bodies, body => body.Contains("<ContinuousMove", StringComparison.Ordinal));
        Assert.Contains("<Timeout>PT1S</Timeout>", move, StringComparison.Ordinal);
        Assert.True(after.Pan > start.Pan + 0.01, $"the tap did not move the camera right: {start} -> {after}");
    }

    [Theory]
    [InlineData("center", "{\"x\":0.6,\"y\":0.5}")]
    [InlineData("nudge", "{\"pan\":1}")]
    public async Task The_box_stops_a_pulse_at_its_own_length_well_before_the_whole_second_the_camera_was_told(string path, string body)
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzWholeSecondTimeouts);
        SetCamera(rig, "ptz.move_mode", "\"generic\"");
        TimeSpan length = path == "center" ? PtzGeometry.Pulse(0.6, 0.5)!.Value.Length : TimeSpan.FromMilliseconds(PtzNudge.TimedMilliseconds);

        await PostAsync(rig, path, JsonDocument.Parse(body).RootElement);

        // The host's clock in small steps, so that each tick and the deadline are handled as they come; when the stop shows, on that clock.
        TimeSpan elapsed = TimeSpan.Zero;
        TimeSpan? stoppedAt = null;
        while (elapsed < TimeSpan.FromSeconds(1) && stoppedAt is null)
        {
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(10));
            elapsed += TimeSpan.FromMilliseconds(10);
            for (int i = 0; i < 5 && !rig.Calls.Contains("Stop"); i++)
            {
                await Task.Delay(2);
            }

            if (rig.Calls.Contains("Stop"))
            {
                stoppedAt = elapsed;
            }
        }

        output.WriteLine($"{path}: {length.TotalMilliseconds:F0} ms asked, stopped at {stoppedAt?.TotalMilliseconds:F0} ms");
        Assert.Contains("<Timeout>PT1S</Timeout>", Assert.Single(rig.Bodies, sent => sent.Contains("<ContinuousMove", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.NotNull(stoppedAt);
        Assert.InRange(stoppedAt.Value, length, length + TimeSpan.FromMilliseconds(150));
    }

    [Fact]
    public async Task The_absolute_mode_centres_with_an_absolute_move_from_where_the_camera_points()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        SetCamera(rig, "ptz.move_mode", "\"absolute\"");
        PtzPosition start = await PositionAsync(rig.Responder);

        JsonElement centred = await PostAsync(rig, "center", new { x = 1.0, y = 0.5 });
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal("absolute", centred.GetProperty("method").GetString());
        Assert.Contains("AbsoluteMove", rig.Calls);
        Assert.Equal(start.Pan!.Value + (0.5 * PtzGeometry.WidePanShare * 2), after.Pan!.Value, 0.01);
    }

    [Fact]
    public async Task A_mode_the_camera_does_not_have_is_refused_in_plain_words_and_never_quietly_another()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzDefaultCrossed);
        SetCamera(rig, "ptz.move_mode", "\"fov\"");

        JsonElement refused = await PostAsync(rig, "center", new { x = 0.9, y = 0.5 }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:ptz-unsupported", refused.GetProperty("type").GetString());
        Assert.Contains("move mode", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("RelativeMove", rig.Calls);
    }

    [Fact]
    public async Task The_capabilities_list_the_move_modes_the_camera_supports_from_its_node()
    {
        await using Rig full = await RigAsync(SimulatedCamera.PtzFull);
        await using Rig crossed = await RigAsync(SimulatedCamera.PtzDefaultCrossed);

        JsonElement fullModes = JsonDocument.Parse(await full.Client.GetStringAsync(Base + "capabilities")).RootElement.GetProperty("moveModes");
        JsonElement crossedModes = JsonDocument.Parse(await crossed.Client.GetStringAsync(Base + "capabilities")).RootElement.GetProperty("moveModes");

        Assert.Equal(["generic", "fov", "absolute"], fullModes.EnumerateArray().Select(mode => mode.GetString() ?? string.Empty).ToArray());
        Assert.Equal(["generic", "absolute"], crossedModes.EnumerateArray().Select(mode => mode.GetString() ?? string.Empty).ToArray());
    }

    // ---- The one-axis brief: a camera that does not turn on a diagonal move

    private static string[] ContinuousMoves(Rig rig) => [.. rig.Bodies.Where(body => body.Contains("<ContinuousMove", StringComparison.Ordinal))];

    /// <summary>Waits for a request while moving the host's clock along with the wall clock, so the box's stops come at their time.</summary>
    private static async Task<JsonElement> WithClockAsync(Rig rig, Task<JsonElement> request)
    {
        for (int i = 0; i < 400 && !request.IsCompleted; i++)
        {
            await Task.Delay(25);
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(25));
        }

        return await request;
    }

    [Fact]
    public async Task The_self_test_finds_that_a_camera_that_moves_on_one_axis_at_a_time_cannot_move_diagonally_and_says_why()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzNoDiagonal);

        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });

        JsonElement caps = tested.GetProperty("capabilities");
        Assert.True(caps.GetProperty("canMove").GetBoolean());
        Assert.False(caps.GetProperty("canMoveDiagonally").GetBoolean());
        Assert.Contains("one axis at a time", caps.GetProperty("reasons").GetProperty("canMoveDiagonally").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_self_test_finds_that_a_camera_that_turns_on_both_axes_at_once_can_move_diagonally()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });

        JsonElement caps = tested.GetProperty("capabilities");
        Assert.True(caps.GetProperty("canMoveDiagonally").GetBoolean());
        Assert.False(caps.GetProperty("reasons").TryGetProperty("canMoveDiagonally", out _));
    }

    [Fact]
    public async Task A_generic_diagonal_click_moves_a_camera_that_moves_on_one_axis_at_a_time_on_pan_and_then_on_tilt()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzNoDiagonal);
        await PostAsync(rig, "self-test", new { consent = true });
        SetCamera(rig, "ptz.move_mode", "\"generic\"");
        PtzPosition start = await PositionAsync(rig.Responder);
        rig.Bodies.Clear();

        JsonElement centred = await WithClockAsync(rig, PostAsync(rig, "center", new { x = 0.9, y = 0.1 }));
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal("pulse", centred.GetProperty("method").GetString());
        Assert.True(centred.GetProperty("ok").GetBoolean(), centred.ToString());
        string[] moves = ContinuousMoves(rig);
        Assert.Equal(2, moves.Length);
        Assert.Contains($"x=\"{PtzGeometry.PulseSpeed}\" y=\"0\"", moves[0], StringComparison.Ordinal);
        Assert.Contains($"x=\"0\" y=\"{PtzGeometry.PulseSpeed}\"", moves[1], StringComparison.Ordinal);
        Assert.True(after.Pan > start.Pan + 0.01, $"the click did not move the camera right: {start} -> {after}");
        Assert.True(after.Tilt > start.Tilt + 0.01, $"the click did not move the camera up: {start} -> {after}");
    }

    [Fact]
    public async Task A_diagonal_joystick_move_on_a_camera_that_moves_on_one_axis_at_a_time_goes_on_its_larger_axis_only()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzNoDiagonal);
        await PostAsync(rig, "self-test", new { consent = true });
        rig.Bodies.Clear();

        await PostAsync(rig, "move", new { pan = 0.3, tilt = -0.8, timeoutMs = 1000 });
        await PostAsync(rig, "stop");

        string move = Assert.Single(ContinuousMoves(rig));
        Assert.Contains("x=\"0\" y=\"-0.8\"", move, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_diagonal_joystick_move_on_a_camera_that_turns_on_both_axes_is_sent_as_asked()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "self-test", new { consent = true });
        rig.Bodies.Clear();

        await PostAsync(rig, "move", new { pan = 0.3, tilt = -0.8, timeoutMs = 1000 });
        await PostAsync(rig, "stop");

        string move = Assert.Single(ContinuousMoves(rig));
        Assert.Contains("x=\"0.3\" y=\"-0.8\"", move, StringComparison.Ordinal);
    }
}
