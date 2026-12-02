using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Replay;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Microsoft.Extensions.Logging.Abstractions;
using MotionChange = Bullseye.Ai.Domain.Motion.MotionChange;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// An analysis replay with fakes around it: a recording the test fills (units at 10 a second, a keyframe every second), a decoder
/// that draws the scene at each unit's time as <see cref="RuntimeRig"/>'s does, the fake detector factory behind a real
/// <see cref="InferenceWorker"/> on its own thread, and the batches the replay sent.
/// </summary>
internal sealed class ReplayRig : IDisposable
{
    public static readonly DateTimeOffset Start = RuntimeRig.Start;

    // Completed and replaced at each unit a decoder is given (UntilDecodedAsync).
    private TaskCompletionSource _decodedMore = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="model">The model in force on the rig's own worker, as a configuration push names it; null for a box with none yet.</param>
    public ReplayRig(FakeDetectorFactory? factory = null, InferenceWorker? worker = null, bool startWorker = true, string? model = "blob-a", TimeProvider? time = null)
    {
        Factory = factory ?? new FakeDetectorFactory();
        OwnsWorker = worker is null;
        Worker = worker ?? new InferenceWorker(Factory, null, TimeProvider.System, NullLogger.Instance);
        if (OwnsWorker && startWorker)
        {
            Worker.Start();
        }

        if (OwnsWorker && model is not null)
        {
            // Named only: it loads at the first frame due, as live's does. A worker the test steps by hand is stepped once here.
            Task<string?> named = Worker.UseModelAsync(model);
            if (!startWorker)
            {
                Worker.Step();
            }

            Assert.Null(named.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult());
        }

        Service = new ReplayService(Worker, Recording, _ => new Decoder(this), () => AnalysisWidth, camera => LiveFormats.GetValueOrDefault(camera), time ?? TimeProvider.System, NullLogger.Instance)
        {
            Watch = Sink,
        };
    }

    public FakeDetectorFactory Factory { get; }

    public InferenceWorker Worker { get; }

    private bool OwnsWorker { get; }

    public FakeRecording Recording { get; } = new();

    public ReplayService Service { get; }

    public WatchSink Sink { get; } = new();

    public int AnalysisWidth { get; set; } = 512;

    public Dictionary<string, StreamFormat> LiveFormats { get; } = [];

    /// <summary>What the scene shows at a time (seconds from <see cref="Start"/>).</summary>
    public Func<double, Box[]> Scene { get; set; } = _ => [];

    /// <summary>The units the replay's decoders were given, in order.</summary>
    public List<EncodedUnit> Decoded { get; } = [];

    /// <summary>A copy of <see cref="Decoded"/> while a replay runs.</summary>
    public List<EncodedUnit> DecodedNow()
    {
        lock (Decoded)
        {
            return [.. Decoded];
        }
    }

    /// <summary>Completes once the replay's decoders were given at least <paramref name="count"/> units: told by each one, never polled.</summary>
    public async Task UntilDecodedAsync(int count)
    {
        while (true)
        {
            Task more;
            lock (Decoded)
            {
                if (Decoded.Count >= count)
                {
                    return;
                }

                more = _decodedMore.Task;
            }

            await more.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>The widths the replay's decoders were opened at.</summary>
    public List<int> OpenedAt { get; } = [];

    public List<ReplayBatch> Batches { get; } = [];

    /// <summary>The batches of footage: <see cref="Batches"/> without the words of what the replay waits for before it.</summary>
    public List<ReplayBatch> Footage => [.. Batches.Where(batch => batch.Progress is null)];

    public List<TraceRecord> Records => [.. Batches.SelectMany(batch => batch.Records)];

    public ReplayEnd? End => Batches.LastOrDefault()?.End;

    public static DateTimeOffset At(double seconds) => Start.AddSeconds(seconds);

    /// <summary>A decoder of the rig's scene, for a job run beside the rig's replay service.</summary>
    public IDecoder NewDecoder() => new Decoder(this);

    public static long Ms(double seconds) => At(seconds).ToUnixTimeMilliseconds();

    public static ReplayRequest Request(CameraAnalysis camera, double from, double to, double preroll = 0, string stream = ReplayJob.Sub, params (double At, double Until)[] wakes)
    {
        var request = new ReplayRequest
        {
            ReplayId = "replay-1",
            Camera = camera,
            Model = "blob-a",
            HwDecode = "auto",
            PrerollFromUnixMs = Ms(from - preroll),
            FromUnixMs = Ms(from),
            ToUnixMs = Ms(to),
            Stream = stream,
            Grant = "grant-for-gate",
        };
        request.Wakes.AddRange(wakes.Select(w => new ReplayWake { AtUnixMs = Ms(w.At), UntilUnixMs = Ms(w.Until) }));
        return request;
    }

    /// <summary>Runs the replay to its end, the batches into <see cref="Batches"/>.</summary>
    public Task RunAsync(ReplayRequest request, CancellationToken cancellation = default) =>
        Service.RunAsync(request, batch =>
        {
            lock (Batches)
            {
                Batches.Add(batch.Clone());
            }

            return Task.CompletedTask;
        }, cancellation);

    public void Dispose()
    {
        if (OwnsWorker)
        {
            Worker.Dispose();
        }
    }

    /// <summary>Waits (bounded) until <paramref name="condition"/> holds.</summary>
    public static void Until(Func<bool> condition, string what) => RuntimeRig.Until(condition, what);

    /// <summary>A recorded stream: the units the test adds, read back in parts of at most 25, the window's units only.</summary>
    internal sealed class FakeRecording : IRecordedReader
    {
        private ulong _sequence;

        public List<RecordedWindow> Windows { get; } = [];

        public List<EncodedUnit> Units { get; } = [];

        public StreamFormat Format { get; set; } = new(StreamFormat.H264, 640, 360, ReadOnlyMemory<byte>.Empty, [new byte[] { 0, 0, 1, 0x67 }]);

        /// <summary>The media core's reason on the last part.</summary>
        public string Reason { get; set; } = string.Empty;

        /// <summary>When set, each part waits for it: the read stays where it is.</summary>
        public SemaphoreSlim? PartGate { get; set; }

        /// <summary>Thrown by the read, as an unreachable media core.</summary>
        public Exception? Fails { get; set; }

        /// <summary>Units at 10 a second from <paramref name="from"/> to <paramref name="to"/> seconds, a keyframe every second of the stream's own count.</summary>
        public void Add(double from, double to, int keyframeEvery = 10)
        {
            int units = (int)Math.Round((to - from) * 10);
            for (int i = 0; i < units; i++)
            {
                ulong sequence = ++_sequence;
                Units.Add(new EncodedUnit(sequence, Start.AddSeconds(from + (i / 10.0)), (sequence - 1) % (ulong)keyframeEvery == 0, false, new byte[] { 1 }));
            }
        }

        public async IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, [EnumeratorCancellation] CancellationToken cancellation)
        {
            await Task.Yield();
            lock (Windows)
            {
                Windows.Add(window);
            }

            if (Fails is { } failure)
            {
                throw failure;
            }

            List<EncodedUnit> units = [.. Units.Where(u => u.At >= window.From && u.At <= window.To)];
            bool first = true;
            for (int i = 0; i < units.Count || first; i += 25)
            {
                if (PartGate is { } gate)
                {
                    await gate.WaitAsync(cancellation);
                }

                cancellation.ThrowIfCancellationRequested();
                bool end = i + 25 >= units.Count;
                yield return new RecordedPart(first && units.Count > 0 ? Format : null, units.Skip(i).Take(25).ToList(), end, end ? Reason : string.Empty, 0);
                first = false;
            }
        }
    }

    /// <summary>Draws the rig's scene at each unit's time.</summary>
    private sealed class Decoder(ReplayRig rig) : IDecoder
    {
        private readonly SceneRenderer _renderer = new();

        public string Path => "fake";

        public long Failures => 0;

        public void Open(StreamFormat format, int analysisWidth)
        {
            lock (rig.OpenedAt)
            {
                rig.OpenedAt.Add(analysisWidth);
            }
        }

        public DecodedFrame? Decode(in EncodedUnit unit)
        {
            // A replay decodes on a thread lowered below the detector on purpose. On a busy machine such a thread waits seconds for each slice of CPU,
            // and these tests check what a replay finds, not how the system schedules it: the rig's decoder puts its thread back to normal. The
            // lowering of a tier-2 job thread has its own test (Tier2PriorityTests); the replay's decoding thread has none.
            Thread.CurrentThread.Priority = ThreadPriority.Normal;

            TaskCompletionSource told;
            lock (rig.Decoded)
            {
                rig.Decoded.Add(unit);
                told = rig._decodedMore;
                rig._decodedMore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            told.TrySetResult();

            return _renderer.Frame(unit.At, rig.Scene((unit.At - Start).TotalSeconds));
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>What a replay's pipeline handed its sink.</summary>
    internal sealed class WatchSink : IPipelineSink
    {
        public List<TrackReport> Tracks { get; } = [];

        public List<MotionChange> Motions { get; } = [];

        public int Encodes { get; private set; }

        public void Motion(string cameraId, MotionChange change)
        {
            lock (Motions)
            {
                Motions.Add(change);
            }
        }

        /// <summary>Set to make the pipeline fail at its first track change.</summary>
        public bool Throws { get; set; }

        public void Track(TrackReport report)
        {
            if (Throws)
            {
                throw new InvalidOperationException("the pipeline broke");
            }

            lock (Tracks)
            {
                Tracks.Add(report);
            }
        }

        public byte[] EncodeBestFrame(DecodedFrame frame)
        {
            Encodes++;
            return [1];
        }
    }
}
