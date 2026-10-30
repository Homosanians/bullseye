using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The PTZ view calibration through the API: start, a step on one axis, a click where the old middle of the picture went, end; and a click to
/// move in the absolute mode then aims by the share kept.
/// </summary>
public class PtzCalibrationApiTests
{
    private const string Base = "api/v1/devices/gate/ptz/";

    /// <summary>The simulated camera's absolute pan and tilt range.</summary>
    private static readonly PtzSpan Range = new(-1, 1);

    private sealed record Rig(ControlHostFixture Host, OnvifResponder Responder) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public SettingsStore Settings => Host.Services.GetRequiredService<SettingsStore>();

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static PtzOptions Fast(TimeSpan? calibrationLease = null) => new()
    {
        MinInterval = TimeSpan.Zero,
        MinMove = TimeSpan.Zero,
        DirectionGap = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,
        // Longer than a manual lease, so that a session whose lease ran out is not yet forgotten.
        SessionIdle = TimeSpan.FromMinutes(1),
        CalibrationLease = calibrationLease ?? new PtzOptions().CalibrationLease,
    };

    private static async Task<Rig> RigAsync(SimulatedCamera camera, PtzOptions? options = null)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new SimulatedCameraHandler(responder));
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(options ?? Fast());
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", camera.Manufacturer, camera.Model, "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        return new Rig(host, responder);
    }

    private static async Task<JsonElement> PostAsync(Rig rig, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await rig.Client.PostAsync(Base + path, JsonContent.Create(body ?? new { }));
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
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

    private static void LoseLease(Rig rig)
    {
        PtzLeases leases = rig.Host.Services.GetRequiredService<PtzLeases>();
        leases.Release("gate", leases.Current("gate")!.Holder);
    }

    private static void SetCamera(Rig rig, string path, string json) =>
        rig.Settings.UpdateCamera("gate", new Dictionary<string, JsonElement> { [path] = JsonDocument.Parse(json).RootElement });

    [Fact]
    public async Task A_pan_step_turns_the_camera_from_the_start_on_pan_only_by_the_amount_the_geometry_gives()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);

        JsonElement started = await PostAsync(rig, "calibration/start");
        JsonElement stepped = await PostAsync(rig, "calibration/step", new { axis = "pan" });
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal(PtzGeometry.WidePanShare, started.GetProperty("panShare").GetDouble());
        Assert.Equal(PtzGeometry.WideTiltShare, started.GetProperty("tiltShare").GetDouble());
        Assert.False(started.GetProperty("panCalibrated").GetBoolean());
        Assert.False(started.GetProperty("tiltCalibrated").GetBoolean());
        Assert.Equal("pan", stepped.GetProperty("axis").GetString());
        PtzCalibrationStep expected = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, 0);
        Assert.Equal(expected.Target, after.Pan!.Value, 3);
        Assert.Equal(start.Tilt!.Value, after.Tilt!.Value, 3);
    }

    [Fact]
    public async Task A_click_on_the_old_middle_keeps_the_pan_share_as_the_cameras_setting_and_puts_the_camera_back()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        double sent = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, 0).Sent;

        // The camera turned left, so the old middle shows to the right: where a widest picture of 0.2 of the range puts it.
        double seen = -sent / (0.2 * Range.Width);
        JsonElement measured = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.5 + seen, y = 0.5 });
        PtzPosition back = await PositionAsync(rig.Responder);

        Assert.Equal("pan", measured.GetProperty("axis").GetString());
        Assert.Equal(0.2, measured.GetProperty("share").GetDouble(), 4);
        Assert.Equal(0.2, rig.Settings.Camera("gate").PtzViewPanShare!.Value, 4);
        Assert.Null(rig.Settings.Camera("gate").PtzViewTiltShare);
        Assert.Equal(start.Pan!.Value, back.Pan!.Value, 3);
        Assert.Equal(start.Tilt!.Value, back.Tilt!.Value, 3);

        JsonElement again = await PostAsync(rig, "calibration/start");
        Assert.Equal(0.2, again.GetProperty("panShare").GetDouble(), 4);
        Assert.True(again.GetProperty("panCalibrated").GetBoolean());
        Assert.False(again.GetProperty("tiltCalibrated").GetBoolean());
    }

    [Fact]
    public async Task An_old_middle_that_moved_with_the_camera_is_the_inverted_problem_and_keeps_nothing()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        double sent = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, 0).Sent;

        JsonElement refused = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.5 + (sent / (0.2 * Range.Width)), y = 0.5 }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:ptz-calibration-inverted", refused.GetProperty("type").GetString());
        Assert.Contains("Invert left and right", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal("ptz.invert_pan", refused.GetProperty("setting").GetString());
        Assert.Null(rig.Settings.Camera("gate").PtzViewPanShare);

        // A click at the middle measures nothing either.
        JsonElement unclear = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.51, y = 0.2 }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("urn:bullseye:problem:ptz-calibration-unclear", unclear.GetProperty("type").GetString());
        Assert.Null(rig.Settings.Camera("gate").PtzViewPanShare);
    }

    [Fact]
    public async Task A_step_or_a_click_without_a_calibration_started_is_refused_as_not_started()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        JsonElement step = await PostAsync(rig, "calibration/step", new { axis = "pan" }, HttpStatusCode.Conflict);
        Assert.Equal("urn:bullseye:problem:ptz-calibration-not-started", step.GetProperty("type").GetString());

        // Started, but the axis clicked was not stepped.
        await PostAsync(rig, "calibration/start");
        JsonElement point = await PostAsync(rig, "calibration/point", new { axis = "tilt", x = 0.5, y = 0.3 }, HttpStatusCode.Conflict);
        Assert.Equal("urn:bullseye:problem:ptz-calibration-not-started", point.GetProperty("type").GetString());

        JsonElement badScale = await PostAsync(rig, "calibration/step", new { axis = "pan", scale = 0.05 }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("scale", badScale.GetProperty("errors")[0].GetProperty("path").GetString());
        await PostAsync(rig, "calibration/step", new { axis = "roll" }, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Ending_puts_the_camera_back_at_the_start_and_lets_it_go()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "tilt", scale = 0.5 });
        PtzPosition stepped = await PositionAsync(rig.Responder);

        await PostAsync(rig, "calibration/end", expected: HttpStatusCode.NoContent);
        PtzPosition back = await PositionAsync(rig.Responder);

        Assert.NotEqual(start.Tilt!.Value, stepped.Tilt!.Value, 3);
        Assert.Equal(start.Pan!.Value, back.Pan!.Value, 3);
        Assert.Equal(start.Tilt!.Value, back.Tilt!.Value, 3);
        Assert.Null(rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate"));

        // Nothing to end is no failure; a step after the end is not started.
        await PostAsync(rig, "calibration/end", expected: HttpStatusCode.NoContent);
        await PostAsync(rig, "calibration/step", new { axis = "pan" }, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Ending_after_the_lease_ran_out_still_puts_the_camera_back_and_a_click_then_is_not_started()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });

        // The person looked longer than a manual lease lasts. The lease is let go here rather than by moving the host's clock, which the simulated camera's
        // login timestamps would then refuse.
        LoseLease(rig);
        await PostAsync(rig, "calibration/end", expected: HttpStatusCode.NoContent);
        PtzPosition back = await PositionAsync(rig.Responder);

        Assert.Equal(start.Pan!.Value, back.Pan!.Value, 3);
        Assert.Equal(start.Tilt!.Value, back.Tilt!.Value, 3);

        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        LoseLease(rig);
        JsonElement late = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.8, y = 0.5 }, HttpStatusCode.Conflict);
        Assert.Equal("urn:bullseye:problem:ptz-calibration-not-started", late.GetProperty("type").GetString());
        await PostAsync(rig, "calibration/end", expected: HttpStatusCode.NoContent);
        PtzPosition again = await PositionAsync(rig.Responder);

        Assert.Equal(start.Pan!.Value, again.Pan!.Value, 3);
        Assert.Null(rig.Settings.Camera("gate").PtzViewPanShare);
    }

    [Fact]
    public async Task A_click_half_a_minute_after_the_step_still_measures()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        double sent = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, 0).Sent;

        rig.Host.Time.Advance(TimeSpan.FromSeconds(30));
        JsonElement measured = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.5 - (sent / (0.2 * Range.Width)), y = 0.5 });

        Assert.Equal(0.2, measured.GetProperty("share").GetDouble(), 4);
    }

    [Fact]
    public async Task A_click_to_move_in_the_absolute_mode_after_calibration_aims_by_the_share_kept()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        double sent = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, 0).Sent;
        await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.5 - (sent / (0.4 * Range.Width)), y = 0.5 });
        await PostAsync(rig, "calibration/end", expected: HttpStatusCode.NoContent);
        SetCamera(rig, "ptz.move_mode", "\"absolute\"");

        JsonElement centred = await PostAsync(rig, "center", new { x = 0.75, y = 0.5 });
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal("absolute", centred.GetProperty("method").GetString());
        PtzPoint expected = PtzGeometry.Absolute(0.75, 0.5, new PtzPoint(start.Pan, start.Tilt, start.Zoom), Range, Range, 0, 0.4, PtzGeometry.WideTiltShare)!.Value;
        Assert.Equal(expected.Pan!.Value, after.Pan!.Value, 3);
        Assert.Equal(start.Pan!.Value + (0.25 * 0.4 * Range.Width), after.Pan!.Value, 3);
        Assert.Equal(start.Tilt!.Value, after.Tilt!.Value, 3);
    }

    [Fact]
    public async Task A_click_to_move_in_auto_on_a_camera_with_both_shares_is_an_absolute_move_by_the_shares_kept()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        SetCamera(rig, "ptz.view_pan_share", "0.4");
        SetCamera(rig, "ptz.view_tilt_share", "0.3");
        PtzPosition start = await PositionAsync(rig.Responder);

        JsonElement centred = await PostAsync(rig, "center", new { x = 0.75, y = 0.25 });
        PtzPosition after = await PositionAsync(rig.Responder);

        // The camera has a field-of-view space, which auto took before it was calibrated.
        Assert.Equal("absolute", centred.GetProperty("method").GetString());
        PtzPoint expected = PtzGeometry.Absolute(0.75, 0.25, new PtzPoint(start.Pan, start.Tilt, start.Zoom), Range, Range, 0, 0.4, 0.3)!.Value;
        Assert.Equal(expected.Pan!.Value, after.Pan!.Value, 3);
        Assert.Equal(expected.Tilt!.Value, after.Tilt!.Value, 3);
    }

    [Fact]
    public async Task A_click_to_move_in_auto_on_a_camera_with_one_share_keeps_the_old_order()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        SetCamera(rig, "ptz.view_pan_share", "0.4");

        JsonElement centred = await PostAsync(rig, "center", new { x = 0.75, y = 0.5 });

        Assert.Equal("fov", centred.GetProperty("method").GetString());
    }

    [Fact]
    public async Task A_tilt_calibration_keeps_a_positive_share_in_the_tilt_setting()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "tilt" });
        PtzPosition stepped = await PositionAsync(rig.Responder);
        double sent = stepped.Tilt!.Value - start.Tilt!.Value;

        // The simulated camera starts at tilt 0.1, so the step goes down (more room) and the old middle shows above the centre.
        double up = -sent / (0.1 * Range.Width);
        JsonElement measured = await PostAsync(rig, "calibration/point", new { axis = "tilt", x = 0.5, y = 0.5 - up });

        Assert.True(sent < 0);
        Assert.True(0.5 - up < 0.5);
        Assert.Equal(0.1, measured.GetProperty("share").GetDouble(), 4);
        Assert.Equal(0.1, rig.Settings.Camera("gate").PtzViewTiltShare!.Value, 4);
        Assert.Null(rig.Settings.Camera("gate").PtzViewPanShare);
    }

    [Fact]
    public async Task With_the_axes_swapped_the_click_on_pan_is_read_up_and_down_and_an_inverted_one_names_the_up_and_down_setting()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        SetCamera(rig, "ptz.swap_axes", "true");
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        double sent = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, 0).Sent;
        double seen = -sent / (0.2 * Range.Width);

        // The camera's pan moves the picture up and down: the old middle went the wrong way for a camera whose up and down are right.
        JsonElement refused = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.5, y = 0.5 + seen }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("ptz.invert_tilt", refused.GetProperty("setting").GetString());
        Assert.Contains("Turn on \"Invert up and down\"", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);

        JsonElement measured = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.5, y = 0.5 - seen });
        Assert.Equal(0.2, measured.GetProperty("share").GetDouble(), 4);
        Assert.Equal(0.2, rig.Settings.Camera("gate").PtzViewPanShare!.Value, 4);
    }

    [Fact]
    public async Task An_invert_that_is_on_already_and_measures_inverted_is_to_be_turned_off()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        SetCamera(rig, "ptz.invert_pan", "true");
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        double sent = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, 0).Sent;

        // The camera pans the right way, so the old middle shows where it should; the setting turns that click around.
        JsonElement refused = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.5 - (sent / (0.2 * Range.Width)), y = 0.5 }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:ptz-calibration-inverted", refused.GetProperty("type").GetString());
        Assert.Equal("ptz.invert_pan", refused.GetProperty("setting").GetString());
        Assert.False(refused.GetProperty("turnOn").GetBoolean());
        Assert.Contains("Turn it off", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Null(rig.Settings.Camera("gate").PtzViewPanShare);
    }

    [Fact]
    public async Task When_the_calibration_lease_runs_out_after_a_step_the_camera_goes_back_to_the_start()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, Fast(calibrationLease: TimeSpan.FromSeconds(20)));
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        PtzPosition stepped = await PositionAsync(rig.Responder);

        // The page was closed: no end comes.
        rig.Host.Time.Advance(TimeSpan.FromSeconds(21));
        PtzPosition back = stepped;
        PtzLeases leases = rig.Host.Services.GetRequiredService<PtzLeases>();
        for (int i = 0; i < 200 && (Math.Abs(back.Pan!.Value - start.Pan!.Value) > 0.001 || leases.Current("gate") is not null); i++)
        {
            await Task.Delay(20);
            back = await PositionAsync(rig.Responder);
        }

        Assert.NotEqual(start.Pan!.Value, stepped.Pan!.Value, 3);
        Assert.Equal(start.Pan!.Value, back.Pan!.Value, 3);
        Assert.Equal(start.Tilt!.Value, back.Tilt!.Value, 3);
        Assert.Null(leases.Current("gate"));
        await PostAsync(rig, "calibration/step", new { axis = "pan" }, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_step_takes_a_scale_up_to_one_and_a_half_for_the_fine_measurement_and_refuses_more()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");

        JsonElement tooFar = await PostAsync(rig, "calibration/step", new { axis = "pan", scale = 1.6 }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("scale", tooFar.GetProperty("errors")[0].GetProperty("path").GetString());

        await PostAsync(rig, "calibration/step", new { axis = "pan", scale = 1.2 });
        PtzPosition after = await PositionAsync(rig.Responder);
        PtzCalibrationStep expected = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1.2, 0);
        Assert.Equal(expected.Target, after.Pan!.Value, 3);
        Assert.Equal(1.2 * PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 1, 0).Sent, expected.Sent, 9);
    }

    [Fact]
    public async Task What_the_page_measured_from_the_picture_and_why_it_refused_a_measurement_reach_the_log()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");

        var refusedBefore = new { reason = "unreadable", axis = "pan", stage = 1 };
        await PostAsync(rig, "calibration/step", new { axis = "pan", scale = 0.5, refused = refusedBefore });
        double sent = PtzGeometry.CalibrationStepOf(start.Pan!.Value, Range, PtzGeometry.WidePanShare, 0.5, 0).Sent;
        double seen = -sent / (0.2 * Range.Width);
        var measured = new { confidence = 7.25, dx = seen, dy = 0.004, stage = 1, coarseDx = seen * 0.8, coarseDy = 0.003 };
        await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.5 + seen, y = 0.5, measured });

        await PostAsync(rig, "calibration/step", new { axis = "tilt", scale = 1.2 });
        var refusedAfter = new { reason = "patch_weak", axis = "tilt", stage = 2, confidence = 3.5, dx = 0.11, dy = -0.2 };
        await PostAsync(rig, "calibration/end", new { refused = refusedAfter }, HttpStatusCode.NoContent);

        List<CapturedLogs.Line> lines = [.. rig.Host.Logs.Lines.Where(line => line.Message.Contains("from the picture", StringComparison.Ordinal))];
        Assert.Equal(3, lines.Count);
        Assert.All(lines, line => Assert.Equal(LogLevel.Information, line.Level));
        Assert.Contains("refused, pan stage 1, unreadable", lines[0].Message, StringComparison.Ordinal);
        Assert.Contains("measured from the picture: pan stage 1", lines[1].Message, StringComparison.Ordinal);
        Assert.Contains("Confidence=7.25", lines[1].Values);
        Assert.Contains("refused, tilt stage 2, patch_weak", lines[2].Message, StringComparison.Ordinal);
        Assert.Contains("Dy=-0.2", lines[2].Values);
        Assert.Equal(0.2, rig.Settings.Camera("gate").PtzViewPanShare!.Value, 3);
    }

    [Fact]
    public async Task A_refusal_or_a_measurement_out_of_range_is_invalid_on_a_step_or_a_click_and_its_reason_is_never_free_text()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "calibration/start");

        JsonElement words = await PostAsync(rig, "calibration/step", new { axis = "pan", refused = new { reason = "the picture was odd", axis = "pan", stage = 1 } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("refused.reason", words.GetProperty("errors")[0].GetProperty("path").GetString());
        JsonElement numbers = await PostAsync(rig, "calibration/step", new { axis = "pan", refused = new { reason = "too_large", axis = "roll", stage = 3, confidence = -1, dx = 1.5 } }, HttpStatusCode.UnprocessableEntity);
        string[] paths = [.. numbers.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()!)];
        Assert.Equal(["refused.axis", "refused.confidence", "refused.dx", "refused.stage"], paths);

        await PostAsync(rig, "calibration/step", new { axis = "pan" });
        JsonElement point = await PostAsync(rig, "calibration/point", new { axis = "pan", x = 0.3, y = 0.5, measured = new { confidence = 1001, dx = -0.2, dy = 0, stage = 2, coarseDy = -2 } }, HttpStatusCode.UnprocessableEntity);
        string[] pointPaths = [.. point.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()!)];
        Assert.Equal(["measured.confidence", "measured.coarseDy"], pointPaths);

        Assert.DoesNotContain("the picture was odd", rig.Host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Host.Logs.Lines, line => line.Message.Contains("from the picture", StringComparison.Ordinal));
        Assert.Null(rig.Settings.Camera("gate").PtzViewPanShare);
    }

    [Fact]
    public async Task An_end_with_no_body_or_a_bad_refusal_still_puts_the_camera_back_and_logs_no_refusal()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition start = await PositionAsync(rig.Responder);
        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "pan" });

        await PostAsync(rig, "calibration/end", new { refused = new { reason = "free words", axis = "pan", stage = 1 } }, HttpStatusCode.NoContent);
        PtzPosition back = await PositionAsync(rig.Responder);
        Assert.Equal(start.Pan!.Value, back.Pan!.Value, 3);
        Assert.Null(rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate"));

        await PostAsync(rig, "calibration/start");
        await PostAsync(rig, "calibration/step", new { axis = "tilt" });
        using HttpResponseMessage bare = await rig.Client.PostAsync(Base + "calibration/end", content: null);
        Assert.Equal(HttpStatusCode.NoContent, bare.StatusCode);
        PtzPosition again = await PositionAsync(rig.Responder);
        Assert.Equal(start.Tilt!.Value, again.Tilt!.Value, 3);

        Assert.DoesNotContain("free words", rig.Host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Host.Logs.Lines, line => line.Message.Contains("from the picture", StringComparison.Ordinal));
    }
}
