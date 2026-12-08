using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A camera's PTZ through the API, against the simulated cameras behind the connector.</summary>
public partial class PtzApiTests
{
    private const string CameraPassword = "sim-password";
    private const string Base = "api/v1/devices/gate/ptz/";

    private static readonly string[] AllCapabilities = ["canMove", "canReportPosition", "canAbsolute", "canSavePreset", "canRemovePreset", "homeWorks"];

    private sealed record Rig(ControlHostFixture Host, OnvifResponder Responder) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static readonly PtzOptions FastOptions = new()
    {
        MinInterval = TimeSpan.Zero,

        // The host keeps a clock the tests move: a stop that waited out the shortest move on it would wait for ever, and so would a new direction that waited out the gap.
        MinMove = TimeSpan.Zero,
        DirectionGap = TimeSpan.Zero,

        // The simulated camera keeps real time and no page resends here: a held move goes to the camera with its own timeout, so that it ends by itself as it did
        // before the held timeout (the held timeout and its refresh have tests of their own, in PtzCameraActorTests and PtzSlowCameraTests).
        HeldCameraTimeout = TimeSpan.Zero,
        HeldRefresh = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        Nudge = TimeSpan.FromMilliseconds(200),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,

        // The simulated camera keeps real time and the host a clock the tests move: a session older than the camera allows for would sign with a stale offset.
        SessionIdle = TimeSpan.FromSeconds(5),
    };

    /// <summary>
    /// A rig for <paramref name="camera"/>; <paramref name="picture"/> true draws its live picture from where its head points (<see cref="Scene"/>), so that
    /// the self-test can see a camera turn that reports no position that changes (2026-12-08: no other evidence counts a move).
    /// </summary>
    private static async Task<Rig> RigAsync(SimulatedCamera camera, bool withDeviceService = true, IPtzQuirkProfiles? quirks = null, IPtzPresetUsers? users = null, bool picture = false)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new SimulatedCameraHandler(responder));
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(FastOptions);
            if (quirks is not null)
            {
                services.RemoveAll<IPtzQuirkProfiles>();
                services.AddSingleton(quirks);
            }

            if (users is not null)
            {
                services.AddSingleton(users);
            }
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", camera.Manufacturer, camera.Model, "192.0.2.10", withDeviceService ? new Uri("http://192.0.2.10:8581/onvif/device_service") : null, "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", CameraPassword, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        if (picture)
        {
            ((FakeAiHost)host.Services.GetRequiredService<Bullseye.Control.Host.Analysis.IAiHost>()).Picture = _ => Scene(responder.PtzHead ?? default);
        }

        return new Rig(host, responder);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<JsonElement> PostAsync(Rig rig, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await rig.Client.PostAsJsonAsync(Base + path, body ?? new { });
        Assert.Equal(expected, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<OnvifPtz> DriverAsync(OnvifResponder responder)
    {
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), new Uri("http://192.0.2.10:8581/onvif/device_service"), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(CancellationToken.None);
        client.SetCredentials("viewer", CameraPassword);
        return (await client.OpenPtzAsync("main", CancellationToken.None))!;
    }

    private static async Task<PtzPosition> PositionAsync(OnvifResponder responder)
    {
        using OnvifPtz ptz = await DriverAsync(responder);
        for (int i = 0; i < 100 && (await ptz.GetStatusAsync(CancellationToken.None)).Moving; i++)
        {
            await Task.Delay(20);
        }

        return (await ptz.GetStatusAsync(CancellationToken.None)).Position!.Value;
    }

    private static async Task<JsonElement> SelfTestAsync(Rig rig)
    {
        JsonElement result = await PostAsync(rig, "self-test", new { consent = true });
        rig.Responder.ResetPtz();
        return result;
    }

    // ---- what is offered

    [Fact]
    public async Task A_camera_without_a_ptz_service_shows_no_ptz()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.Cam1);

        JsonElement body = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));

        Assert.False(body.GetProperty("hasPtz").GetBoolean());
        Assert.False(body.GetProperty("offer").GetProperty("move").GetBoolean());
        Assert.False(body.GetProperty("offer").GetProperty("selfTest").GetBoolean());
    }

    [Fact]
    public async Task A_camera_added_by_its_stream_addresses_has_no_ptz_to_ask_about_and_says_why_when_moved()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, withDeviceService: false);

        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        JsonElement moved = await PostAsync(rig, "move", new { pan = 0.5 }, HttpStatusCode.UnprocessableEntity);

        Assert.False(caps.GetProperty("hasPtz").GetBoolean());
        Assert.Equal("urn:bullseye:problem:ptz-unsupported", moved.GetProperty("type").GetString());
        Assert.Contains("stream addresses", moved.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Centring_the_view_is_audited_as_a_change_of_the_device()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await AuditHooksTests.StartAuditAsync(rig.Host);

        await PostAsync(rig, "center", new { x = 1.0, y = 0.5 });

        IReadOnlyList<Bullseye.Control.Host.Store.StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(rig.Host);
        Bullseye.Control.Host.Store.StoredAudit row = Assert.Single(rows, row => row.Action == "device_changed");
        Assert.Equal(("admin centred the view of Gate.", "gate", "done"), (row.Description, row.CameraId, row.Outcome));
    }

    [Fact]
    public async Task A_camera_that_turns_takes_no_privacy_mask_when_asked_and_one_that_got_a_mask_before_is_held_still()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        object[] window =
        [
            new { name = "Window", kind = "privacy_mask", points = new[] { new { x = 0.1, y = 0.1 }, new { x = 0.4, y = 0.1 }, new { x = 0.4, y = 0.5 } }, color = "series-2" },
        ];

        // Its PTZ not known yet: the camera is asked, says it turns, and the mask is refused on its kind.
        using HttpResponseMessage refused = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/zones", window);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains(ZonesApi.PtzPrivacyMaskRefused, await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Asked once, the camera's node is kept: the next save is refused all the same, not taken for a camera that does not turn.
        using HttpResponseMessage again = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/zones", window);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);

        Assert.True((await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"))).GetProperty("offer").GetProperty("follow").GetBoolean());

        // A mask drawn before the box knew it turns (written past the check): every move is refused with why, going home too.
        Assert.True(rig.Host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Bullseye.Control.Domain.Analysis.Zone("p1", "Window", Bullseye.Control.Domain.Analysis.ZoneKind.PrivacyMask,
                [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.5)], [], null, null, "series-2")]));
        JsonElement move = await PostAsync(rig, "move", new { pan = 0.5, tilt = 0.0, zoom = 0.0 }, HttpStatusCode.UnprocessableEntity);
        JsonElement center = await PostAsync(rig, "center", new { x = 1.0, y = 0.5 }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("This camera has a privacy mask", move.GetProperty("title").GetString());
        Assert.Contains("Remove the mask", center.GetProperty("detail").GetString(), StringComparison.Ordinal);
        JsonElement home = await PostAsync(rig, "home/go", null, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("This camera has a privacy mask", home.GetProperty("title").GetString());

        // Nor is Follow offered, or zoom while following: every turn and zoom they would send is refused.
        JsonElement offer = (await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"))).GetProperty("offer");
        Assert.False(offer.GetProperty("follow").GetBoolean());
        Assert.False(offer.GetProperty("followZoom").GetBoolean());
    }

    [Fact]
    public async Task A_camera_whose_test_could_not_check_its_moves_takes_no_privacy_mask()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, withDeviceService: false);
        rig.Host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", new PtzCapabilities { CanMove = false, MoveUnchecked = true });

        using HttpResponseMessage refused = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/zones", new object[]
        {
            new { name = "Window", kind = "privacy_mask", points = new[] { new { x = 0.1, y = 0.1 }, new { x = 0.4, y = 0.1 }, new { x = 0.4, y = 0.5 } }, color = "series-2" },
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
    }

    [Fact]
    public async Task An_untested_camera_offers_moves_its_own_presets_and_removing_one_but_saves_nothing()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        JsonElement body = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));

        Assert.True(body.GetProperty("hasPtz").GetBoolean());
        Assert.False(body.GetProperty("tested").GetBoolean());
        JsonElement offer = body.GetProperty("offer");
        Assert.True(offer.GetProperty("move").GetBoolean());
        Assert.True(offer.GetProperty("zoom").GetBoolean());
        Assert.True(offer.GetProperty("center").GetBoolean());
        Assert.True(offer.GetProperty("presets").GetBoolean());
        Assert.False(offer.GetProperty("savePreset").GetBoolean());
        Assert.True(offer.GetProperty("removePreset").GetBoolean());
        Assert.False(offer.GetProperty("goHome").GetBoolean());
        Assert.False(offer.GetProperty("setHome").GetBoolean());
        Assert.True(body.GetProperty("node").GetProperty("homeClaimed").GetBoolean());
    }

    [Fact]
    public async Task An_untested_camera_refuses_to_save_a_preset_and_says_to_run_the_test()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        JsonElement body = await PostAsync(rig, "presets", new { name = "Porch" }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:ptz-cannot-save-presets", body.GetProperty("type").GetString());
        Assert.Equal("This camera doesn't allow saving presets", body.GetProperty("title").GetString());
        Assert.Contains("PTZ test", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Equal(2, (await direct.GetPresetsAsync(CancellationToken.None)).Count);
    }

    // ---- access

    [Fact]
    public async Task A_viewer_without_the_ptz_permission_may_do_nothing_with_a_cameras_ptz()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        BecomeRole(rig.Host, "Viewer", "live,playback,playbackDownload");

        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.GetAsync(Base + "capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.GetAsync(Base + "presets")).StatusCode);
        foreach (string path in new[] { "move", "stop", "center", "zoom", "presets", "presets/slot:1/go", "home/go", "home/set", "self-test" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.PostAsJsonAsync(Base + path, new { consent = true })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.DeleteAsync(Base + "presets/slot:1")).StatusCode);
        using var patch = new HttpRequestMessage(HttpMethod.Patch, Base + "presets/slot:1") { Content = JsonContent.Create(new { name = "x" }) };
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.SendAsync(patch)).StatusCode);
    }

    [Fact]
    public async Task A_viewer_with_the_ptz_permission_may_move_and_go_to_a_preset_but_not_change_the_presets_or_home()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        BecomeRole(rig.Host, "Viewer", "live,playback,playbackDownload,ptz");

        Assert.Equal(HttpStatusCode.OK, (await rig.Client.GetAsync(Base + "capabilities")).StatusCode);
        using HttpResponseMessage listed = await rig.Client.GetAsync(Base + "presets");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        string key = (await JsonAsync(listed)).GetProperty("presets")[0].GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await rig.Client.PostAsJsonAsync(Base + "move", new { pan = 0.2 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rig.Client.PostAsync(Base + "stop", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rig.Client.PostAsync(Base + $"presets/{key}/go", null)).StatusCode);

        foreach (string path in new[] { "presets", "home/set", "self-test", $"presets/{key}/rewrite", "calibration/start" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.PostAsJsonAsync(Base + path, new { name = "Gate", consent = true })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.DeleteAsync(Base + $"presets/{key}")).StatusCode);
        using var patch = new HttpRequestMessage(HttpMethod.Patch, Base + $"presets/{key}") { Content = JsonContent.Create(new { name = "x" }) };
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.SendAsync(patch)).StatusCode);
    }

    [Fact]
    public async Task An_editor_may_move_a_camera_but_not_test_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        BecomeRole(rig.Host, "Editor");

        Assert.Equal(HttpStatusCode.OK, (await rig.Client.PostAsJsonAsync(Base + "move", new { pan = 0.2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.PostAsJsonAsync(Base + "self-test", new { consent = true })).StatusCode);
    }

    [Fact]
    public async Task Every_ptz_route_states_the_move_the_setup_or_the_test_action()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        RouteEndpoint[] routes = [.. rig.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(endpoint => (endpoint.RoutePattern.RawText ?? string.Empty).Contains("/ptz/", StringComparison.Ordinal))];
        string[] moves = ["/capabilities", "/move", "/stop", "/center", "/zoom", "/nudge", "/go", "/follow", "/follow/stream", "/home/confirm"];

        // Fifteen (with the preset rewrite), the four of the view calibration (start, step, point, end), the response measurement, and the follow's
        // five (start, stop, its state, and its socket over HTTP/1.1 and HTTP/2). And "Try steps again" (2026-11-15), a change to the camera's setup, and
        // the camera's follow rule, read and set, an admin's. And "It's home, resume zones" (was "Camera is home", 2026-11-22), a person's word with the Ptz permission.
        Assert.Equal(29, routes.Length);
        var viewer = new User("v", Role.Viewer, CameraScope.All, CameraScope.All) { Permissions = PermissionRules.Preset(AccessLevel.ViewOnly) };
        foreach (RouteEndpoint route in routes)
        {
            string pattern = route.RoutePattern.RawText!;
            AccessAction action = route.Metadata.GetMetadata<Access.ActionMetadata>()!.Action;
            bool listing = pattern.EndsWith("/presets", StringComparison.Ordinal) && route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains("GET");
            AccessAction expected = pattern.EndsWith("/self-test", StringComparison.Ordinal) ? AccessAction.TestPtz
                : pattern.EndsWith("/follow/rule", StringComparison.Ordinal) ? AccessAction.ChangeSystemSettings
                : listing || moves.Any(end => pattern.EndsWith(end, StringComparison.Ordinal)) ? AccessAction.MovePtz
                : AccessAction.ControlPtz;
            Assert.Equal(expected, action);
            Assert.False(AccessControl.Decide(new Principal(viewer), action, "gate").Allowed);
            // An editor who sees the camera but may not edit it moves it, and changes nothing of its setup.
            Assert.Equal(action == AccessAction.MovePtz, AccessControl.Decide(new Principal(new User("e", Role.Editor, CameraScope.All, CameraScope.None)), action, "gate").Allowed);
        }
    }

    private static void BecomeRole(ControlHostFixture host, string role, string? permissions = null)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = permissions is null
            ? "UPDATE users SET role = $role, edit_scope = '{\"kind\":\"allExcept\",\"cameras\":[]}';"
            : "UPDATE users SET role = $role, permissions = $permissions, view_scope = '{\"kind\":\"allExcept\",\"cameras\":[]}', edit_scope = '{\"kind\":\"noneExcept\",\"cameras\":[]}';";
        command.Parameters.AddWithValue("$role", role);
        if (permissions is not null)
        {
            command.Parameters.AddWithValue("$permissions", permissions);
        }

        command.ExecuteNonQuery();
    }

    // ---- moves and the lock

    [Fact]
    public async Task A_move_reaches_the_camera_and_a_stop_ends_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition before = await PositionAsync(rig.Responder);

        JsonElement moved = await PostAsync(rig, "move", new { pan = 1, tilt = 0, zoom = 0, timeoutMs = 1000 });
        await Task.Delay(250);
        JsonElement stopped = await PostAsync(rig, "stop");
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.True(moved.GetProperty("ok").GetBoolean());
        Assert.False(moved.GetProperty("verified").GetBoolean());
        Assert.True(stopped.GetProperty("ok").GetBoolean());
        Assert.True(after.Pan > before.Pan);
        Assert.Equal(after, await PositionAsync(rig.Responder));
    }

    [Fact]
    public async Task A_move_of_all_zeros_is_a_stop()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 1000 });
        await Task.Delay(100);

        JsonElement stop = await PostAsync(rig, "move", new { pan = 0, tilt = 0, zoom = 0 });
        PtzPosition first = await PositionAsync(rig.Responder);
        await Task.Delay(100);

        Assert.Contains("stop", stop.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Equal(first, await PositionAsync(rig.Responder));
    }

    [Fact]
    public async Task A_move_and_a_stop_say_where_their_time_went_in_the_server_timing_header()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        using HttpResponseMessage moved = await rig.Client.PostAsJsonAsync(Base + "move", new { pan = 0.5, timeoutMs = 300 });
        using HttpResponseMessage stopped = await rig.Client.PostAsJsonAsync(Base + "stop", new { });

        foreach (HttpResponseMessage response in new[] { moved, stopped })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            string timing = string.Join(", ", response.Headers.GetValues("Server-Timing"));
            Assert.Matches("^prepare;dur=\\d+\\.\\d, queue;dur=\\d+\\.\\d, send;dur=\\d+\\.\\d$", timing);
        }
    }

    [Fact]
    public async Task Pan_and_tilt_are_swapped_and_inverted_by_the_camera_s_settings_in_one_place()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzSwapped);
        PtzPosition start = await PositionAsync(rig.Responder);

        // The camera as it is: told to pan right, it tilts.
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(250);
        await PostAsync(rig, "stop");
        PtzPosition crossed = await PositionAsync(rig.Responder);
        Assert.Equal(start.Pan!.Value, crossed.Pan!.Value, 0.02);
        Assert.NotEqual(start.Tilt!.Value, crossed.Tilt!.Value, 0.05);

        rig.Responder.ResetPtz();
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement>
        {
            ["ptz.swap_axes"] = JsonDocument.Parse("true").RootElement,
            ["ptz.invert_tilt"] = JsonDocument.Parse("true").RootElement,
        });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(250);
        await PostAsync(rig, "stop");
        PtzPosition panned = await PositionAsync(rig.Responder);

        Assert.True(panned.Pan!.Value - start.Pan!.Value > 0.05);
        Assert.Equal(start.Tilt!.Value, panned.Tilt!.Value, 0.02);
    }

    [Fact]
    public async Task Reading_the_capabilities_opens_the_session_once_per_idle_period_and_backs_off_for_a_minute_after_a_failed_opening()
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzFull, TimeProvider.System);
        int opened = 0;
        bool refuse = false;
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ =>
            {
                Interlocked.Increment(ref opened);
                return refuse ? throw new HttpRequestException("no answer") : new SimulatedCameraHandler(responder);
            });
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(FastOptions);
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "PTZ", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", CameraPassword, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        PtzSessions sessions = host.Services.GetRequiredService<PtzSessions>();
        using (HttpResponseMessage tested = await host.Client.PostAsJsonAsync(Base + "self-test", new { consent = true }))
        {
            Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        }

        async Task ReadAsync()
        {
            using HttpResponseMessage response = await host.Client.GetAsync(Base + "capabilities");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        async Task OpenedAsync(int expected)
        {
            for (int i = 0; i < 100 && Volatile.Read(ref opened) < expected; i++)
            {
                await Task.Delay(20);
            }

            await Task.Delay(150);
            Assert.Equal(expected, Volatile.Read(ref opened));
        }

        // The self-test's warm-up period is over a few idle periods on.
        host.Time.Advance(TimeSpan.FromSeconds(10));
        sessions.Invalidate("gate");
        int before = Volatile.Read(ref opened);
        await ReadAsync();
        await OpenedAsync(before + 1);

        // Another read inside the period (the blocked poll) opens nothing.
        sessions.Invalidate("gate");
        await ReadAsync();
        await OpenedAsync(before + 1);

        // A new idle period: once more, and the camera now refuses.
        host.Time.Advance(TimeSpan.FromSeconds(6));
        await ReadAsync();
        await OpenedAsync(before + 2);
        sessions.Invalidate("gate");
        refuse = true;
        host.Time.Advance(TimeSpan.FromSeconds(6));
        await ReadAsync();
        await OpenedAsync(before + 3);

        // After the failure: nothing for a minute, then another try.
        host.Time.Advance(TimeSpan.FromSeconds(30));
        await ReadAsync();
        await OpenedAsync(before + 3);
        host.Time.Advance(TimeSpan.FromSeconds(31));
        await ReadAsync();
        await OpenedAsync(before + 4);
    }

    [Fact]
    public async Task The_swapped_camera_is_nudged_and_centred_the_way_it_is_asked_once_swap_and_invert_are_set()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzSwapped);
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement>
        {
            ["ptz.swap_axes"] = JsonDocument.Parse("true").RootElement,
            ["ptz.invert_tilt"] = JsonDocument.Parse("true").RootElement,
        });
        PtzPosition start = await PositionAsync(rig.Responder);

        // A nudge to the right pans right and does not tilt; a nudge up tilts up and does not pan.
        await PostAsync(rig, "nudge", new { pan = 1 });
        PtzPosition right = await PositionAsync(rig.Responder);
        Assert.True(right.Pan!.Value - start.Pan!.Value > 0.005);
        Assert.Equal(start.Tilt!.Value, right.Tilt!.Value, 0.001);
        await PostAsync(rig, "nudge", new { tilt = 1 });
        PtzPosition up = await PositionAsync(rig.Responder);
        Assert.True(up.Tilt!.Value - right.Tilt!.Value > 0.005);
        Assert.Equal(right.Pan!.Value, up.Pan!.Value, 0.001);

        // A click at the right edge, at the middle height, brings that point to the middle: pan right, no tilt.
        await PostAsync(rig, "center", new { x = 1.0, y = 0.5 });
        PtzPosition centred = await PositionAsync(rig.Responder);
        Assert.True(centred.Pan!.Value - up.Pan!.Value > 0.02);
        Assert.Equal(up.Tilt!.Value, centred.Tilt!.Value, 0.001);
        // A click at the top, at the middle width: tilt up, no pan.
        await PostAsync(rig, "center", new { x = 0.5, y = 0.0 });
        PtzPosition top = await PositionAsync(rig.Responder);
        Assert.True(top.Tilt!.Value - centred.Tilt!.Value > 0.01);
        Assert.Equal(centred.Pan!.Value, top.Pan!.Value, 0.001);
    }

    [Fact]
    public async Task A_global_axis_setting_applies_to_every_camera_that_does_not_set_its_own()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(new Dictionary<string, JsonElement> { ["ptz.invert_pan"] = JsonDocument.Parse("true").RootElement });
        PtzPosition start = await PositionAsync(rig.Responder);

        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(250);
        await PostAsync(rig, "stop");

        Assert.True((await PositionAsync(rig.Responder)).Pan < start.Pan - 0.05);
    }

    [Fact]
    public async Task A_nudge_of_a_camera_that_moves_continuously_is_a_short_continuous_move_even_where_it_has_a_relative_step()
    {
        // The full camera lists the field-of-view space a Dahua lists and mishandles (the PTZ tap brief): a nudge never uses it.
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition before = await PositionAsync(rig.Responder);

        JsonElement nudged = await PostAsync(rig, "nudge", new { pan = 1 });
        await Task.Delay(700);
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.True(nudged.GetProperty("ok").GetBoolean());
        Assert.Equal("timed", nudged.GetProperty("method").GetString());
        Assert.InRange(after.Pan!.Value - before.Pan!.Value, 0.005, 0.3);
        Assert.Equal(before.Tilt!.Value, after.Tilt!.Value, 0.001);
    }

    [Fact]
    public async Task A_nudge_on_a_camera_with_no_relative_move_is_a_continuous_move_that_ends_by_itself()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { NoRelativeMove = true } });
        PtzPosition before = await PositionAsync(rig.Responder);

        JsonElement nudged = await PostAsync(rig, "nudge", new { tilt = 1 });
        await Task.Delay(700);
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal("timed", nudged.GetProperty("method").GetString());
        Assert.InRange(after.Tilt!.Value - before.Tilt!.Value, 0.03, 0.3);
        Assert.Equal(after, await PositionAsync(rig.Responder));
    }

    [Fact]
    public async Task A_camera_with_only_continuous_moves_keeps_its_pad_and_taps_and_is_clicked_to_move_by_pulses()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { NoRelativeMove = true, SupportsAbsolute = false } });
        PtzPosition before = await PositionAsync(rig.Responder);

        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        JsonElement clicked = await PostAsync(rig, "center", new { x = 0.9, y = 0.5 });
        PtzPosition after = await PositionAsync(rig.Responder);

        // 2026-11-15: a timed continuous move and a stop, approximate, the last fallback of click to move.
        JsonElement offer = caps.GetProperty("offer");
        Assert.True(offer.GetProperty("move").GetBoolean());
        Assert.True(offer.GetProperty("nudge").GetBoolean());
        Assert.True(offer.GetProperty("center").GetBoolean());
        Assert.True(offer.GetProperty("centerApproximate").GetBoolean());
        Assert.True(offer.GetProperty("follow").GetBoolean());
        Assert.Empty(caps.GetProperty("moveModes").EnumerateArray());
        Assert.Equal("pulse", clicked.GetProperty("method").GetString());
        Assert.True(after.Pan > before.Pan + 0.01, "the pulse turned it right");
    }

    [Fact]
    public async Task A_nudge_on_the_camera_that_only_takes_steps_works_and_a_move_is_refused()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzRelativeOnly);

        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        JsonElement nudged = await PostAsync(rig, "nudge", new { tilt = -1 });
        JsonElement moved = await PostAsync(rig, "move", new { pan = 0.5 }, HttpStatusCode.UnprocessableEntity);

        Assert.False(caps.GetProperty("offer").GetProperty("move").GetBoolean());
        Assert.True(caps.GetProperty("offer").GetProperty("nudge").GetBoolean());
        Assert.True(nudged.GetProperty("ok").GetBoolean());
        Assert.Equal("urn:bullseye:problem:ptz-unsupported", moved.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"pan":0,"tilt":0,"zoom":0}""")]
    [InlineData("""{"pan":2}""")]
    [InlineData("""{"tilt":-1.5}""")]
    public async Task A_nudge_with_no_direction_or_an_impossible_one_is_refused_before_the_camera_is_asked(string json)
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition before = await PositionAsync(rig.Responder);

        using HttpResponseMessage response = await rig.Client.PostAsync(Base + "nudge", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(before, await PositionAsync(rig.Responder));
    }

    [Fact]
    public async Task A_viewer_may_not_nudge()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        BecomeRole(rig.Host, "Viewer", "live,playback,playbackDownload");

        using HttpResponseMessage response = await rig.Client.PostAsJsonAsync(Base + "nudge", new { pan = 1 });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"pan":2}""", "pan")]
    [InlineData("""{"tilt":-1.5}""", "tilt")]
    [InlineData("""{"zoom":1.0001}""", "zoom")]
    [InlineData("""{"pan":1,"timeoutMs":5000}""", "timeoutMs")]
    [InlineData("""{"pan":1,"timeoutMs":0}""", "timeoutMs")]
    public async Task A_move_outside_the_ranges_is_refused_before_the_camera_is_asked(string json, string path)
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition before = await PositionAsync(rig.Responder);

        using HttpResponseMessage response = await rig.Client.PostAsync(Base + "move", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(path, body.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(before, await PositionAsync(rig.Responder));
    }

    [Fact]
    public async Task A_lower_priority_actor_gets_409_busy_while_a_higher_priority_lease_is_live_and_a_person_takes_over_an_equal_one()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzLeases leases = rig.Host.Services.GetRequiredService<PtzLeases>();
        leases.TryAcquire("gate", PtzHolder.Rule("autotrack"), 200, TimeSpan.FromSeconds(20));

        JsonElement busy = await PostAsync(rig, "move", new { pan = 0.5 }, HttpStatusCode.Conflict);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(21));
        JsonElement free = await PostAsync(rig, "move", new { pan = 0.5 });
        leases.TryAcquire("gate", PtzHolder.Session("someone-else"), PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);
        JsonElement tookOver = await PostAsync(rig, "move", new { pan = 0.5 });

        Assert.Equal("urn:bullseye:problem:ptz-busy", busy.GetProperty("type").GetString());
        Assert.Equal("rule", busy.GetProperty("heldBy").GetString());
        Assert.Equal(20, busy.GetProperty("retryAfterSeconds").GetInt32());
        Assert.True(free.GetProperty("ok").GetBoolean());
        Assert.True(tookOver.GetProperty("ok").GetBoolean());
        Assert.Equal("session", leases.Current("gate")!.Holder.Kind.ToString().ToLowerInvariant());
    }

    // ---- autotrack: its moves take the camera at their own priority

    [Fact]
    public async Task Busy_answer_says_heldBy_autotrack()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        PtzLeases leases = rig.Host.Services.GetRequiredService<PtzLeases>();
        await service.MoveAsync("gate", PtzHolder.Autotrack("gate"), 0.3, 0, 0, TimeSpan.FromMilliseconds(300), PtzLeases.AutotrackPriority, CancellationToken.None);

        PtzProblemException busy = await Assert.ThrowsAsync<PtzProblemException>(() => service.GoHomeAsync("gate", PtzHolder.System("return-home"), PtzLeases.SystemPriority, CancellationToken.None));
        PtzLease held = leases.Current("gate")!;
        JsonElement tookOver = await PostAsync(rig, "move", new { pan = -0.3, timeoutMs = 100 });

        Assert.Equal(Problems.PtzBusy, busy.Type);
        Assert.Equal("Autotrack is following on this camera", busy.Title);
        Assert.Equal("autotrack", busy.Extensions!["heldBy"]);
        Assert.Equal(PtzLeases.AutotrackPriority, held.Priority);
        Assert.Equal(rig.Host.Time.GetUtcNow() + PtzLeases.AutotrackTimeToLive, held.ExpiresAt);
        Assert.True(tookOver.GetProperty("ok").GetBoolean());
        Assert.Equal(PtzHolderKind.Session, leases.Current("gate")!.Holder.Kind);
    }

    [Fact]
    public async Task Moves_without_a_priority_keep_the_manual_priority()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        PtzLeases leases = rig.Host.Services.GetRequiredService<PtzLeases>();

        await service.MoveAsync("gate", PtzHolder.Session("alice"), 0.3, 0, 0, TimeSpan.FromMilliseconds(100), CancellationToken.None);
        PtzLease moved = leases.Current("gate")!;
        await service.StopAsync("gate", PtzHolder.Session("bob"), CancellationToken.None);
        PtzLease stopped = leases.Current("gate")!;
        await PostAsync(rig, "center", new { x = 0.6, y = 0.5 });
        PtzLease centred = leases.Current("gate")!;

        Assert.Equal(PtzLeases.ManualPriority, moved.Priority);
        Assert.Equal(PtzLeases.ManualPriority, stopped.Priority);
        Assert.Equal(PtzLeases.ManualPriority, centred.Priority);
        Assert.Equal(rig.Host.Time.GetUtcNow() + PtzLeases.ManualTimeToLive, centred.ExpiresAt);
        Assert.False(leases.TryAcquire("gate", PtzHolder.Autotrack("gate"), PtzLeases.AutotrackPriority, PtzLeases.AutotrackTimeToLive).Granted);
    }

    [Fact]
    public async Task Autotrack_through_a_call_without_a_priority_is_still_refused_while_a_person_holds_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        PtzLeases leases = rig.Host.Services.GetRequiredService<PtzLeases>();
        await PostAsync(rig, "move", new { pan = 0.3, timeoutMs = 100 });
        PtzHolder person = leases.Current("gate")!.Holder;

        PtzProblemException busy = await Assert.ThrowsAsync<PtzProblemException>(() => service.StopAsync("gate", PtzHolder.Autotrack("gate"), false, CancellationToken.None));

        Assert.Equal(Problems.PtzBusy, busy.Type);
        Assert.Equal("person", busy.Extensions!["heldBy"]);
        Assert.Equal(person, leases.Current("gate")!.Holder);
    }

    [Fact]
    public async Task An_expired_autotrack_lease_stops_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        await service.MoveAsync("gate", PtzHolder.Autotrack("gate"), 0.3, 0, 0, TimeSpan.FromSeconds(10), PtzLeases.AutotrackPriority, CancellationToken.None);
        using OnvifPtz ptz = await DriverAsync(rig.Responder);
        Assert.True((await ptz.GetStatusAsync(CancellationToken.None)).Moving);

        // Autotrack went away without a stop: its lease runs out after its short life, and the idle look stops the camera as it does a rule's.
        rig.Host.Time.Advance(PtzLeases.AutotrackTimeToLive + TimeSpan.FromSeconds(1));
        await rig.Host.Services.GetRequiredService<PtzIdleHome>().RunOnceAsync(CancellationToken.None);
        bool moving = true;
        for (int i = 0; i < 100 && moving; i++)
        {
            await Task.Delay(20);
            moving = (await ptz.GetStatusAsync(CancellationToken.None)).Moving;
        }

        Assert.False(moving);
        Assert.Null(rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate"));
    }

    [Fact]
    public async Task Every_write_goes_through_the_lock()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        rig.Host.Services.GetRequiredService<PtzLeases>().TryAcquire("gate", PtzHolder.Rule("patrol"), 200, TimeSpan.FromMinutes(5));

        foreach (string path in new[] { "move", "stop", "center", "zoom", "presets/slot:1/go", "home/go", "self-test" })
        {
            using HttpResponseMessage response = await rig.Client.PostAsJsonAsync(Base + path, new { pan = 0.5, x = 0.2, y = 0.2, velocity = 0.5, consent = true });
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{path} answered {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task A_stop_lets_the_lease_go_after_the_grace_period()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzLeases leases = rig.Host.Services.GetRequiredService<PtzLeases>();
        await PostAsync(rig, "move", new { pan = 0.5 });
        Assert.NotNull(leases.Current("gate"));

        await PostAsync(rig, "stop");
        rig.Host.Time.Advance(PtzLeases.Grace + TimeSpan.FromMilliseconds(1));

        Assert.Null(leases.Current("gate"));
    }

    // ---- click to center and zoom

    [Fact]
    public async Task A_click_in_the_field_of_view_space_moves_the_camera_toward_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition before = await PositionAsync(rig.Responder);

        JsonElement body = await PostAsync(rig, "center", new { x = 1.0, y = 0.5 });
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal("fov", body.GetProperty("method").GetString());
        Assert.Equal(before.Pan!.Value + 0.25, after.Pan!.Value, 2);
        Assert.Equal(before.Tilt!.Value, after.Tilt!.Value, 2);
    }

    [Fact]
    public async Task A_click_on_a_camera_without_a_field_of_view_space_is_a_proportional_move_and_says_so()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzBlind);

        JsonElement body = await PostAsync(rig, "center", new { x = 0.0, y = 0.5 });

        Assert.Equal("proportional", body.GetProperty("method").GetString());
        Assert.Contains("calibrated", body.GetProperty("note").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"x":1.5,"y":0.5}""", "x")]
    [InlineData("""{"x":0.5,"y":-1}""", "y")]
    [InlineData("""{"x":0.5,"y":0.5,"zoomStep":3}""", "zoomStep")]
    public async Task A_click_outside_the_picture_is_refused(string json, string path)
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        using HttpResponseMessage response = await rig.Client.PostAsync(Base + "center", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(path, (await JsonAsync(response)).GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task A_zoom_moves_the_zoom_and_zero_stops_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        await PostAsync(rig, "zoom", new { velocity = 1, timeoutMs = 1000 });
        await Task.Delay(300);
        await PostAsync(rig, "zoom", new { velocity = 0 });
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.True(after.Zoom > 0.05);
        Assert.Equal(after, await PositionAsync(rig.Responder));
    }

    // ---- presets

    [Fact]
    public async Task The_cameras_presets_are_read_each_time_and_imported_under_the_cameras_names()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        JsonElement first = await JsonAsync(await rig.Client.GetAsync(Base + "presets"));

        Assert.Equal(["Door", "Gate"], first.GetProperty("presets").EnumerateArray().Select(preset => preset.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(2, first.GetProperty("imported").GetArrayLength());
        JsonElement door = first.GetProperty("presets").EnumerateArray().First(preset => preset.GetProperty("name").GetString() == "Door");
        Assert.Equal(("slot:1", "camera"), (door.GetProperty("key").GetString(), door.GetProperty("kind").GetString()));
        JsonElement second = await JsonAsync(await rig.Client.GetAsync(Base + "presets"));
        Assert.Equal(0, second.GetProperty("imported").GetArrayLength());
    }

    [Fact]
    public async Task A_preset_that_vanishes_on_the_camera_is_marked_and_a_new_one_is_imported_with_no_cache_between()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await rig.Client.GetAsync(Base + "presets");
        using (OnvifPtz direct = await DriverAsync(rig.Responder))
        {
            await direct.RemovePresetAsync("1", CancellationToken.None);
            await direct.SetPresetAsync("Shed", null, CancellationToken.None);
        }

        JsonElement list = await JsonAsync(await rig.Client.GetAsync(Base + "presets"));

        JsonElement[] presets = [.. list.GetProperty("presets").EnumerateArray()];
        Assert.True(presets.Single(preset => preset.GetProperty("name").GetString() == "Door").GetProperty("missing").GetBoolean());
        Assert.Contains(presets, preset => preset.GetProperty("name").GetString() == "Shed" && !preset.GetProperty("missing").GetBoolean());
        Assert.Equal(["slot:1"], list.GetProperty("vanished").EnumerateArray().Select(key => key.GetString()));
        Assert.Single(list.GetProperty("imported").EnumerateArray());
    }

    [Fact]
    public async Task A_rename_changes_the_name_in_bullseye_and_writes_nothing_to_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await rig.Client.GetAsync(Base + "presets");
        using var rename = new HttpRequestMessage(HttpMethod.Patch, Base + "presets/slot:1") { Content = JsonContent.Create(new { name = "Front door" }) };

        using HttpResponseMessage response = await rig.Client.SendAsync(rename);
        JsonElement list = await JsonAsync(await rig.Client.GetAsync(Base + "presets"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement renamed = list.GetProperty("presets").EnumerateArray().First(preset => preset.GetProperty("key").GetString() == "slot:1");
        Assert.Equal("Front door", renamed.GetProperty("name").GetString());
        Assert.Equal("Door", renamed.GetProperty("cameraName").GetString());
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Equal("Door", (await direct.GetPresetsAsync(CancellationToken.None)).First(preset => preset.Token == "1").Name);
    }

    [Fact]
    public async Task A_rename_of_a_preset_that_is_not_there_is_a_404_and_a_blank_name_is_refused()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await rig.Client.GetAsync(Base + "presets");
        using var missing = new HttpRequestMessage(HttpMethod.Patch, Base + "presets/slot:99") { Content = JsonContent.Create(new { name = "x" }) };
        using var blank = new HttpRequestMessage(HttpMethod.Patch, Base + "presets/slot:1") { Content = JsonContent.Create(new { name = "   " }) };

        Assert.Equal(HttpStatusCode.NotFound, (await rig.Client.SendAsync(missing)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await rig.Client.SendAsync(blank)).StatusCode);
    }

    [Fact]
    public async Task Going_to_a_cameras_preset_is_checked_against_where_the_camera_lists_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await rig.Client.GetAsync(Base + "presets");

        JsonElement went = await PostAsync(rig, "presets/slot:1/go");
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.True(went.GetProperty("ok").GetBoolean());
        Assert.True(went.GetProperty("verified").GetBoolean());
        Assert.Equal(0.6, after.Pan!.Value, 2);
    }

    [Fact]
    public async Task Going_to_a_preset_the_camera_no_longer_has_says_so_and_nothing_moves()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await rig.Client.GetAsync(Base + "presets");
        using (OnvifPtz direct = await DriverAsync(rig.Responder))
        {
            await direct.RemovePresetAsync("1", CancellationToken.None);
        }

        JsonElement went = await PostAsync(rig, "presets/slot:1/go");

        Assert.False(went.GetProperty("ok").GetBoolean());
        Assert.False(went.GetProperty("verified").GetBoolean());
        Assert.Contains("no longer has", went.GetProperty("note").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_preset_that_is_not_in_bullseyes_list_is_a_404()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        Assert.Equal(HttpStatusCode.NotFound, (await rig.Client.PostAsJsonAsync(Base + "presets/pos:nothing/go", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Client.PostAsJsonAsync(Base + "presets/garbage/go", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Client.DeleteAsync(Base + "presets/slot:1")).StatusCode);
    }

    // ---- the self-test

    [Fact]
    public async Task The_self_test_does_nothing_without_consent()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition before = await PositionAsync(rig.Responder);

        JsonElement none = await PostAsync(rig, "self-test", new { }, HttpStatusCode.UnprocessableEntity);
        JsonElement no = await PostAsync(rig, "self-test", new { consent = false }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("consent", none.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal("urn:bullseye:problem:validation", no.GetProperty("type").GetString());
        Assert.Equal(before, await PositionAsync(rig.Responder));
        Assert.Null(rig.Host.Services.GetRequiredService<PtzStore>().Capabilities("gate"));
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Equal(2, (await direct.GetPresetsAsync(CancellationToken.None)).Count);
    }

    [Fact]
    public async Task The_self_test_of_a_good_camera_passes_everything_leaves_its_presets_alone_and_puts_it_back()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition before = await PositionAsync(rig.Responder);

        JsonElement result = await PostAsync(rig, "self-test", new { consent = true });

        JsonElement caps = result.GetProperty("capabilities");
        Assert.True(caps.GetProperty("tested").GetBoolean());
        Assert.All(AllCapabilities, name => Assert.True(caps.GetProperty(name).GetBoolean(), name));
        Assert.Empty(caps.GetProperty("reasons").EnumerateObject());
        Assert.Equal(JsonValueKind.Null, caps.GetProperty("leftoverTestPreset").ValueKind);
        Assert.Equal(0, result.GetProperty("notes").GetArrayLength());
        // A camera that can save slots saves its presets there, though it could keep positions.
        Assert.Equal("camera", caps.GetProperty("offer").GetProperty("saveStorage").GetString());
        Assert.Equal("camera", caps.GetProperty("offer").GetProperty("homeKind").GetString());
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Equal(["Door", "Gate"], (await direct.GetPresetsAsync(CancellationToken.None)).Select(preset => preset.Name).Order(StringComparer.Ordinal));
        PtzPosition after = await PositionAsync(rig.Responder);
        Assert.Equal(before.Pan!.Value, after.Pan!.Value, 1);
        Assert.Equal(before.Tilt!.Value, after.Tilt!.Value, 1);
        Assert.NotNull(rig.Host.Services.GetRequiredService<PtzStore>().Capabilities("gate")!.HomePosition);
    }

    [Fact]
    public async Task The_self_test_of_a_camera_with_fixed_slots_passes_and_the_name_given_later_stays_in_bullseye()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFixedSlots);
        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });
        Assert.True(tested.GetProperty("capabilities").GetProperty("canSavePreset").GetBoolean());

        // A camera that can save slots saves there, though it reports positions too; the camera keeps its own name for the slot.
        JsonElement saved = await PostAsync(rig, "presets", new { name = "Front gate" });
        JsonElement list = await JsonAsync(await rig.Client.GetAsync(Base + "presets"));

        Assert.True(saved.GetProperty("ok").GetBoolean());
        Assert.True(saved.GetProperty("verified").GetBoolean());
        JsonElement front = list.GetProperty("presets").EnumerateArray().First(preset => preset.GetProperty("name").GetString() == "Front gate");
        Assert.Equal("camera", front.GetProperty("kind").GetString());
        Assert.Matches("^Preset\\d{3}$", front.GetProperty("cameraName").GetString());
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.DoesNotContain(await direct.GetPresetsAsync(CancellationToken.None), preset => preset.Name == "Front gate");
    }

    [Fact]
    public async Task A_camera_that_reports_no_position_is_given_slots_and_a_fixed_slot_camera_keeps_the_bullseye_name()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzBlind with { Ptz = new SimulatedPtz { ReportsPosition = false, SupportsAbsolute = false, DropsPresetNames = true, FovTranslation = false } }, picture: true);
        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });
        JsonElement caps = tested.GetProperty("capabilities");
        Assert.True(caps.GetProperty("canMove").GetBoolean());
        Assert.False(caps.GetProperty("canReportPosition").GetBoolean());
        Assert.False(caps.GetProperty("canAbsolute").GetBoolean());
        Assert.True(caps.GetProperty("canSavePreset").GetBoolean());
        Assert.Equal("camera", caps.GetProperty("offer").GetProperty("saveStorage").GetString());
        Assert.Equal("The camera does not tell where it points.", caps.GetProperty("reasons").GetProperty("canReportPosition").GetString());

        JsonElement saved = await PostAsync(rig, "presets", new { name = "Front gate" });
        JsonElement list = await JsonAsync(await rig.Client.GetAsync(Base + "presets"));

        Assert.True(saved.GetProperty("ok").GetBoolean());
        Assert.True(saved.GetProperty("verified").GetBoolean());
        Assert.Contains("calls it 'Preset", saved.GetProperty("note").GetString(), StringComparison.Ordinal);
        JsonElement front = list.GetProperty("presets").EnumerateArray().First(preset => preset.GetProperty("name").GetString() == "Front gate");
        Assert.Equal(("camera", true), (front.GetProperty("kind").GetString(), front.GetProperty("cameraName").GetString()!.StartsWith("Preset", StringComparison.Ordinal)));

        // A second save with the same name takes another slot: duplicates are found by token, never by name.
        await PostAsync(rig, "presets", new { name = "Front gate" });
        JsonElement again = await JsonAsync(await rig.Client.GetAsync(Base + "presets"));
        Assert.Equal(2, again.GetProperty("presets").EnumerateArray().Count(preset => preset.GetProperty("name").GetString() == "Front gate"));
    }

    [Fact]
    public async Task A_camera_that_says_it_has_a_home_and_does_nothing_has_none_and_home_becomes_a_position_bullseye_keeps_with_its_button_once_set()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzHomeLies);
        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });
        JsonElement caps = tested.GetProperty("capabilities");
        Assert.False(caps.GetProperty("homeWorks").GetBoolean());
        Assert.Equal("The camera says it went home but did not move.", caps.GetProperty("reasons").GetProperty("homeWorks").GetString());
        Assert.Equal("stored", caps.GetProperty("offer").GetProperty("homeKind").GetString());
        Assert.False(caps.GetProperty("offer").GetProperty("goHome").GetBoolean());
        Assert.True(caps.GetProperty("node").GetProperty("homeClaimed").GetBoolean());

        // No home yet: the stored one is set where the camera points now, then gone to from elsewhere.
        JsonElement none = await PostAsync(rig, "home/go", null, HttpStatusCode.UnprocessableEntity);
        await PostAsync(rig, "center", new { x = 0.5, y = 0.5 });
        JsonElement set = await PostAsync(rig, "home/set");
        JsonElement afterSet = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        PtzPosition home = await PositionAsync(rig.Responder);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 500 });
        await Task.Delay(400);
        await PostAsync(rig, "stop");
        JsonElement went = await PostAsync(rig, "home/go");
        PtzPosition after = await PositionAsync(rig.Responder);

        Assert.Equal("urn:bullseye:problem:ptz-unsupported", none.GetProperty("type").GetString());
        Assert.True(set.GetProperty("verified").GetBoolean());
        Assert.True(afterSet.GetProperty("offer").GetProperty("goHome").GetBoolean());
        Assert.Contains("Nothing was written to the camera", set.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.True(went.GetProperty("verified").GetBoolean());
        Assert.Equal(home.Pan!.Value, after.Pan!.Value, 2);
        Assert.Contains("own home does not work", went.GetProperty("note").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_with_a_working_home_goes_there_and_is_seen_to_be_there()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");

        JsonElement went = await PostAsync(rig, "home/go");

        Assert.True(went.GetProperty("ok").GetBoolean());
        Assert.True(went.GetProperty("verified").GetBoolean());
        Assert.Equal(0, (await PositionAsync(rig.Responder)).Pan!.Value, 2);
    }

    [Fact]
    public async Task A_click_to_move_tells_the_ai_host_the_camera_left_home_and_a_go_home_that_it_is_back()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        var ai = (FakeAiHost)rig.Host.Services.GetRequiredService<Bullseye.Control.Host.Analysis.IAiHost>();
        var settings = rig.Host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("gate", new Bullseye.Control.Domain.Settings.SettingsLayer { DetectionEnabled = true });

        // Click-to-move is a move like any other: it reaches the AI host through the one door commands leave by.
        await PostAsync(rig, "center", new { x = 1.0, y = 0.5 });
        await ClockRig.UntilAsync(() => ai.PtzStates.Contains(("gate", false, true)));

        JsonElement went = await PostAsync(rig, "home/go");
        Assert.True(went.GetProperty("verified").GetBoolean());
        rig.Host.Time.Advance(Bullseye.Control.Domain.Analysis.PtzHomeState.SettleAfter);
        await ClockRig.UntilAsync(() => ai.PtzStates.Count > 0 && ai.PtzStates[^1] == ("gate", true, false));
        Assert.Equal(PtzOperation.GoHome, rig.Host.Services.GetRequiredService<Bullseye.Control.Host.Analysis.PtzHomeTracker>().LastMove("gate")?.Operation);
    }

    [Fact]
    public async Task A_move_made_by_others_is_caught_by_the_poll_and_the_ai_host_is_told_the_camera_is_away()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        var ai = (FakeAiHost)rig.Host.Services.GetRequiredService<Bullseye.Control.Host.Analysis.IAiHost>();
        await PostAsync(rig, "home/set");
        rig.Host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new Bullseye.Control.Domain.Settings.SettingsLayer { DetectionEnabled = true });
        await ClockRig.UntilAsync(() => ai.PtzStates.Count > 0 && ai.PtzStates[^1].AtHome);

        // The camera's own app turns it: no command of Bullseye's, no lease.
        using (OnvifPtz driver = await DriverAsync(rig.Responder))
        {
            await driver.AbsoluteMoveAsync(new PtzPosition(0.5, 0.2, null), CancellationToken.None);
        }

        await PositionAsync(rig.Responder);
        rig.Host.Time.Advance(Bullseye.Control.Host.Analysis.PtzHomeTracker.PollEvery);

        await ClockRig.UntilAsync(() => ai.PtzStates[^1] == ("gate", false, false));
    }

    [Fact]
    public async Task An_untested_camera_has_no_home_to_show_and_a_tested_one_with_a_working_home_may_go_there_and_set_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        JsonElement before = (await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"))).GetProperty("home");
        await SelfTestAsync(rig);
        JsonElement after = (await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"))).GetProperty("home");

        Assert.False(before.GetProperty("supported").GetBoolean());
        Assert.False(before.GetProperty("settable").GetBoolean());
        Assert.True(after.GetProperty("supported").GetBoolean());
        Assert.True(after.GetProperty("settable").GetBoolean());
    }

    [Fact]
    public async Task A_camera_that_takes_only_whole_second_timeouts_is_found_to_move_and_keeps_its_controls()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzWholeSecondTimeouts);

        JsonElement tested = await SelfTestAsync(rig);

        JsonElement caps = tested.GetProperty("capabilities");
        Assert.True(caps.GetProperty("canMove").GetBoolean());
        Assert.True(caps.GetProperty("canReportPosition").GetBoolean());
    }

    [Fact]
    public async Task A_camera_with_a_fixed_home_goes_there_and_does_not_offer_to_set_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFixedHome);
        JsonElement tested = await SelfTestAsync(rig);

        JsonElement caps = (await JsonAsync(await rig.Client.GetAsync(Base + "capabilities")));
        JsonElement set = await PostAsync(rig, "home/set", null, HttpStatusCode.UnprocessableEntity);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        JsonElement went = await PostAsync(rig, "home/go");

        Assert.True(tested.GetProperty("capabilities").GetProperty("homeWorks").GetBoolean());
        Assert.True(caps.GetProperty("home").GetProperty("supported").GetBoolean());
        Assert.False(caps.GetProperty("home").GetProperty("settable").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("setHome").GetBoolean());
        Assert.True(caps.GetProperty("node").GetProperty("homeClaimed").GetBoolean());
        Assert.Equal("urn:bullseye:problem:ptz-unsupported", set.GetProperty("type").GetString());
        Assert.Contains("fixed", set.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.True(went.GetProperty("ok").GetBoolean() && went.GetProperty("verified").GetBoolean());
    }

    [Fact]
    public async Task A_camera_with_no_home_and_no_position_has_no_home_in_Bullseye_and_its_test_leaves_its_position_unknown()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzNoHome, picture: true);
        await SelfTestAsync(rig);

        // Since 2026-12-06 Bullseye has no home for it. The test's own moves left it somewhere Bullseye can't see, so its position is unknown.
        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        JsonElement go = await PostAsync(rig, "home/go", null, HttpStatusCode.UnprocessableEntity);
        await PostAsync(rig, "home/set", null, HttpStatusCode.UnprocessableEntity);

        Assert.True(caps.GetProperty("noWayHome").GetBoolean());
        Assert.False(caps.GetProperty("home").GetProperty("supported").GetBoolean());
        Assert.True(caps.GetProperty("positionUnknown").GetBoolean());
        Assert.Equal("Bullseye has no home for this camera", go.GetProperty("title").GetString());
        Assert.False(caps.GetProperty("home").GetProperty("settable").GetBoolean());
        Assert.False(caps.GetProperty("node").GetProperty("homeClaimed").GetBoolean());
    }

    /// <summary>A fixed camera that announces PTZ: it takes every move and does nothing, tells no position and has no home (2026-12-08).</summary>
    private static readonly SimulatedCamera FixedWithPtz = SimulatedCamera.PtzFull with
    {
        Ptz = new SimulatedPtz { ReportsPosition = false, IgnoresContinuousMove = true, IgnoresRelativeMove = true, HomeClaimed = false },
    };

    [Fact]
    public async Task A_fixed_camera_that_announces_ptz_is_not_said_to_move_and_is_offered_nothing_that_turns_it()
    {
        // No picture: nothing confirms a move, so none counts.
        await using Rig rig = await RigAsync(FixedWithPtz);
        JsonElement tested = await SelfTestAsync(rig);
        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));

        JsonElement record = tested.GetProperty("capabilities");
        Assert.False(record.GetProperty("canMove").GetBoolean());
        Assert.True(record.GetProperty("moveUnchecked").GetBoolean());
        Assert.True(record.GetProperty("notSeenToMove").GetBoolean());
        Assert.Contains("could not confirm", record.GetProperty("reasons").GetProperty("canMove").GetString(), StringComparison.Ordinal);

        // Click to move is not tried on a camera not seen to move, so no "didn't move to the middle"; the notes say what to do instead.
        string notes = string.Join(" ", tested.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));
        Assert.DoesNotContain("middle of the picture", notes, StringComparison.Ordinal);
        Assert.Contains("switch PTZ controls off", notes, StringComparison.Ordinal);

        JsonElement offer = caps.GetProperty("offer");
        Assert.True(caps.GetProperty("hasPtz").GetBoolean());
        Assert.False(offer.GetProperty("move").GetBoolean());
        Assert.False(offer.GetProperty("zoom").GetBoolean());
        Assert.False(offer.GetProperty("nudge").GetBoolean());
        Assert.False(offer.GetProperty("center").GetBoolean());
        Assert.False(offer.GetProperty("follow").GetBoolean());
        Assert.False(offer.GetProperty("followZoom").GetBoolean());

        // The test stays, to run again (with detection on, its picture can show a move).
        Assert.True(offer.GetProperty("selfTest").GetBoolean());

        // Not moved, so not lost: its zones do not pause, and it is not a camera with no way home.
        Assert.False(caps.GetProperty("noWayHome").GetBoolean());
        Assert.False(caps.GetProperty("positionUnknown").GetBoolean());
    }

    [Fact]
    public async Task Setting_home_waits_for_the_person_who_has_the_camera_and_is_a_camera_action_for_an_editor()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);

        BecomeRole(rig.Host, "Editor");
        JsonElement set = await PostAsync(rig, "home/set");
        rig.Host.Services.GetRequiredService<PtzLeases>().TryAcquire("gate", PtzHolder.Rule("patrol"), 200, TimeSpan.FromMinutes(5));
        using HttpResponseMessage busy = await rig.Client.PostAsync(Base + "home/set", content: null);
        using HttpResponseMessage busyGo = await rig.Client.PostAsync(Base + "home/go", content: null);

        Assert.True(set.GetProperty("ok").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, busyGo.StatusCode);
    }

    [Fact]
    public async Task A_camera_that_refuses_presets_fails_that_step_and_is_told_so_in_plain_words()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzReadOnly);
        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });
        JsonElement caps = tested.GetProperty("capabilities");

        Assert.True(caps.GetProperty("canMove").GetBoolean());
        Assert.False(caps.GetProperty("canSavePreset").GetBoolean());
        Assert.Equal("This camera doesn't allow saving presets.", caps.GetProperty("reasons").GetProperty("canSavePreset").GetString());

        // It reports its position and goes to one, so a preset can still be a position.
        Assert.Equal("position", caps.GetProperty("offer").GetProperty("saveStorage").GetString());
    }

    [Fact]
    public async Task A_camera_that_would_not_take_a_slot_preset_and_cannot_report_a_position_cannot_save_at_all()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzReadOnly with { Ptz = new SimulatedPtz { RefusesPresetWrites = true, ReportsPosition = false, SupportsAbsolute = false } });
        await PostAsync(rig, "self-test", new { consent = true });

        JsonElement body = await PostAsync(rig, "presets", new { name = "Porch" }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:ptz-cannot-save-presets", body.GetProperty("type").GetString());
        Assert.Equal("This camera doesn't allow saving presets", body.GetProperty("title").GetString());
        Assert.Equal("This camera doesn't allow saving presets.", body.GetProperty("detail").GetString());
        string logs = rig.Host.Logs.Text;
        Assert.DoesNotContain("Presets cannot be saved", logs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_with_all_its_preset_slots_in_use_is_not_tested_for_saving_and_nothing_of_the_users_is_overwritten()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { PresetSlots = 2 } });

        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });

        JsonElement caps = tested.GetProperty("capabilities");
        Assert.False(caps.GetProperty("canSavePreset").GetBoolean());
        Assert.Contains("all in use", caps.GetProperty("reasons").GetProperty("canSavePreset").GetString(), StringComparison.Ordinal);
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Equal(["Door", "Gate"], (await direct.GetPresetsAsync(CancellationToken.None)).Select(preset => preset.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_camera_that_hides_its_preset_limit_and_refuses_a_new_preset_when_full_gets_a_plain_no_free_slot_answer()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzBlind with { Ptz = new SimulatedPtz { ReportsPosition = false, SupportsAbsolute = false, FovTranslation = false, PresetSlots = 3, HidesPresetLimit = true } });
        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });
        Assert.True(tested.GetProperty("capabilities").GetProperty("canSavePreset").GetBoolean());
        await PostAsync(rig, "presets", new { name = "One" });

        JsonElement full = await PostAsync(rig, "presets", new { name = "Two" }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:ptz-cannot-save-presets", full.GetProperty("type").GetString());
        Assert.Equal("The camera has no free preset slot", full.GetProperty("title").GetString());
        Assert.DoesNotContain("TooManyPresets", full.ToString(), StringComparison.Ordinal);
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Equal(["Door", "Gate", "One"], (await direct.GetPresetsAsync(CancellationToken.None)).Select(preset => preset.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_camera_that_will_not_remove_the_test_preset_keeps_one_and_the_result_names_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { IgnoresPresetRemoval = true } });

        JsonElement tested = await PostAsync(rig, "self-test", new { consent = true });

        JsonElement caps = tested.GetProperty("capabilities");
        Assert.True(caps.GetProperty("canSavePreset").GetBoolean());
        Assert.False(caps.GetProperty("canRemovePreset").GetBoolean());
        Assert.Equal("3", caps.GetProperty("leftoverTestPreset").GetString());
        Assert.Contains(tested.GetProperty("notes").EnumerateArray(), note => note.GetString()!.Contains("remains on it", StringComparison.Ordinal));
        Assert.Equal("The camera said it removed the preset, but the preset is still in its list.", caps.GetProperty("reasons").GetProperty("canRemovePreset").GetString());
    }

    [Fact]
    public async Task The_result_of_a_test_is_kept_and_read_back_without_asking_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PostAsync(rig, "self-test", new { consent = true });

        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));

        Assert.True(caps.GetProperty("tested").GetBoolean());
        Assert.Equal(rig.Host.Time.GetUtcNow(), caps.GetProperty("testedAt").GetDateTimeOffset());
        Assert.True(caps.GetProperty("offer").GetProperty("savePreset").GetBoolean());
        Assert.True(caps.GetProperty("offer").GetProperty("goHome").GetBoolean());
    }

    // ---- presets after the test

    [Fact]
    public async Task A_camera_that_cannot_save_slots_but_reports_positions_saves_a_position_in_bullseye_and_goes_to_it_and_checks()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzReadOnly);
        await SelfTestAsync(rig);
        await PostAsync(rig, "center", new { x = 1.0, y = 0.5 });
        PtzPosition at = await PositionAsync(rig.Responder);

        JsonElement saved = await PostAsync(rig, "presets", new { name = "Porch" });
        string key = saved.GetProperty("preset").GetProperty("key").GetString()!;
        await PostAsync(rig, "move", new { pan = -1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        JsonElement went = await PostAsync(rig, $"presets/{key}/go");

        Assert.StartsWith("pos:", key, StringComparison.Ordinal);
        Assert.True(saved.GetProperty("verified").GetBoolean());
        Assert.Contains("Nothing was written to the camera", saved.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.True(went.GetProperty("verified").GetBoolean());
        Assert.Equal(at.Pan!.Value, (await PositionAsync(rig.Responder)).Pan!.Value, 2);
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Equal(2, (await direct.GetPresetsAsync(CancellationToken.None)).Count);
    }

    [Fact]
    public async Task A_slot_preset_is_saved_read_back_gone_to_and_removed_from_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);

        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        JsonElement saved = await PostAsync(rig, "presets", new { name = "Porch" });
        string key = saved.GetProperty("preset").GetProperty("key").GetString()!;

        Assert.StartsWith("slot:", key, StringComparison.Ordinal);
        Assert.True(saved.GetProperty("ok").GetBoolean());
        Assert.True(saved.GetProperty("verified").GetBoolean());
        using (OnvifPtz direct = await DriverAsync(rig.Responder))
        {
            Assert.Contains(await direct.GetPresetsAsync(CancellationToken.None), preset => preset.Token == key[5..] && preset.Name == "Porch");
        }

        using HttpResponseMessage deleted = await rig.Client.DeleteAsync(Base + "presets/" + key);
        JsonElement body = await JsonAsync(deleted);
        using OnvifPtz after = await DriverAsync(rig.Responder);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.True(body.GetProperty("result").GetProperty("verified").GetBoolean());
        Assert.DoesNotContain(await after.GetPresetsAsync(CancellationToken.None), preset => preset.Token == key[5..]);
        Assert.Null(store.Find("gate", key));
    }

    // ---- slots asked for, and saving a view over a preset

    /// <summary>Something that uses one preset, as a patrol or a rule will.</summary>
    private sealed class OneUse(string key) : IPtzPresetUsers
    {
        public IReadOnlyList<PtzPresetUse> UsesOf(string cameraId, string presetKey) => presetKey == key ? [new PtzPresetUse("patrol", "A patrol stops here.")] : [];
    }

    private static async Task<JsonElement> RewriteAsync(Rig rig, string key, HttpStatusCode expected = HttpStatusCode.OK, bool force = false)
    {
        using HttpResponseMessage response = await rig.Client.PostAsync(Base + $"presets/{key}/rewrite" + (force ? "?force=true" : string.Empty), content: null);
        Assert.Equal(expected, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<PtzPreset> SlotAsync(Rig rig, string token)
    {
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        return (await direct.GetPresetsAsync(CancellationToken.None)).Single(preset => preset.Token == token);
    }

    [Fact]
    public async Task A_new_preset_on_a_camera_that_can_save_slots_and_report_positions_goes_into_a_slot()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);

        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        JsonElement saved = await PostAsync(rig, "presets", new { name = "Porch" });

        Assert.Equal("camera", caps.GetProperty("offer").GetProperty("saveStorage").GetString());
        Assert.Equal("camera", saved.GetProperty("preset").GetProperty("kind").GetString());
        Assert.StartsWith("slot:", saved.GetProperty("preset").GetProperty("key").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_preset_saved_in_a_free_slot_the_person_names_uses_that_slot_and_reports_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);

        JsonElement saved = await PostAsync(rig, "presets", new { name = "Porch", slot = " 7 " });

        JsonElement preset = saved.GetProperty("preset");
        Assert.True(saved.GetProperty("ok").GetBoolean() && saved.GetProperty("verified").GetBoolean());
        Assert.Equal("slot:7", preset.GetProperty("key").GetString());
        Assert.Equal("7", preset.GetProperty("token").GetString());
        Assert.Contains("Saved in slot 7", saved.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("would not use", saved.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Equal("Porch", (await SlotAsync(rig, "7")).Name);
    }

    [Fact]
    public async Task A_new_preset_asked_for_in_a_slot_that_holds_one_is_refused_and_the_camera_is_untouched()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        PtzPreset door = await SlotAsync(rig, "1");
        await PostAsync(rig, "center", new { x = 1.0, y = 0.5 });

        JsonElement refused = await PostAsync(rig, "presets", new { name = "Porch", slot = "1" }, HttpStatusCode.Conflict);

        Assert.Equal("urn:bullseye:problem:ptz-slot-taken", refused.GetProperty("type").GetString());
        Assert.Equal("Slot 1 already holds a preset", refused.GetProperty("title").GetString());
        Assert.Equal("Use Rewrite on that preset to save this view over it.", refused.GetProperty("detail").GetString());
        PtzPreset after = await SlotAsync(rig, "1");
        Assert.Equal(door.Name, after.Name);
        Assert.Equal(door.Position!.Value.Pan!.Value, after.Position!.Value.Pan!.Value, 3);
    }

    [Fact]
    public async Task A_camera_that_will_not_take_a_new_slot_token_saves_in_a_slot_it_picks_and_the_note_names_both()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { RefusesNewSlotTokens = true } });
        await SelfTestAsync(rig);

        JsonElement saved = await PostAsync(rig, "presets", new { name = "Porch", slot = "7" });

        string token = saved.GetProperty("preset").GetProperty("token").GetString()!;
        Assert.True(saved.GetProperty("ok").GetBoolean() && saved.GetProperty("verified").GetBoolean());
        Assert.NotEqual("7", token);
        Assert.Contains($"The camera would not use slot 7, so it saved in slot {token}.", saved.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Equal("Porch", (await SlotAsync(rig, token)).Name);
    }

    [Fact]
    public async Task A_slot_asked_of_a_camera_whose_presets_are_positions_is_refused_as_a_bad_request()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzReadOnly);
        await SelfTestAsync(rig);

        JsonElement refused = await PostAsync(rig, "presets", new { name = "Porch", slot = "3" }, HttpStatusCode.UnprocessableEntity);
        JsonElement bad = await PostAsync(rig, "presets", new { name = "Porch", slot = new string('9', 120) }, HttpStatusCode.UnprocessableEntity);

        Assert.Contains("\"slot\"", refused.ToString(), StringComparison.Ordinal);
        Assert.Contains("\"slot\"", bad.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rewriting_a_slot_preset_keeps_its_key_and_name_sends_the_cameras_own_name_and_checks_the_list()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        await rig.Client.GetAsync(Base + "presets");
        using (HttpResponseMessage renamed = await rig.Client.PatchAsJsonAsync(Base + "presets/slot:1", new { name = "Front door" }))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        }

        await PostAsync(rig, "center", new { x = 0.0, y = 0.5 });
        PtzPosition at = await PositionAsync(rig.Responder);

        JsonElement body = await RewriteAsync(rig, "slot:1");

        JsonElement result = body.GetProperty("result");
        Assert.True(result.GetProperty("ok").GetBoolean() && result.GetProperty("verified").GetBoolean());
        Assert.Contains("Saved this view over slot 1 and found it in the camera's list.", result.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Equal("slot:1", result.GetProperty("preset").GetProperty("key").GetString());
        Assert.Equal("Front door", result.GetProperty("preset").GetProperty("name").GetString());
        Assert.Equal(0, body.GetProperty("uses").GetArrayLength());
        PtzPreset slot = await SlotAsync(rig, "1");
        Assert.Equal("Door", slot.Name);
        Assert.Equal(at.Pan!.Value, slot.Position!.Value.Pan!.Value, 2);
        StoredPreset stored = rig.Host.Services.GetRequiredService<PtzStore>().Find("gate", "slot:1")!;
        Assert.Equal(("Front door", "Door"), (stored.Name, stored.CameraName));
        Assert.Equal(at.Pan!.Value, stored.Position!.Value.Pan!.Value, 2);
    }

    [Fact]
    public async Task Rewriting_a_preset_something_uses_lists_the_uses_and_touches_nothing_until_forced()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, users: new OneUse("slot:1"));
        await SelfTestAsync(rig);
        await rig.Client.GetAsync(Base + "presets");
        PtzPreset door = await SlotAsync(rig, "1");
        await PostAsync(rig, "center", new { x = 0.0, y = 0.5 });

        JsonElement refused = await RewriteAsync(rig, "slot:1", HttpStatusCode.Conflict);
        PtzPreset untouched = await SlotAsync(rig, "1");
        JsonElement forced = await RewriteAsync(rig, "slot:1", force: true);

        Assert.Equal("urn:bullseye:problem:ptz-preset-in-use", refused.GetProperty("type").GetString());
        Assert.Equal(["patrol"], refused.GetProperty("uses").EnumerateArray().Select(use => use.GetProperty("kind").GetString()));
        Assert.Equal(door.Position!.Value.Pan!.Value, untouched.Position!.Value.Pan!.Value, 3);
        Assert.True(forced.GetProperty("result").GetProperty("ok").GetBoolean());
        Assert.Equal(["patrol"], forced.GetProperty("uses").EnumerateArray().Select(use => use.GetProperty("kind").GetString()));
        Assert.NotEqual(door.Position!.Value.Pan!.Value, (await SlotAsync(rig, "1")).Position!.Value.Pan!.Value, 2);
    }

    [Fact]
    public async Task Rewriting_home_or_a_preset_the_camera_dropped_is_refused_in_plain_words()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzHomeLies);
        await SelfTestAsync(rig);
        await PostAsync(rig, "home/set");
        await rig.Client.GetAsync(Base + "presets");
        using (OnvifPtz direct = await DriverAsync(rig.Responder))
        {
            await direct.RemovePresetAsync("1", CancellationToken.None);
        }

        await rig.Client.GetAsync(Base + "presets");

        JsonElement home = await RewriteAsync(rig, "pos:home", HttpStatusCode.UnprocessableEntity);
        JsonElement dropped = await RewriteAsync(rig, "slot:1", HttpStatusCode.UnprocessableEntity);

        Assert.Equal("urn:bullseye:problem:ptz-unsupported", home.GetProperty("type").GetString());
        Assert.Contains("Set home", home.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal("The camera no longer has this preset", dropped.GetProperty("title").GetString());
        using OnvifPtz after = await DriverAsync(rig.Responder);
        Assert.DoesNotContain(await after.GetPresetsAsync(CancellationToken.None), preset => preset.Token == "1");
    }

    [Fact]
    public async Task Rewriting_a_position_preset_moves_its_position_in_bullseye_and_writes_nothing_to_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzReadOnly);
        await SelfTestAsync(rig);
        JsonElement saved = await PostAsync(rig, "presets", new { name = "Porch" });
        string key = saved.GetProperty("preset").GetProperty("key").GetString()!;
        await PostAsync(rig, "center", new { x = 1.0, y = 0.5 });
        PtzPosition at = await PositionAsync(rig.Responder);

        JsonElement body = await RewriteAsync(rig, key);

        JsonElement result = body.GetProperty("result");
        Assert.StartsWith("pos:", key, StringComparison.Ordinal);
        Assert.True(result.GetProperty("ok").GetBoolean() && result.GetProperty("verified").GetBoolean());
        Assert.Contains("Nothing was written to the camera", result.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Equal((key, "Porch"), (result.GetProperty("preset").GetProperty("key").GetString(), result.GetProperty("preset").GetProperty("name").GetString()));
        StoredPreset stored = rig.Host.Services.GetRequiredService<PtzStore>().Find("gate", key)!;
        Assert.Equal(at.Pan!.Value, stored.Position!.Value.Pan!.Value, 2);
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Equal(2, (await direct.GetPresetsAsync(CancellationToken.None)).Count);
    }

    [Fact]
    public async Task Deleting_what_the_home_position_uses_needs_force_and_lists_what_uses_it()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzHomeLies);
        await SelfTestAsync(rig);
        await PostAsync(rig, "home/set");
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { ["ptz.return_home_after"] = JsonDocument.Parse("45").RootElement });

        using HttpResponseMessage refused = await rig.Client.DeleteAsync(Base + "presets/pos:home");
        JsonElement body = await JsonAsync(refused);
        using HttpResponseMessage forced = await rig.Client.DeleteAsync(Base + "presets/pos:home?force=true");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:bullseye:problem:ptz-preset-in-use", body.GetProperty("type").GetString());
        Assert.Equal(["home", "return-home"], body.GetProperty("uses").EnumerateArray().Select(use => use.GetProperty("kind").GetString()));
        Assert.Contains("45 seconds", body.GetProperty("uses")[1].GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, forced.StatusCode);
        Assert.Null(rig.Host.Services.GetRequiredService<PtzStore>().Find("gate", PtzKeys.Home));
    }

    [Fact]
    public async Task A_position_preset_and_one_the_camera_dropped_can_be_deleted_without_asking_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await rig.Client.GetAsync(Base + "presets");
        using (OnvifPtz direct = await DriverAsync(rig.Responder))
        {
            await direct.RemovePresetAsync("1", CancellationToken.None);
        }

        await rig.Client.GetAsync(Base + "presets");
        using HttpResponseMessage deleted = await rig.Client.DeleteAsync(Base + "presets/slot:1");

        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Contains("no longer had it", (await JsonAsync(deleted)).GetProperty("result").GetProperty("note").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_that_failed_the_removal_in_its_self_test_keeps_the_slot_and_says_why()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { IgnoresPresetRemoval = true } });
        await PostAsync(rig, "self-test", new { consent = true });
        await rig.Client.GetAsync(Base + "presets");

        using HttpResponseMessage response = await rig.Client.DeleteAsync(Base + "presets/slot:1");
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("This camera doesn't allow removing presets", body.GetProperty("title").GetString());
        Assert.NotNull(rig.Host.Services.GetRequiredService<PtzStore>().Find("gate", "slot:1"));
    }

    private sealed class ModelCannotRemove : IPtzQuirkProfiles
    {
        public PtzQuirk? Lookup(string manufacturer, string model) => new(CanSavePreset: false, CanRemovePreset: false);
    }

    [Fact]
    public async Task A_model_profile_that_says_no_to_removal_counts_as_known_for_an_untested_camera_in_the_offer_and_the_refusal()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, quirks: new ModelCannotRemove());
        await rig.Client.GetAsync(Base + "presets");

        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        using HttpResponseMessage response = await rig.Client.DeleteAsync(Base + "presets/slot:1");
        JsonElement body = await JsonAsync(response);

        Assert.False(caps.GetProperty("tested").GetBoolean());
        Assert.False(caps.GetProperty("offer").GetProperty("removePreset").GetBoolean());
        Assert.Equal("This camera model can't remove presets from the camera.", caps.GetProperty("reasons").GetProperty("canRemovePreset").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("This camera model can't remove presets from the camera.", body.GetProperty("detail").GetString());
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.Contains(await direct.GetPresetsAsync(CancellationToken.None), preset => preset.Token == "1");
    }

    [Fact]
    public async Task A_camera_that_was_not_tested_is_offered_removal_and_removes_the_preset_from_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await rig.Client.GetAsync(Base + "presets");

        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        using HttpResponseMessage response = await rig.Client.DeleteAsync(Base + "presets/slot:1");
        JsonElement body = await JsonAsync(response);

        Assert.True(caps.GetProperty("offer").GetProperty("removePreset").GetBoolean());
        Assert.False(caps.GetProperty("canRemovePreset").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("result").GetProperty("verified").GetBoolean());
        using OnvifPtz direct = await DriverAsync(rig.Responder);
        Assert.DoesNotContain(await direct.GetPresetsAsync(CancellationToken.None), preset => preset.Token == "1");
    }

    [Fact]
    public async Task A_camera_that_was_not_tested_and_will_not_remove_the_preset_says_so_and_the_preset_stays()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz { IgnoresPresetRemoval = true } });
        await rig.Client.GetAsync(Base + "presets");

        using HttpResponseMessage response = await rig.Client.DeleteAsync(Base + "presets/slot:1");
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(body.GetProperty("result").GetProperty("ok").GetBoolean());
        Assert.Contains("still in its list", body.GetProperty("result").GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Contains("Run the PTZ test to check what this camera supports.", body.GetProperty("result").GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.NotNull(rig.Host.Services.GetRequiredService<PtzStore>().Find("gate", "slot:1"));
    }

    // ---- the camera goes, its PTZ records go

    [Fact]
    public async Task Deleting_a_camera_deletes_its_capabilities_and_presets()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        await rig.Client.GetAsync(Base + "presets");
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        Assert.NotNull(store.Capabilities("gate"));
        Assert.NotEmpty(store.Presets("gate"));

        rig.Host.Services.GetRequiredService<CameraStore>().Delete("gate");

        Assert.Null(store.Capabilities("gate"));
        Assert.Empty(store.Presets("gate"));
    }

    // ---- faults and secrets

    [Fact]
    public async Task A_camera_that_cannot_be_reached_is_a_422_that_names_no_address_and_a_missing_camera_is_a_404()
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzFull, TimeProvider.System);
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new SimulatedCameraHandler(responder) { Unreachable = true });
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 PTZ", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", CameraPassword, new Uri("rtsp://192.0.2.10/main"), null));

        using HttpResponseMessage response = await host.Client.PostAsJsonAsync(Base + "move", new { pan = 1 });
        string text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("camera-unreachable", text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2", text, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsJsonAsync("api/v1/devices/nowhere/ptz/move", new { pan = 1 })).StatusCode);
    }

    [Fact]
    public async Task The_actions_are_logged_as_who_did_what_and_what_came_of_it_with_no_login_or_name()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        await PostAsync(rig, "presets", new { name = "Porch secret-name" });

        string logs = rig.Host.Logs.Text;

        Assert.Contains("PTZ self-test on device gate by admin: done", logs, StringComparison.Ordinal);
        Assert.Contains("PTZ save-preset on device gate by admin: done and seen", logs, StringComparison.Ordinal);
        Assert.DoesNotContain(CameraPassword, logs, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-name", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("device_service", logs, StringComparison.Ordinal);
    }

    // ---- the return home after idle time

    [Fact]
    public async Task A_camera_goes_home_after_the_idle_time_and_is_seen_there()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { ["ptz.return_home_after"] = JsonDocument.Parse("40").RootElement });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        PtzIdleHome idle = rig.Host.Services.GetRequiredService<PtzIdleHome>();
        Assert.True((await PositionAsync(rig.Responder)).Pan > 0.05);

        // The lease ends two seconds after the stop; the camera is idle from then.
        rig.Host.Time.Advance(PtzLeases.Grace + TimeSpan.FromSeconds(39));
        await idle.RunOnceAsync(CancellationToken.None);
        Assert.True((await PositionAsync(rig.Responder)).Pan > 0.05);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(2));
        await idle.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, (await PositionAsync(rig.Responder)).Pan!.Value, 2);
        Assert.Contains("was sent home after idle time (took it: True, seen there: True)", rig.Host.Logs.Text, StringComparison.Ordinal);
        Assert.Empty(rig.Host.Services.GetRequiredService<PtzLeases>().Idle());
    }

    [Fact]
    public async Task A_camera_with_the_setting_at_zero_stays_where_it_is()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        PtzPosition moved = await PositionAsync(rig.Responder);

        rig.Host.Time.Advance(TimeSpan.FromHours(2));
        await rig.Host.Services.GetRequiredService<PtzIdleHome>().RunOnceAsync(CancellationToken.None);

        Assert.Equal(moved, await PositionAsync(rig.Responder));
        Assert.Empty(rig.Host.Services.GetRequiredService<PtzLeases>().Idle());
    }

    [Fact]
    public async Task A_person_who_takes_the_camera_before_the_idle_time_ends_stops_the_move_home()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { ["ptz.return_home_after"] = JsonDocument.Parse("10").RootElement });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        rig.Host.Time.Advance(TimeSpan.FromSeconds(8));
        await PostAsync(rig, "move", new { tilt = 0.2, timeoutMs = 100 });
        PtzPosition held = await PositionAsync(rig.Responder);

        rig.Host.Time.Advance(TimeSpan.FromSeconds(9));
        await rig.Host.Services.GetRequiredService<PtzIdleHome>().RunOnceAsync(CancellationToken.None);

        // The move's own lease (30 s) is still live: nobody has gone home.
        Assert.Equal(held, await PositionAsync(rig.Responder));
    }

    [Fact]
    public async Task The_return_home_leaves_a_camera_with_no_way_home_alone_and_counts_no_failure()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzBlind, picture: true);
        await SelfTestAsync(rig);
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { ["ptz.return_home_after"] = JsonDocument.Parse("5").RootElement });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 200 });
        await PostAsync(rig, "stop");
        rig.Host.Time.Advance(TimeSpan.FromSeconds(30));

        await rig.Host.Services.GetRequiredService<PtzIdleHome>().RunOnceAsync(CancellationToken.None);

        Assert.Empty(rig.Host.Services.GetRequiredService<PtzLeases>().Idle());
        Assert.DoesNotContain("was not sent home after idle time", rig.Host.Logs.Text, StringComparison.Ordinal);
    }
}
