using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Google.Protobuf.Reflection;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>1k D2: autotrack's follow and motion through the AI host's runtime, and the add-only contract it rides on.</summary>
public class FollowRuntimeTests
{
    [Fact]
    public async Task Follow_on_a_camera_that_is_not_running_is_refused_not_running()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));

        FollowReply reply = await rig.Runtime.FollowAsync(new FollowRequest { CameraId = "yard", X = 0.5f, Y = 0.5f });

        Assert.Equal(FollowTarget.NotRunning, reply.Refused);
        Assert.Empty(reply.TrackId);

        // A stop for it is answered all the same.
        Assert.Empty((await rig.Runtime.FollowAsync(new FollowRequest { CameraId = "yard", Stop = true })).Refused);
    }

    [Fact]
    public async Task A_follow_streams_the_target_box_with_the_tracks_id_at_each_step()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        rig.Scenes["gate"] = _ => [PipelineRig.Walker(0.3)];
        rig.Runtime.Trigger(new TriggerRequest { CameraId = "gate", UntilUnixMs = RuntimeRig.Start.AddSeconds(2).ToUnixTimeMilliseconds(), Source = "camera", Kind = "motion" });
        rig.Pump("gate", 0, 2);

        // The camera's thread takes the request at its next unit.
        Task<FollowReply> following = rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", X = 0.34f, Y = 0.6f });
        rig.Pump("gate", 2, 2.1);
        FollowReply reply = await following.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(reply.Refused);
        Assert.StartsWith("site:" + RuntimeRig.StartId + ":", reply.TrackId, StringComparison.Ordinal);
        Assert.InRange(reply.Box.X1, 0.29f, 0.31f);

        rig.Pump("gate", 2.1, 4);
        rig.SettleResults();
        List<TargetBox> targets;
        lock (rig.Received)
        {
            targets = [.. rig.Received.Where(r => r.ResultCase == AnalysisResult.ResultOneofCase.Target).Select(r => r.Target)];
        }

        Assert.True(targets.Count >= 8, $"{targets.Count} target boxes in 2 s at 5 fps");
        Assert.All(targets, t =>
        {
            Assert.Equal(reply.TrackId, t.TrackId);
            Assert.Equal("gate", t.CameraId);
            Assert.False(t.Lost);
        });
    }

    [Fact]
    public async Task A_follow_by_track_id_follows_that_track_and_another_starts_id_is_nothing_there()
    {
        await using var rig = new RuntimeRig();
        await StandingAsync(rig, 0.2, 0.6);
        Task<FollowReply> picked = rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", X = 0.64f, Y = 0.6f });
        rig.Pump("gate", 2, 2.1);
        string right = (await picked.WaitAsync(TimeSpan.FromSeconds(30))).TrackId;
        await rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", Stop = true });

        // 1k Task 11: a filter's start names the track; the point is not read.
        Task<FollowReply> named = rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", TrackId = right, Labels = { "person" } });
        rig.Pump("gate", 2.1, 2.2);
        FollowReply reply = await named.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(reply.Refused);
        Assert.Equal(right, reply.TrackId);
        Assert.InRange(reply.Box.X1, 0.59f, 0.61f);

        // A standing person has not passed D23's moved test; the reply says so, and when the track began, for a lost follow's pickup.
        Assert.True(reply.Unmoved);
        Assert.InRange(reply.StartUnixMs, RuntimeRig.Start.ToUnixTimeMilliseconds(), RuntimeRig.Start.AddSeconds(2).ToUnixTimeMilliseconds());
        Assert.Equal((6, 7), (FollowReply.Descriptor.FindFieldByName("unmoved").FieldNumber, FollowReply.Descriptor.FindFieldByName("start_unix_ms").FieldNumber));

        // An id of another start of the AI host, or no id of ours, is nothing there at once.
        Assert.Equal(FollowTarget.NothingThere, (await rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", TrackId = "site:another:1" })).Refused);
        Assert.Equal(FollowTarget.NothingThere, (await rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", TrackId = "nonsense" })).Refused);
        Assert.Equal(7, FollowRequest.Descriptor.FindFieldByName("track_id").FieldNumber);
    }

    [Fact]
    public async Task A_cancelled_follow_leaves_no_follow_behind()
    {
        await using var rig = new RuntimeRig();
        await StandingAsync(rig, 0.3);

        // The feed is quiet: the request waits in the camera's queue, and its caller goes away.
        using var cancel = new CancellationTokenSource();
        Task<FollowReply> following = rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", X = 0.34f, Y = 0.6f }, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => following);

        // The camera takes it at its next unit, and makes no follow: no target box, and the detector sleeps on a standing person.
        rig.Pump("gate", 2, 5);
        rig.SettleResults();
        Assert.Null(rig.Runtime.Runner("gate")!.Pipeline.Followed);
        Assert.Empty(Targets(rig));
    }

    [Fact]
    public async Task A_timed_out_re_pick_keeps_the_earlier_follow()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        await StandingAsync(rig, 0.2, 0.6);
        Task<FollowReply> first = rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", X = 0.24f, Y = 0.6f });
        rig.Pump("gate", 2, 2.1);
        FollowReply followed = await first.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(followed.Refused);

        // A re-pick of the other person, on a quiet feed, times out. Quiet: the camera has finished its last unit, so it cannot take the re-pick
        // there (taken, then given up, it would end every follow, 1k D2).
        rig.Idle("gate");
        int timers = time.ActiveTimers;
        Task<FollowReply> second = rig.Runtime.FollowAsync(new FollowRequest { CameraId = "gate", X = 0.64f, Y = 0.6f });
        RuntimeRig.Until(() => time.ActiveTimers > timers, "the follow's wait to start");
        time.Advance(AnalysisRuntime.FollowWait);
        Assert.Equal(FollowTarget.NotRunning, (await second.WaitAsync(TimeSpan.FromSeconds(30))).Refused);

        // Taken late, it makes no follow, and the first goes on.
        rig.Pump("gate", 2.1, 3);
        rig.SettleResults();
        Assert.EndsWith(":" + rig.Runtime.Runner("gate")!.Pipeline.Followed, followed.TrackId, StringComparison.Ordinal);
        List<TargetBox> targets = Targets(rig);
        Assert.NotEmpty(targets);
        Assert.All(targets, t => Assert.Equal(followed.TrackId, t.TrackId));
    }

    [Fact]
    public async Task Motion_the_pipeline_cannot_take_is_refused_before_the_cameras_thread()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        var backwards = new PtzMotion { CameraId = "gate" };
        backwards.Segments.Add(new PtzMotionSegment { FromUnixMs = 2_000, ToUnixMs = 1_000, DxPerS = -0.1f });

        Assert.Throws<ArgumentException>(() => rig.Runtime.SetPtzMotion(backwards));

        using var directory = new TempDirectory();
        var service = new AiHostService(directory.Path, rig.Results, RuntimeRig.StartId, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, rig.Runtime);
        Grpc.Core.RpcException refused = await Assert.ThrowsAsync<Grpc.Core.RpcException>(() => service.SetPtzMotion(backwards, new AiHostServiceTests.FakeCallContext()));
        Assert.Equal(Grpc.Core.StatusCode.InvalidArgument, refused.StatusCode);
    }

    [Fact]
    public void The_contract_gains_the_four_items_of_D2_at_their_numbers()
    {
        Assert.Equal(4, AnalysisResult.Descriptor.FindFieldByName("target").FieldNumber);
        Assert.Equal(5, PtzStateRequest.Descriptor.FindFieldByName("own_move").FieldNumber);
        ServiceDescriptor service = AiHostControl.Descriptor;
        Assert.Equal((FollowRequest.Descriptor, FollowReply.Descriptor), (service.FindMethodByName("Follow").InputType, service.FindMethodByName("Follow").OutputType));
        Assert.Equal(PtzMotion.Descriptor, service.FindMethodByName("SetPtzMotion").InputType);

        // The fields before 1k keep their numbers.
        Assert.Equal((1, 2, 3), (AnalysisResult.Descriptor.FindFieldByName("motion").FieldNumber, AnalysisResult.Descriptor.FindFieldByName("track").FieldNumber, AnalysisResult.Descriptor.FindFieldByName("feed").FieldNumber));
        Assert.Equal(4, PtzStateRequest.Descriptor.FindFieldByName("at_unix_ms").FieldNumber);
    }

    // A person standing at each place, tracked over two seconds of a camera event on camera "gate".
    private static async Task StandingAsync(RuntimeRig rig, params double[] lefts)
    {
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        rig.Scenes["gate"] = _ => [.. lefts.Select(PipelineRig.Walker)];
        rig.Runtime.Trigger(new TriggerRequest { CameraId = "gate", UntilUnixMs = RuntimeRig.Start.AddSeconds(2).ToUnixTimeMilliseconds(), Source = "camera", Kind = "motion" });
        rig.Pump("gate", 0, 2);

        // Done with its last unit: a request sent now waits for the next unit, never taken by a frame still in hand.
        rig.Idle("gate");
    }

    private static List<TargetBox> Targets(RuntimeRig rig)
    {
        lock (rig.Received)
        {
            return [.. rig.Received.Where(r => r.ResultCase == AnalysisResult.ResultOneofCase.Target).Select(r => r.Target)];
        }
    }

    [Fact]
    public void A_target_goes_on_the_wire_with_its_track_id_and_every_figure()
    {
        var report = new TargetReport("gate", 42, new Box(0.1f, 0.2f, 0.3f, 0.6f), 0.05f, -0.02f, RuntimeRig.Start, Matched: true, Lost: false);

        TargetBox wire = CameraRunner.ToWire(report, "site:start");

        Assert.Equal("site:start:42", wire.TrackId);
        Assert.Equal((0.1f, 0.2f, 0.3f, 0.6f), (wire.Box.X1, wire.Box.Y1, wire.Box.X2, wire.Box.Y2));
        Assert.Equal((0.05f, -0.02f), (wire.Vx, wire.Vy));
        Assert.Equal(RuntimeRig.Start.ToUnixTimeMilliseconds(), wire.AtUnixMs);
        Assert.True(wire.Matched);
        Assert.False(wire.Lost);
        Assert.Empty(wire.Reason);
        Assert.Equal(FollowTarget.Replaced, CameraRunner.ToWire(report with { Lost = true, Reason = FollowTarget.Replaced }, "site:start").Reason);
    }
}
