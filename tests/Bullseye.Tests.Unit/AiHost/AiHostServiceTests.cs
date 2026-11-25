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
    public async Task A_test_of_a_model_runs_it_once_on_the_picture_and_refuses_a_picture_of_the_wrong_size()
    {
        string user = Directory.CreateDirectory(Path.Combine(_directory.Path, "user")).FullName;
        string builtIn = Directory.CreateDirectory(Path.Combine(_directory.Path, "built-in")).FullName;
        File.WriteAllText(Path.Combine(builtIn, Bullseye.Ai.Inference.ModelRegistry.FileName), """{ "models": [] }""");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "colorblob.models.json"), Path.Combine(user, Bullseye.Ai.Inference.ModelRegistry.FileName));
        Bullseye.Ai.Domain.Detection.IDetectorFamily[] families = [new Bullseye.Ai.Testing.ColorBlobFamily()];
        var factory = new Bullseye.Ai.Inference.DetectorFactory(
            Bullseye.Ai.Inference.ModelRegistry.Load(builtIn, user, families, NullLogger.Instance), families, null, TimeProvider.System, NullLogger.Instance);
        var service = new AiHostService(_directory.Path, _queue, "0000000000010123456789abcdef0123", NullLogger.Instance, detectors: factory);

        // A magenta block, the colorblob family's person, in a grey picture.
        const int Width = 64, Height = 48;
        byte[] bgr = new byte[Width * Height * 3];
        Array.Fill(bgr, (byte)128);
        for (int y = 10; y < 40; y++)
        {
            for (int x = 20; x < 36; x++)
            {
                int at = ((y * Width) + x) * 3;
                (bgr[at], bgr[at + 1], bgr[at + 2]) = ((byte)255, (byte)0, (byte)255);
            }
        }

        TestModelReply ran = await service.TestModel(new TestModelRequest { Name = "colorblob", Width = Width, Height = Height, Bgr = Google.Protobuf.ByteString.CopyFrom(bgr) }, null!);
        TestModelReply wrong = await service.TestModel(new TestModelRequest { Name = "colorblob", Width = Width, Height = Height, Bgr = Google.Protobuf.ByteString.CopyFrom(bgr, 0, 10) }, null!);
        TestModelReply unknown = await service.TestModel(new TestModelRequest { Name = "nothing", Width = Width, Height = Height, Bgr = Google.Protobuf.ByteString.CopyFrom(bgr) }, null!);

        Assert.Equal(string.Empty, ran.Refused);
        Assert.Equal(AiHostService.TestBusy, Bullseye.Control.Host.Api.ModelsApi.Busy);
        Assert.Equal("person", Assert.Single(ran.Detections).Label);
        Assert.NotEqual(string.Empty, wrong.Refused);
        Assert.NotEqual(string.Empty, unknown.Refused);
        Assert.Empty(factory.RefusedDevices);
    }

    [Fact]
    public async Task A_second_test_while_one_runs_is_answered_busy()
    {
        using var held = new SemaphoreSlim(0, 1);
        var factory = new HeldFactory(held);
        var service = new AiHostService(_directory.Path, _queue, "0000000000010123456789abcdef0123", NullLogger.Instance, detectors: factory);
        var request = new TestModelRequest { Name = "any", Width = 2, Height = 2, Bgr = Google.Protobuf.ByteString.CopyFrom(new byte[12]) };

        Task<TestModelReply> first = service.TestModel(request, null!);
        await factory.Entered.Task.WaitAsync(Soon);
        TestModelReply second = await service.TestModel(request, null!);
        held.Release();
        TestModelReply firstReply = await first.WaitAsync(Soon);
        held.Release();
        TestModelReply third = await service.TestModel(request, null!);

        Assert.Equal(AiHostService.TestBusy, second.Refused);
        Assert.NotEqual(AiHostService.TestBusy, firstReply.Refused);
        Assert.NotEqual(AiHostService.TestBusy, third.Refused);
    }

    /// <summary>A factory whose load waits until the test lets it go, then fails: enough to hold a test on the AI host.</summary>
    private sealed class HeldFactory(SemaphoreSlim held) : Bullseye.Ai.Domain.Detection.IDetectorFactory
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> RefusedDevices => [];

        public IReadOnlyList<Bullseye.Ai.Domain.Detection.ModelEntry> Known => [];

        public Bullseye.Ai.Domain.Detection.IDetector Load(string modelName, CancellationToken cancellation)
        {
            Entered.TrySetResult();
            if (!held.Wait(Soon, CancellationToken.None))
            {
                throw new TimeoutException();
            }

            throw new Bullseye.Ai.Domain.Detection.DetectorLoadException("No such model.");
        }
    }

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
    public async Task Its_status_names_the_contract_revision_it_speaks_so_the_update_gate_can_check_a_separate_ai_host()
    {
        AiStatusReply status = await Service().GetStatus(new AiStatusRequest(), new FakeCallContext());

        Assert.Equal(AiContractRevision.Current, status.ContractRevision);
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
