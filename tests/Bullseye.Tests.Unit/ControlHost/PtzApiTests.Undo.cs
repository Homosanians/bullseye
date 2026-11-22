using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The way home of a camera with no position and no working home (undo the moves; the Fence camera stayed away for hours): the box's own
/// moves sent backwards, "Position unknown, zones paused" when it can't, and "Camera is home".
/// </summary>
public partial class PtzApiTests
{
    /// <summary>The fast options, with the waits of the way back (a step's time, the settle) taken at once.</summary>
    private static readonly PtzOptions UndoOptions = new()
    {
        MinInterval = TimeSpan.Zero,
        MinMove = TimeSpan.Zero,
        DirectionGap = TimeSpan.Zero,
        HeldCameraTimeout = TimeSpan.Zero,
        HeldRefresh = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        Nudge = TimeSpan.FromMilliseconds(200),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,
        SessionIdle = TimeSpan.FromSeconds(5),
        Pause = (span, token) => Task.Delay(span < TimeSpan.FromMilliseconds(100) ? span : TimeSpan.FromMilliseconds(100), token),
    };

    /// <summary>A camera like Fence: steps only, nothing read back, no home of its own; tested.</summary>
    private static readonly SimulatedPtz NoHomeSteps = new() { RelativeOnly = true, ReportsPosition = false, HomeClaimed = false, MoveTime = TimeSpan.FromMilliseconds(1) };

    private static readonly PtzCapabilities FenceTested = new() { CanMove = true, CanSavePreset = true, Node = new PtzNodeFacts { RelativePanTilt = true, RelativeFov = true } };

    private static async Task<StepRig> FenceRigAsync() => await StepRigAsync(NoHomeSteps, tested: FenceTested, options: UndoOptions);

    private static ConcurrentQueue<PtzCommandFact> Facts(StepRig rig)
    {
        var facts = new ConcurrentQueue<PtzCommandFact>();
        rig.Host.Services.GetRequiredService<PtzService>().CommandSent += facts.Enqueue;
        return facts;
    }

    /// <summary>Where the simulated head rests once it stopped moving (it moves in real time).</summary>
    private static async Task<SimulatedPosition> SettledHeadAsync(StepRig rig)
    {
        SimulatedPosition last = rig.Responder.PtzHead!.Value;
        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(30);
            SimulatedPosition now = rig.Responder.PtzHead!.Value;
            if (now == last)
            {
                return now;
            }

            last = now;
        }

        return last;
    }

    private static void AssertHead(SimulatedPosition expected, SimulatedPosition actual)
    {
        Assert.Equal(expected.Pan, actual.Pan, 6);
        Assert.Equal(expected.Tilt, actual.Tilt, 6);
    }

    [Fact]
    public async Task A_follows_relative_moves_are_undone_exactly_on_the_way_home_and_home_is_recorded()
    {
        await using StepRig rig = await FenceRigAsync();
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        ConcurrentQueue<PtzCommandFact> facts = Facts(rig);
        SimulatedPosition start = rig.Responder.PtzHead!.Value;
        PtzHolder follow = PtzHolder.Autotrack("gate");

        // A follow's steps, each given time to land, as autotrack waits its step time.
        await service.NudgeAsync("gate", follow, 1, 0, 0, CancellationToken.None);
        await SettledHeadAsync(rig);
        await service.NudgeAsync("gate", follow, 1, 0, 0, CancellationToken.None);
        await SettledHeadAsync(rig);
        await service.NudgeAsync("gate", follow, 0, 1, 0, CancellationToken.None);
        SimulatedPosition away = await SettledHeadAsync(rig);
        int sent = rig.Count("RelativeMove");
        rig.Forget();

        PtzActionResult back = await service.GoHomeAsync("gate", follow, PtzLeases.AutotrackPriority, CancellationToken.None);

        Assert.Equal(3, sent);
        Assert.NotEqual(start, away);
        Assert.True(back.Ok);
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(0, rig.Count("GotoHomePosition"));
        AssertHead(start, await SettledHeadAsync(rig));
        Assert.Equal(PtzCommandKind.HomeReached, facts.Last().Kind);
        Assert.False((await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean());
    }

    [Fact]
    public async Task A_move_the_box_can_not_undo_leaves_the_camera_away_and_says_its_position_is_unknown()
    {
        await using StepRig rig = await FenceRigAsync();
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        ConcurrentQueue<PtzCommandFact> facts = Facts(rig);
        PtzHolder person = PtzHolder.Session("alice");
        PtzActionResult saved = await service.SavePresetAsync("gate", person, "Gate", null, CancellationToken.None);
        await service.NudgeAsync("gate", person, 1, 0, 0, CancellationToken.None);
        await service.GoToPresetAsync("gate", person, saved.Preset!.Key, CancellationToken.None);
        rig.Forget();

        PtzProblemException refused = await Assert.ThrowsAsync<PtzProblemException>(() => service.GoHomeAsync("gate", person, PtzLeases.ManualPriority, CancellationToken.None));
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal("Position unknown, zones paused", refused.Title);
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.DoesNotContain(facts, fact => fact.Kind == PtzCommandKind.HomeReached);
        Assert.True(caps.GetProperty("positionUnknown").GetBoolean());
        Assert.True(caps.GetProperty("autotrackExperimental").GetBoolean());
    }

    [Fact]
    public async Task Camera_is_home_clears_away_and_the_next_moves_are_undone_from_there()
    {
        await using StepRig rig = await FenceRigAsync();
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        ConcurrentQueue<PtzCommandFact> facts = Facts(rig);
        PtzHolder person = PtzHolder.Session("alice");
        PtzActionResult saved = await service.SavePresetAsync("gate", person, "Gate", null, CancellationToken.None);
        await service.GoToPresetAsync("gate", person, saved.Preset!.Key, CancellationToken.None);
        Assert.True((await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean());

        using HttpResponseMessage confirmed = await rig.Client.PostAsync("api/v1/devices/gate/ptz/home/confirm", null);
        SimulatedPosition home = rig.Responder.PtzHead!.Value;
        await service.NudgeAsync("gate", person, 1, 0, 0, CancellationToken.None);
        await SettledHeadAsync(rig);
        await service.GoHomeAsync("gate", person, PtzLeases.ManualPriority, CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Contains(facts, fact => fact.Kind == PtzCommandKind.HomeReached && fact.Operation == PtzOperation.SetHome);
        Assert.False((await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean());
        AssertHead(home, await SettledHeadAsync(rig));
    }

    [Fact]
    public async Task A_camera_with_a_working_home_still_goes_to_it_and_undoes_nothing()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { RelativeOnly = true, MoveTime = TimeSpan.FromMilliseconds(1) }, tested: Reports with { HomeWorks = true, CanAbsolute = true }, options: UndoOptions);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        PtzHolder person = PtzHolder.Session("alice");
        await service.NudgeAsync("gate", person, 1, 0, 0, CancellationToken.None);
        rig.Forget();

        await service.GoHomeAsync("gate", person, PtzLeases.ManualPriority, CancellationToken.None);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal(1, rig.Count("GotoHomePosition"));
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.False(caps.GetProperty("positionUnknown").GetBoolean());
        Assert.False(caps.GetProperty("autotrackExperimental").GetBoolean());
    }

    [Fact]
    public async Task A_step_the_camera_never_answers_counts_as_sent_and_a_way_back_never_answered_leaves_the_position_unknown()
    {
        // The fence camera's steps (2026-11-16): taken, landing late or never answered until the box gives up. Given up on counts as sent, as everywhere.
        var options = new PtzOptions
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
            SendTimeout = TimeSpan.FromMilliseconds(300),
            CallLimit = TimeSpan.FromSeconds(1),
            Pause = (span, token) => Task.Delay(span < TimeSpan.FromMilliseconds(100) ? span : TimeSpan.FromMilliseconds(100), token),
        };
        await using StepRig rig = await StepRigAsync(NoHomeSteps with { FovTranslation = false, NeverAnswersRelativeMove = true }, tested: FenceTested, options: options);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        ConcurrentQueue<PtzCommandFact> facts = Facts(rig);
        SimulatedPosition start = rig.Responder.PtzHead!.Value;
        PtzHolder follow = PtzHolder.Autotrack("gate");

        // Given up on by its caller (the host's clock stands still here, so the give-up is the caller's own, in real time).
        using (var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.NudgeAsync("gate", follow, 1, 0, 0, giveUp.Token));
        }

        SimulatedPosition away = await SettledHeadAsync(rig);
        rig.Forget();
        PtzProblemException back = await Assert.ThrowsAsync<PtzProblemException>(() => service.GoHomeAsync("gate", follow, PtzLeases.AutotrackPriority, CancellationToken.None));

        // The step out counted (the way back was tried), but a step back never known to land leaves where the camera is unknown: no home is recorded.
        Assert.NotEqual(start, away);
        Assert.Equal("Position unknown, zones paused", back.Title);
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.DoesNotContain(facts, fact => fact.Kind == PtzCommandKind.HomeReached);
        Assert.True((await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean());
    }

    [Fact]
    public async Task Steps_the_camera_was_seen_to_ignore_leave_nothing_to_undo()
    {
        await using StepRig rig = await StepRigAsync(
            NoHomeSteps with { IgnoresRelativeMove = true },
            tested: FenceTested with { Steps = new PtzStepsRecord { Steps = PtzStepVerdict.Ignored } },
            options: UndoOptions);
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        PtzHolder person = PtzHolder.Session("alice");
        await service.NudgeAsync("gate", person, 1, 0, 0, CancellationToken.None);
        rig.Forget();

        PtzActionResult back = await service.GoHomeAsync("gate", person, PtzLeases.ManualPriority, CancellationToken.None);

        Assert.True(back.Ok);
        Assert.Equal(0, rig.Count("RelativeMove"));
    }

    /// <summary>What the camera does to the moves of the way back once <see cref="Mode"/> is set: refuses them, answers unreadably, or never answers.</summary>
    private sealed class UndoBreaker(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public string Mode { get; set; } = "none";

        public string Call { get; set; } = "RelativeMove";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            if (Mode == "none" || !System.Text.RegularExpressions.Regex.IsMatch(body, $"[<:]{Call}[ >/]"))
            {
                return await base.SendAsync(request, cancellationToken);
            }

            switch (Mode)
            {
                case "refuse":
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:ter=\"http://www.onvif.org/ver10/error\"><s:Body><s:Fault><s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>ter:InvalidArgVal</s:Value></s:Subcode></s:Code><s:Reason><s:Text xml:lang=\"en\">Refused</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>", System.Text.Encoding.UTF8, "application/soap+xml") };
                case "garble":
                    // An error the camera answered with no fault to read (a 200 to a move is the move taken, whatever its body says).
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("not a reply", System.Text.Encoding.UTF8, "text/plain") };
                default:
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    throw new OperationCanceledException(cancellationToken);
            }
        }
    }

    private static readonly PtzOptions BreakingOptions = new()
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
        SendTimeout = TimeSpan.FromMilliseconds(300),
        CallLimit = TimeSpan.FromSeconds(1),
        Pause = (span, token) => Task.Delay(span < TimeSpan.FromMilliseconds(100) ? span : TimeSpan.FromMilliseconds(100), token),
    };

    private static async Task<(StepRig Rig, UndoBreaker Breaker)> BreakingRigAsync(SimulatedPtz ptz)
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzFull with { Ptz = ptz }, TimeProvider.System);
        var calls = new ConcurrentQueue<string>();
        var breaker = new UndoBreaker(new CallTape(calls, new SimulatedCameraHandler(responder)));
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => breaker);
            services.RemoveAll<PtzOptions>();
            services.AddSingleton(BreakingOptions);
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "PTZ", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", CameraPassword, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", FenceTested with { Node = FenceTested.Node! with { ContinuousPanTilt = true }, TestedAt = host.Time.GetUtcNow() });
        return (new StepRig(host, responder, calls), breaker);
    }

    [Theory]
    [InlineData("refuse")]
    [InlineData("garble")]
    [InlineData("silent")]
    public async Task A_step_of_the_way_back_that_fails_leaves_the_position_unknown_and_records_no_home(string mode)
    {
        (StepRig rig, UndoBreaker breaker) = await BreakingRigAsync(NoHomeSteps with { FovTranslation = false });
        await using (rig)
        {
            PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
            ConcurrentQueue<PtzCommandFact> facts = Facts(rig);
            PtzHolder person = PtzHolder.Session("alice");
            await service.NudgeAsync("gate", person, 1, 0, 0, CancellationToken.None);
            await SettledHeadAsync(rig);
            breaker.Mode = mode;

            PtzProblemException refused = await Assert.ThrowsAsync<PtzProblemException>(() => service.GoHomeAsync("gate", person, PtzLeases.ManualPriority, CancellationToken.None));
            breaker.Mode = "none";

            Assert.Equal("Position unknown, zones paused", refused.Title);
            Assert.DoesNotContain(facts, fact => fact.Kind == PtzCommandKind.HomeReached);
            Assert.True((await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean());
        }
    }

    [Fact]
    public async Task A_continuous_step_of_the_way_back_not_answered_in_time_leaves_the_position_unknown()
    {
        (StepRig rig, UndoBreaker breaker) = await BreakingRigAsync(new SimulatedPtz { ReportsPosition = false, HomeClaimed = false, MoveTime = TimeSpan.FromMilliseconds(1) });
        await using (rig)
        {
            PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
            ConcurrentQueue<PtzCommandFact> facts = Facts(rig);
            PtzHolder person = PtzHolder.Session("alice");
            await service.MoveAsync("gate", person, 0.5, 0, 0, TimeSpan.FromSeconds(2), CancellationToken.None);
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(500));
            await service.StopAsync("gate", person, CancellationToken.None);
            breaker.Call = "ContinuousMove";
            breaker.Mode = "silent";

            PtzProblemException refused = await Assert.ThrowsAsync<PtzProblemException>(() => service.GoHomeAsync("gate", person, PtzLeases.ManualPriority, CancellationToken.None));
            breaker.Mode = "none";

            Assert.Equal("Position unknown, zones paused", refused.Title);
            Assert.DoesNotContain(facts, fact => fact.Kind == PtzCommandKind.HomeReached);
            Assert.True((await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean());
        }
    }
}
