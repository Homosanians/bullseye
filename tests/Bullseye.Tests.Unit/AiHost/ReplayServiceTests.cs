using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Replay;
using Bullseye.Contracts.Ai;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary><c>RunReplay</c>'s checks around the job: the request, what this host can do, and the model, which a replay never changes for live analysis.</summary>
public class ReplayServiceTests
{
    [Fact]
    public async Task A_request_a_replay_cannot_run_is_refused_as_invalid()
    {
        using var rig = new ReplayRig();
        ReplayRequest stream = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5, stream: "main_huge");
        ReplayRequest backwards = ReplayRig.Request(RuntimeRig.Camera("gate"), 5, 4);
        CameraAnalysis wrong = RuntimeRig.Camera("gate");
        wrong.RateFps = 50;
        ReplayRequest settings = ReplayRig.Request(wrong, 0, 5);
        ReplayRequest ungranted = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5);
        ungranted.Grant = string.Empty;

        foreach (ReplayRequest request in (ReplayRequest[])[stream, backwards, settings, ungranted])
        {
            RpcException refused = await Assert.ThrowsAsync<RpcException>(() => rig.RunAsync(request));
            Assert.Equal(StatusCode.InvalidArgument, refused.StatusCode);
        }

        Assert.Empty(rig.Recording.Windows);
        Assert.False(rig.Service.Running);
    }

    [Fact]
    public async Task A_host_without_recorded_reads_ends_every_replay_unavailable()
    {
        using var worker = new InferenceWorker(new FakeDetectorFactory(), null, TimeProvider.System, NullLogger.Instance);
        var service = new ReplayService(worker, reader: null, decoders: null, () => 512, _ => null, TimeProvider.System, NullLogger.Instance);
        var batches = new List<ReplayBatch>();

        await service.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5), batch =>
        {
            batches.Add(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);

        ReplayBatch end = Assert.Single(batches);
        Assert.Equal((ReplayStates.Failed, ReplayReasons.Unavailable), (end.End.State, end.End.Reason));
    }

    [Fact]
    public async Task A_replay_on_a_box_with_no_model_in_force_leaves_the_worker_and_the_runtime_as_they_were()
    {
        await using var live = new RuntimeRig();
        WorkerStatus before = live.Runtime.Worker.Status;
        int width = live.Runtime.AnalysisWidth;
        Assert.Equal(string.Empty, before.Model);
        using var rig = new ReplayRig(worker: live.Runtime.Worker);
        rig.Recording.Add(0, 3);

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 3));

        ReplayBatch end = Assert.Single(rig.Batches);
        Assert.Equal((ReplayStates.Failed, ReplayReasons.Unavailable), (end.End.State, end.End.Reason));
        Assert.Equal(before, live.Runtime.Worker.Status);
        Assert.Equal(width, live.Runtime.AnalysisWidth);
        Assert.Empty(live.Factory.Loads);
        Assert.Empty(rig.Recording.Windows);
    }

    [Fact]
    public async Task A_configuration_push_during_a_replay_wins()
    {
        await using var live = new RuntimeRig();
        await live.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a"));
        using var rig = new ReplayRig(worker: live.Runtime.Worker) { Scene = s => [Ai.PipelineRig.Walker(0.05 + (s * 0.05))] };
        rig.Recording.Add(0, 10);
        rig.Recording.PartGate = new SemaphoreSlim(1);
        Task run = rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 10));
        ReplayRig.Until(() => rig.DecodedNow().Count >= 20, "the replay's first part");

        // The push switches the model while the replay runs; the replay neither holds it back nor puts the old one back.
        ApplyAnalysisReply reply = await live.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-b"));
        rig.Recording.PartGate.Release(100);
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(string.Empty, reply.RefusedModel);
        Assert.Equal(ReplayStates.Done, rig.End?.State);
        Assert.Equal("blob-b", live.Runtime.Worker.Status.Model);
        Assert.Equal(FakeDetectorFactory.EntryB.InputWidth, live.Runtime.AnalysisWidth);
    }

    [Fact]
    public async Task A_replay_never_switches_the_model_live_analysis_runs()
    {
        using var rig = new ReplayRig();
        Assert.Null(await rig.Worker.UseModelAsync("blob-b"));
        rig.Recording.Add(0, 3);
        rig.Scene = s => [Ai.PipelineRig.Walker(0.1 + (s * 0.05))];

        // The request names the model the control host has in force; live runs another (the named one was refused, say).
        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 3));

        Assert.Equal("blob-b", rig.Worker.Status.Model);
        Assert.DoesNotContain("blob-a", rig.Factory.Loads);
        Assert.Equal(("blob-b", "2"), (rig.Batches[0].Start.Model, rig.Batches[0].Start.ModelVersion));
    }

    [Fact]
    public async Task A_replay_on_a_chosen_model_runs_it_apart_and_releases_it_while_live_keeps_its_own()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 3);
        rig.Scene = s => [Ai.PipelineRig.Walker(0.1 + (s * 0.05))];
        ReplayRequest request = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 3);
        request.ReplayModel = "blob-b";

        await rig.RunAsync(request);

        Assert.Equal(("blob-b", "2"), (rig.Batches[0].Start.Model, rig.Batches[0].Start.ModelVersion));
        Assert.Equal(ReplayStates.Done, rig.End!.State);
        Assert.Equal("blob-a", rig.Worker.Status.Model);
        FakeDetector chosen = Assert.Single(rig.Factory.Built, d => d.Model == "blob-b");
        Assert.True(chosen.Calls > 0);
        ReplayRig.Until(() => chosen.Disposed, "the replay's own model released");

        // Live's model was never ended for it.
        Assert.DoesNotContain(rig.Factory.Built, d => d.Model == "blob-a" && d.Disposed);
    }

    [Fact]
    public async Task A_replay_on_a_chosen_model_decodes_at_that_models_width_as_live_would_with_it()
    {
        using var rig = new ReplayRig { AnalysisWidth = 512 };
        rig.Recording.Add(0, 3);
        ReplayRequest sub = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 3);
        sub.ReplayModel = "blob-b";

        await rig.RunAsync(sub);

        // blob-b takes 384 wide; live's blob-a, 512.
        Assert.Equal([384], rig.OpenedAt);
    }

    [Fact]
    public async Task A_replay_on_the_live_model_by_name_loads_nothing_more()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 3);
        ReplayRequest request = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 3);
        request.ReplayModel = "blob-a";

        await rig.RunAsync(request);

        Assert.Equal("blob-a", rig.Batches[0].Start.Model);
        Assert.DoesNotContain("blob-b", rig.Factory.Loads);
        Assert.True(rig.Factory.Loads.Count(name => name == "blob-a") <= 1);
    }

    [Fact]
    public async Task A_chosen_model_that_cannot_load_ends_the_replay_with_its_reason_and_live_as_it_was()
    {
        using var rig = new ReplayRig(new FakeDetectorFactory("blob-b"));
        rig.Recording.Add(0, 3);
        ReplayRequest request = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 3);
        request.ReplayModel = "blob-b";

        await rig.RunAsync(request);

        Assert.Equal((ReplayStates.Failed, ReplayReasons.Model), (rig.End!.State, rig.End.Reason));
        Assert.Empty(rig.Recording.Windows);
        Assert.Equal("blob-a", rig.Worker.Status.Model);
        Assert.Equal(string.Empty, rig.Worker.Status.Refused);
        Assert.False(rig.Service.Running);
    }

    [Fact]
    public async Task The_control_link_without_replays_ends_a_replay_unavailable()
    {
        string directory = Directory.CreateTempSubdirectory("bullseye-replay-").FullName;
        try
        {
            using var results = new ResultQueue();
            var service = new AiHostService(directory, results, RuntimeRig.StartId, NullLogger.Instance);
            var writer = new Writer();

            await service.RunReplay(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 5), writer, new AiHostServiceTests.FakeCallContext());

            ReplayBatch end = Assert.Single(writer.Written);
            Assert.Equal((ReplayStates.Failed, ReplayReasons.Unavailable), (end.End.State, end.End.Reason));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class Writer : IServerStreamWriter<ReplayBatch>
    {
        public List<ReplayBatch> Written { get; } = [];

        public WriteOptions? WriteOptions { get; set; }

        public Task WriteAsync(ReplayBatch message)
        {
            Written.Add(message);
            return Task.CompletedTask;
        }
    }
}
