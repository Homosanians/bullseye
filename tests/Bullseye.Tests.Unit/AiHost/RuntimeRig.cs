using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// The analysis runtime with fakes around it: feeds the test writes to, decoders that draw each unit's scene (magenta blocks, by
/// the unit's time), the fake detector factory, and the real result queue. <see cref="Pump"/> paces the feed so that every
/// frame due for detection is taken by the worker before the next one comes: what a test sees does not hang on thread timing.
/// </summary>
internal sealed class RuntimeRig : IAsyncDisposable
{
    public const string StartId = "0000000000010123456789abcdef0123";

    public static readonly DateTimeOffset Start = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private readonly Meter _meter = new("Bullseye.Ai.Test." + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, ulong> _sequence = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reader;

    public RuntimeRig(TimeProvider? time = null, Func<string, IDecoder?>? decoders = null, FakeDetectorFactory? factory = null)
    {
        Factory = factory ?? new FakeDetectorFactory();
        Runtime = new AnalysisRuntime(
            Feeds, (camera, hardware) =>
            {
                lock (DecodersMade)
                {
                    DecodersMade.Add((camera, hardware));
                }

                return decoders?.Invoke(camera) ?? new SceneDecoder(camera, this);
            }, null,
            () => new BestFrameEncoder((_, _) => [0xFF, 0xD8, 0xFF, 0xD9]), Factory, Results, StartId,
            new DecoderMetrics(_meter), null, time ?? TimeProvider.System, NullLogger.Instance, _meter);
        Runtime.Start();
        _reader = Task.Run(async () =>
        {
            try
            {
                await foreach (AnalysisResult result in Results.ReadAllAsync(_stop.Token))
                {
                    lock (Received)
                    {
                        Received.Add(result);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    public FakeFeeds Feeds { get; } = new();

    public FakeDetectorFactory Factory { get; }

    /// <summary>The meter the runtime's instruments are on.</summary>
    public Meter Meter => _meter;

    /// <summary>Each time a camera's decoder was opened, with the width asked for.</summary>
    public List<(string Camera, int Width)> Opens { get; } = [];

    /// <summary>Each decoder the runtime made: for which camera, on which path.</summary>
    public List<(string Camera, HardwareDecode Hardware)> DecodersMade { get; } = [];

    public ResultQueue Results { get; } = new();

    public AnalysisRuntime Runtime { get; }

    public List<AnalysisResult> Received { get; } = [];

    /// <summary>What a camera's scene shows at a time (seconds from <see cref="Start"/>).</summary>
    public Dictionary<string, Func<double, Box[]>> Scenes { get; } = [];

    public static CameraAnalysis Camera(string id, int rateFps = 5) => new() { CameraId = id, Detector = true, MotionSource = "server", MotionSensitivity = 50, RateFps = rateFps, MinScore = 0.5, MinBoxHeight = 3 };

    public static AnalysisConfiguration Configuration(long version, string model, params CameraAnalysis[] cameras)
    {
        var configuration = new AnalysisConfiguration { Version = version, Model = model, SiteId = "site", HwDecode = "auto" };
        configuration.Cameras.AddRange(cameras);
        return configuration;
    }

    public static Box[] Walking(double seconds, double from, double to) =>
        seconds >= from && seconds < to ? [PipelineRig.Walker(0.05 + ((seconds - from) * 0.1))] : [];

    public List<TrackChange> Tracks(string camera)
    {
        lock (Received)
        {
            return [.. Received.Where(r => r.Track is { } t && t.CameraId == camera).Select(r => r.Track)];
        }
    }

    /// <summary>Waits (bounded) until <paramref name="condition"/> holds.</summary>
    public static void Until(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(30)), "timed out waiting for " + what);

    /// <summary>Writes the camera's units at 10 a second from <paramref name="from"/> to <paramref name="to"/> seconds, each once the previous frame is handled.</summary>
    public void Pump(string camera, double from, double to)
    {
        MemoryFeed feed = Feeds.Get(camera);
        if (!_sequence.ContainsKey(camera))
        {
            _sequence[camera] = 0;
            feed.Write(new FeedItem.Format(new StreamFormat(StreamFormat.H264, 640, 360, new byte[] { 1 }, [new byte[] { 0, 0, 0, 1, 0x67 }])));
        }

        int units = (int)Math.Round((to - from) * 10);
        for (int i = 0; i < units; i++)
        {
            ulong sequence = ++_sequence[camera];
            feed.Write(new FeedItem.Unit(new EncodedUnit(sequence, Start.AddSeconds(from + (i / 10.0)), sequence == 1, false, new byte[] { 1 })));

            // The camera has decoded this unit (so handled the one before), and the worker has taken any frame due.
            Until(() => Feeds.Decoded(camera) >= (long)sequence, $"{camera} to decode unit {sequence}");
            CameraRunner? runner = Runtime.Runner(camera);
            Until(() => runner is null || runner.Slot.Waiting is null, $"the worker to take {camera}'s frame");
        }
    }

    public void Opened(string camera, int width)
    {
        lock (Opens)
        {
            Opens.Add((camera, width));
        }
    }

    public List<int> OpenWidths(string camera)
    {
        lock (Opens)
        {
            return [.. Opens.Where(o => o.Camera == camera).Select(o => o.Width)];
        }
    }

    public async ValueTask DisposeAsync()
    {
        Runtime.Dispose();
        await _stop.CancelAsync();
        await _reader;
        _stop.Dispose();
        Results.Dispose();
        _meter.Dispose();
    }

    /// <summary>Feeds by camera, made when first asked for; what SetCameras last said.</summary>
    internal sealed class FakeFeeds : IFeedSource
    {
        private readonly Dictionary<string, MemoryFeed> _feeds = [];
        private readonly Dictionary<string, long> _decoded = [];

        public IReadOnlySet<string> Set { get; private set; } = new HashSet<string>();

        /// <summary>The camera whose feed was asked for last: the runtime makes that camera's decoder next.</summary>
        public string LastAsked { get; private set; } = string.Empty;

        public void SetCameras(IEnumerable<string> cameras)
        {
            var set = new HashSet<string>(cameras);
            lock (_feeds)
            {
                foreach (string removed in Set.Where(c => !set.Contains(c)))
                {
                    // As the feed client does: a camera left out ends with "removed", and a new feed starts if it comes back.
                    if (_feeds.Remove(removed, out MemoryFeed? feed))
                    {
                        feed.Write(new FeedItem.Ended("removed"));
                    }
                }

                Set = set;
            }
        }

        public IAnalysisFeed? Feed(string cameraId)
        {
            LastAsked = cameraId;
            return Set.Contains(cameraId) ? Get(cameraId) : null;
        }

        public MemoryFeed Get(string camera)
        {
            lock (_feeds)
            {
                if (!_feeds.TryGetValue(camera, out MemoryFeed? feed))
                {
                    feed = new MemoryFeed(camera);
                    _feeds[camera] = feed;
                }

                return feed;
            }
        }

        public void CountDecode(string camera)
        {
            lock (_decoded)
            {
                _decoded[camera] = _decoded.GetValueOrDefault(camera) + 1;
            }
        }

        public long Decoded(string camera)
        {
            lock (_decoded)
            {
                return _decoded.GetValueOrDefault(camera);
            }
        }
    }

    internal sealed class MemoryFeed(string cameraId) : IAnalysisFeed
    {
        private readonly Channel<FeedItem> _items = Channel.CreateUnbounded<FeedItem>();
        private int _reading;

        public string CameraId { get; } = cameraId;

        public void Write(FeedItem item) => _items.Writer.TryWrite(item);

        /// <summary>One reader at a time, as the feed client's camera feed allows.</summary>
        public async IAsyncEnumerable<FeedItem> ReadAsync([EnumeratorCancellation] CancellationToken cancellation)
        {
            if (Interlocked.Exchange(ref _reading, 1) == 1)
            {
                throw new InvalidOperationException($"The feed of {CameraId} already has a reader.");
            }

            try
            {
                await foreach (FeedItem item in _items.Reader.ReadAllAsync(cancellation))
                {
                    yield return item;
                }
            }
            finally
            {
                Volatile.Write(ref _reading, 0);
            }
        }
    }

    /// <summary>A decoder that draws the camera's scene at each unit's time; a decode is counted as it starts.</summary>
    internal sealed class SceneDecoder(string camera, RuntimeRig rig) : IDecoder
    {
        private readonly SceneRenderer _renderer = new();

        public string Path => "fake";

        public long Failures => 0;

        public void Open(StreamFormat format, int analysisWidth)
        {
            rig.Opened(camera, analysisWidth);
        }

        public DecodedFrame? Decode(in EncodedUnit unit)
        {
            rig.Feeds.CountDecode(camera);
            double seconds = (unit.At - Start).TotalSeconds;
            return _renderer.Frame(unit.At, rig.Scenes.TryGetValue(camera, out Func<double, Box[]>? scene) ? scene(seconds) : []);
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }
}
