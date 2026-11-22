using System.Threading.Channels;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>A stream is Receiving only between a session's first frame and its end: a finished setup with no picture is not.</summary>
public class StreamPipelineStateTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task TracksWithoutFramesStaysConnecting()
    {
        await using var camera = new ScriptedCamera();
        await camera.Step(Act.Tracks);

        Assert.Equal(StreamState.Connecting, camera.State);
    }

    [Fact]
    public async Task FirstFrameMakesReceiving()
    {
        await using var camera = new ScriptedCamera();
        await camera.Step(Act.Tracks);
        await camera.Step(Act.Frame);

        Assert.Equal(StreamState.Receiving, camera.State);
    }

    [Fact]
    public async Task NewSessionWaitsForItsFrame()
    {
        await using var camera = new ScriptedCamera();
        await camera.Step(Act.Tracks);
        await camera.Step(Act.Frame);
        Assert.Equal(StreamState.Receiving, camera.State);

        // The session ends, and the next one has its description but no picture yet.
        await camera.Step(Act.End);
        await camera.Step(Act.Tracks);
        Assert.Equal(StreamState.Reconnecting, camera.State);

        await camera.Step(Act.Frame);
        Assert.Equal(StreamState.Receiving, camera.State);
    }

    private enum Act
    {
        Tracks,
        Frame,
        End,
    }

    /// <summary>
    /// One recorded stream whose sessions do only what the test says, one step at a time: each step is taken on the
    /// receive thread and <see cref="Step"/> returns once it is done.
    /// </summary>
    private sealed class ScriptedCamera : IAsyncDisposable
    {
        private readonly Channel<(Act Act, TaskCompletionSource Done)> _steps = Channel.CreateUnbounded<(Act, TaskCompletionSource)>();
        private readonly MediaCore _core;
        private long _ticks;
        private TaskCompletionSource? _ended;

        public ScriptedCamera()
        {
            var configuration = CoreConfiguration.Empty with
            {
                Version = 1,
                Cameras = [new CoreCamera("gate", null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.1/main"), TimeSpan.FromSeconds(20), true)], CoreConfiguration.DefaultRetention)],
            };
            _core = new MediaCore(
                "volume",
                configuration,
                new InMemorySegmentStore(),
                new RecordedLogFactory(new RecordedLog()),
                new ManualTimeProvider(StartUtc.AddSeconds(4)),
                static () => 0,
                new MediaCoreOptions { Sessions = (_, callbacks) => cancellation => RunAsync(callbacks, cancellation) });
            _core.Start();
        }

        public StreamState State => Assert.Single(_core.Streams).State;

        public async Task Step(Act act)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await _steps.Writer.WriteAsync((act, done));
            await done.Task.WaitAsync(Soon);
        }

        public async ValueTask DisposeAsync() => await _core.DisposeAsync();

        private async Task<RtspSessionEnd> RunAsync(RtspStreamCallbacks callbacks, CancellationToken cancellation)
        {
            Interlocked.Exchange(ref _ended, null)?.SetResult();
            try
            {
                while (true)
                {
                    (Act act, TaskCompletionSource done) = await _steps.Reader.ReadAsync(cancellation);
                    switch (act)
                    {
                        case Act.Tracks:
                            callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
                            done.SetResult();
                            break;
                        case Act.Frame:
                            callbacks.Video(Key(_ticks));
                            _ticks += F;
                            done.SetResult();
                            break;
                        default:
                            // Ended as a restart is, so the receiver reports the end and connects again at once, with no wait.
                            // The step is done when the next session begins: the end has been reported by then.
                            _ended = done;
                            return new RtspSessionEnd(RtspEndReason.Canceled, 1, "ended by the test");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return new RtspSessionEnd(RtspEndReason.Canceled, 0, "stopped");
            }
        }
    }
}
