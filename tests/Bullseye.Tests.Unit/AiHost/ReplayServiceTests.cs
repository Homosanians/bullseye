using Bullseye.Ai.Domain.Pipeline;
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
        Assert.Equal(("blob-b", "2"), (rig.Footage[0].Start.Model, rig.Footage[0].Start.ModelVersion));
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

        // First the word that it was taken, then that it loads, then the footage, whose first batch names the model.
        Assert.Equal([ReplayPhases.Starting, ReplayPhases.LoadingModel], rig.Batches.Take(2).Select(batch => batch.Progress?.Phase));
        Assert.Equal(("blob-b", "2"), (rig.Footage[0].Start.Model, rig.Footage[0].Start.ModelVersion));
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

        Assert.Equal("blob-a", rig.Footage[0].Start.Model);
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
    public async Task A_replay_makes_progress_while_live_cameras_keep_the_detector_saturated()
    {
        // On a real server, live skipped about 312 frames a minute, so a live frame always waited at the worker and a
        // replay at priority -1 never got one inference: no first batch, and the control host gave up after a minute.
        using var rig = new ReplayRig();
        rig.Factory.OnDetect = () => Thread.Sleep(2);
        using var saturated = new Saturated(rig.Worker, DetectionPriority.TierZero);
        rig.Recording.Add(0, 2);
        rig.Scene = s => [Ai.PipelineRig.Walker(0.1 + (s * 0.05))];
        ReplayRequest request = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 2);
        request.LiveImpactPercent = 10;

        await rig.RunAsync(request).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(ReplayStates.Done, rig.End?.State);
        Assert.Contains(rig.Records, record => record.Stage == "detector");
        Assert.True(saturated.Served > 0);
    }

    [Fact]
    public async Task A_replay_says_it_loads_its_own_model_before_the_load_ends()
    {
        // A slow load of the replay's own model: the control host hears at once what the replay waits for, not silence for a minute.
        var factory = new FakeDetectorFactory();
        using var gate = new ManualResetEventSlim(false);
        factory.LoadGates["blob-b"] = gate;
        using var rig = new ReplayRig(factory);
        rig.Recording.Add(0, 2);
        ReplayRequest request = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 2);
        request.ReplayModel = "blob-b";

        Task run = rig.RunAsync(request);
        ReplayRig.Until(() => Snapshot(rig).Count > 1, "a word before the load ends");
        Assert.Equal(ReplayPhases.Starting, Snapshot(rig)[0].Progress?.Phase);
        ReplayBatch first = Snapshot(rig)[1];
        Assert.Equal(("loading_model", "blob-b"), (first.Progress?.Phase, first.Progress?.Model));
        Assert.Null(first.Start);
        Assert.False(run.IsCompleted);

        gate.Set();
        await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(ReplayStates.Done, rig.End?.State);
        Assert.Equal("blob-b", rig.Batches.First(batch => batch.Start is not null).Start.Model);
    }

    [Fact]
    public async Task A_replay_cancelled_while_its_model_loads_frees_the_host_at_once()
    {
        var factory = new FakeDetectorFactory { Unstoppable = true };
        using var gate = new ManualResetEventSlim(false);
        factory.LoadGates["blob-b"] = gate;
        using var rig = new ReplayRig(factory);
        rig.Recording.Add(0, 2);
        ReplayRequest request = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 2);
        request.ReplayModel = "blob-b";
        using var cancel = new CancellationTokenSource();

        Task run = rig.RunAsync(request, cancel.Token);
        ReplayRig.Until(() => Snapshot(rig).Count > 0, "the load under way");
        await cancel.CancelAsync();

        // The call ends at once, but the host stays taken while the load it cannot stop runs: a quick restart must not load a
        // second model beside it on a 4 GB server (review of PR 449).
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(rig.Service.Running);
        var again = new List<ReplayBatch>();
        await rig.Service.RunAsync(request, batch =>
        {
            again.Add(batch);
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.Equal(ReplayReasons.Busy, Assert.Single(again).End?.Reason);
        Assert.DoesNotContain("blob-b", rig.Factory.Loads);

        gate.Set();
        ReplayRig.Until(() => !rig.Service.Running, "the host free once the load ended");
        ReplayRig.Until(() => rig.Factory.Built.Where(d => d.Model == "blob-b").All(d => d.Disposed), "the late model released");
    }

    [Fact]
    public async Task A_replay_says_a_word_at_once_and_keeps_saying_it_through_a_slow_warm_up_with_no_live_frames()
    {
        // Re-review of PR 449: the beat ran only once the replay had been passed over, so a slow warm-up with no live camera went
        // silent and the control host ended a working replay not_started. A word goes out as soon as the replay is taken, then every
        // ProgressEvery until the first footage, passed over or not.
        var time = new Bullseye.Tests.Unit.Media.ManualTimeProvider(ReplayRig.Start.AddHours(1));
        var factory = new FakeDetectorFactory();
        using var held = new ManualResetEventSlim(false);
        factory.DetectGate = held;
        using var rig = new ReplayRig(factory, time: time);
        rig.Recording.Add(0, 2);
        rig.Scene = s => [Ai.PipelineRig.Walker(0.1 + (s * 0.05))];

        Task run = rig.RunAsync(ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 2));
        try
        {
            ReplayRig.Until(() => Snapshot(rig).Count == 1, "the word as the replay is taken");
            for (int beat = 2; beat <= 5; beat++)
            {
                time.Advance(ReplayLimits.ProgressEvery);
                int expected = beat;
                ReplayRig.Until(() => Snapshot(rig).Count == expected, $"word {expected}, {(expected - 1) * 5} s into the warm-up");
            }

            Assert.All(Snapshot(rig), batch => Assert.NotNull(batch.Progress));
        }
        finally
        {
            // The worker's thread waits on the gate: it must open before the rig stops it.
            held.Set();
        }

        await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(ReplayStates.Done, rig.End?.State);
        List<ReplayBatch> all = Snapshot(rig);
        int footage = all.FindIndex(batch => batch.Progress is null);
        Assert.DoesNotContain(all.Skip(footage), batch => batch.Progress is not null);
    }

    [Fact]
    public async Task A_replay_repeats_what_it_waits_for_while_its_model_loads()
    {
        // The control host fails a replay whose word goes silent: the AI host says it again every ProgressEvery while it waits.
        var time = new Bullseye.Tests.Unit.Media.ManualTimeProvider(ReplayRig.Start.AddHours(1));
        var factory = new FakeDetectorFactory();
        using var gate = new ManualResetEventSlim(false);
        factory.LoadGates["blob-b"] = gate;
        using var rig = new ReplayRig(factory, time: time);
        rig.Recording.Add(0, 2);
        ReplayRequest request = ReplayRig.Request(RuntimeRig.Camera("gate"), 0, 2);
        request.ReplayModel = "blob-b";

        Task run = rig.RunAsync(request);
        ReplayRig.Until(() => Snapshot(rig).Count == 2, "the first words");
        for (int beat = 3; beat <= 4; beat++)
        {
            // A word is written before the wait for the next one is set: time moved on in between would fire nothing, and that word would never come.
            while (await time.NextDelayAsync() != ReplayLimits.ProgressEvery)
            {
            }

            time.Advance(ReplayLimits.ProgressEvery);
            int expected = beat;
            ReplayRig.Until(() => Snapshot(rig).Count == expected, $"word {expected}");
        }

        Assert.All(Snapshot(rig).Skip(1), batch => Assert.Equal(("loading_model", "blob-b"), (batch.Progress?.Phase, batch.Progress?.Model)));
        gate.Set();
        await run.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static List<ReplayBatch> Snapshot(ReplayRig rig)
    {
        lock (rig.Batches)
        {
            return [.. rig.Batches];
        }
    }

    /// <summary>A live camera whose slot is refilled as soon as the worker takes its frame: the detector never runs out of live work.</summary>
    internal sealed class Saturated : IDisposable
    {
        private readonly InferenceWorker _worker;
        private readonly LatestFrameSlot _slot = new("busy");
        private long _order;
        private int _served;

        public Saturated(InferenceWorker worker, DetectionPriority priority)
        {
            _worker = worker;
            _worker.Add(_slot, (frame, _, _, _) =>
            {
                _slot.Return(frame);
                Interlocked.Increment(ref _served);
                _slot.Offer(Frame(), priority, Interlocked.Increment(ref _order));
            });
            _slot.Offer(Frame(), priority, Interlocked.Increment(ref _order));
            _worker.Wake();
        }

        public int Served => Volatile.Read(ref _served);

        public void Dispose() => _worker.Remove(_slot);

        private static Bullseye.Ai.Domain.Decode.DecodedFrame Frame() =>
            new(ReplayRig.Start, 64, 36, new byte[64 * 36 * 3], new Bullseye.Ai.Domain.Frames.GreyPlane(160, 90, new byte[160 * 90]));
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
