using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Storage;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

public sealed class AiHostServiceTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    private readonly TempDirectory _directory = new();
    private readonly ResultQueue _queue = new();

    public void Dispose()
    {
        _queue.Dispose();
        _directory.Dispose();
    }

    private AiHostService Service() => new(_directory.Path, _queue, "0000000000010123456789abcdef0123", NullLogger.Instance);

    private static AnalysisConfiguration Configuration(long version) => new()
    {
        Version = version,
        Model = "yolox-s",
        SiteId = "site",
        Cameras = { new CameraAnalysis { CameraId = "gate", Detector = true, RateFps = 5 }, new CameraAnalysis { CameraId = "yard", Detector = false } },
    };

    private static AnalysisResult Motion(long at) => new() { Motion = new MotionChange { CameraId = "gate", Started = true, AtUnixMs = at } };

    [Fact]
    public async Task Every_status_carries_the_worker_info()
    {
        WorkerInfo worker = Bullseye.Ai.Host.Tier2.WorkerInfoProbe.From("local", new(2, 1L << 30, [], false));
        var service = new AiHostService(_directory.Path, _queue, "0000000000010123456789abcdef0123", NullLogger.Instance, worker: worker);

        AiStatusReply status = await service.GetStatus(new AiStatusRequest(), new FakeCallContext());

        Assert.Equal(worker, status.Worker);
        Assert.Empty(status.Modules);
    }

    [Fact]
    public async Task Apply_persists_the_configuration_and_answers_its_version()
    {
        AiHostService service = Service();

        ApplyAnalysisReply reply = await service.Apply(Configuration(12), new FakeCallContext());

        Assert.Equal(12, reply.AppliedVersion);
        Assert.Empty(reply.RefusedCameras);
        Assert.Equal(12, AnalysisConfigurationFile.Load(_directory.Path)!.Version);
        Assert.Equal(12, service.Configuration!.Version);
    }

    [Fact]
    public async Task A_restarted_host_loads_the_last_applied_configuration()
    {
        await Service().Apply(Configuration(3), new FakeCallContext());
        await Service().Apply(Configuration(7), new FakeCallContext());

        AiHostService restarted = Service();
        AiStatusReply status = await restarted.GetStatus(new AiStatusRequest(), new FakeCallContext());

        Assert.Equal(7, restarted.Configuration!.Version);
        Assert.Equal("yolox-s", status.Model);
        Assert.Equal(["gate", "yard"], status.Cameras.Select(camera => camera.CameraId));
    }

    [Fact]
    public async Task A_host_with_nothing_applied_says_so_and_names_its_start()
    {
        AiStatusReply status = await Service().GetStatus(new AiStatusRequest(), new FakeCallContext());

        Assert.Equal("0000000000010123456789abcdef0123", status.StartId);
        Assert.False(status.ModelLoaded);
        Assert.Empty(status.Cameras);
        Assert.Equal(-1, status.GpuBusy);
        Assert.Equal(-1, status.GpuMemoryBytes);
    }

    [Fact]
    public async Task A_configuration_that_cannot_be_saved_still_runs_and_is_answered()
    {
        // A file where the directory should be: the save fails, and the configuration runs from memory.
        File.WriteAllText(Path.Combine(_directory.Path, "ai"), "in the way");
        AiHostService service = Service();

        ApplyAnalysisReply reply = await service.Apply(Configuration(2), new FakeCallContext());

        Assert.Equal(2, reply.AppliedVersion);
        Assert.Equal(2, service.Configuration!.Version);
    }

    [Fact]
    public async Task Without_a_runtime_a_trigger_and_a_ptz_state_are_answered_and_queue_nothing()
    {
        AiHostService service = Service();

        Assert.NotNull(await service.Trigger(new TriggerRequest { CameraId = "gate", UntilUnixMs = 5 }, new FakeCallContext()));
        Assert.NotNull(await service.SetPtzState(new PtzStateRequest { CameraId = "gate", AtHome = true }, new FakeCallContext()));
        Assert.Equal(0, _queue.Count);
    }

    [Fact]
    public async Task A_watcher_gets_the_queued_results_in_order()
    {
        AiHostService service = Service();
        _queue.Offer(Motion(1));
        _queue.Offer(Motion(2));
        var writer = new CollectingWriter();
        using var caller = new CancellationTokenSource();

        Task watching = service.WatchResults(new WatchResultsRequest(), writer, new FakeCallContext(caller.Token));
        await writer.WaitForAsync(2);
        await caller.CancelAsync();
        await watching.WaitAsync(Soon);

        Assert.Equal([1L, 2L], writer.Written.Select(result => result.Motion.AtUnixMs));
    }

    [Fact]
    public async Task A_second_watcher_ends_the_first_ones_stream()
    {
        AiHostService service = Service();
        var firstWriter = new CollectingWriter();
        var secondWriter = new CollectingWriter();
        using var firstCaller = new CancellationTokenSource();
        using var secondCaller = new CancellationTokenSource();

        Task first = service.WatchResults(new WatchResultsRequest(), firstWriter, new FakeCallContext(firstCaller.Token));
        _queue.Offer(Motion(1));
        await firstWriter.WaitForAsync(1);

        Task second = service.WatchResults(new WatchResultsRequest(), secondWriter, new FakeCallContext(secondCaller.Token));

        // The first call returns by itself, without its caller going away.
        await first.WaitAsync(Soon);
        Assert.False(firstCaller.IsCancellationRequested);
        _queue.Offer(Motion(2));
        await secondWriter.WaitForAsync(1);
        Assert.Equal(2, secondWriter.Written[0].Motion.AtUnixMs);
        Assert.Single(firstWriter.Written);
        await secondCaller.CancelAsync();
        await second.WaitAsync(Soon);
    }

    [Fact]
    public async Task A_watch_ends_when_its_caller_goes_away_and_a_later_watcher_is_not_ended_by_it()
    {
        AiHostService service = Service();
        using var gone = new CancellationTokenSource();
        Task first = service.WatchResults(new WatchResultsRequest(), new CollectingWriter(), new FakeCallContext(gone.Token));
        await gone.CancelAsync();
        await first.WaitAsync(Soon);

        var writer = new CollectingWriter();
        using var caller = new CancellationTokenSource();
        Task second = service.WatchResults(new WatchResultsRequest(), writer, new FakeCallContext(caller.Token));
        _queue.Offer(Motion(3));
        await writer.WaitForAsync(1);
        Assert.False(second.IsCompleted);
        await caller.CancelAsync();
        await second.WaitAsync(Soon);
    }

    private sealed class CollectingWriter : IServerStreamWriter<AnalysisResult>
    {
        private readonly Lock _gate = new();
        private readonly List<AnalysisResult> _written = [];

        public WriteOptions? WriteOptions { get; set; }

        public IReadOnlyList<AnalysisResult> Written
        {
            get
            {
                lock (_gate)
                {
                    return [.. _written];
                }
            }
        }

        public Task WriteAsync(AnalysisResult message)
        {
            lock (_gate)
            {
                _written.Add(message);
            }

            return Task.CompletedTask;
        }

        public async Task WaitForAsync(int count)
        {
            DateTime giveUp = DateTime.UtcNow + Soon;
            while (Written.Count < count)
            {
                Assert.True(DateTime.UtcNow < giveUp, $"Fewer than {count} results arrived.");
                await Task.Delay(5);
            }
        }
    }

    internal sealed class FakeCallContext(CancellationToken cancellation = default) : ServerCallContext
    {
        protected override string MethodCore => "test";

        protected override string HostCore => "test";

        protected override string PeerCore => "test";

        protected override DateTime DeadlineCore => DateTime.MaxValue;

        protected override Metadata RequestHeadersCore { get; } = [];

        protected override CancellationToken CancellationTokenCore => cancellation;

        protected override Metadata ResponseTrailersCore { get; } = [];

        protected override Status StatusCore { get; set; }

        protected override WriteOptions? WriteOptionsCore { get; set; }

        protected override AuthContext AuthContextCore => new(null, new Dictionary<string, List<AuthProperty>>());

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
