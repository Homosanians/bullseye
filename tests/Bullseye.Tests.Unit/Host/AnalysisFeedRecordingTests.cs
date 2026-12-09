using System.Threading.Channels;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// Recording comes first: a real media core records a camera's two streams from stand-in sessions while the
/// analysis feed of its sub stream is open on a call whose reader never reads. The recording must not lose a frame nor fall
/// behind, and the receive thread must not wait.
/// </summary>
public sealed class AnalysisFeedRecordingTests : IAsyncDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    private readonly TempDirectory _directory = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly StandInCameras _cameras = new();
    private readonly MediaCore _core;
    private readonly PreviewStreams _previews;
    private readonly MediaControl _control;

    public AnalysisFeedRecordingTests()
    {
        CoreCamera gate = new(
            "gate",
            null,
            null,
            [
                new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.10/main"), TimeSpan.FromSeconds(20), Recorded: true),
                new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.10/sub"), TimeSpan.FromSeconds(20), Recorded: true),
            ],
            CoreConfiguration.DefaultRetention);

        // A live budget of 16 KiB: the stalled feed spends it within a few groups and is cut for it.
        _core = new MediaCore(
            "volume",
            CoreConfiguration.Empty with { Version = 1, Cameras = [gate] },
            _store,
            new RecordedLogFactory(_log),
            TimeProvider.System,
            static () => 0,
            new MediaCoreOptions { Sessions = _cameras.Sessions, LiveMemoryBytes = 16 * 1024 });
        var saved = new AppliedConfigurationFile(Path.Combine(_directory.Path, AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration));
        _previews = new PreviewStreams(_core.Services, TimeProvider.System, _log);
        _control = new MediaControl(_core, saved, _previews, () => null, _log, TimeProvider.System, ServeStart.Clean);
    }

    public async ValueTask DisposeAsync()
    {
        await _previews.DisposeAsync();
        await _core.DisposeAsync();
        _cameras.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void The_main_streams_picture_is_read_from_its_pipeline_and_the_main_stream_is_never_fed()
    {
        _core.Start();
        Assert.True(SpinWait.SpinUntil(() => _cameras.Began("gate/main") == 1 && _cameras.Began("gate/sub") == 1, Soon));
        StreamPipeline main = _core.Streams.Single(stream => stream.Role == StreamRole.Main);
        _cameras.Last("gate/main").Deliver(groups: 1);
        Assert.True(SpinWait.SpinUntil(() => _control.MainPictureOf("gate") is not null, Soon), "the main stream's picture was never read");

        (string _, int width, int height) = main.Picture!.Value;
        Assert.Equal(new PictureSize(width, height), _control.MainPictureOf("gate"));
        Assert.Null(_control.MainPictureOf("nowhere"));
        Assert.Equal(0, main.Hub.Feeds);
    }

    [Fact]
    public async Task A_feed_whose_reader_stalls_costs_the_recording_no_frame_and_no_wait()
    {
        _core.Start();
        Assert.True(SpinWait.SpinUntil(() => _cameras.Began("gate/main") == 1 && _cameras.Began("gate/sub") == 1, Soon));
        LiveHub sub = _core.Streams.Single(stream => stream.Role == StreamRole.Sub).Hub;

        // The AI host's side: the controls in, and a write that takes the first batch and never returns from the second.
        var controls = Channel.CreateUnbounded<Wire.FeedControl>();
        int writes = 0;
        var never = new TaskCompletionSource();
        Task Write(Wire.FeedBatch batch, CancellationToken cancellation) => Interlocked.Increment(ref writes) == 1 ? Task.CompletedTask : never.Task;
        var feeds = new AnalysisFeeds(_control.FeedStreamOf, new System.Diagnostics.Metrics.Meter("Bullseye.Tests.FeedRecording"), TimeProvider.System, NullLogger.Instance, CancellationToken.None, writeDeadline: TimeSpan.FromHours(1));
        using var call = new CancellationTokenSource();
        Task run = feeds.RunAsync(new Controls(controls.Reader), Write, call.Token);
        await controls.Writer.WriteAsync(new Wire.FeedControl { AddCameraIds = { "gate" } });
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref writes) >= 1, Soon), "the feed never wrote");
        StandInSession main = _cameras.Last("gate/main");
        StandInSession subSession = _cameras.Last("gate/sub");
        subSession.Deliver(groups: 1);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref writes) >= 2, Soon), "the feed never wrote a second batch");
        Assert.Equal(1, sub.Feeds);

        // Both streams deliver while the AI host reads nothing: each group handed over as the receive thread hands it over.
        TimeSpan longest = TimeSpan.Zero;
        for (int i = 0; i < 300; i++)
        {
            foreach (StandInSession session in (StandInSession[])[main, subSession])
            {
                long before = TimeProvider.System.GetTimestamp();
                session.Deliver(groups: 1);
                TimeSpan took = TimeProvider.System.GetElapsedTime(before);
                longest = took > longest ? took : longest;
            }
        }

        // Every frame received is written but the newest, whose length the next frame tells (the writer holds it until then),
        // none is dropped, the write queues drain, and only the feed was cut.
        Assert.True(
            SpinWait.SpinUntil(() => _core.Status().All(stream => stream.FramesReceived > 600 && stream.FramesWritten >= stream.FramesReceived - 2), Soon),
            string.Join("; ", _core.Status().Select(stream => $"{stream.Role}: received {stream.FramesReceived}, written {stream.FramesWritten}, dropped {stream.FramesDropped}")));
        Assert.All(_core.Status(), stream => Assert.Equal(0, stream.FramesDropped));
        Assert.True(SpinWait.SpinUntil(() => _core.Budget.Snapshot().UsedBytes == 0, Soon), "the write queues did not drain");
        Assert.True(longest < TimeSpan.FromMilliseconds(250), $"a group took {longest.TotalMilliseconds} ms to hand over");
        Assert.True(sub.FeedsCut >= 1, "the stalled feed was never cut");
        Assert.Equal(0, sub.Feeds);

        await call.CancelAsync();
        await run.WaitAsync(Soon);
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
}
