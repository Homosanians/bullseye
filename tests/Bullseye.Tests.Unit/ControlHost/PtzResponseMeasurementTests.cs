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
using Bullseye.Tests.Unit.Control;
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

    /// <summary>
    /// The ONVIF calls that reached the camera, by name, in order, over every session the box opened to it; the calls named in <paramref name="refused"/> are
    /// refused, and the next call named there as <c>drop:</c> and its name is lost on the way (the camera unreachable for it).
    /// </summary>
    private sealed class Tape(ConcurrentQueue<string> calls, ConcurrentDictionary<string, byte> refused, ConcurrentDictionary<string, TaskCompletionSource> held,
        HttpMessageHandler inner) : DelegatingHandler(inner)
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
                if (call == "AbsoluteMove")
                {
                    // The zoom an absolute move sends, as a call of its own ("zoom:0.4", or "zoom:none" for a move that leaves the zoom as it is).
                    System.Text.RegularExpressions.Match zoom = System.Text.RegularExpressions.Regex.Match(body, "<Zoom [^>]*x=\"([^\"]+)\"");
                    calls.Enqueue("zoom:" + (zoom.Success ? zoom.Groups[1].Value : "none"));
                }

                // A call held by the test ("AbsoluteMove#2", the second one) waits, sent, until the test lets it go or its sender gives up.
                if (held.TryGetValue($"{call}#{calls.Count(seen => seen == call)}", out TaskCompletionSource? hold))
                {
                    await hold.Task.WaitAsync(cancellationToken);
                }

                if (refused.TryRemove("drop:" + call, out _))
                {
                    throw new HttpRequestException("The test dropped the call.");
                }

                if (refused.ContainsKey(call))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(Refusal, System.Text.Encoding.UTF8, "application/soap+xml") };
                }
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record Rig(ControlHostFixture Host, OnvifResponder Responder, ConcurrentQueue<string> Calls, ConcurrentDictionary<string, byte> Refused,
        ConcurrentDictionary<string, TaskCompletionSource> Held) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public PtzResponse? Stored => Host.Services.GetRequiredService<PtzStore>().Capabilities("gate")?.Response;

        public ValueTask DisposeAsync()
        {
            foreach (TaskCompletionSource hold in Held.Values)
            {
                hold.TrySetResult();
            }

            return Host.DisposeAsync();
        }

        /// <summary>Holds the <paramref name="nth"/> <paramref name="call"/> once it is sent, until the rig is disposed or its sender gives up.</summary>
        public void Hold(string call, int nth) => Held[$"{call}#{nth}"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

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

    /// <summary>
    /// A host with the camera. With <paramref name="timed"/>, for the tests that read what was measured, the camera turns on a clock of its
    /// own that moves only as far as the measurement waits (<see cref="PtzOptions.Pause"/>), and the measurement reads that clock: what it
    /// measures is what the camera did, however busy the machine is. The others keep the wall clock, as their requests, presses and expiries
    /// meet a measurement that is under way.
    /// </summary>
    private static async Task<Rig> RigAsync(SimulatedCamera camera, bool calibrated, bool timed = false)
    {
        Bullseye.Tests.Unit.Media.ManualTimeProvider? cameraClock = timed ? new(DateTimeOffset.UtcNow) : null;
        var responder = new OnvifResponder(camera, cameraClock ?? TimeProvider.System)
        {
            // The host runs on a fake clock the tests jump by minutes; the camera reads the real one, so it takes any login time.
            LoginWindow = TimeSpan.FromDays(3650),
        };
        var calls = new ConcurrentQueue<string>();
        var refused = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var held = new ConcurrentDictionary<string, TaskCompletionSource>(StringComparer.Ordinal);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new Tape(calls, refused, held, new SimulatedCameraHandler(responder)));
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
                ResponseFocusWait = TimeSpan.Zero,
                ResponsePictureLag = TimeSpan.FromMilliseconds(5),
                Clock = cameraClock ?? TimeProvider.System,
                Pause = cameraClock is null
                    ? (span, token) => Task.Delay(span, TimeProvider.System, token)
                    : (span, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        cameraClock.Advance(span);
                        return Task.CompletedTask;
                    },
            });
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", camera.Manufacturer, camera.Model, "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        var rig = new Rig(host, responder, calls, refused, held);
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
        await using Rig rig = await RigAsync(Camera(), calibrated: false, timed: true);

        JsonElement measured = await MeasureAsync(rig);

        int delay = measured.GetProperty("stepDelayMs").GetInt32();
        Assert.InRange(delay, StartDelay.TotalMilliseconds - 100, StartDelay.TotalMilliseconds + 100);
        Assert.Equal(delay, rig.Stored!.StepDelay!.Value.TotalMilliseconds, 0);
    }

    [Fact]
    public async Task Step_time_matches_the_simulated_move_time()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: false, timed: true);

        JsonElement measured = await MeasureAsync(rig);

        // The step time is the delay and the travel together, as the controller waits for it.
        double expected = (StartDelay + MoveTime).TotalMilliseconds;
        Assert.InRange(measured.GetProperty("stepTimeMs").GetInt32(), expected - 100, expected + 150);
    }

    [Fact]
    public async Task Speed_steps_are_fitted_from_the_camera_one_axis_at_a_time()
    {
        await using Rig rig = await RigAsync(Camera(), calibrated: true, timed: true);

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

        // All measured but the zoom curve: the rig has no live picture.
        Assert.Equal([PtzResponseGaps.ZoomCurve], measured.GetProperty("missing").EnumerateObject().Select(gap => gap.Name));
        Assert.Contains("live picture was not available", measured.GetProperty("missing").GetProperty(PtzResponseGaps.ZoomCurve).GetString(), StringComparison.Ordinal);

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
        await using Rig rig = await RigAsync(Camera(), calibrated: true, timed: true);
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
        await using Rig rig = await RigAsync(Camera(), calibrated: false, timed: true);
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
        // The second absolute move is the one back, after the measurement was kept: it is held, so the time runs out while it is under way
        // however long the test takes to see it sent.
        rig.Hold("AbsoluteMove", 2);
        Task<JsonElement> measuring = MeasureAsync(rig);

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

    /// <summary>
    /// The zoom curve's rig: a quick camera (no start delay, short moves), no wait for focus, and a live picture of a textured scene seen from where the
    /// simulated head points, <paramref name="narrowing"/> times narrower at its zoom; <paramref name="spoil"/>, when given, makes the picture of a call (the
    /// head and how many pictures came before) something else. The widest picture spans a quarter of the pan range of 2 (0.5 units, as the calibration says):
    /// 128 pixels of the 64-wide picture a unit of pan. Frames are stamped on the box's clock, a millisecond apart.
    /// </summary>
    private static async Task<Rig> CurveRigAsync(Func<double, double> narrowing, Func<SimulatedPosition, int, PictureSample?>? spoil = null, SimulatedPtz? ptz = null)
    {
        Rig rig = await RigAsync(Camera(ptz ?? new SimulatedPtz { MoveTime = TimeSpan.FromMilliseconds(60), NoDiagonalMoves = true }), calibrated: true);
        FakeAiHost ai = (FakeAiHost)rig.Host.Services.GetRequiredService<Bullseye.Control.Host.Analysis.IAiHost>();
        int calls = 0;
        ai.Picture = _ =>
        {
            SimulatedPosition head = rig.Responder.PtzHead ?? default;
            int call = Interlocked.Increment(ref calls);
            DateTimeOffset at = rig.Host.Time.GetUtcNow() + TimeSpan.FromMilliseconds(call);
            PictureSample picture = spoil?.Invoke(head, call) ?? SyntheticScene.Picture(head.Pan * 128, -head.Tilt * 128, narrowing(head.Zoom));
            return picture with { At = at };
        };
        return rig;
    }

    [Theory]
    [InlineData(2.0)]
    [InlineData(29.0)]
    public async Task The_zoom_curve_is_measured_from_the_live_picture(double gain)
    {
        // A 3× camera (1 + 2z) and a 30× one (1 + 29z): the second's steps are sized down level by level, its first zoomed one taken again smaller.
        await using Rig rig = await CurveRigAsync(zoom => 1 + (gain * zoom));

        JsonElement measured = await MeasureAsync(rig);

        IReadOnlyList<NarrowingPoint> points = rig.Stored!.ZoomNarrowing;
        Assert.False(measured.GetProperty("missing").TryGetProperty(PtzResponseGaps.ZoomCurve, out JsonElement gap), gap.ToString());
        Assert.Equal([0, 0.25, 0.5, 0.75, 1], points.Select(point => Math.Round(point.Level, 2)));
        foreach (NarrowingPoint point in points)
        {
            double real = 1 + (gain * point.Level);
            Assert.InRange(point.Times, real * 0.93, real * 1.07);
        }

        Assert.InRange(measured.GetProperty("zoomNarrowsUpTo").GetDouble(), (1 + gain) * 0.93, (1 + gain) * 1.07);
    }

    [Fact]
    public async Task A_blank_scene_leaves_the_curve_unmeasured_says_why_and_puts_the_zoom_back()
    {
        await using Rig rig = await CurveRigAsync(zoom => 1 + (2 * zoom), (_, _) => SyntheticScene.Flat());
        await MoveHeadAsync(rig.Responder, 0.1, 0.05, 0.3);

        JsonElement measured = await MeasureAsync(rig);

        Assert.Empty(rig.Stored!.ZoomNarrowing);
        Assert.Contains("did not line up", measured.GetProperty("missing").GetProperty(PtzResponseGaps.ZoomCurve).GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, measured.GetProperty("zoomNarrowsUpTo").ValueKind);
        PtzStatus after = await StatusAsync(rig.Responder);
        Assert.Equal(0.3, after.Position!.Value.Zoom!.Value, 2);
        Assert.Equal(0.1, after.Position.Value.Pan!.Value, 2);
    }

    [Fact]
    public async Task A_level_that_fails_is_left_out_and_the_rest_kept()
    {
        // Past half the zoom the scene goes blank (the camera zooms into a wall): those levels are said to be missing, the others kept.
        await using Rig rig = await CurveRigAsync(zoom => 1 + (2 * zoom), (head, _) => head.Zoom > 0.6 ? SyntheticScene.Flat() : null);

        JsonElement measured = await MeasureAsync(rig);

        Assert.Equal([0, 0.25, 0.5], rig.Stored!.ZoomNarrowing.Select(point => Math.Round(point.Level, 2)));
        string missing = measured.GetProperty("missing").GetProperty(PtzResponseGaps.ZoomCurve).GetString()!;
        Assert.Contains("At 75% zoom", missing, StringComparison.Ordinal);
        Assert.Contains("At 100% zoom", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("·", missing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_inflated_level_is_left_out_and_does_not_lift_the_levels_above_it()
    {
        // At a quarter of the zoom something in the scene moves with every turn (a car passing): both takes read three times the true narrowing.
        await using Rig rig = await CurveRigAsync(zoom => Math.Abs(zoom - 0.25) < 0.05 ? 3 * (1 + (2 * zoom)) : 1 + (2 * zoom));

        JsonElement measured = await MeasureAsync(rig);

        IReadOnlyList<NarrowingPoint> points = rig.Stored!.ZoomNarrowing;
        Assert.Equal([0, 0.5, 0.75, 1], points.Select(point => Math.Round(point.Level, 2)));
        foreach (NarrowingPoint point in points)
        {
            Assert.InRange(point.Times, (1 + (2 * point.Level)) * 0.93, (1 + (2 * point.Level)) * 1.07);
        }

        Assert.Contains("At 25% zoom", measured.GetProperty("missing").GetProperty(PtzResponseGaps.ZoomCurve).GetString(), StringComparison.Ordinal);
    }

    /// <summary>A scene that drifts a few pixels with every picture at <paramref name="near"/> of the zoom: two takes there disagree.</summary>
    private static Func<SimulatedPosition, int, PictureSample?> Drifting(double near) =>
        (head, call) => Math.Abs(head.Zoom - near) < 0.05
            ? SyntheticScene.Picture((head.Pan * 128) - (call * 4 / (1 + (2 * head.Zoom))), -head.Tilt * 128, 1 + (2 * head.Zoom))
            : null;

    [Fact]
    public async Task Two_takes_that_disagree_fail_their_level()
    {
        await using Rig rig = await CurveRigAsync(zoom => 1 + (2 * zoom), Drifting(0.5));

        JsonElement measured = await MeasureAsync(rig);

        Assert.Equal([0, 0.25, 0.75, 1], rig.Stored!.ZoomNarrowing.Select(point => Math.Round(point.Level, 2)));
        string missing = measured.GetProperty("missing").GetProperty(PtzResponseGaps.ZoomCurve).GetString()!;
        Assert.Contains("At 50% zoom", missing, StringComparison.Ordinal);
        Assert.Contains("did not agree", missing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_widest_level_whose_takes_disagree_leaves_no_curve_and_the_guess()
    {
        await using Rig rig = await CurveRigAsync(zoom => 1 + (2 * zoom), Drifting(0));

        JsonElement measured = await MeasureAsync(rig);

        Assert.Empty(rig.Stored!.ZoomNarrowing);
        Assert.Same(NarrowingCurve.Guess, NarrowingCurve.For(rig.Stored));
        Assert.Contains("did not agree", measured.GetProperty("missing").GetProperty(PtzResponseGaps.ZoomCurve).GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stored_curve_with_a_calibration_says_to_calibrate_again_if_it_was_calibrated_zoomed_in()
    {
        await using Rig rig = await CurveRigAsync(zoom => 1 + (2 * zoom));

        JsonElement measured = await MeasureAsync(rig);

        Assert.Equal(
            "If the camera was calibrated while zoomed in, calibrate it again.",
            measured.GetProperty("missing").GetProperty(PtzResponseGaps.Recalibrate).GetString());
    }

    [Fact]
    public async Task A_camera_that_does_not_say_how_far_it_is_zoomed_is_never_zoomed_and_says_why()
    {
        await using Rig rig = await CurveRigAsync(zoom => 1 + (2 * zoom), ptz: new SimulatedPtz { MoveTime = TimeSpan.FromMilliseconds(60), NoDiagonalMoves = true, ReportsZoom = false });
        await MoveHeadAsync(rig.Responder, 0.1, 0.05, 0.3);
        double least = 1;
        double most = 0;
        using var watching = new CancellationTokenSource();
        Task watch = Task.Run(async () =>
        {
            while (!watching.IsCancellationRequested)
            {
                double zoom = rig.Responder.PtzHead?.Zoom ?? 0;
                least = Math.Min(least, zoom);
                most = Math.Max(most, zoom);
                await Task.Delay(2);
            }
        });

        JsonElement measured = await MeasureAsync(rig);
        await watching.CancelAsync();
        await watch;

        Assert.Equal(0.3, least, 3);
        Assert.Equal(0.3, most, 3);
        Assert.Contains("does not say how far it is zoomed", measured.GetProperty("missing").GetProperty(PtzResponseGaps.ZoomCurve).GetString(), StringComparison.Ordinal);
        Assert.Empty(rig.Stored!.ZoomNarrowing);
    }

    [Fact]
    public async Task The_zoom_curve_ends_by_zooming_back_to_where_the_camera_began()
    {
        await using Rig rig = await CurveRigAsync(zoom => 1 + (2 * zoom));
        await MoveHeadAsync(rig.Responder, 0.1, 0.05, 0.4);

        await MeasureAsync(rig);

        // The last two absolute moves: the curve's zoom back, then the measurement's turn back, both to the zoom it began at. The one before them is the
        // curve's last turn back on pan, fully zoomed in, which leaves the zoom as it is.
        string[] zooms = [.. rig.Calls.Where(call => call.StartsWith("zoom:", StringComparison.Ordinal))];
        Assert.Equal(["zoom:none", "zoom:0.4", "zoom:0.4"], zooms[^3..]);
    }

    [Fact]
    public async Task A_measurement_that_fails_during_the_zoom_curve_puts_the_camera_back()
    {
        int pictures = 0;
        await using Rig rig = await CurveRigAsync(zoom => 1 + (2 * zoom), (_, call) =>
        {
            Volatile.Write(ref pictures, call);
            return null;
        });
        await MoveHeadAsync(rig.Responder, -0.2, 0.1, 0.4);
        Task<JsonElement> measuring = MeasureAsync(rig, HttpStatusCode.UnprocessableEntity);

        // Well into the curve (its probe and a few frames), the camera does not answer a move: the measurement fails, nothing is kept, and the camera goes
        // back, zoom and all.
        for (int i = 0; i < 2000 && Volatile.Read(ref pictures) < 4; i++)
        {
            await Task.Delay(5);
        }

        rig.Refused.TryAdd("drop:AbsoluteMove", 0);
        await measuring.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(rig.Stored);
        PtzStatus after = await StatusAsync(rig.Responder);
        Assert.Equal(-0.2, after.Position!.Value.Pan!.Value, 2);
        Assert.Equal(0.1, after.Position.Value.Tilt!.Value, 2);
        Assert.Equal(0.4, after.Position.Value.Zoom!.Value, 2);
    }

    /// <summary>Points the simulated head somewhere before a measurement, as a person would have left it.</summary>
    private static async Task MoveHeadAsync(OnvifResponder responder, double pan, double tilt, double zoom)
    {
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), new Uri("http://192.0.2.10:8581/onvif/device_service"), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", "sim-password");
        using OnvifPtz ptz = (await client.OpenPtzAsync("main", CancellationToken.None))!;
        await ptz.AbsoluteMoveAsync(new PtzPosition(pan, tilt, zoom), CancellationToken.None);
        await StatusAsync(responder);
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
