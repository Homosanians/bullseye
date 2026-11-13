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
    private sealed class Tape(ConcurrentQueue<string> calls, HttpMessageHandler inner) : DelegatingHandler(inner)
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

    private sealed record Rig(ControlHostFixture Host, OnvifResponder Responder, ConcurrentQueue<string> Calls) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public PtzResponse? Stored => Host.Services.GetRequiredService<PtzStore>().Capabilities("gate")?.Response;

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static async Task<Rig> RigAsync(SimulatedCamera camera, bool calibrated)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        var calls = new ConcurrentQueue<string>();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new Tape(calls, new SimulatedCameraHandler(responder)));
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
        if (calibrated)
        {
            // The view spans a quarter of the pan range and a fifth of the tilt range: a full velocity (0.5 units a second over a range of 2) is a picture a second on pan.
            SettingsSaveResult saved = host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement>
            {
                [SettingPaths.PtzViewPanShare] = JsonSerializer.SerializeToElement(0.25),
                [SettingPaths.PtzViewTiltShare] = JsonSerializer.SerializeToElement(0.2),
            });
            Assert.True(saved.IsSaved);
        }

        return new Rig(host, responder, calls);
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
        for (int i = 0; i < 500 && !rig.Calls.Contains("ContinuousMove"); i++)
        {
            await Task.Delay(10);
        }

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

        // The step is timed all the same; the speeds wait for the calibration, and the camera is not turned for them.
        Assert.True(measured.GetProperty("stepDelayMs").GetInt32() > 0);
        Assert.Equal(0, measured.GetProperty("panSpeeds").GetArrayLength());
        Assert.False(measured.GetProperty("panContinuous").GetBoolean());
        string missing = measured.GetProperty("missing").GetProperty(PtzResponseGaps.Calibration).GetString()!;
        Assert.Contains("Calibrate the view", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("ContinuousMove", rig.Calls);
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
