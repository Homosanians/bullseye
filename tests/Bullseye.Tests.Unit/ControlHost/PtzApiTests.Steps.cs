using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Click to move's fallback chain: the camera's step, once more with another, then timed pulses, then nothing; what was seen kept per camera
/// and per model; "Try steps again"; a camera whose reported position never changes judged by its picture.
/// </summary>
public partial class PtzApiTests
{
    /// <summary>The ONVIF calls that reached the camera, by name.</summary>
    private sealed class CallTape(ConcurrentQueue<string> calls, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            int start = body.IndexOf("<s:Body>", StringComparison.Ordinal);
            if (start >= 0)
            {
                start += "<s:Body>".Length + 1;
                calls.Enqueue(body[start..body.IndexOfAny([' ', '>', '/'], start)]);
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record StepRig(ControlHostFixture Host, OnvifResponder Responder, ConcurrentQueue<string> Calls) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public FakeAiHost Ai => (FakeAiHost)Host.Services.GetRequiredService<IAiHost>();

        public int Count(string call) => Calls.Count(seen => seen == call);

        public void Forget() => Calls.Clear();

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>
    /// A rig whose camera's live picture is drawn from where its head really points, as the AI host's would be (<paramref name="picture"/> false: none). The
    /// camera runs on <paramref name="cameraClock"/>, real time by default.
    /// </summary>
    private static async Task<StepRig> StepRigAsync(SimulatedPtz ptz, bool picture = false, PtzCapabilities? tested = null, PtzOptions? options = null, TimeProvider? cameraClock = null)
    {
        // The box's clock stands still while the camera's runs: a login would be too old for the camera once a test has run for half a minute.
        var responder = new OnvifResponder(SimulatedCamera.PtzFull with { Ptz = ptz }, cameraClock ?? TimeProvider.System) { LoginWindow = TimeSpan.FromDays(3650) };
        var calls = new ConcurrentQueue<string>();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new CallTape(calls, new SimulatedCameraHandler(responder)));
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(options ?? FastOptions);
        });
        await host.SignInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        foreach ((string id, string name) in new[] { ("gate", "Gate"), ("yard", "Yard") })
        {
            cameras.Add(
                new CameraRecord(id, name, "CameraSim", "PTZ", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
                new CameraSecret("viewer", CameraPassword, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        }

        if (tested is not null)
        {
            host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", tested with { TestedAt = host.Time.GetUtcNow() });
        }

        var rig = new StepRig(host, responder, calls);
        if (picture)
        {
            rig.Ai.Picture = _ => Scene(responder.PtzHead ?? default);
        }

        return rig;
    }

    /// <summary>A fixed scene of noise, 64 by 36, seen from where the head points: a turn shifts the whole picture.</summary>
    internal static PictureSample Scene(SimulatedPosition head)
    {
        const int width = 64;
        const int height = 36;
        int offsetX = (int)Math.Round(head.Pan * 128);
        int offsetY = (int)Math.Round(-head.Tilt * 120);
        byte[] grey = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                uint h = unchecked((uint)((x + offsetX) * 73856093) ^ (uint)((y + offsetY) * 19349663));
                h ^= h >> 13;
                h *= 0x5bd1e995;
                grey[(y * width) + x] = (byte)(h >> 24);
            }
        }

        Thread.Sleep(2);
        return new PictureSample(width, height, grey, DateTimeOffset.UtcNow);
    }

    /// <summary>A test's record of a camera whose reported position changes when it moves: its "not moved" is believed (an untested one's may be frozen).</summary>
    private static readonly PtzCapabilities Reports = new() { CanMove = true, CanReportPosition = true };

    private static async Task<JsonElement> ClickAsync(StepRig rig, string camera = "gate", double x = 0.8, double y = 0.5, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await rig.Client.PostAsJsonAsync($"api/v1/devices/{camera}/ptz/center", new { x, y });
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await JsonAsync(response);
    }

    private static async Task<JsonElement> CapsAsync(StepRig rig, string camera = "gate") =>
        await JsonAsync(await rig.Client.GetAsync($"api/v1/devices/{camera}/ptz/capabilities"));

    [Fact]
    public async Task Steps_the_camera_ignores_are_tried_again_then_pulsed_and_the_next_click_pulses_at_once()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresRelativeMove = true }, tested: Reports);
        SimulatedPosition start = rig.Responder.PtzHead!.Value;

        JsonElement first = await ClickAsync(rig);
        SimulatedPosition after = rig.Responder.PtzHead!.Value;
        int firstSteps = rig.Count("RelativeMove");
        int firstPulses = rig.Count("ContinuousMove");
        rig.Forget();
        JsonElement second = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal("pulse", first.GetProperty("method").GetString());
        Assert.Equal(2, firstSteps);
        Assert.Equal(1, firstPulses);
        Assert.True(after.Pan > start.Pan + 0.01, "the pulse turned the camera right");
        Assert.Equal("pulse", second.GetProperty("method").GetString());
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.Equal(1, rig.Count("ContinuousMove"));
        JsonElement offer = caps.GetProperty("offer");
        Assert.True(offer.GetProperty("center").GetBoolean());
        Assert.True(offer.GetProperty("centerApproximate").GetBoolean());
        Assert.True(offer.GetProperty("follow").GetBoolean());
        JsonElement steps = caps.GetProperty("steps");
        Assert.Equal("pulses", steps.GetProperty("route").GetString());
        Assert.Equal("ignored", steps.GetProperty("steps").GetString());
        Assert.Equal("works", steps.GetProperty("pulses").GetString());
        Assert.Equal("position", steps.GetProperty("seenBy").GetString());
    }

    [Fact]
    public async Task Try_steps_again_clears_the_record_and_the_next_click_tries_the_steps()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresRelativeMove = true }, tested: Reports);
        await ClickAsync(rig);
        rig.Forget();

        using HttpResponseMessage reset = await rig.Client.PostAsJsonAsync(Base + "steps/reset", new { });
        JsonElement caps = await JsonAsync(reset);
        await ClickAsync(rig);

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal("steps", caps.GetProperty("steps").GetProperty("route").GetString());
        Assert.Equal("unknown", caps.GetProperty("steps").GetProperty("steps").GetString());
        Assert.False(caps.GetProperty("offer").GetProperty("centerApproximate").GetBoolean());
        Assert.Equal(2, rig.Count("RelativeMove"));
    }

    [Fact]
    public async Task A_camera_of_the_same_model_starts_with_pulses_and_its_own_try_again_is_its_own()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresRelativeMove = true }, tested: Reports);
        await ClickAsync(rig);

        JsonElement yard = await CapsAsync(rig, "yard");
        rig.Forget();
        await ClickAsync(rig, "yard");
        int yardSteps = rig.Count("RelativeMove");
        using HttpResponseMessage reset = await rig.Client.PostAsJsonAsync("api/v1/devices/yard/ptz/steps/reset", new { });
        JsonElement afterReset = await CapsAsync(rig, "yard");

        Assert.Equal("pulses", yard.GetProperty("steps").GetProperty("route").GetString());
        Assert.Equal("Gate", yard.GetProperty("steps").GetProperty("learnedFrom").GetString());
        Assert.Equal(0, yardSteps);
        Assert.Equal("steps", afterReset.GetProperty("steps").GetProperty("route").GetString());
        Assert.Equal(JsonValueKind.Null, afterReset.GetProperty("steps").GetProperty("learnedFrom").ValueKind);
        Assert.Equal("pulses", (await CapsAsync(rig)).GetProperty("steps").GetProperty("route").GetString());
    }

    [Fact]
    public async Task A_camera_nothing_turns_hides_click_to_move_and_follow()
    {
        // Tested: its position is known to change, so a pulse it did not turn on is believed.
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { IgnoresRelativeMove = true, IgnoresContinuousMove = true },
            tested: new PtzCapabilities { CanMove = true, CanReportPosition = true });

        // One miss of the pulses is not believed alone: the first click stays approximate, the second confirms it.
        JsonElement once = await ClickAsync(rig);
        JsonElement afterOnce = await CapsAsync(rig);
        JsonElement first = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);
        JsonElement refused = await ClickAsync(rig, expected: HttpStatusCode.UnprocessableEntity);
        Assert.Equal("pulse", once.GetProperty("method").GetString());
        Assert.Equal("pulses", afterOnce.GetProperty("steps").GetProperty("route").GetString());
        Assert.True(afterOnce.GetProperty("offer").GetProperty("follow").GetBoolean());
        var saved = rig.Host.Services.GetRequiredService<Bullseye.Control.Host.Store.SettingsStore>().UpdateCamera(
            "gate",
            new Dictionary<string, JsonElement> { ["autotrack.enabled"] = JsonSerializer.SerializeToElement(true), ["detection.enabled"] = JsonSerializer.SerializeToElement(true) });
        Assert.True(saved.IsSaved);
        using HttpResponseMessage follow = await rig.Client.PostAsJsonAsync(Base + "follow", new { x = 0.5, y = 0.5 });
        JsonElement followed = await JsonAsync(follow);

        Assert.False(first.GetProperty("verified").GetBoolean());
        Assert.Contains("did not turn", first.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.False(caps.GetProperty("offer").GetProperty("center").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("follow").GetBoolean());
        Assert.True(caps.GetProperty("offer").GetProperty("move").GetBoolean());
        Assert.Equal("none", caps.GetProperty("steps").GetProperty("route").GetString());
        Assert.Equal("urn:bullseye:problem:ptz-unsupported", refused.GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.Conflict, follow.StatusCode);
        Assert.Equal("urn:bullseye:problem:autotrack-off", followed.GetProperty("type").GetString());
        Assert.Equal("cannot_turn", followed.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task An_untested_camera_whose_position_never_changes_is_not_taken_as_one_nothing_turns()
    {
        // The box's fence camera before its test: a position that stays through a continuous move is more likely frozen than the camera dead.
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresRelativeMove = true, FrozenPosition = true });

        JsonElement first = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        // Its position staying is no verdict: the steps are trusted as before, never recorded ignored, and certainly not "nothing turns it".
        Assert.Equal("fov", first.GetProperty("method").GetString());
        Assert.Equal(0, rig.Count("ContinuousMove"));
        Assert.Equal("steps", caps.GetProperty("steps").GetProperty("route").GetString());
        Assert.Equal("unknown", caps.GetProperty("steps").GetProperty("steps").GetString());
        Assert.True(caps.GetProperty("offer").GetProperty("center").GetBoolean());
        Assert.True(caps.GetProperty("offer").GetProperty("follow").GetBoolean());
    }

    [Fact]
    public async Task The_step_that_worked_on_the_retry_is_the_one_clicks_go_by()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresFovRelativeMove = true }, tested: Reports);

        JsonElement first = await ClickAsync(rig);
        int firstSteps = rig.Count("RelativeMove");
        rig.Forget();
        SimulatedPosition before = rig.Responder.PtzHead!.Value;
        JsonElement second = await ClickAsync(rig);
        await Task.Delay(400);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal(2, firstSteps);
        Assert.Equal("proportional", first.GetProperty("method").GetString());
        Assert.Equal("proportional", second.GetProperty("method").GetString());
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.True(rig.Responder.PtzHead!.Value.Pan > before.Pan + 0.01, "the second click went by the step that works");
        Assert.Equal("works", caps.GetProperty("steps").GetProperty("steps").GetString());
        Assert.Equal("steps", caps.GetProperty("steps").GetProperty("route").GetString());
    }

    [Fact]
    public async Task A_same_model_verdict_seen_only_by_a_position_that_may_be_frozen_is_not_taken_over()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz());
        rig.Host.Services.GetRequiredService<PtzStore>().SaveSteps("gate", new PtzStepsRecord { Steps = PtzStepVerdict.Ignored, SeenBy = "position" });

        JsonElement yard = await CapsAsync(rig, "yard");

        Assert.Equal("steps", yard.GetProperty("steps").GetProperty("route").GetString());
        Assert.Equal(JsonValueKind.Null, yard.GetProperty("steps").GetProperty("learnedFrom").ValueKind);
    }

    [Fact]
    public async Task A_pulse_cut_short_by_its_caller_still_stops_the_camera()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { NoRelativeMove = true, SupportsAbsolute = false });
        using var gone = new CancellationTokenSource();
        Task<HttpResponseMessage> clicking = rig.Client.PostAsJsonAsync(Base + "center", new { x = 0.8, y = 0.5 }, gone.Token);
        for (int i = 0; i < 200 && rig.Count("ContinuousMove") == 0; i++)
        {
            await Task.Delay(10);
        }

        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clicking);
        for (int i = 0; i < 100 && rig.Count("Stop") == 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(1, rig.Count("ContinuousMove"));
        Assert.True(rig.Count("Stop") >= 1, string.Join(",", rig.Calls));
        await Task.Delay(100);
        Assert.False(rig.Responder.PtzMoving);
    }

    [Fact]
    public async Task Try_steps_again_during_a_click_is_not_written_over_by_it()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresRelativeMove = true }, tested: Reports);
        Task<JsonElement> clicking = ClickAsync(rig);
        for (int i = 0; i < 200 && rig.Count("RelativeMove") == 0; i++)
        {
            await Task.Delay(10);
        }

        using HttpResponseMessage reset = await rig.Client.PostAsJsonAsync(Base + "steps/reset", new { });
        await clicking;
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal("steps", caps.GetProperty("steps").GetProperty("route").GetString());
        Assert.Equal("unknown", caps.GetProperty("steps").GetProperty("steps").GetString());
        Assert.Equal("unknown", caps.GetProperty("steps").GetProperty("pulses").GetString());
    }

    [Fact]
    public async Task A_working_camera_keeps_its_steps_and_is_checked_once()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz());

        JsonElement first = await ClickAsync(rig);
        rig.Forget();
        JsonElement second = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal("fov", first.GetProperty("method").GetString());
        Assert.Equal("fov", second.GetProperty("method").GetString());
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(0, rig.Count("ContinuousMove"));
        Assert.Equal(0, rig.Count("GetStatus"));
        Assert.Equal("works", caps.GetProperty("steps").GetProperty("steps").GetString());
        Assert.False(caps.GetProperty("offer").GetProperty("centerApproximate").GetBoolean());
    }

    [Fact]
    public async Task A_frozen_position_is_not_taken_as_not_moved_the_picture_says_the_steps_are_ignored_and_pulses_turn_it()
    {
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { IgnoresRelativeMove = true, FrozenPosition = true },
            picture: true,
            tested: new PtzCapabilities { CanMove = true, CanReportPosition = false });

        JsonElement first = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal("pulse", first.GetProperty("method").GetString());
        Assert.Equal(2, rig.Count("RelativeMove"));
        Assert.Equal(1, rig.Count("ContinuousMove"));
        JsonElement steps = caps.GetProperty("steps");
        Assert.Equal("ignored", steps.GetProperty("steps").GetString());
        Assert.Equal("works", steps.GetProperty("pulses").GetString());
        Assert.Equal("picture", steps.GetProperty("seenBy").GetString());
    }

    [Fact]
    public async Task A_frozen_position_camera_whose_steps_move_the_picture_keeps_its_steps()
    {
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { FrozenPosition = true },
            picture: true,
            tested: new PtzCapabilities { CanMove = true, CanReportPosition = false });

        JsonElement first = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal("fov", first.GetProperty("method").GetString());
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(0, rig.Count("ContinuousMove"));
        Assert.Equal("works", caps.GetProperty("steps").GetProperty("steps").GetString());
        Assert.Equal("picture", caps.GetProperty("steps").GetProperty("seenBy").GetString());
    }

    [Fact]
    public async Task A_frozen_position_with_no_picture_trusts_the_node_as_before()
    {
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { IgnoresRelativeMove = true, FrozenPosition = true },
            tested: new PtzCapabilities { CanMove = true, CanReportPosition = false });

        JsonElement first = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal("fov", first.GetProperty("method").GetString());
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(0, rig.Count("ContinuousMove"));
        Assert.Equal("unknown", caps.GetProperty("steps").GetProperty("steps").GetString());
    }

    [Fact]
    public async Task The_self_test_on_a_frozen_position_camera_says_it_moved_by_its_picture_and_checks_click_to_move()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresRelativeMove = true, FrozenPosition = true }, picture: true);

        using HttpResponseMessage tested = await rig.Client.PostAsJsonAsync(Base + "self-test", new { consent = true });
        JsonElement report = await JsonAsync(tested);
        JsonElement caps = report.GetProperty("capabilities");
        string notes = string.Join(" ", report.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));

        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        Assert.True(caps.GetProperty("canMove").GetBoolean());
        Assert.False(caps.GetProperty("moveUnchecked").GetBoolean());
        Assert.False(caps.GetProperty("canReportPosition").GetBoolean());
        Assert.Contains("picture moved", caps.GetProperty("reasons").GetProperty("canReportPosition").GetString(), StringComparison.Ordinal);
        Assert.Contains("short timed turns", notes, StringComparison.Ordinal);
        Assert.Equal("pulses", caps.GetProperty("steps").GetProperty("route").GetString());
    }

    [Fact]
    public async Task The_self_test_on_a_frozen_position_camera_with_no_picture_never_says_it_did_not_move_nor_that_it_moved()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { FrozenPosition = true });

        using HttpResponseMessage tested = await rig.Client.PostAsJsonAsync(Base + "self-test", new { consent = true });
        JsonElement caps = (await JsonAsync(tested)).GetProperty("capabilities");

        // Nothing confirmed the move (2026-12-08): not counted as moving, and said as not confirmed, with how to check it.
        Assert.False(caps.GetProperty("canMove").GetBoolean());
        Assert.True(caps.GetProperty("moveUnchecked").GetBoolean());
        Assert.True(caps.GetProperty("notSeenToMove").GetBoolean());
        string why = caps.GetProperty("reasons").GetProperty("canMove").GetString()!;
        Assert.Contains("could not confirm", why, StringComparison.Ordinal);
        Assert.Contains("turn on detection", why, StringComparison.Ordinal);
        Assert.DoesNotContain("did not move", why, StringComparison.Ordinal);

        // Not seen to move: nothing that turns it is offered, and it is not a camera Bullseye lost.
        Assert.False(caps.GetProperty("offer").GetProperty("move").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("follow").GetBoolean());
        Assert.False(caps.GetProperty("noWayHome").GetBoolean());
    }
}
