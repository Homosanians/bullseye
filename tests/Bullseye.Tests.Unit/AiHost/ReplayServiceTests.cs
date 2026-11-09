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

        foreach (ReplayRequest request in (ReplayRequest[])[stream, backwards, settings])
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
    public async Task A_box_with_no_model_named_replays_on_the_model_the_request_names()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 3);
        rig.Scene = s => [Ai.PipelineRig.Walker(0.1 + (s * 0.05))];

        await rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 3));

        Assert.Equal("blob-a", rig.Worker.Status.Model);
        Assert.Equal(["blob-a"], rig.Factory.Loads);
        Assert.Equal("blob-a", rig.Batches[0].Start.Model);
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
