using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Autotrack;
using Bullseye.Control.Host.Events;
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
/// The follow itself: the whole control host in memory with a fake AI host that picks and streams the target, and a simulated PTZ camera in process
/// (its delay, its one axis at a time, its whole-second timeouts) whose ONVIF calls are recorded.
/// </summary>
public class AutotrackServiceTests
{
    internal const string Base = "api/v1/devices/gate/ptz/";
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

    /// <summary>A camera's fault for a call it refuses, as an ONVIF camera answers one.</summary>
    private const string Refusal =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:ter=\"http://www.onvif.org/ver10/error\"><s:Body><s:Fault>"
        + "<s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>ter:InvalidArgVal</s:Value></s:Subcode></s:Code>"
        + "<s:Reason><s:Text xml:lang=\"en\">Refused</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>";

    /// <summary>
    /// The ONVIF calls that reached the camera, by name, in order. A call named in <see cref="Slow"/> is answered that much later (real time, given up when its
    /// caller gives up); one named in <see cref="Refused"/> is refused.
    /// </summary>
    internal sealed class Tape(ConcurrentQueue<string> calls, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public ConcurrentDictionary<string, TimeSpan> Slow { get; } = new(StringComparer.Ordinal);

        public ConcurrentDictionary<string, byte> Refused { get; } = new(StringComparer.Ordinal);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            int start = body.IndexOf("<s:Body>", StringComparison.Ordinal);
            if (start >= 0)
            {
                start += "<s:Body>".Length + 1;
                string call = body[start..body.IndexOfAny([' ', '>', '/'], start)];
                calls.Enqueue(call);
                if (Slow.TryGetValue(call, out TimeSpan slow))
                {
                    await Task.Delay(slow, cancellationToken);
                }

                if (Refused.ContainsKey(call))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(Refusal, System.Text.Encoding.UTF8, "application/soap+xml") };
                }
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    internal sealed class KeptAudit : IAuditLog
    {
        private readonly ConcurrentQueue<AuditEntry> _entries = new();

        public IReadOnlyList<AuditEntry> Entries => [.. _entries];

        public void Write(AuditEntry entry) => _entries.Enqueue(entry);
    }

    internal sealed record Rig(ControlHostFixture Host, ConcurrentQueue<string> Calls, KeptAudit Audit, Tape Camera) : IAsyncDisposable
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

    internal static async Task<Rig> RigAsync(SimulatedPtz? ptz = null, bool diagonal = true, PtzCapabilities? capabilities = null)
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzFull with { Ptz = ptz ?? new SimulatedPtz() }, TimeProvider.System);
        var calls = new ConcurrentQueue<string>();
        var audit = new KeptAudit();
        Tape? tape = null;
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            tape = new Tape(calls, new SimulatedCameraHandler(responder));
            services.AddSingleton<OnvifConnector>(_ => _ => tape);
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(FastOptions);
            services.AddSingleton<IAuditLog>(audit);
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "PTZ", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));

        // Tested: it moves, says where it points, and its own home works (unless the test gives its own).
        host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", capabilities ?? new PtzCapabilities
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
        var rig = new Rig(host, calls, audit, tape!);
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

    internal static async Task<Rig> FollowingAsync(SimulatedPtz? ptz = null, bool diagonal = true, Action<Rig>? before = null)
    {
        Rig rig = await RigAsync(ptz, diagonal);
        before?.Invoke(rig);
        using HttpResponseMessage started = await rig.FollowAsync();
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        return rig;
    }

    internal static AutotrackChangeModel? Ended(Rig rig)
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

    /// <summary>A follow of the gate with zoom on, on a camera that zooms and says how far.</summary>
    private static Task<Rig> ZoomingAsync() => FollowingAsync(before: rig =>
    {
        PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
        store.SaveCapabilities("gate", store.Capabilities("gate")! with
        {
            Node = new PtzNodeFacts { ContinuousPanTilt = true, ContinuousZoom = true, Absolute = true, AbsolutePanWidth = 2, AbsoluteZoomWidth = 1 },
        });
        rig.Set(new() { ["autotrack.zoom"] = true });
    });

    /// <summary>A small person in the middle of the picture: 0.1 of its height, so a follow with zoom on zooms in.</summary>
    private static void SmallInTheMiddle(Rig rig) => rig.Ai.Send(new AnalysisResult
    {
        Target = new TargetBox
        {
            CameraId = "gate",
            TrackId = "gate:7",
            Box = new FrameBox { X1 = 0.48f, Y1 = 0.465f, X2 = 0.52f, Y2 = 0.565f },
            AtUnixMs = rig.Host.Time.GetUtcNow().ToUnixTimeMilliseconds(),
            Matched = true,
        },
    });

    [Fact]
    public async Task A_zoom_tells_the_AI_host_its_growth_once_the_camera_took_it_and_while_it_runs()
    {
        // The zoom call returns only once the zoom is over, so its motion goes to the AI host as soon as the camera took the zoom: held at the AI
        // host, the zoom has reached the camera and has not been stopped yet.
        var gate = new TaskCompletionSource();
        await using Rig rig = await ZoomingAsync();
        rig.Ai.MotionGate = gate.Task;
        int movesBefore = rig.Count("ContinuousMove");
        int stopsBefore = rig.Count("Stop");

        SmallInTheMiddle(rig);
        await rig.UntilAsync(() => rig.Ai.MotionAttempts > 0, "the zoom's motion on its way", TimeSpan.Zero);

        Assert.Equal(movesBefore + 1, rig.Count("ContinuousMove"));
        Assert.Equal(stopsBefore, rig.Count("Stop"));
        gate.SetResult();
        await rig.UntilAsync(() => rig.Count("Stop") > stopsBefore, "the zoom stopped after its time", TimeSpan.Zero);
        PtzMotionSegment zoom = rig.Ai.Motions.SelectMany(motion => motion.Segments).Single(segment => segment.ScalePerS != 0);
        Assert.True(zoom.ScalePerS > 0, "a zoom in grows the picture");
        Assert.True(zoom.DxPerS == 0 && zoom.DyPerS == 0, "the camera does not turn while it zooms");
    }

    [Fact]
    public async Task A_zoom_cut_short_by_a_person_is_cut_at_the_AI_host_too()
    {
        // The zoom's motion is on its way when a person moves the camera: their move stops the zoom, so what was planned from then on is cut at the AI host.
        var gate = new TaskCompletionSource();
        await using Rig rig = await ZoomingAsync();
        rig.Ai.MotionGate = gate.Task;
        SmallInTheMiddle(rig);
        await rig.UntilAsync(() => rig.Ai.MotionAttempts > 0, "the zoom's motion on its way", TimeSpan.Zero);

        using var move = new HttpRequestMessage(HttpMethod.Post, Base + "move") { Content = JsonContent.Create(new { pan = -0.5, tilt = 0, zoom = 0, timeoutMs = 500 }) };
        move.Headers.Add("X-Bullseye-Ptz-Client", "tab-2");
        using HttpResponseMessage moved = await rig.Client.SendAsync(move);
        gate.SetResult();
        await rig.UntilAsync(() => Ended(rig) is not null, "the follow's end");

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal("taken_over", Ended(rig)!.Reason);
        IReadOnlyList<PtzMotion> motions = rig.Ai.Motions;
        int zoomed = motions.ToList().FindIndex(motion => motion.Segments.Any(segment => segment.ScalePerS > 0));
        Assert.True(zoomed >= 0, "the zoom was told");
        Assert.Contains(motions.Skip(zoomed + 1), motion => motion.Segments.Count == 1 && motion.Segments[0].FromUnixMs == motion.Segments[0].ToUnixMs);
    }

    [Fact]
    public async Task A_zoom_the_camera_refuses_never_scales_the_AI_hosts_boxes()
    {
        await using Rig rig = await ZoomingAsync();
        rig.Camera.Refused["ContinuousMove"] = 0;
        int movesBefore = rig.Count("ContinuousMove");

        SmallInTheMiddle(rig);
        await rig.UntilAsync(() => rig.Count("ContinuousMove") > movesBefore, "the zoom asked of the camera", TimeSpan.Zero);
        await rig.Autotrack.SettledAsync();

        Assert.DoesNotContain(rig.Ai.Motions, motion => motion.Segments.Any(segment => segment.ScalePerS != 0));
        Assert.Equal("following", rig.Autotrack.State("gate").State);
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
    public async Task A_standing_person_already_there_near_the_lost_path_is_no_pickup_even_through_the_send_back_pick()
    {
        // The target is gone; every pick, the retake at the path and the send-back at where it was last seen, lands on a person seated near it since long
        // before, and the AI host then streams that person's boxes. The follow ends lost at lost_after, not at max_duration.
        await using Rig rig = await FollowingAsync(before: rig => rig.Set(new() { ["autotrack.lost_after"] = 3, ["autotrack.max_duration"] = 30 }));
        long seatedSince = rig.Host.Time.GetUtcNow().AddMinutes(-5).ToUnixTimeMilliseconds();
        var seated = new FrameBox { X1 = 0.48f, Y1 = 0.395f, X2 = 0.56f, Y2 = 0.695f };
        rig.Ai.FollowReply = request => request.Stop
            ? new FollowReply()
            : new FollowReply { TrackId = "gate:9", Label = "person", Box = seated, Unmoved = true, StartUnixMs = seatedSince };

        await rig.UntilAsync(
            () =>
            {
                rig.Ai.Send(new AnalysisResult
                {
                    Target = new TargetBox { CameraId = "gate", TrackId = "gate:9", Box = seated, AtUnixMs = rig.Host.Time.GetUtcNow().ToUnixTimeMilliseconds(), Matched = true },
                });
                return Ended(rig) is not null;
            },
            "the follow's end");

        Assert.Equal("lost", Ended(rig)!.Reason);
        Assert.True(rig.Ai.Follows.Count(request => !request.Stop) >= 3, $"{rig.Ai.Follows.Count} picks, the send-back among them");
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

        // The AI host goes away: no box comes, and the picks that look for the lost target fail, each after a second (its client reconnects its watch by
        // itself, so that is where the follow hears it). Well within the lost-target timeout of 10 s.
        rig.Ai.FollowAnswer = async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1), rig.Host.Time, token);
            throw new AiHostUnavailableException("gone");
        };
        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0 && Ended(rig) is not null, "the return home");

        Assert.Equal("ai_gone", Ended(rig)!.Reason);

        // The follow stopped the camera itself before it went back, not only the go-home's own script; and it asked the gone AI host nothing more.
        Assert.Contains(rig.Host.Logs.Lines, line => line.ToString().Contains("stops the camera before it goes back", StringComparison.Ordinal));
        Assert.True(rig.Count("Stop") > stopsBefore, string.Join(", ", rig.Calls));
        Assert.True(rig.Calls.ToList().IndexOf("Stop") < rig.Calls.ToList().LastIndexOf("GotoHomePosition"));
        Assert.DoesNotContain(rig.Ai.Follows, request => request.Stop);
        Assert.True(Ended(rig)!.At - started < TimeSpan.FromSeconds(8), $"ended after {(Ended(rig)!.At - started).TotalSeconds} s");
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
        IServiceProvider services = rig.Host.Services;
        rig.Box(0.85, 0.5);
        await rig.UntilAsync(() => rig.Ai.Motions.Count > 0, "a move", TimeSpan.Zero);

        // The box stops: its autotrack ends where it is.
        await rig.Autotrack.StopAsync(CancellationToken.None);
        for (int i = 0; i < 70; i++)
        {
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }

        // The box as it comes back: the stores as they were, a new autotrack.
        using var restarted = new AutotrackService(
            services.GetRequiredService<PtzService>(),
            rig.Leases,
            services.GetRequiredService<PtzStore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            rig.Ai,
            new AutotrackSignals(),
            rig.Host.Time,
            NullLoggerFactory.Instance);

        Assert.Empty(rig.Autotrack.Following);
        Assert.Empty(restarted.Following);
        Assert.Equal("idle", restarted.State("gate").State);

        // No return, no end announced: the follow just stopped with the box.
        Assert.Equal(0, rig.Count("GotoHomePosition") + rig.Count("GotoPreset"));
        Assert.Null(Ended(rig));

        // Nothing renews autotrack's 5 s lease any more: it lapsed, and the AI host was told to follow nothing.
        Assert.Null(rig.Leases.Current("gate"));
        Assert.Contains(rig.Ai.Follows, request => request.Stop);
    }

    [Fact]
    public async Task A_click_during_the_return_cancels_it_and_the_new_follow_keeps_the_camera()
    {
        await using Rig rig = await FollowingAsync(before: rig => rig.Set(new() { ["autotrack.lost_after"] = 1 }));
        rig.Camera.Slow["GotoHomePosition"] = TimeSpan.FromSeconds(20);
        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0, "the return under way");
        int picksBefore = rig.Ai.Follows.Count;

        using HttpResponseMessage started = await rig.FollowAsync(0.3, 0.5);

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        List<AutotrackChangeModel> changes;
        lock (rig.Changes)
        {
            changes = [.. rig.Changes];
        }

        Assert.Equal(["started", "ended", "started"], changes.Select(change => change.State));
        Assert.Equal("lost", changes[1].Reason);
        Assert.Equal("following", rig.Autotrack.State("gate").State);
        Assert.Equal(PtzHolder.Autotrack("gate"), rig.Leases.Current("gate")!.Holder);

        // The old follow's end told the AI host nothing after the new pick: the new follow is still the AI host's.
        Assert.DoesNotContain(rig.Ai.Follows.Skip(picksBefore), request => request.Stop);

        // And it keeps the camera past the 5 s of one lease.
        for (int i = 0; i < 80; i++)
        {
            rig.Box(0.5, 0.5);
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }

        await rig.Autotrack.SettledAsync();
        Assert.Equal(PtzHolder.Autotrack("gate"), rig.Leases.Current("gate")!.Holder);
        Assert.Equal("following", rig.Autotrack.State("gate").State);
    }

    [Fact]
    public async Task A_slow_retake_of_the_same_track_does_not_end_the_follow()
    {
        await using Rig rig = await FollowingAsync();

        // The AI host answers a pick in 1.5 s, the same track: slower than a motion may take, well within a pick's time.
        rig.Ai.FollowAnswer = async (request, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5), rig.Host.Time, token);
            return new FollowReply { TrackId = "gate:7", Label = "person", Box = new FrameBox { X1 = request.X - 0.04f, Y1 = request.Y - 0.105f, X2 = request.X + 0.04f, Y2 = request.Y + 0.195f } };
        };

        // No box for 4 s (lost, and looked for twice), then the target is seen again.
        // Each step waits for the loop, so a slow machine does not let the clock run ahead of it, and the target
        // stays in view until the loop has seen it.
        for (int i = 0; i < 60 || (i < 200 && rig.Autotrack.State("gate").State == "lost"); i++)
        {
            if (i >= 40)
            {
                rig.Box(0.5, 0.5);
            }

            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(100));
            await rig.Autotrack.SettledAsync();
            await Task.Delay(10);
        }

        await rig.Autotrack.SettledAsync();
        Assert.True(rig.Ai.Follows.Count >= 3, $"{rig.Ai.Follows.Count} picks");
        Assert.Null(Ended(rig));
        Assert.Equal("following", rig.Autotrack.State("gate").State);
    }

    [Fact]
    public async Task A_click_during_the_return_whose_pick_fails_leaves_the_return_and_its_end_as_they_were()
    {
        await using Rig rig = await FollowingAsync(before: rig => rig.Set(new() { ["autotrack.lost_after"] = 1 }));
        rig.Camera.Slow["GotoHomePosition"] = TimeSpan.FromSeconds(1);
        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0, "the return under way");
        rig.Ai.FollowReply = _ => new FollowReply { Refused = "nothing_there" };

        using HttpResponseMessage refused = await rig.FollowAsync(0.3, 0.5);
        await rig.UntilAsync(() => Ended(rig) is not null && rig.Ai.Follows.Any(request => request.Stop), "the old follow's own end");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("lost", Ended(rig)!.Reason);
        Assert.Contains(rig.Ai.Motions, motion => motion.Segments.Count == 1 && motion.Segments[0].FromUnixMs == motion.Segments[0].ToUnixMs);
        await rig.UntilAsync(() => rig.Leases.Current("gate") is null, "the lease let go");
    }

    [Fact]
    public async Task A_click_whose_pick_outlasts_the_old_follows_end_picks_again()
    {
        await using Rig rig = await FollowingAsync(before: rig => rig.Set(new() { ["autotrack.lost_after"] = 1 }));
        var click = new TaskCompletionSource();
        rig.Ai.FollowAnswer = async (request, token) =>
        {
            if (Math.Abs(request.X - 0.3f) < 0.001f)
            {
                await click.Task.WaitAsync(token);
            }

            return new FollowReply { TrackId = "gate:7", Label = "person", Box = new FrameBox { X1 = request.X - 0.04f, Y1 = request.Y - 0.105f, X2 = request.X + 0.04f, Y2 = request.Y + 0.195f } };
        };

        // The click's pick waits; meanwhile the old follow is lost and ends wholly: it lets the camera go and stops the AI host's follow.
        Task<HttpResponseMessage> starting = rig.FollowAsync(0.3, 0.5);
        await rig.UntilAsync(() => Ended(rig) is not null && rig.Ai.Follows.Any(request => request.Stop), "the old follow's own end");
        int stopAt = rig.Ai.Follows.ToList().FindLastIndex(request => request.Stop);
        click.SetResult();
        using HttpResponseMessage started = await starting;

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Contains(rig.Ai.Follows.Skip(stopAt + 1), request => !request.Stop && Math.Abs(request.X - 0.3f) < 0.001f);
        Assert.Equal("following", rig.Autotrack.State("gate").State);
        Assert.Equal(PtzHolder.Autotrack("gate"), rig.Leases.Current("gate")?.Holder);
    }

    [Fact]
    public async Task A_return_longer_than_the_lease_keeps_it()
    {
        await using Rig rig = await FollowingAsync(before: rig => rig.Set(new() { ["autotrack.lost_after"] = 1 }));
        rig.Camera.Slow["GotoHomePosition"] = TimeSpan.FromSeconds(20);
        await rig.UntilAsync(() => rig.Count("GotoHomePosition") > 0, "the return under way");

        for (int i = 0; i < 80; i++)
        {
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }

        Assert.Null(Ended(rig));
        Assert.Equal(PtzHolder.Autotrack("gate"), rig.Leases.Current("gate")?.Holder);
    }

    [Fact]
    public async Task A_hanging_AI_host_does_not_let_the_lease_lapse()
    {
        await using Rig rig = await FollowingAsync();
        var hang = new TaskCompletionSource();
        rig.Ai.MotionGate = hang.Task;

        rig.Box(0.85, 0.5);
        await rig.UntilAsync(() => rig.Ai.MotionAttempts > 0, "a motion sent", TimeSpan.Zero);
        for (int i = 0; i < 80; i++)
        {
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }

        PtzLease? lease = rig.Leases.Current("gate");
        hang.SetResult();

        Assert.Equal(PtzHolder.Autotrack("gate"), lease?.Holder);
    }

    [Fact]
    public async Task Boxes_keep_the_AI_host_alive_while_its_motion_calls_fail()
    {
        await using Rig rig = await FollowingAsync();
        rig.Ai.MotionUnavailable = true;

        for (int i = 0; i < 50; i++)
        {
            rig.Box(i % 2 == 0 ? 0.85 : 0.15, 0.5);
            await rig.Autotrack.SettledAsync();
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }

        await rig.Autotrack.SettledAsync();
        Assert.True(rig.Ai.MotionAttempts >= 3, $"{rig.Ai.MotionAttempts} motions tried");
        Assert.Null(Ended(rig));
        Assert.Equal("following", rig.Autotrack.State("gate").State);
    }

    [Fact]
    public async Task One_refused_command_does_not_end_the_follow_three_in_a_row_do()
    {
        await using Rig rig = await FollowingAsync();
        rig.Camera.Refused["RelativeMove"] = 0;

        rig.Box(0.85, 0.5);
        await rig.UntilAsync(() => rig.Count("RelativeMove") == 1, "a refused step", TimeSpan.Zero);
        await rig.Autotrack.SettledAsync();
        bool goneAfterOne = Ended(rig) is not null;
        await rig.UntilAsync(
            () =>
            {
                rig.Box(0.85, 0.5);
                return Ended(rig) is not null;
            },
            "the follow's end");

        Assert.False(goneAfterOne);
        Assert.Equal("camera_gone", Ended(rig)!.Reason);
        Assert.Equal(3, rig.Count("RelativeMove"));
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
        // The first step is checked by the position (its record is unknown), and its motion is sent once it is back.
        await rig.UntilAsync(() => rig.Count("AbsoluteMove") > 0 && rig.Ai.Motions.Count > 0, "an absolute step and its motion", TimeSpan.Zero);

        Assert.Equal(0, rig.Count("ContinuousMove"));
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.Contains(rig.Ai.Motions, motion => motion.Segments.Any(segment => segment.DxPerS < 0 && segment.DyPerS > 0));
    }

    [Fact]
    public async Task An_events_socket_that_opens_during_a_follow_is_told_it_started_and_only_by_a_viewer_of_the_camera()
    {
        await using Rig rig = await FollowingAsync();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        IEventBus bus = rig.Host.Services.GetRequiredService<IEventBus>();
        var admin = new Principal(User.Admin("admin-1"));
        var porchOnly = new Principal(User.Viewer("v", CameraScope.NoneExcept("porch")) with { Permissions = PermissionRules.Preset(AccessLevel.ViewOnly) });

        using var adminFeed = new EventStreamFeed(bus, admin, json, EventsApi.StreamQueueLength, () => { }, null, rig.Autotrack);
        using var porchFeed = new EventStreamFeed(bus, porchOnly, json, EventsApi.StreamQueueLength, () => { }, null, rig.Autotrack);

        Assert.True(adminFeed.Messages.TryRead(out byte[]? sent));
        using JsonDocument message = JsonDocument.Parse(Encoding.UTF8.GetString(sent!));
        Assert.Equal("autotrack", message.RootElement.GetProperty("type").GetString());
        JsonElement change = message.RootElement.GetProperty("autotrack");
        Assert.Equal("gate", change.GetProperty("cameraId").GetString());
        Assert.Equal("started", change.GetProperty("state").GetString());
        Assert.Equal("gate:7", change.GetProperty("trackId").GetString());
        Assert.Equal("person", change.GetProperty("startedBy").GetString());
        Assert.False(adminFeed.Messages.TryRead(out _));
        Assert.False(porchFeed.Messages.TryRead(out _));

        // Once it has ended, a socket that opens is told nothing of it.
        using HttpResponseMessage stopped = await rig.Client.PostAsync(Base + "follow/stop", null);
        await rig.UntilAsync(() => Ended(rig) is not null, "the follow ended");
        await rig.UntilAsync(() => rig.Autotrack.Following.Count == 0, "the follow is gone");
        using var later = new EventStreamFeed(bus, admin, json, EventsApi.StreamQueueLength, () => { }, null, rig.Autotrack);
        Assert.False(later.Messages.TryRead(out _));
    }

    /// <summary>A motion segment of a pulse as the controller planned it: one of the standard speeds, for a pulse's length.</summary>
    private static bool PulseShaped(PtzMotionSegment segment)
    {
        long length = segment.ToUnixMs - segment.FromUnixMs;
        return length >= PtzPulse.Shortest.TotalMilliseconds - 1 && length <= PtzPulse.Longest.TotalMilliseconds + 1
            && Bullseye.Control.Domain.Autotrack.AutotrackFigures.SpeedSteps.Any(step => Math.Abs(Math.Abs(segment.DxPerS) - step.ImageSpeed) < 1e-4);
    }

    [Fact]
    public async Task A_camera_with_only_continuous_moves_follows_a_walker_by_pulses()
    {
        await using Rig rig = await RigAsync(new SimulatedPtz { NoRelativeMove = true, SupportsAbsolute = false });
        using HttpResponseMessage started = await rig.FollowAsync();
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);

        DateTimeOffset at = rig.Host.Time.GetUtcNow();
        rig.Box(0.85, 0.5);
        await rig.UntilAsync(() => rig.Count("ContinuousMove") > 0 && rig.Ai.Motions.Count > 0, "a pulse and its motion", TimeSpan.Zero);
        PtzMotionSegment segment = rig.Ai.Motions[0].Segments.Single();

        // The walker goes on: more pulses, and the follow lasts.
        for (int i = 0; i < 6; i++)
        {
            rig.Host.Time.Advance(TimeSpan.FromSeconds(1));
            rig.Box(0.8, 0.5);
            await rig.Autotrack.SettledAsync();
        }

        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.Equal(0, rig.Count("AbsoluteMove"));
        Assert.True(rig.Count("Stop") > 0, "each pulse ends with a stop");
        Assert.True(segment.DxPerS < 0, "a pulse to the right moves the picture left");
        Assert.True(PulseShaped(segment), $"{segment.ToUnixMs - segment.FromUnixMs} ms at {segment.DxPerS}");
        Assert.Equal((at + Bullseye.Control.Domain.Autotrack.AutotrackFigures.CommandDelay).ToUnixTimeMilliseconds(), segment.FromUnixMs);
        Assert.True(rig.Count("ContinuousMove") > 1, "the walker was followed on");
        Assert.Null(Ended(rig));
        Assert.Equal("following", rig.Autotrack.State("gate").State);
    }

    [Fact]
    public async Task A_camera_whose_steps_were_seen_ignored_follows_by_pulses_from_the_start()
    {
        await using Rig rig = await FollowingAsync(new SimulatedPtz { IgnoresRelativeMove = true }, before: rig =>
            rig.Host.Services.GetRequiredService<PtzStore>().SaveSteps("gate", new PtzStepsRecord { Steps = PtzStepVerdict.Ignored, Pulses = PtzStepVerdict.Works }));

        rig.Box(0.85, 0.5);
        await rig.UntilAsync(() => rig.Count("ContinuousMove") > 0 && rig.Ai.Motions.Count > 0, "a pulse", TimeSpan.Zero);

        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.Contains(rig.Ai.Motions, motion => motion.Segments.Any(PulseShaped));
    }

    [Fact]
    public async Task A_follow_whose_first_step_is_ignored_goes_on_with_pulses()
    {
        await using Rig rig = await FollowingAsync(new SimulatedPtz { IgnoresRelativeMove = true });

        rig.Box(0.85, 0.5);
        await rig.UntilAsync(() => rig.Count("ContinuousMove") > 0, "the fallback's pulse", TimeSpan.Zero);
        int steps = rig.Count("RelativeMove");
        for (int i = 0; i < 6; i++)
        {
            rig.Host.Time.Advance(TimeSpan.FromSeconds(1));
            rig.Box(0.85, 0.5);
            await rig.Autotrack.SettledAsync();
        }

        Assert.Equal(2, steps);
        Assert.Equal(2, rig.Count("RelativeMove"));
        Assert.True(rig.Count("ContinuousMove") > 1, "later steps are pulses");
        Assert.Null(Ended(rig));
    }

    [Fact]
    public async Task A_camera_that_nothing_turns_is_refused_a_follow()
    {
        await using Rig rig = await RigAsync(new SimulatedPtz { IgnoresRelativeMove = true });
        rig.Host.Services.GetRequiredService<PtzStore>().SaveSteps("gate", new PtzStepsRecord { Steps = PtzStepVerdict.Ignored, Pulses = PtzStepVerdict.Ignored });

        using HttpResponseMessage refused = await rig.FollowAsync();
        JsonElement problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("cannot_turn", problem.GetProperty("reason").GetString());
        Assert.Empty(rig.Ai.Follows);
        Assert.Empty(rig.Autotrack.Following);
    }

    [Fact]
    public async Task A_follow_on_a_camera_found_to_turn_on_nothing_ends_cannot_turn()
    {
        // Its short turns missed once already: this follow's step confirms that nothing turns it.
        await using Rig rig = await FollowingAsync(new SimulatedPtz { IgnoresRelativeMove = true, IgnoresContinuousMove = true }, before: rig =>
            rig.Host.Services.GetRequiredService<PtzStore>().SaveSteps("gate", new PtzStepsRecord { PulsesMissed = 1, SeenBy = "position" }));

        rig.Box(0.85, 0.5);
        await rig.UntilAsync(() => Ended(rig) is not null, "the follow's end", TimeSpan.Zero);

        Assert.Equal("cannot_turn", Ended(rig)!.Reason);
        Assert.Equal(0, rig.Count("GotoHomePosition") + rig.Count("GotoPreset"));
        Assert.DoesNotContain(rig.Ai.Motions, motion => motion.Segments.Any(segment => segment.ToUnixMs > segment.FromUnixMs));
    }

    [Fact]
    public async Task A_pan_held_at_its_end_is_logged_once_and_let_go_on_the_clock_before_a_later_decision()
    {
        // 2026-11-22 (Dune): a camera at the right end of its pan whose steps are known to work. Steps right show no turn a delay past the asking, so the
        // end is held and logged; a held axis sends no step, and the clock alone lets the end go, after which the steps right are sent again. The end learnt
        // again is not logged a second time in the same follow.
        await using Rig rig = await FollowingAsync(new SimulatedPtz { StartPosition = new SimulatedPosition(1, 0.1, 0) }, before: rig =>
        {
            PtzStore store = rig.Host.Services.GetRequiredService<PtzStore>();
            store.SaveCapabilities("gate", store.Capabilities("gate")! with
            {
                Steps = new PtzStepsRecord { Steps = PtzStepVerdict.Works, WorkingStep = PtzStepKind.Fov, SeenBy = "position", At = rig.Host.Time.GetUtcNow() },
            });
        });
        const string held = "holds its pan at the top end";
        int Logged() => rig.Host.Logs.Lines.Count(line => line.Message.Contains(held, StringComparison.Ordinal));
        int Steps() => rig.Count("RelativeMove") + rig.Count("AbsoluteMove");

        await rig.UntilAsync(() => { rig.Box(0.85, 0.5); return Logged() > 0; }, "the end held and logged");
        DateTimeOffset heldAt = rig.Host.Time.GetUtcNow();
        int stepsWhenHeld = Steps();

        // Held: boxes out to the right send no step that way until the hold has run its time.
        await rig.UntilAsync(() => { rig.Box(0.85, 0.5); return rig.Host.Time.GetUtcNow() - heldAt >= Bullseye.Control.Domain.Autotrack.AutotrackFigures.EndHoldLasts - TimeSpan.FromMilliseconds(500); }, "most of the hold");
        Assert.Equal(stepsWhenHeld, Steps());

        await rig.UntilAsync(() => { rig.Box(0.85, 0.5); return Steps() > stepsWhenHeld; }, "a step right once the hold let go");
        await rig.UntilAsync(() => { rig.Box(0.85, 0.5); return rig.Host.Time.GetUtcNow() - heldAt >= TimeSpan.FromSeconds(9); }, "the end learnt again");

        Assert.Equal(1, Logged());
        Assert.Null(Ended(rig));
    }
}
