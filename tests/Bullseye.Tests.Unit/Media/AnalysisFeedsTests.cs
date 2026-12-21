using System.Buffers;
using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Tests.Unit.Mp4;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// The analysis feed against real hubs, with frames the test publishes as a stream's receive thread does, and the call's
/// two halves in memory: the AI host's controls in, the batches out through a write the test can hold.
/// </summary>
public sealed class AnalysisFeedsTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly Meter _meter = new("Bullseye.Tests.Feed." + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<(string Camera, StreamRole Role), LiveHub> _hubs = [];
    private readonly HashSet<string> _configured = new(StringComparer.Ordinal);
    private readonly List<StreamRole> _asked = [];
    private readonly Dictionary<string, PictureSize> _mainPictures = new(StringComparer.Ordinal);
    private readonly Channel<Wire.FeedControl> _controls = Channel.CreateUnbounded<Wire.FeedControl>();
    private readonly Sink _sink = new();
    private readonly CancellationTokenSource _call = new();
    private readonly Dictionary<string, long> _ticks = new(StringComparer.Ordinal);

    public void Dispose()
    {
        _call.Cancel();
        _call.Dispose();
        _meter.Dispose();
    }

    [Fact]
    public async Task A_camera_added_starts_with_the_cached_gop_from_its_keyframe()
    {
        LiveHub gate = Hub("gate");
        AccessUnit key = Publish(gate, "gate", key: true);
        AccessUnit delta = Publish(gate, "gate");
        Task run = Start(out _);

        Add("gate");
        List<Wire.FeedPacket> packets = await _sink.PacketsAsync("gate", 2);

        Wire.FeedCodec codec = Assert.Single(_sink.Codecs("gate"));
        Assert.Equal(("h264", 640, 360, 1UL), (codec.Codec, codec.Width, codec.Height, codec.FromSequence));
        Assert.Equal([TestStreams.AnnexB(TestStreams.Sps264), TestStreams.AnnexB(TestStreams.Pps264)], codec.AnnexbParameterSets.Select(set => set.ToByteArray()));
        Assert.Equal(gate.Cache.SnapshotFromLastKeyframe()[0].Data.Length, packets[0].Data.Length);
        Assert.Equal([1UL, 2], packets.Select(packet => packet.Sequence));
        Assert.Equal([1u, 0], packets.Select(packet => packet.Flags));
        Assert.Equal(key.Data.ToArray(), packets[0].Data.ToByteArray());
        Assert.Equal(delta.Data.ToArray(), packets[1].Data.ToByteArray());
        Assert.Equal(Micros(key.Time), packets[0].UnixUs);
        Assert.Equal(1, gate.Feeds);
        await StopAsync(run);
    }

    [Fact]
    public async Task A_slow_camera_is_cut_alone_and_the_others_keep_flowing()
    {
        // The gate's hub holds 64 KiB at most for a subscriber; a burst of 200 KiB between two looks of the writer is more.
        LiveHub gate = Hub("gate", maxViewerBytes: 64 * 1024);
        LiveHub yard = Hub("yard");
        Publish(gate, "gate", key: true);
        Publish(yard, "yard", key: true);
        Task run = Start(out _);
        Add("gate", "yard");
        await _sink.PacketsAsync("gate", 1);
        await _sink.PacketsAsync("yard", 1);

        _sink.Hold();
        Publish(yard, "yard");
        await _sink.HeldAsync();
        for (int i = 0; i < 200; i++)
        {
            Publish(gate, "gate", size: 1024);
        }

        _sink.Release();
        for (int i = 0; i < 50; i++)
        {
            Publish(yard, "yard");
            await Task.Delay(2);
        }

        Wire.FeedEnded ended = await _sink.EndedAsync("gate");
        List<Wire.FeedPacket> yardPackets = await _sink.PacketsAsync("yard", 52);

        Assert.Equal("slow", ended.Reason);
        Assert.Equal(1, gate.FeedsCut);
        Assert.Equal(0, yard.FeedsCut);
        Assert.Equal([.. Enumerable.Range(1, 52).Select(n => (ulong)n)], yardPackets.Select(packet => packet.Sequence));
        Assert.Empty(_sink.Ended("yard"));
        Assert.Equal(0, gate.Feeds);
        Assert.Equal(1, yard.Feeds);
        await StopAsync(run);
    }

    [Fact]
    public async Task A_stalled_stream_never_blocks_the_hub_and_recording_continues()
    {
        LiveHub gate = Hub("gate", maxViewerBytes: 256 * 1024);
        Publish(gate, "gate", key: true);
        Task run = Start(out _);
        Add("gate");
        await _sink.PacketsAsync("gate", 1);
        _sink.Stall();
        Publish(gate, "gate");
        await _sink.HeldAsync();

        // A subscriber that keeps up takes every frame while the AI host reads nothing. (The real recording is not a hub
        // subscriber at all: the pipeline hands it each frame before the hub, through the write queues' own budget.) It takes
        // its frames on the publishing thread itself, after each publish, so it keeps up by construction whatever the load:
        // what is proven is the hub's side, never how fast a pool thread happens to be scheduled.
        LiveSubscription keeper = gate.Subscribe()!;
        var published = new List<AccessUnit>();
        var kept = new List<AccessUnit>();
        TimeSpan longest = TimeSpan.Zero;

        // A thread of its own at the highest priority: a busy thread pool cannot stretch the time a publish is measured to take.
        var publisher = new Thread(() =>
        {
            // 1 MiB: four times what the feed may hold, read by nobody.
            for (int i = 0; i < 1000; i++)
            {
                long before = TimeProvider.System.GetTimestamp();
                published.Add(Publish(gate, "gate", size: 1024));
                TimeSpan took = TimeProvider.System.GetElapsedTime(before);
                longest = took > longest ? took : longest;
                while (keeper.Frames.TryRead(out AccessUnit? unit))
                {
                    kept.Add(unit);
                    keeper.Taken(unit);
                }
            }
        })
        { IsBackground = true, Priority = ThreadPriority.Highest, Name = "publisher" };
        publisher.Start();
        Assert.True(publisher.Join(Soon), "the publisher did not finish");

        // A frame that met the hub's lock held by another thread is handed on by that thread: take the last of them too.
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    while (keeper.Frames.TryRead(out AccessUnit? unit))
                    {
                        kept.Add(unit);
                        keeper.Taken(unit);
                    }

                    return kept.Count == published.Count;
                },
                Soon),
            $"the keeping subscriber has {kept.Count} of {published.Count}");
        Assert.Equal(published, kept);
        // A publish that waited on the stalled feed would take seconds, or never return; 250 ms proves it did not, with room
        // for a loaded runner that deschedules even a top-priority thread for a while (119 ms was seen under a full run).
        Assert.True(longest < TimeSpan.FromMilliseconds(250), $"a publish took {longest.TotalMilliseconds} ms");
        Assert.Equal(1, gate.FeedsCut);
        Assert.Equal(0, gate.PendingOverflows);
        Assert.Equal(LiveEnd.None, keeper.End);
        Assert.Equal(0, gate.SlowViewersEnded);

        keeper.Dispose();
        await StopAsync(run);
    }

    [Fact]
    public async Task Every_subscription_ends_within_a_second_of_the_call_ending()
    {
        LiveHub gate = Hub("gate");
        LiveHub yard = Hub("yard");
        Publish(gate, "gate", key: true);
        Publish(yard, "yard", key: true);
        Task run = Start(out _);
        Add("gate", "yard");
        await _sink.PacketsAsync("gate", 1);
        await _sink.PacketsAsync("yard", 1);

        // A write that never returns, as on a socket nobody reads: the end of the call must not wait for it.
        _sink.Stall();
        Publish(gate, "gate");
        await _sink.HeldAsync();
        long before = TimeProvider.System.GetTimestamp();
        await _call.CancelAsync();

        Assert.True(await UntilAsync(() => gate.Feeds == 0 && yard.Feeds == 0, TimeSpan.FromSeconds(1)), "a subscription outlived the call by a second");
        await run.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.True(TimeProvider.System.GetElapsedTime(before) < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_stalled_reader_holds_no_more_than_its_batch_and_is_let_go_of_at_the_write_deadline()
    {
        // Four cameras on one budget, a writer that never returns, and frames enough to cut every camera's feed.
        var budget = new LiveMemoryBudget(64 * 1024);
        string[] cameras = ["c1", "c2", "c3", "c4"];
        LiveHub[] hubs = [.. cameras.Select(camera => Hub(camera, maxViewerBytes: 32 * 1024, budget: budget))];
        foreach ((LiveHub hub, string camera) in hubs.Zip(cameras))
        {
            Publish(hub, camera, key: true);
        }

        AnalysisFeeds feeds = Feeds(writeDeadline: TimeSpan.FromSeconds(1));
        int aborted = 0;
        Task run = feeds.RunAsync(new Controls(_controls.Reader), _sink.WriteAsync, _call.Token, () => Interlocked.Increment(ref aborted));
        Add(cameras);
        foreach (string camera in cameras)
        {
            await _sink.PacketsAsync(camera, 1);
        }

        _sink.Stall();
        Publish(hubs[0], "c1");
        Wire.FeedBatch stuck = await _sink.HeldAsync();
        long stalledAt = TimeProvider.System.GetTimestamp();
        for (int i = 0; i < 100; i++)
        {
            foreach ((LiveHub hub, string camera) in hubs.Zip(cameras))
            {
                Publish(hub, camera, size: 1024);
            }
        }

        // Every feed is cut; what is still charged is what the stuck batch holds, and the frames it had not read are gone.
        Assert.All(hubs, hub => Assert.Equal(1, hub.FeedsCut));
        Assert.True(budget.UsedBytes <= stuck.Packets.Sum(packet => packet.Data.Length), $"{budget.UsedBytes} bytes are charged");

        // At the deadline the call ends, the transport is broken off, and nothing is held any more.
        await run.WaitAsync(Soon);
        Assert.InRange(TimeProvider.System.GetElapsedTime(stalledAt), TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(5));
        Assert.Equal(1, aborted);
        Assert.Equal(0, budget.UsedBytes);
        Assert.False(feeds.IsOpen);
    }

    [Fact]
    public async Task With_no_feed_open_the_media_core_subscribes_to_no_hub()
    {
        LiveHub gate = Hub("gate");
        AnalysisFeeds feeds = Feeds();
        Publish(gate, "gate", key: true);
        Publish(gate, "gate");

        Assert.False(feeds.IsOpen);
        Assert.Empty(_asked);
        Assert.Equal(0, gate.Feeds);

        Task run = feeds.RunAsync(new Controls(_controls.Reader), _sink.WriteAsync, _call.Token);
        Add("gate");
        await _sink.PacketsAsync("gate", 2);
        await StopAsync(run);

        Assert.False(feeds.IsOpen);
        Assert.Equal(0, gate.Feeds);
    }

    [Fact]
    public async Task A_sub_streams_codec_carries_the_main_streams_picture_size()
    {
        // A camera whose sub stream squeezes its 16:9 picture into 704 x 576 pixels: the codec says the main stream's shape.
        LiveHub gate = Hub("gate");
        SetMainPicture("gate", 1920, 1080);
        Publish(gate, "gate", key: true);
        Task run = Start(out _);

        Add("gate");
        await _sink.PacketsAsync("gate", 1);

        Wire.FeedCodec codec = Assert.Single(_sink.Codecs("gate"));
        Assert.Equal((640, 360, 1920, 1080), (codec.Width, codec.Height, codec.PictureWidth, codec.PictureHeight));
        Assert.All(_asked, role => Assert.Equal(StreamRole.Sub, role));
        await StopAsync(run);
    }

    [Fact]
    public async Task A_main_picture_first_seen_after_the_codec_went_comes_in_a_new_codec_before_the_next_keyframe()
    {
        LiveHub gate = Hub("gate");
        Publish(gate, "gate", key: true);
        Task run = Start(out _);
        Add("gate");
        await _sink.PacketsAsync("gate", 1);

        Publish(gate, "gate");
        await _sink.PacketsAsync("gate", 2);
        SetMainPicture("gate", 1920, 1080);
        Publish(gate, "gate", key: true);
        await _sink.PacketsAsync("gate", 3);

        List<Wire.FeedCodec> codecs = _sink.Codecs("gate");
        Assert.Equal([(0, 0, 1UL), (1920, 1080, 3UL)], codecs.Select(codec => (codec.PictureWidth, codec.PictureHeight, codec.FromSequence)));
        Assert.Equal([1u, 0, 1u], _sink.Packets("gate").Select(packet => packet.Flags));
        await StopAsync(run);
    }

    [Fact]
    public async Task A_main_stream_is_never_fed()
    {
        LiveHub main = Hub("gate", StreamRole.Main);
        Publish(main, "gate", key: true);
        Task run = Start(out _);

        Add("gate");
        Wire.FeedEnded ended = await _sink.EndedAsync("gate");

        Assert.Equal("refused", ended.Reason);
        Assert.Equal(0, main.Feeds);
        Assert.All(_asked, role => Assert.Equal(StreamRole.Sub, role));
        Assert.Empty(_sink.Packets("gate"));
        await StopAsync(run);
    }

    [Fact]
    public async Task A_camera_that_is_not_configured_is_refused()
    {
        Task run = Start(out _);

        Add("nowhere", "../etc");

        Assert.Equal("refused", (await _sink.EndedAsync("nowhere")).Reason);
        Assert.Equal("refused", (await _sink.EndedAsync("../etc")).Reason);
        await StopAsync(run);
    }

    [Fact]
    public async Task Removing_a_camera_ends_only_its_subscription()
    {
        LiveHub gate = Hub("gate");
        LiveHub yard = Hub("yard");
        Publish(gate, "gate", key: true);
        Publish(yard, "yard", key: true);
        Task run = Start(out _);
        Add("gate", "yard");
        await _sink.PacketsAsync("gate", 1);
        await _sink.PacketsAsync("yard", 1);

        await _controls.Writer.WriteAsync(new Wire.FeedControl { RemoveCameraIds = { "gate" } });
        Wire.FeedEnded ended = await _sink.EndedAsync("gate");
        Publish(gate, "gate");
        Publish(yard, "yard");
        await _sink.PacketsAsync("yard", 2);

        Assert.Equal("removed", ended.Reason);
        Assert.Equal(0, gate.Feeds);
        Assert.Equal(1, yard.Feeds);
        Assert.Single(_sink.Packets("gate"));
        await StopAsync(run);
    }

    [Fact]
    public async Task A_camera_reconnect_keeps_the_camera_in_the_feed_with_a_new_codec_and_the_timeline_broke_flag()
    {
        LiveHub gate = Hub("gate");
        Publish(gate, "gate", key: true);
        Publish(gate, "gate");
        Task run = Start(out _);
        Add("gate");
        await _sink.PacketsAsync("gate", 2);

        // The camera's session ends and a new one begins, as at a reconnect: the hub starts over.
        gate.EndSession();
        gate.BeginSession(VideoCodec.H264);
        Publish(gate, "gate", key: true);
        Publish(gate, "gate");
        List<Wire.FeedPacket> packets = await _sink.PacketsAsync("gate", 4);

        Assert.Equal([1UL, 2, 3, 4], packets.Select(packet => packet.Sequence));
        Assert.Equal([1u, 0, 1u | 2u, 0], packets.Select(packet => packet.Flags));
        Assert.Equal([1UL, 3UL], _sink.Codecs("gate").Select(codec => codec.FromSequence));
        Assert.Empty(_sink.Ended("gate"));
        Assert.Equal(1, gate.Feeds);
        await StopAsync(run);
    }

    [Fact]
    public async Task A_feed_is_not_counted_against_the_viewer_cap()
    {
        LiveHub gate = Hub("gate", maxViewers: 1);
        Publish(gate, "gate", key: true);
        using LiveSubscription viewer = gate.Subscribe()!;
        Task run = Start(out _);

        Add("gate");
        await _sink.PacketsAsync("gate", 1);

        Assert.Equal(1, gate.Viewers);
        Assert.Equal(1, gate.Feeds);
        Assert.Null(gate.Subscribe());
        Assert.Equal(1, gate.ViewersRefused);
        await StopAsync(run);
    }

    [Fact]
    public async Task Under_live_memory_pressure_a_feed_is_cut_before_any_viewer()
    {
        // 16 KiB for every subscriber of the process; the viewer and the feed hold the same frames, neither takes them.
        var budget = new LiveMemoryBudget(16 * 1024);
        LiveHub gate = Hub("gate", budget: budget);
        Publish(gate, "gate", key: true);
        using LiveSubscription viewer = gate.Subscribe()!;
        Task run = Start(out _);
        Add("gate");
        await _sink.PacketsAsync("gate", 1);
        _sink.Stall();
        Publish(gate, "gate");
        await _sink.HeldAsync();

        // Each frame is charged twice, once for each; at the eighth the budget is spent.
        for (int i = 0; i < 12; i++)
        {
            Publish(gate, "gate", size: 1024);
        }

        Assert.Equal(1, gate.FeedsCut);
        Assert.Equal(1, gate.FeedsCutForMemory);
        Assert.Equal(LiveEnd.None, viewer.End);
        Assert.Equal(0, gate.SlowViewersEnded);
        await StopAsync(run);
    }

    [Fact]
    public async Task A_live_unit_is_wrapped_without_a_copy_and_taken_only_after_its_batch_is_written()
    {
        var budget = new LiveMemoryBudget();
        LiveHub gate = Hub("gate", budget: budget);
        Publish(gate, "gate", key: true);
        Task run = Start(out _);
        Add("gate");
        await _sink.PacketsAsync("gate", 1);

        _sink.Hold();
        AccessUnit live = Publish(gate, "gate", size: 4096);
        Wire.FeedBatch offered = await _sink.HeldAsync();

        Wire.FeedPacket packet = Assert.Single(offered.Packets);
        Assert.True(MemoryMarshal.TryGetArray(packet.Data.Memory, out ArraySegment<byte> wrapped));
        Assert.True(MemoryMarshal.TryGetArray(live.Data, out ArraySegment<byte> own));
        Assert.Same(own.Array, wrapped.Array);
        Assert.Equal(live.Data.Length, budget.UsedBytes);

        _sink.Release();
        Assert.True(await UntilAsync(() => budget.UsedBytes == 0), "the frame was not taken after its batch was written");
        await StopAsync(run);
    }

    [Fact]
    public async Task A_backlog_unit_is_wrapped_too()
    {
        // The GOP cache holds references to the frames, whose arrays the ingest made for them alone: nothing recycles them.
        using var copied = new Measured(_meter, "bullseye.media.feed.copied_bytes");
        LiveHub gate = Hub("gate");
        AccessUnit key = Publish(gate, "gate", key: true);
        Task run = Start(out _);

        Add("gate");
        Wire.FeedPacket packet = (await _sink.PacketsAsync("gate", 1))[0];

        Assert.True(MemoryMarshal.TryGetArray(packet.Data.Memory, out ArraySegment<byte> wrapped));
        Assert.True(MemoryMarshal.TryGetArray(key.Data, out ArraySegment<byte> own));
        Assert.Same(own.Array, wrapped.Array);
        Assert.Equal(0, copied.Total);
        await StopAsync(run);
    }

    [Fact]
    public async Task A_frame_whose_memory_is_not_an_array_is_copied_and_counted()
    {
        using var copied = new Measured(_meter, "bullseye.media.feed.copied_bytes");
        LiveHub gate = Hub("gate");
        Publish(gate, "gate", key: true);
        Task run = Start(out _);
        Add("gate");
        await _sink.PacketsAsync("gate", 1);

        using var native = new NotAnArray(TestStreams.Delta264(100));
        gate.Publish(new AccessUnit(At(Next("gate")), false, native.Memory));
        Wire.FeedPacket packet = (await _sink.PacketsAsync("gate", 2))[1];

        Assert.Equal(native.Memory.ToArray(), packet.Data.ToByteArray());
        Assert.Equal(native.Memory.Length, copied.Total);
        await StopAsync(run);
    }

    [Fact]
    public void A_cameras_cut_is_said_once_per_interval_and_the_cuts_not_said_come_as_one_summary()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 26, 8, 0, 0, TimeSpan.Zero));
        var log = new Bullseye.Tests.Unit.Recording.RecordedLog();
        var feeds = new AnalysisFeeds((_, _) => new FeedStream(FeedStreamState.NoCamera), _meter, time, log, CancellationToken.None);

        for (int i = 0; i < 50; i++)
        {
            feeds.SayCut("gate");
            feeds.SayCut("yard");
        }

        Assert.Equal(2, log.At(Microsoft.Extensions.Logging.LogLevel.Warning).Count);
        time.Advance(AnalysisFeeds.CutLinesEvery);
        feeds.SayCut("gate");

        IReadOnlyList<Bullseye.Tests.Unit.Recording.LoggedLine> lines = log.At(Microsoft.Extensions.Logging.LogLevel.Warning);
        Assert.Equal(4, lines.Count);
        Assert.Equal((2, 98L), ((int)lines[2].Properties["Cameras"]!, (long)lines[2].Properties["Cuts"]!));
        Assert.Equal("gate", lines[3].Properties["Camera"]);
    }

    [Fact]
    public void No_frame_of_the_media_path_comes_from_a_pool_so_wrapping_an_array_without_a_copy_stays_safe()
    {
        // The feed wraps any frame whose memory is an array (MemoryMarshal.TryGetArray), trusting that nothing hands the array
        // back for reuse while the packet points at it. A pooled array passes TryGetArray too: if the media path ever pools,
        // this fails, and the feed's Wrap must copy what it cannot keep alive.
        string[] pooling = ["ArrayPool", "MemoryPool", "NativeMemory", "IMemoryOwner"];
        string[] found =
        [
            .. Directory.EnumerateDirectories(Bullseye.Tests.Unit.Contracts.SolutionFiles.File("src"), "Bullseye.Media.*")
                .SelectMany(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
                .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .SelectMany(file => pooling.Where(word => File.ReadAllText(file).Contains(word, StringComparison.Ordinal)).Select(word => $"{Path.GetFileName(file)}: {word}")),
        ];

        Assert.Empty(found);
    }

    [Fact]
    public async Task A_second_call_ends_the_first()
    {
        LiveHub gate = Hub("gate");
        Publish(gate, "gate", key: true);
        AnalysisFeeds feeds = Feeds();
        Task first = feeds.RunAsync(new Controls(_controls.Reader), _sink.WriteAsync, _call.Token);
        Add("gate");
        await _sink.PacketsAsync("gate", 1);

        var second = new Sink();
        var controls = Channel.CreateUnbounded<Wire.FeedControl>();
        using var call = new CancellationTokenSource();
        Task next = feeds.RunAsync(new Controls(controls.Reader), second.WriteAsync, call.Token);
        await first.WaitAsync(Soon);
        await controls.Writer.WriteAsync(new Wire.FeedControl { AddCameraIds = { "gate" } });
        await second.PacketsAsync("gate", 1);

        Assert.Equal(1, gate.Feeds);
        await call.CancelAsync();
        await next.WaitAsync(Soon);
        Assert.Equal(0, gate.Feeds);
    }

    private static long Micros(MediaTime time) => (time.ToUtc() - DateTimeOffset.UnixEpoch).Ticks / 10;

    private static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan? within = null)
    {
        long start = TimeProvider.System.GetTimestamp();
        while (!condition())
        {
            if (TimeProvider.System.GetElapsedTime(start) > (within ?? Soon))
            {
                return condition();
            }

            await Task.Delay(5);
        }

        return true;
    }

    private LiveHub Hub(string camera, StreamRole role = StreamRole.Sub, long maxViewerBytes = LiveHub.DefaultMaxViewerBytes, int maxViewers = LiveHub.DefaultMaxViewers, LiveMemoryBudget? budget = null)
    {
        var hub = new LiveHub(1024 * 1024, maxViewerBytes, maxViewers, budget);
        hub.BeginSession(VideoCodec.H264);
        _hubs[(camera, role)] = hub;
        _configured.Add(camera);
        return hub;
    }

    private long Next(string camera)
    {
        long ticks = _ticks.GetValueOrDefault(camera) + F;
        _ticks[camera] = ticks;
        return ticks;
    }

    private AccessUnit Publish(LiveHub hub, string camera, bool key = false, int size = 40)
    {
        var unit = new AccessUnit(At(Next(camera)), key, key ? TestStreams.Keyframe264(size) : TestStreams.Delta264(size));
        hub.Publish(unit);
        return unit;
    }

    // The stall tests hold their write for as long as they look; only the deadline's own test sets a short one.
    private AnalysisFeeds Feeds(TimeSpan? writeDeadline = null) => new(
        (camera, role) =>
        {
            lock (_asked)
            {
                _asked.Add(role);
            }

            return !_configured.Contains(camera) ? new FeedStream(FeedStreamState.NoCamera)
                : _hubs.TryGetValue((camera, role), out LiveHub? hub) ? new FeedStream(FeedStreamState.Running, hub)
                : new FeedStream(FeedStreamState.NoStream);
        },
        _meter,
        TimeProvider.System,
        NullLogger.Instance,
        CancellationToken.None,
        writeDeadline ?? TimeSpan.FromHours(1),
        camera =>
        {
            lock (_mainPictures)
            {
                return _mainPictures.TryGetValue(camera, out PictureSize picture) ? picture : null;
            }
        });

    private void SetMainPicture(string camera, int width, int height)
    {
        lock (_mainPictures)
        {
            _mainPictures[camera] = new PictureSize(width, height);
        }
    }

    private Task Start(out AnalysisFeeds feeds)
    {
        feeds = Feeds();
        return feeds.RunAsync(new Controls(_controls.Reader), _sink.WriteAsync, _call.Token);
    }

    private void Add(params string[] cameras) => Assert.True(_controls.Writer.TryWrite(new Wire.FeedControl { AddCameraIds = { cameras } }));

    private async Task StopAsync(Task run)
    {
        await _call.CancelAsync();
        await run.WaitAsync(Soon);
        Assert.All(_hubs.Values, hub => Assert.Equal(0, hub.Feeds));
    }

    /// <summary>The AI host's controls, as the call reads them.</summary>
    private sealed class Controls(ChannelReader<Wire.FeedControl> reader) : IAsyncStreamReader<Wire.FeedControl>
    {
        public Wire.FeedControl Current { get; private set; } = null!;

        public async Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (!await reader.WaitToReadAsync(cancellationToken))
            {
                return false;
            }

            Current = await reader.ReadAsync(cancellationToken);
            return true;
        }
    }

    /// <summary>The call's response stream: keeps what was written, and can be held or stalled.</summary>
    private sealed class Sink
    {
        private readonly Lock _gate = new();
        private readonly List<Wire.FeedBatch> _written = [];
        private TaskCompletionSource? _hold;
        private TaskCompletionSource<Wire.FeedBatch> _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _stalled;

        /// <summary>The next write waits until <see cref="Release"/>.</summary>
        public void Hold()
        {
            lock (_gate)
            {
                _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _held = new TaskCompletionSource<Wire.FeedBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        /// <summary>The next write never returns, whatever it is told.</summary>
        public void Stall()
        {
            Hold();
            lock (_gate)
            {
                _stalled = true;
            }
        }

        public void Release()
        {
            lock (_gate)
            {
                _hold?.TrySetResult();
                _hold = null;
            }
        }

        /// <summary>The batch the held write was given.</summary>
        public Task<Wire.FeedBatch> HeldAsync()
        {
            lock (_gate)
            {
                return _held.Task.WaitAsync(Soon);
            }
        }

        public async Task WriteAsync(Wire.FeedBatch batch, CancellationToken cancellation)
        {
            Task? hold;
            lock (_gate)
            {
                hold = _hold?.Task;
                _held.TrySetResult(batch);
            }

            if (hold is not null)
            {
                bool stalled;
                lock (_gate)
                {
                    stalled = _stalled;
                }

                await (stalled ? hold : hold.WaitAsync(cancellation));
            }

            lock (_gate)
            {
                _written.Add(batch);
            }
        }

        public List<Wire.FeedPacket> Packets(string camera)
        {
            lock (_gate)
            {
                return [.. _written.SelectMany(batch => batch.Packets).Where(packet => packet.CameraId == camera)];
            }
        }

        public List<Wire.FeedCodec> Codecs(string camera)
        {
            lock (_gate)
            {
                return [.. _written.SelectMany(batch => batch.Codecs).Where(codec => codec.CameraId == camera)];
            }
        }

        public List<Wire.FeedEnded> Ended(string camera)
        {
            lock (_gate)
            {
                return [.. _written.SelectMany(batch => batch.Ended).Where(ended => ended.CameraId == camera)];
            }
        }

        public async Task<List<Wire.FeedPacket>> PacketsAsync(string camera, int count)
        {
            Assert.True(await UntilAsync(() => Packets(camera).Count >= count), $"{camera} has {Packets(camera).Count} of {count} packets");
            return Packets(camera);
        }

        public async Task<Wire.FeedEnded> EndedAsync(string camera)
        {
            Assert.True(await UntilAsync(() => Ended(camera).Count > 0), $"{camera} was never ended");
            return Ended(camera)[0];
        }
    }

    /// <summary>What an instrument of the meter measured, in all.</summary>
    private sealed class Measured : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _total;

        public Measured(Meter meter, string name)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter == meter && instrument.Name == name)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref _total, value));
            _listener.Start();
        }

        public long Total => Interlocked.Read(ref _total);

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>Memory that is not a managed array, as pooled native memory would be.</summary>
    private sealed class NotAnArray(byte[] content) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => content;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
