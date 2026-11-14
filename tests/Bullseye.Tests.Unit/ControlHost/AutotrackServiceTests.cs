using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Autotrack;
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
/// The follow itself (1k Task 8): the whole control host in memory with a fake AI host that picks and streams the target, and a simulated PTZ camera in process
/// (its delay, its one axis at a time, its whole-second timeouts) whose ONVIF calls are recorded.
/// </summary>
public class AutotrackServiceTests
{
    private const string Base = "api/v1/devices/gate/ptz/";
    private const string Tab = "tab-1";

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

    /// <summary>The ONVIF calls that reached the camera, by name, in order.</summary>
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

    private sealed class KeptAudit : IAuditLog
    {
        private readonly ConcurrentQueue<AuditEntry> _entries = new();

        public IReadOnlyList<AuditEntry> Entries => [.. _entries];

        public void Write(AuditEntry entry) => _entries.Enqueue(entry);
    }

    private sealed record Rig(ControlHostFixture Host, ConcurrentQueue<string> Calls, KeptAudit Audit) : IAsyncDisposable
    {
        public HttpClient Client => Host.Client;

        public AutotrackService Autotrack => Host.Services.GetRequiredService<AutotrackService>();

        public FakeAiHost Ai => (FakeAiHost)Host.Services.GetRequiredService<IAiHost>();

        public PtzLeases Leases => Host.Services.GetRequiredService<PtzLeases>();

        public List<AutotrackChangeModel> Changes { get; } = [];

        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public int Count(string call) => Calls.Count(seen => seen == call);

        public void Set(Dictionary<string, object> values)
        {
            SettingsSaveResult saved = Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", values.ToDictionary(pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value)));
            Assert.True(saved.IsSaved, string.Join(", ", saved.Problems.Select(problem => problem.Problem.ToString())));
        }

        /// <summary>A box of the followed target whose aim point is at <paramref name="x"/>, <paramref name="y"/>, now.</summary>
        public void Box(double x, double y, bool matched = true) => Ai.Send(new AnalysisResult
        {
            Target = new TargetBox
            {
                CameraId = "gate",
                TrackId = "gate:7",
                Box = new FrameBox { X1 = (float)(x - 0.04), Y1 = (float)(y - 0.105), X2 = (float)(x + 0.04), Y2 = (float)(y + 0.195) },
                AtUnixMs = Host.Time.GetUtcNow().ToUnixTimeMilliseconds(),
                Matched = matched,
            },
        });

        public async Task<HttpResponseMessage> FollowAsync(double x = 0.5, double y = 0.5, string client = Tab)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Base + "follow") { Content = JsonContent.Create(new { x, y }) };
            request.Headers.Add("X-Bullseye-Ptz-Client", client);
            return await Client.SendAsync(request);
        }

        /// <summary>Waits for <paramref name="done"/>, moving the host's clock on by <paramref name="step"/> each time (the follow's ticks run on it).</summary>
        public async Task UntilAsync(Func<bool> done, string what, TimeSpan? step = null)
        {
            for (int i = 0; i < 400 && !done(); i++)
            {
                await Autotrack.SettledAsync();
                if (done())
                {
                    break;
                }

                Host.Time.Advance(step ?? TimeSpan.FromMilliseconds(100));
                await Task.Delay(10);
            }

            Assert.True(done(), what);
        }
    }

    private static async Task<Rig> RigAsync(SimulatedPtz? ptz = null, bool diagonal = true)
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzFull with { Ptz = ptz ?? new SimulatedPtz() }, TimeProvider.System);
        var calls = new ConcurrentQueue<string>();
        var audit = new KeptAudit();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new Tape(calls, new SimulatedCameraHandler(responder)));
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(FastOptions);
            services.AddSingleton<IAuditLog>(audit);
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "PTZ", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));

        // Tested: it moves, says where it points, and its own home works.
        host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", new PtzCapabilities
        {
            CanMove = true,
            CanReportPosition = true,
            CanAbsolute = true,
            CanSavePreset = true,
            CanRemovePreset = true,
            HomeWorks = true,
            CanMoveDiagonally = diagonal,
            TestedAt = host.Time.GetUtcNow(),
        });
        var rig = new Rig(host, calls, audit);
        rig.Set(new() { ["autotrack.enabled"] = true, ["detection.enabled"] = true });
        rig.Ai.FollowReply = request => new FollowReply
        {
            TrackId = "gate:7",
            Label = "person",
            Box = new FrameBox { X1 = request.X - 0.04f, Y1 = request.Y - 0.105f, X2 = request.X + 0.04f, Y2 = request.Y + 0.195f },
        };
        rig.Autotrack.Subscribe(change =>
        {
            lock (rig.Changes)
            {
                rig.Changes.Add(change);
            }
        });
        return rig;
    }

    private static async Task<Rig> FollowingAsync(SimulatedPtz? ptz = null, bool diagonal = true, Action<Rig>? before = null)
    {
        Rig rig = await RigAsync(ptz, diagonal);
        before?.Invoke(rig);
        using HttpResponseMessage started = await rig.FollowAsync();
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        return rig;
    }

    private static AutotrackChangeModel? Ended(Rig rig)
    {
        lock (rig.Changes)
        {
            return rig.Changes.LastOrDefault(change => change.State == "ended");
        }
    }

    [Fact]
    public async Task A_click_start_releases_the_starters_lease_and_takes_an_autotrack_lease()
    {
        await using Rig rig = await RigAsync();
        using var move = new HttpRequestMessage(HttpMethod.Post, Base + "move") { Content = JsonContent.Create(new { pan = 0.3, tilt = 0, zoom = 0, timeoutMs = 500 }) };
        move.Headers.Add("X-Bullseye-Ptz-Client", Tab);
        using HttpResponseMessage moved = await rig.Client.SendAsync(move);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(PtzHolderKind.Session, rig.Leases.Current("gate")!.Holder.Kind);

        using HttpResponseMessage started = await rig.FollowAsync(0.6, 0.4);
        JsonElement body = JsonDocument.Parse(await started.Content.ReadAsStringAsync()).RootElement;
        JsonElement state = JsonDocument.Parse(await rig.Client.GetStringAsync(Base + "follow")).RootElement;

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal("gate:7", body.GetProperty("trackId").GetString());
        Assert.Equal("person", body.GetProperty("label").GetString());
        PtzLease lease = rig.Leases.Current("gate")!;
        Assert.Equal(PtzHolder.Autotrack("gate"), lease.Holder);
        Assert.Equal(PtzLeases.AutotrackPriority, lease.Priority);
        FollowRequest asked = Assert.Single(rig.Ai.Follows);
        Assert.Equal(0.6f, asked.X);
        Assert.Equal(["person", "vehicle"], asked.Labels);
        Assert.Equal("following", state.GetProperty("state").GetString());
        Assert.Equal("person", state.GetProperty("startedBy").GetString());
        Assert.Equal("started", Assert.Single(rig.Changes).State);
    }

    [Fact]
    public async Task Another_persons_hold_refuses_the_start_and_nothing_there_is_said()
    {
        await using Rig rig = await RigAsync();
        rig.Leases.TryAcquire("gate", PtzHolder.Session("someone-else", "tab-9"), PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        using HttpResponseMessage busy = await rig.FollowAsync();
        rig.Leases.Release("gate", PtzHolder.Session("someone-else", "tab-9"));
        rig.Ai.FollowReply = _ => new FollowReply { Refused = "nothing_there" };
        using HttpResponseMessage nothing = await rig.FollowAsync();

        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Contains("ptz-busy", await busy.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nothing.StatusCode);
        Assert.Contains("autotrack-nothing-there", await nothing.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Null(rig.Leases.Current("gate"));
        Assert.Empty(rig.Autotrack.Following);
    }

    [Fact]
    public async Task Each_command_also_sends_its_motion_plan()
    {
        await using Rig rig = await FollowingAsync();
        PtzHomeTracker tracker = rig.Host.Services.GetRequiredService<PtzHomeTracker>();

        rig.Box(0.85, 0.5);
        await rig.UntilAsync(() => rig.Ai.Motions.Count > 0, "a motion plan", TimeSpan.Zero);

        PtzMotion motion = rig.Ai.Motions[0];
        Assert.Equal("gate", motion.CameraId);
        PtzMotionSegment segment = Assert.Single(motion.Segments);
        Assert.True(segment.DxPerS < 0, "a step to the right moves the picture left");
        Assert.True(segment.ToUnixMs > segment.FromUnixMs);
        Assert.True(rig.Count("RelativeMove") + rig.Count("AbsoluteMove") == 1, string.Join(", ", rig.Calls));

        // The step is autotrack's own: when it ends, the AI host is told so, and keeps the tracks.
        Assert.True(tracker.OwnMove("gate"));
        await rig.UntilAsync(() => rig.Ai.OwnMoves.Any(state => state.CameraId == "gate" && !state.Moving && state.OwnMove), "the move's end told as our own");
    }

    [Fact]
    public async Task A_person_moving_the_camera_ends_the_follow_taken_over_and_it_stays_put()
    {
        await using Rig rig = await FollowingAsync();
        using var move = new HttpRequestMessage(HttpMethod.Post, Base + "move") { Content = JsonContent.Create(new { pan = -0.5, tilt = 0, zoom = 0, timeoutMs = 500 }) };
        move.Headers.Add("X-Bullseye-Ptz-Client", "tab-2");

        using HttpResponseMessage moved = await rig.Client.SendAsync(move);
        await rig.UntilAsync(() => Ended(rig) is not null, "the follow's end");

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        AutotrackChangeModel end = Ended(rig)!;
        Assert.Equal("taken_over", end.Reason);
        Assert.Equal(ControlHostFixture.AdminUser, end.By);
        Assert.Equal(PtzHolderKind.Session, rig.Leases.Current("gate")!.Holder.Kind);
        Assert.Equal(0, rig.Count("GotoHomePosition") + rig.Count("GotoPreset"));
        Assert.Equal("idle", rig.Autotrack.State("gate").State);
    }

    [Fact]
    public async Task Lost_target_holds_then_returns_to_the_return_preset()
    {
        await using Rig rig = await FollowingAsync(before: rig =>
        {
            rig.Client.GetAsync(Base + "presets").GetAwaiter().GetResult().Dispose();
            rig.Set(new() { ["autotrack.return_preset"] = "slot:1", ["autotrack.lost_after"] = 3 });
        });
        bool sawLost = false;

        await rig.UntilAsync(
            () =>
            {
                sawLost |= rig.Autotrack.State("gate").State == "lost";
                return Ended(rig) is not null;
            },
            "the follow's end");
        await rig.UntilAsync(() => rig.Count("GotoPreset") > 0, "the return to the preset");

        Assert.True(sawLost, "the target was held as lost before the end");
        Assert.Equal("lost", Ended(rig)!.Reason);
        Assert.Equal(0, rig.Count("GotoHomePosition"));
        Assert.False(rig.Host.Services.GetRequiredService<PtzHomeTracker>().OwnMove("gate"));

        // The return was autotrack's; it lets the camera go after it, so the idle return home counts from there.
        await rig.UntilAsync(() => rig.Leases.Current("gate") is null, "the lease let go");
    }

    [Fact]
    public async Task Unset_return_preset_goes_home()
    {
        await using Rig rig = await FollowingAsync(before: rig => rig.Set(new() { ["autotrack.lost_after"] = 1 }));

        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0 && Ended(rig) is not null, "the return home");

        Assert.Equal("lost", Ended(rig)!.Reason);
        Assert.False(rig.Host.Services.GetRequiredService<PtzHomeTracker>().OwnMove("gate"));
    }

    [Fact]
    public async Task A_return_preset_that_is_gone_goes_home()
    {
        await using Rig rig = await FollowingAsync(before: rig => rig.Set(new() { ["autotrack.lost_after"] = 1, ["autotrack.return_preset"] = "slot:6" }));

        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0 && Ended(rig) is not null, "the return home");

        Assert.Equal(0, rig.Count("GotoPreset"));
    }

    [Fact]
    public async Task Max_duration_returns_home()
    {
        await using Rig rig = await FollowingAsync(before: rig => rig.Set(new() { ["autotrack.max_duration"] = 2 }));

        await rig.UntilAsync(
            () =>
            {
                // The target is in the middle all along: only the longest follow ends it.
                rig.Box(0.5, 0.5);
                return Ended(rig) is not null;
            },
            "the follow's end");
        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0 && Ended(rig) is not null, "the return home");

        Assert.Equal("timeout", Ended(rig)!.Reason);
    }

    [Fact]
    public async Task Detection_switched_off_ends_and_returns()
    {
        await using Rig rig = await FollowingAsync();

        rig.Set(new() { ["detection.enabled"] = false });
        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0 && Ended(rig) is not null, "the return home", TimeSpan.Zero);

        Assert.Equal("detection_off", Ended(rig)!.Reason);
    }

    [Fact]
    public async Task The_AI_host_going_away_stops_the_camera()
    {
        await using Rig rig = await FollowingAsync();
        int stopsBefore = rig.Count("Stop");
        DateTimeOffset started = rig.Host.Time.GetUtcNow();

        // The AI host stops answering: no box comes, and the picks that look for the lost target go unanswered (its client reconnects its watch by
        // itself, so that is where the follow hears it). Well within the lost-target timeout of 10 s.
        rig.Ai.FollowReply = null;
        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0 && Ended(rig) is not null, "the return home");

        Assert.Equal("ai_gone", Ended(rig)!.Reason);
        Assert.True(rig.Count("Stop") > stopsBefore, string.Join(", ", rig.Calls));
        Assert.True(rig.Calls.ToList().LastIndexOf("Stop") < rig.Calls.ToList().LastIndexOf("GotoHomePosition"));
        Assert.True(Ended(rig)!.At - started < TimeSpan.FromSeconds(5), $"ended after {(Ended(rig)!.At - started).TotalSeconds} s");
    }

    [Fact]
    public async Task The_end_of_the_ai_hosts_watch_ends_the_follow_as_the_ai_host_gone()
    {
        await using Rig rig = await FollowingAsync();

        rig.Host.Services.GetRequiredService<AutotrackSignals>().RaiseAiGone();
        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0 && Ended(rig) is not null, "the return home", TimeSpan.Zero);

        Assert.Equal("ai_gone", Ended(rig)!.Reason);
    }

    [Fact]
    public async Task A_restart_resumes_nothing()
    {
        await using Rig rig = await FollowingAsync();
        int sent = rig.Calls.Count;
        IServiceProvider services = rig.Host.Services;

        // The box as it comes back: the stores as they were, a new autotrack.
        using var restarted = new AutotrackService(
            services.GetRequiredService<PtzService>(),
            new PtzLeases(rig.Host.Time),
            services.GetRequiredService<PtzStore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            rig.Ai,
            new AutotrackSignals(),
            rig.Host.Time,
            NullLoggerFactory.Instance);

        Assert.Empty(restarted.Following);
        Assert.Equal("idle", restarted.State("gate").State);
        Assert.Equal(sent, rig.Calls.Count);
    }

    [Fact]
    public async Task Start_and_stop_by_a_person_are_audited()
    {
        await using Rig rig = await FollowingAsync();

        using HttpResponseMessage stopped = await rig.Client.PostAsync(Base + "follow/stop", null);
        using HttpResponseMessage again = await rig.Client.PostAsync(Base + "follow/stop", null);

        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        AuditEntry[] rows = [.. rig.Audit.Entries.Where(entry => entry.Action == AuditActions.PtzFollow)];
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal(ControlHostFixture.AdminUser, row.ActorName));
        Assert.All(rows, row => Assert.Equal("gate", row.CameraId));
        Assert.Contains("started", rows[0].Description, StringComparison.Ordinal);
        Assert.Contains("stopped", rows[1].Description, StringComparison.Ordinal);
        Assert.Equal("stopped", Ended(rig)!.Reason);

        // Stop leaves the camera where it is.
        Assert.Equal(0, rig.Count("GotoHomePosition") + rig.Count("GotoPreset"));
        Assert.Contains(rig.Ai.Follows, request => request.Stop);
    }

    [Fact]
    public async Task Steps_mode_on_a_one_axis_whole_second_camera_sends_absolute_steps()
    {
        await using Rig rig = await FollowingAsync(new SimulatedPtz { NoDiagonalMoves = true, WholeSecondTimeoutsOnly = true }, diagonal: false, before: rig =>
            rig.Set(new() { ["ptz.move_mode"] = "absolute", ["ptz.view_pan_share"] = 0.25, ["ptz.view_tilt_share"] = 0.2 }));

        rig.Box(0.85, 0.2);
        await rig.UntilAsync(() => rig.Count("AbsoluteMove") > 0, "an absolute step", TimeSpan.Zero);

        Assert.Equal(0, rig.Count("ContinuousMove"));
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.Contains(rig.Ai.Motions, motion => motion.Segments.Any(segment => segment.DxPerS < 0 && segment.DyPerS > 0));
    }
}
