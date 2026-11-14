using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Autotrack;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Google.Protobuf;
using Zone = Bullseye.Control.Domain.Analysis.Zone;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The automatic start from a filter (1k Task 11, D13): the whole control host in memory, a simulated PTZ camera <c>gate</c> with a zone Drive (and Lawn), a
/// plain camera <c>yard</c>, a public filter "Dune people" (a person in Drive) carrying a <c>ptz_autotrack</c> rule for <c>gate</c>, and tracks fed through
/// the ingest as the AI host sends them. Firings are waited for on the starter; a check that something started nothing is closed by a later track that does.
/// </summary>
public class AutotrackRuleStarterTests
{
    private const string Drive = "z-drive";
    private const string Lawn = "z-lawn";

    private static readonly PtzOptions FastOptions = new()
    {
        MinInterval = TimeSpan.Zero,
        MinMove = TimeSpan.Zero,
        DirectionGap = TimeSpan.Zero,
        HeldCameraTimeout = TimeSpan.Zero,
        HeldRefresh = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,
        SessionIdle = TimeSpan.FromSeconds(5),
    };

    private sealed record Rig(ControlHostFixture Host, string Filter, string Site, DateTimeOffset Start) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public AutotrackService Autotrack => Host.Services.GetRequiredService<AutotrackService>();

        public AutotrackRuleStarter Starter => Host.Services.GetRequiredService<AutotrackRuleStarter>();

        public FakeAiHost Ai => (FakeAiHost)Host.Services.GetRequiredService<IAiHost>();

        public List<AutotrackChangeModel> Changes { get; } = [];

        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public string TrackId(int n) => $"{Site}:{AnalysisResultsIngestTests.S1}:{n}";

        public void Set(Dictionary<string, object> values)
        {
            SettingsSaveResult saved = Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", values.ToDictionary(pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value)));
            Assert.True(saved.IsSaved, string.Join(", ", saved.Problems.Select(problem => problem.Problem.ToString())));
        }

        /// <summary>One change of track <paramref name="n"/> on <paramref name="camera"/>, fed to the ingest as the AI host sends it.</summary>
        public void Track(string phase, int n, string label = "person", string? entered = null, string camera = "gate", bool ended = false)
        {
            DateTimeOffset now = Host.Time.GetUtcNow();
            var change = new TrackChange
            {
                CameraId = camera,
                TrackId = TrackId(n),
                Phase = phase,
                Label = label,
                MaxScore = 0.8,
                StartUnixMs = Start.ToUnixTimeMilliseconds(),
                EndUnixMs = ended ? now.ToUnixTimeMilliseconds() : 0,
                BoxPath = ByteString.CopyFrom([(byte)n]),
                GroundPointPath = ByteString.CopyFrom([9]),
                BestFrameAtUnixMs = Start.AddSeconds(1).ToUnixTimeMilliseconds(),
                BestFrameJpeg = phase == "confirmed" ? ByteString.CopyFrom([0xff, 0xd8, 0xff, 0xe0, (byte)n]) : ByteString.Empty,
                Model = "yolo11n",
                ModelVersion = "2026.10",
            };
            if (entered is not null)
            {
                change.EnteredNow.Add(entered);
                change.Zones.Add(new ZoneVisit { ZoneId = entered, InUnixMs = now.ToUnixTimeMilliseconds() });
            }

            Host.Services.GetRequiredService<AnalysisResultsIngest>().Apply(new AnalysisResult { Track = change });
        }

        /// <summary>A person confirmed on the gate and walking into Drive: the filter's match.</summary>
        public void Walk(int n, string label = "person", string zone = Drive, string camera = "gate")
        {
            Track("confirmed", n, label, camera: camera);
            Track("updated", n, label, zone, camera);
        }

        public IReadOnlyList<AutotrackRuleFiring> FiringsOf(int n) => [.. Starter.Firings.Where(firing => firing.TrackId == TrackId(n))];

        public async Task UntilAsync(Func<bool> done, string what, TimeSpan? step = null)
        {
            for (int i = 0; i < 400 && !done(); i++)
            {
                await Autotrack.SettledAsync();
                if (done())
                {
                    break;
                }

                if (step is { } advance)
                {
                    Host.Time.Advance(advance);
                }

                await Task.Delay(10);
            }

            Assert.True(done(), what);
        }

        /// <summary>Waits until track <paramref name="n"/> has fired: every change before it on the bus was handled.</summary>
        public Task FiredAsync(int n) => UntilAsync(() => FiringsOf(n).Count > 0, $"track {n} fired");

        public async Task<HttpResponseMessage> AddRuleAsync(string filterId, string camera = "gate", HttpClient? client = null) =>
            await (client ?? Client).PostAsJsonAsync($"api/v1/filters/{filterId}/rules", new { kind = "ptz_autotrack", @params = new { camera_id = camera } });

        public AutotrackChangeModel? Last(string state)
        {
            lock (Changes)
            {
                return Changes.LastOrDefault(change => change.State == state);
            }
        }
    }

    private static async Task<Rig> RigAsync(bool withRule = true)
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzFull with { Ptz = new SimulatedPtz() }, TimeProvider.System);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            var handler = new SimulatedCameraHandler(responder);
            services.AddSingleton<OnvifConnector>(_ => _ => handler);
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(FastOptions);
        });
        await host.SignInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        cameras.Add(
            new CameraRecord("gate", "Gate", "CameraSim", "PTZ", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        cameras.Add(
            new CameraRecord("yard", "Yard", "Vendor", "Model", "192.0.2.11", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("u", "p", new Uri("rtsp://192.0.2.11/live"), null));
        host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", new PtzCapabilities
        {
            CanMove = true,
            CanReportPosition = true,
            CanAbsolute = true,
            CanSavePreset = true,
            CanRemovePreset = true,
            HomeWorks = true,
            CanMoveDiagonally = true,
            TestedAt = host.Time.GetUtcNow(),
        });
        ZonePoint[] square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate",
        [
            new Zone(Drive, "Drive", ZoneKind.Alert, square, ["person", "vehicle"], null, null, "zone-1"),
            new Zone(Lawn, "Lawn", ZoneKind.Alert, square, ["person", "vehicle"], null, null, "zone-2"),
        ]));

        // A person in Drive, on any camera.
        var conditions = new FilterConditions([new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ById(Drive)))]);
        Filter filter = host.Services.GetRequiredService<FilterStore>().AddPublic("admin", "Dune people", conditions).Filter!;
        var rig = new Rig(host, filter.Id, host.Services.GetRequiredService<ControlDatabase>().SiteId(), host.Time.GetUtcNow().AddMinutes(-1));
        rig.Set(new() { ["autotrack.enabled"] = true, ["detection.enabled"] = true });
        rig.Ai.FollowReply = request => new FollowReply
        {
            TrackId = request.TrackId.Length > 0 ? request.TrackId : "gate:clicked",
            Label = "person",
            Box = new FrameBox { X1 = 0.46f, Y1 = 0.4f, X2 = 0.54f, Y2 = 0.7f },
        };
        rig.Autotrack.Subscribe(change =>
        {
            lock (rig.Changes)
            {
                rig.Changes.Add(change);
            }
        });
        if (withRule)
        {
            using HttpResponseMessage made = await rig.AddRuleAsync(filter.Id);
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        }

        return rig;
    }

    [Fact]
    public async Task A_filter_match_on_the_PTZ_camera_starts_following_that_track()
    {
        await using Rig rig = await RigAsync();

        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "a follow started");

        // That track, by its id: no pick by point, at autotrack's priority, named by the filter for Live's badge.
        FollowRequest asked = Assert.Single(rig.Ai.Follows, request => !request.Stop);
        Assert.Equal(rig.TrackId(1), asked.TrackId);
        AutotrackChangeModel started = rig.Last("started")!;
        Assert.Equal((rig.TrackId(1), "filter", rig.Filter, "Dune people"), (started.TrackId, started.StartedBy, started.FilterId, started.FilterName));
        Assert.Equal(PtzLeases.AutotrackPriority, rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate")!.Priority);
        Assert.Equal(AutotrackRuleOutcome.Started, rig.FiringsOf(1)[^1].Outcome);
        Assert.Equal("Dune people", rig.Autotrack.State("gate").FilterName);
        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains("Autotrack rule of filter", StringComparison.Ordinal) && line.ToString().Contains("started", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_match_outside_the_filters_zone_starts_nothing()
    {
        await using Rig rig = await RigAsync();

        // Confirmed with no zone, then into Lawn: the filter asks for Drive.
        rig.Walk(1, zone: Lawn);
        rig.Walk(2);
        await rig.FiredAsync(2);

        Assert.Empty(rig.FiringsOf(1));
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(1));
        Assert.Equal(rig.TrackId(2), rig.Last("started")!.TrackId);
    }

    [Fact]
    public async Task A_match_of_a_type_the_filter_lacks_starts_nothing()
    {
        await using Rig rig = await RigAsync();

        // A vehicle in Drive: the filter asks for a person.
        rig.Walk(1, label: "vehicle");
        rig.Walk(2);
        await rig.FiredAsync(2);

        Assert.Empty(rig.FiringsOf(1));
        Assert.Equal(rig.TrackId(2), rig.Last("started")!.TrackId);
    }

    [Fact]
    public async Task A_match_on_another_camera_does_nothing()
    {
        await using Rig rig = await RigAsync();
        ZonePoint[] square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];
        Assert.True(rig.Host.Services.GetRequiredService<ZoneStore>().Replace("yard", [new Zone("z-yard-drive", "Drive", ZoneKind.Alert, square, ["person"], null, null, "zone-1")]));

        // The yard's person passes the filter (any camera), but the rule names the gate: handoff is Phase 3.
        rig.Walk(1, zone: "z-yard-drive", camera: "yard");
        rig.Walk(2);
        await rig.FiredAsync(2);

        Assert.DoesNotContain(rig.Starter.Firings, firing => firing.CameraId == "yard");
        Assert.All(rig.Ai.Follows.Where(request => !request.Stop), request => Assert.Equal("gate", request.CameraId));
    }

    [Fact]
    public async Task A_second_match_while_following_keeps_the_current_target_and_is_logged()
    {
        await using Rig rig = await RigAsync();
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first follow started");

        rig.Walk(2);
        await rig.FiredAsync(2);

        // Each of its event's changes on the bus is a firing (its start and its update into Drive), every one keeping the target.
        Assert.All(rig.FiringsOf(2), second => Assert.Equal((AutotrackRuleOutcome.Running, rig.TrackId(1)), (second.Outcome, second.FollowedTrackId)));
        Assert.Equal(rig.TrackId(1), rig.Autotrack.State("gate").TrackId);
        Assert.DoesNotContain(rig.Ai.Follows, request => request.TrackId == rig.TrackId(2));
        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains($"already following track {rig.TrackId(1)}", StringComparison.Ordinal));

        // Said once per track, however often its event is updated.
        rig.Track("updated", 2, entered: Lawn);
        rig.Walk(3);
        await rig.FiredAsync(3);
        Assert.Single(rig.Host.Logs.Lines, line => line.ToString().Contains($"track {rig.TrackId(2)}", StringComparison.Ordinal) && line.ToString().Contains("already following", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_click_replaces_a_rule_started_target()
    {
        await using Rig rig = await RigAsync();
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the rule's follow started");

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/follow") { Content = JsonContent.Create(new { x = 0.5, y = 0.5 }) };
        request.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
        using HttpResponseMessage clicked = await rig.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, clicked.StatusCode);
        await rig.UntilAsync(() => rig.Autotrack.State("gate").TrackId == "gate:clicked", "the click's target followed");
        Assert.Equal("person", rig.Autotrack.State("gate").StartedBy);
        Assert.Null(rig.Autotrack.State("gate").FilterName);
    }

    [Fact]
    public async Task No_automatic_start_until_back_at_the_return_point_and_the_cooldown_passed()
    {
        await using Rig rig = await RigAsync();
        rig.Set(new() { ["autotrack.lost_after"] = 1, ["autotrack.cooldown"] = 30 });
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the first follow started");

        // Not seen: lost, then back home, and the end is said once the camera is back.
        await rig.UntilAsync(() => rig.Last("ended") is not null, "the follow ended", TimeSpan.FromMilliseconds(200));
        Assert.Equal("lost", rig.Last("ended")!.Reason);

        rig.Walk(2);
        await rig.FiredAsync(2);
        Assert.Equal(AutotrackRuleOutcome.Cooldown, rig.FiringsOf(2)[^1].Outcome);

        // A Stop leaves the camera where it is: not back, however long after.
        rig.Host.Time.Advance(TimeSpan.FromSeconds(31));
        rig.Track("updated", 2, entered: Drive);
        await rig.UntilAsync(() => rig.Last("started")!.TrackId == rig.TrackId(2), "the cooldown passed: the second follow started");
        using (HttpResponseMessage stopped = await rig.Client.PostAsync("api/v1/devices/gate/ptz/follow/stop", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        }

        rig.Host.Time.Advance(TimeSpan.FromSeconds(31));
        rig.Walk(3);
        await rig.FiredAsync(3);
        Assert.Equal(AutotrackRuleOutcome.Cooldown, rig.FiringsOf(3)[^1].Outcome);

        // Sent home by anyone, it is back; once the cooldown has passed from there (and the person's own hold has run out), the next one starts.
        using (var home = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/home/go"))
        {
            home.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
            using HttpResponseMessage went = await rig.Client.SendAsync(home);
            Assert.True(went.IsSuccessStatusCode, await went.Content.ReadAsStringAsync());
        }

        rig.Host.Time.Advance(TimeSpan.FromSeconds(20));
        rig.Walk(4);
        await rig.FiredAsync(4);
        Assert.Equal(AutotrackRuleOutcome.Cooldown, rig.FiringsOf(4)[^1].Outcome);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(11));
        rig.Track("updated", 4, entered: Drive);
        await rig.UntilAsync(() => rig.Last("started")!.TrackId == rig.TrackId(4), "back home and the cooldown passed: started");
    }

    [Fact]
    public async Task A_click_is_not_held_by_the_cooldown()
    {
        await using Rig rig = await RigAsync();
        rig.Set(new() { ["autotrack.lost_after"] = 1, ["autotrack.cooldown"] = 600 });
        rig.Walk(1);
        await rig.UntilAsync(() => rig.Last("started") is not null, "the rule's follow started");
        await rig.UntilAsync(() => rig.Last("ended") is not null, "the follow ended", TimeSpan.FromMilliseconds(200));

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/follow") { Content = JsonContent.Create(new { x = 0.5, y = 0.5 }) };
        request.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
        using HttpResponseMessage clicked = await rig.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, clicked.StatusCode);
        Assert.Equal("following", rig.Autotrack.State("gate").State);
    }

    [Fact]
    public async Task A_person_holding_the_camera_skips_the_start_and_the_firing_says_ptz_busy()
    {
        await using Rig rig = await RigAsync();
        using (var move = new HttpRequestMessage(HttpMethod.Post, "api/v1/devices/gate/ptz/move") { Content = JsonContent.Create(new { pan = 0.5, tilt = 0, zoom = 0 }) })
        {
            move.Headers.Add("X-Bullseye-Ptz-Client", "tab-1");
            using HttpResponseMessage moved = await rig.Client.SendAsync(move);
            Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        }

        rig.Walk(1);
        await rig.FiredAsync(1);

        Assert.Equal(AutotrackRuleOutcome.Busy, rig.FiringsOf(1)[^1].Outcome);
        Assert.Null(rig.Last("started"));
        Assert.DoesNotContain(rig.Ai.Follows, request => !request.Stop);
        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains("skipped (ptz-busy)", StringComparison.Ordinal));
        Assert.Equal(PtzLeases.ManualPriority, rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate")!.Priority);
    }

    [Fact]
    public async Task Only_admins_make_the_rule()
    {
        await using Rig rig = await RigAsync(withRule: false);
        using HttpClient editor = rig.Host.NewBrowser(IPAddress.Parse("192.0.2.34"), out _);
        await ScopedUser.Editor("ed", "gate").SignInAsync(rig.Host, editor);

        using HttpResponseMessage refused = await rig.AddRuleAsync(rig.Filter, client: editor);
        using HttpResponseMessage card = await editor.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = rig.Filter });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, card.StatusCode);
        Assert.Empty(rig.Host.Services.GetRequiredService<FilterRuleStore>().Of(rig.Filter));
        using HttpResponseMessage made = await rig.AddRuleAsync(rig.Filter);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
    }

    [Fact]
    public async Task A_rule_on_a_camera_with_autotrack_off_is_refused_in_plain_words()
    {
        await using Rig rig = await RigAsync(withRule: false);
        rig.Set(new() { ["autotrack.enabled"] = false });

        using HttpResponseMessage refused = await rig.AddRuleAsync(rig.Filter);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        string body = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Autotrack is off for Gate. Switch on Autotrack in the camera's PTZ settings first.", body, StringComparison.Ordinal);

        // A camera the filter leaves out is refused as plainly.
        rig.Set(new() { ["autotrack.enabled"] = true });
        FilterStore filters = rig.Host.Services.GetRequiredService<FilterStore>();
        Filter yardOnly = filters.AddPublic("admin", "Yard people", new FilterConditions([new CameraCondition(Pick.Only("yard"))])).Filter!;
        using HttpResponseMessage leftOut = await rig.AddRuleAsync(yardOnly.Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, leftOut.StatusCode);
        Assert.Contains("This filter leaves out Gate", await leftOut.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_cameras_card_writes_the_same_rule_on_the_filter_and_moves_it_between_filters()
    {
        await using Rig rig = await RigAsync(withRule: false);
        FilterStore filters = rig.Host.Services.GetRequiredService<FilterStore>();
        FilterRuleStore rules = rig.Host.Services.GetRequiredService<FilterRuleStore>();
        Filter everyone = filters.AddPublic("admin", "Anyone at the gate", new FilterConditions([new CameraCondition(Pick.Only("gate")), new LabelCondition(Pick.Only("person"), null)])).Filter!;
        filters.AddPublic("admin", "Yard people", new FilterConditions([new CameraCondition(Pick.Only("yard"))]));

        CameraFollowRuleRead none = (await rig.Client.GetFromJsonAsync<CameraFollowRuleRead>("api/v1/devices/gate/ptz/follow/rule"))!;
        Assert.Null(none.FilterId);
        Assert.Contains(none.Filters, choice => choice.FilterId == rig.Filter);
        Assert.Contains(none.Filters, choice => choice.FilterId == everyone.Id);
        Assert.DoesNotContain(none.Filters, choice => choice.Name == "Yard people");

        // A built-in is never offered and never takes the rule: the filter's rules card, where the rule shows too, is not drawn on one.
        Assert.DoesNotContain(none.Filters, choice => choice.FilterId == BuiltInFilters.DetectionsId);
        using (HttpResponseMessage builtIn = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = BuiltInFilters.DetectionsId }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, builtIn.StatusCode);
            Assert.Contains("is built in, so it cannot start a follow", await builtIn.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (HttpResponseMessage set = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = rig.Filter }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        // One source of truth: the rule on the filter, as filters/{id}/rules shows it.
        FilterRule rule = Assert.Single(rules.Of(rig.Filter));
        Assert.Equal((FilterRuleKinds.PtzAutotrack, new PtzAutotrackParams("gate")), (rule.Kind, (PtzAutotrackParams)rule.Params!));

        // Another filter for the same camera: the rule moves, never two.
        using (HttpResponseMessage moved = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = everyone.Id }))
        {
            CameraFollowRuleRead read = (await moved.Content.ReadFromJsonAsync<CameraFollowRuleRead>())!;
            Assert.Equal(everyone.Id, read.FilterId);
        }

        Assert.Empty(rules.Of(rig.Filter));
        Assert.Single(rules.Of(everyone.Id));

        // Through the filter's own route, a second filter for the gate is refused in words.
        using (HttpResponseMessage second = await rig.AddRuleAsync(rig.Filter))
        {
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Contains("Gate already follows by Anyone at the gate", await second.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (HttpResponseMessage off = await rig.Client.PutAsJsonAsync("api/v1/devices/gate/ptz/follow/rule", new { filterId = (string?)null }))
        {
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        }

        Assert.DoesNotContain(rules.All(), one => one.Kind == FilterRuleKinds.PtzAutotrack);
    }

    private sealed record CameraFollowRuleRead(string? FilterId, string? FilterName, string? RuleId, bool On, List<Choice> Filters);

    private sealed record Choice(string FilterId, string Name);
}
