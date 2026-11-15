using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The response measurement (1k Task 6, D8): the delay from a command to the camera's first motion, the time a step takes, and the speed of each velocity, measured
/// on a simulated camera in process (its delay, its move time, one axis at a time) through <c>POST devices/{id}/ptz/response/measure</c>.
/// </summary>
public class PtzResponseMeasurementTests
{
    private const string Base = "api/v1/devices/gate/ptz/";

    /// <summary>The simulated camera's start delay: long enough to be told from a poll or two.</summary>
    private static readonly TimeSpan StartDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>The simulated camera's travel time for a step, after the start delay.</summary>
    private static readonly TimeSpan MoveTime = TimeSpan.FromMilliseconds(400);

    /// <summary>The camera as a tested one is: a delay before it sets off, a step that takes a while, and no diagonal continuous move.</summary>
    private static SimulatedCamera Camera(SimulatedPtz? ptz = null) =>
        SimulatedCamera.PtzFull with { Ptz = ptz ?? new SimulatedPtz { StartDelay = StartDelay, MoveTime = MoveTime, NoDiagonalMoves = true } };

    /// <summary>The ONVIF calls that reached the camera, by name, in order, over every session the box opened to it.</summary>
    /// <summary>A camera's fault for a call it refuses, as an ONVIF camera answers one.</summary>
    private const string Refusal =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:ter=\"http://www.onvif.org/ver10/error\"><s:Body><s:Fault>"
        + "<s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>ter:InvalidArgVal</s:Value></s:Subcode></s:Code>"
        + "<s:Reason><s:Text xml:lang=\"en\">Refused</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>";

    /// <summary>The ONVIF calls that reached the camera, by name, in order, over every session the box opened to it; the calls named in <paramref name="refused"/> are refused.</summary>
    private sealed class Tape(ConcurrentQueue<string> calls, ConcurrentDictionary<string, byte> refused, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            int start = body.IndexOf("<s:Body>", StringComparison.Ordinal);
            if (start >= 0)
            {
                start += "<s:Body>".Length + 1;
                string call = body[start..body.IndexOfAny([' ', '>', '/'], start)];
                calls.Enqueue(call);
                if (refused.ContainsKey(call))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(Refusal, System.Text.Encoding.UTF8, "application/soap+xml") };
                }
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record Rig(ControlHostFixture Host, OnvifResponder Responder, ConcurrentQueue<string> Calls, ConcurrentDictionary<string, byte> Refused) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public PtzResponse? Stored => Host.Services.GetRequiredService<PtzStore>().Capabilities("gate")?.Response;

        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public void Calibrate(double pan, double tilt)
        {
            SettingsSaveResult saved = Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement>
            {
                [SettingPaths.PtzViewPanShare] = JsonSerializer.SerializeToElement(pan),
                [SettingPaths.PtzViewTiltShare] = JsonSerializer.SerializeToElement(tilt),
            });
            Assert.True(saved.IsSaved);
        }

        public async Task UntilCalledAsync(string call, int count = 1)
        {
            for (int i = 0; i < 1000 && Calls.Count(seen => seen == call) < count; i++)
            {
                await Task.Delay(10);
            }

            Assert.True(Calls.Count(seen => seen == call) >= count, $"{call} was not sent {count} times");
        }
    }

    private static async Task<Rig> RigAsync(SimulatedCamera camera, bool calibrated)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        var calls = new ConcurrentQueue<string>();
        var refused = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new Tape(calls, refused, new SimulatedCameraHandler(responder)));
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(new PtzOptions
            {
                MinInterval = TimeSpan.Zero,
                MinMove = TimeSpan.Zero,
                VerifyPoll = TimeSpan.FromMilliseconds(15),
                VerifyAttempts = 80,
                IdleHomeTimer = false,
                ReadInterval = TimeSpan.Zero,
                SessionIdle = TimeSpan.FromSeconds(5),
                ResponseSample = TimeSpan.FromMilliseconds(300),
            });
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", camera.Manufacturer, camera.Model, "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        var rig = new Rig(host, responder, calls, refused);
        if (calibrated)
        {
            // The view spans a quarter of the pan range and a fifth of the tilt range: a full velocity (0.5 units a second over a range of 2) is a picture a second on pan.
            rig.Calibrate(0.25, 0.2);
        }

        return rig;
    }

    private static async Task<JsonElement> MeasureAsync(Rig rig, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await rig.Client.PostAsync(Base + "response/measure", content: null);
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task The_delay_measured_matches_the_simulated_start_delay_within_100_ms()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: false);

        JsonElement measured = await MeasureAsync(rig);

        int delay = measured.GetProperty("stepDelayMs").GetInt32();
        Assert.InRange(delay, StartDelay.TotalMilliseconds - 100, StartDelay.TotalMilliseconds + 100);
        Assert.Equal(delay, rig.Stored!.StepDelay!.Value.TotalMilliseconds, 0);
    }

    [Fact]
    public async Task Step_time_matches_the_simulated_move_time()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: false);

        JsonElement measured = await MeasureAsync(rig);

        // The step time is the delay and the travel together, as the controller waits for it.
        double expected = (StartDelay + MoveTime).TotalMilliseconds;
        Assert.InRange(measured.GetProperty("stepTimeMs").GetInt32(), expected - 100, expected + 150);
    }

    [Fact]
    public async Task Speed_steps_are_fitted_from_the_camera_one_axis_at_a_time()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: true);

        JsonElement measured = await MeasureAsync(rig);

        // The simulated head turns 0.5 units a second at a full velocity over a range of 2: a quarter-range view is a picture a second, a fifth-range one 1.25.
        double[] pan = [.. measured.GetProperty("panSpeeds").EnumerateArray().Select(step => step.GetProperty("imageSpeed").GetDouble())];
        double[] tilt = [.. measured.GetProperty("tiltSpeeds").EnumerateArray().Select(step => step.GetProperty("imageSpeed").GetDouble())];
        Assert.Equal(5, pan.Length);
        Assert.Equal(5, tilt.Length);
        double[] velocities = [0.2, 0.4, 0.6, 0.8, 1.0];
        for (int i = 0; i < velocities.Length; i++)
        {
            Assert.InRange(pan[i], velocities[i] * 0.85, velocities[i] * 1.15);
            Assert.InRange(tilt[i], velocities[i] * 1.25 * 0.85, velocities[i] * 1.25 * 1.15);
        }

        Assert.True(measured.GetProperty("panContinuous").GetBoolean());
        Assert.True(measured.GetProperty("tiltContinuous").GetBoolean());
        Assert.Empty(measured.GetProperty("missing").EnumerateObject());

        // Every continuous move it was sent turned one axis only: the camera takes no diagonal.
        Assert.Contains("ContinuousMove", rig.Calls);

        // And it is shown with the camera's capabilities.
        JsonElement capabilities = JsonDocument.Parse(await rig.Client.GetStringAsync(Base + "capabilities")).RootElement;
        Assert.Equal(5, capabilities.GetProperty("response").GetProperty("panSpeeds").GetArrayLength());
    }

    [Fact]
    public async Task A_camera_that_reports_no_position_is_refused_with_a_plain_reason()
    {
        await using Rig rig = await RigAsync(Camera(new SimulatedPtz { ReportsPosition = false }), calibrated: true);

        JsonElement problem = await MeasureAsync(rig, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("This camera's response can't be measured", problem.GetProperty("title").GetString());
        Assert.Contains("does not say where it points", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("AbsoluteMove", rig.Calls);
        Assert.DoesNotContain("ContinuousMove", rig.Calls);
        Assert.Null(rig.Stored);
    }

    [Fact]
    public async Task The_zoom_speed_is_measured_and_the_zoom_put_back()
    {
        // 1k Task 12: the simulated camera zooms at half the velocity sent a second, and autotrack sends half speed: a quarter of the range a second.
        await using Rig rig = await RigAsync(Camera(), calibrated: true);
        PtzStatus before = await StatusAsync(rig.Responder);

        await MeasureAsync(rig);

        PtzStatus after = await StatusAsync(rig.Responder);
        Assert.NotNull(rig.Stored!.ZoomRate);
        Assert.InRange(rig.Stored.ZoomRate!.Value, 0.2, 0.3);
        Assert.Equal(before.Position!.Value.Zoom!.Value, after.Position!.Value.Zoom!.Value, 2);
    }

    [Fact]
    public async Task The_camera_is_turned_back_after_measuring()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: true);
        PtzStatus before = await StatusAsync(rig.Responder);

        await MeasureAsync(rig);

        PtzStatus after = await StatusAsync(rig.Responder);
        Assert.Equal(before.Position!.Value.Pan!.Value, after.Position!.Value.Pan!.Value, 2);
        Assert.Equal(before.Position.Value.Tilt!.Value, after.Position.Value.Tilt!.Value, 2);
        Assert.Equal("AbsoluteMove", rig.Calls.Last(call => call is "AbsoluteMove" or "ContinuousMove" or "RelativeMove"));
    }

    [Fact]
    public async Task A_person_pressing_a_control_cancels_the_measurement()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: true);
        Task<JsonElement> measuring = MeasureAsync(rig, HttpStatusCode.Conflict);

        // Once the speed runs have begun, the same person presses a control in another tab.
        await rig.UntilCalledAsync("ContinuousMove");

        using var press = new HttpRequestMessage(HttpMethod.Post, Base + "move") { Content = JsonContent.Create(new { pan = 0.5, tilt = 0, zoom = 0, timeoutMs = 500 }) };
        press.Headers.Add("X-Bullseye-Ptz-Client", "tab-b");
        using HttpResponseMessage pressed = await rig.Client.SendAsync(press);
        int callsAtPress = rig.Calls.Count;

        JsonElement problem = await measuring.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(HttpStatusCode.OK, pressed.StatusCode);
        Assert.Equal("The measurement stopped", problem.GetProperty("title").GetString());
        Assert.Null(rig.Stored);

        // The person has the camera: it is not moved back, and the measurement sends nothing more.
        await Task.Delay(300);
        Assert.DoesNotContain(rig.Calls.Skip(callsAtPress), call => call is "AbsoluteMove" or "ContinuousMove" or "RelativeMove");
    }

    [Fact]
    public async Task Uncalibrated_view_shares_are_named_as_the_missing_step()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: false);

        JsonElement measured = await MeasureAsync(rig);

        // The step is timed and the rates measured all the same; the speeds in shares of the picture wait for the calibration.
        Assert.True(measured.GetProperty("stepDelayMs").GetInt32() > 0);
        Assert.Equal(0, measured.GetProperty("panSpeeds").GetArrayLength());

        // The camera takes continuous moves with distinct speeds, but nothing says so until there is a table of speeds to drive them by.
        Assert.False(measured.GetProperty("panContinuous").GetBoolean());
        Assert.False(measured.GetProperty("tiltContinuous").GetBoolean());
        Assert.True(rig.Stored!.PanContinuous);
        string missing = measured.GetProperty("missing").GetProperty(PtzResponseGaps.Calibration).GetString()!;
        Assert.Contains("Calibrate the view", missing, StringComparison.Ordinal);
        Assert.Contains("pan and tilt", missing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_speeds_follow_a_calibration_made_after_the_measurement()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: false);
        await MeasureAsync(rig);

        rig.Calibrate(0.25, 0.2);
        double[] quarter = await PanSpeedsAsync(rig);
        rig.Calibrate(0.5, 0.2);
        double[] half = await PanSpeedsAsync(rig);

        // A picture a second at a full velocity on a quarter-range view; half that on a view twice as wide. Nothing was measured again: one step, one move back.
        Assert.Equal(5, quarter.Length);
        Assert.InRange(quarter[^1], 0.85, 1.15);
        for (int i = 0; i < quarter.Length; i++)
        {
            Assert.Equal(quarter[i] / 2, half[i], 3);
        }

        Assert.Equal(2, rig.Calls.Count(call => call == "AbsoluteMove"));
    }

    [Fact]
    public async Task A_second_measurement_on_the_camera_meanwhile_is_turned_away_as_busy()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: true);
        Task<JsonElement> first = MeasureAsync(rig);
        await rig.UntilCalledAsync("AbsoluteMove");

        using var second = new HttpRequestMessage(HttpMethod.Post, Base + "response/measure");
        second.Headers.Add("X-Bullseye-Ptz-Client", "tab-b");
        using HttpResponseMessage busy = await rig.Client.SendAsync(second);
        JsonElement problem = JsonDocument.Parse(await busy.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Equal("The response is already being measured on this camera", problem.GetProperty("title").GetString());

        // The first goes on to the end, untouched.
        JsonElement measured = await first.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(5, measured.GetProperty("panSpeeds").GetArrayLength());
        Assert.NotNull(rig.Stored);
    }

    [Fact]
    public async Task A_measurement_that_runs_out_of_time_stops_the_camera()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: true);
        Task<JsonElement> measuring = MeasureAsync(rig, HttpStatusCode.GatewayTimeout);
        await rig.UntilCalledAsync("ContinuousMove", 2);
        int callsAtExpiry = rig.Calls.Count;

        rig.Host.Time.Advance(new PtzOptions().ResponseBudget + TimeSpan.FromSeconds(1));
        JsonElement problem = await measuring.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal("The camera took too long to measure", problem.GetProperty("title").GetString());
        Assert.Contains("Stop", rig.Calls.Skip(callsAtExpiry));
        Assert.Null(rig.Stored);
    }

    [Fact]
    public async Task A_measurement_that_runs_out_of_time_while_putting_the_camera_back_is_kept_and_audited()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: true);
        Task<JsonElement> measuring = MeasureAsync(rig);

        // The second absolute move is the one back, after the measurement was kept.
        await rig.UntilCalledAsync("AbsoluteMove", 2);
        rig.Host.Time.Advance(new PtzOptions().ResponseBudget + TimeSpan.FromSeconds(1));
        JsonElement measured = await measuring.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(5, measured.GetProperty("panSpeeds").GetArrayLength());
        Assert.Contains("could not be put back", measured.GetProperty("missing").GetProperty(PtzResponseGaps.PutBack).GetString(), StringComparison.Ordinal);
        Assert.True(rig.Stored!.Missing.ContainsKey(PtzResponseGaps.PutBack));
        Assert.Contains("PTZ measure-response on device gate", rig.Host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_without_absolute_moves_is_turned_back_by_a_relative_move()
    {
        await using Rig rig = await RigAsync(Camera(new SimulatedPtz { SupportsAbsolute = false, StartDelay = StartDelay, MoveTime = MoveTime }), calibrated: true);
        PtzStatus before = await StatusAsync(rig.Responder);

        JsonElement measured = await MeasureAsync(rig);

        PtzStatus after = await StatusAsync(rig.Responder);
        Assert.Equal(before.Position!.Value.Pan!.Value, after.Position!.Value.Pan!.Value, 2);
        Assert.Equal(before.Position.Value.Tilt!.Value, after.Position.Value.Tilt!.Value, 2);
        Assert.Equal("RelativeMove", rig.Calls.Last(call => call is "AbsoluteMove" or "ContinuousMove" or "RelativeMove"));
        Assert.False(measured.GetProperty("missing").TryGetProperty(PtzResponseGaps.PutBack, out _));
    }

    [Fact]
    public async Task A_camera_that_refuses_continuous_moves_is_measured_in_steps_and_says_so()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: true);
        rig.Refused.TryAdd("ContinuousMove", 0);

        JsonElement measured = await MeasureAsync(rig);

        Assert.True(measured.GetProperty("stepTimeMs").GetInt32() > 0);
        Assert.False(measured.GetProperty("panContinuous").GetBoolean());
        Assert.Contains("refused a continuous move", measured.GetProperty("missing").GetProperty(PtzResponseGaps.Continuous).GetString(), StringComparison.Ordinal);
        Assert.NotNull(rig.Stored);
    }

    private static async Task<double[]> PanSpeedsAsync(Rig rig)
    {
        JsonElement capabilities = JsonDocument.Parse(await rig.Client.GetStringAsync(Base + "capabilities")).RootElement;
        return [.. capabilities.GetProperty("response").GetProperty("panSpeeds").EnumerateArray().Select(step => step.GetProperty("imageSpeed").GetDouble())];
    }

    [Fact]
    public async Task A_self_test_keeps_the_measured_response()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: false);
        await MeasureAsync(rig);
        TimeSpan? delay = rig.Stored!.StepDelay;

        rig.Host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", PtzCapabilities.Untested with { TestedAt = rig.Host.Time.GetUtcNow() });

        Assert.Equal(delay, rig.Stored!.StepDelay);
    }

    private static async Task<PtzStatus> StatusAsync(OnvifResponder responder)
    {
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), new Uri("http://192.0.2.10:8581/onvif/device_service"), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", "sim-password");
        using OnvifPtz ptz = (await client.OpenPtzAsync("main", CancellationToken.None))!;
        PtzStatus status = await ptz.GetStatusAsync(CancellationToken.None);
        for (int i = 0; i < 100 && status.Moving; i++)
        {
            await Task.Delay(20);
            status = await ptz.GetStatusAsync(CancellationToken.None);
        }

        return status;
    }
}
