using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>Audio never costs video: a fault on a stream's audio path costs the frame, never the session.</summary>
public class StreamPipelineAudioFaultTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly long AacFrameTicks = 1024L * MediaTime.ClockRate / 16000;

    [Fact]
    public async Task A_throwing_audio_path_drops_the_frame_and_video_keeps_recording()
    {
        var log = new RecordedLog();
        var store = new InMemorySegmentStore();
        var time = new ManualTimeProvider(StartUtc.AddSeconds(4));
        int delivered = 0;
        Exception? thrown = null;
        var configuration = CoreConfiguration.Empty with
        {
            Version = 1,
            Cameras = [new CoreCamera("gate", null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.1/main"), TimeSpan.FromSeconds(20), true)], CoreConfiguration.DefaultRetention)],
        };
        await using var core = new MediaCore(
            "volume",
            configuration,
            store,
            new RecordedLogFactory(log),
            time,
            static () => 0,
            new MediaCoreOptions
            {
                Sessions = (_, callbacks) => async cancellation =>
                {
                    callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, new RtspAudioTrack("AAC", 16000, new byte[] { 0x14, 0x08 })));
                    try
                    {
                        long nextAudio = 0;
                        for (int frame = 0; frame <= 100; frame++)
                        {
                            long ticks = frame * F;
                            for (; nextAudio <= ticks; nextAudio += AacFrameTicks)
                            {
                                // Every frame of the second second is one the audio path throws on (a codec it cannot name).
                                string codec = nextAudio is >= S and < 2 * S ? null! : "AAC";
                                callbacks.Audio(new AudioFrame(At(nextAudio), codec, 16000, new byte[] { 0x21, 0x10, 0x00, 0x07 }));
                            }

                            callbacks.Video(frame % 50 == 0 ? Key(ticks) : Delta(ticks));
                        }
                    }
                    catch (Exception error)
                    {
                        thrown = error;
                    }

                    Interlocked.Increment(ref delivered);
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    return new RtspSessionEnd(RtspEndReason.Canceled, 0, "ended by the test");
                },
            });
        core.Start();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref delivered) == 1, Soon));

        // Nothing reached the receiver, the session goes on, and every video frame was taken and written.
        Assert.Null(thrown);
        Assert.True(SpinWait.SpinUntil(() => Assert.Single(core.Status()).FramesWritten >= 100, Soon));
        StreamStatus status = Assert.Single(core.Status());
        Assert.Equal(StreamState.Receiving, status.State);
        Assert.Null(status.StoppedReason);
        Assert.Equal(101, status.FramesReceived);

        // The frames it threw on are counted as dropped, and it is said once for the session.
        long faulted = Enumerable.Range(0, 1000).Select(i => i * AacFrameTicks).Count(ticks => ticks is >= S and < 2 * S);
        Assert.True(status.AudioFramesDropped >= faulted, $"{status.AudioFramesDropped} dropped, {faulted} faulted");
        Assert.Single(log.Lines, line => line.Message.Contains("could not be handled", StringComparison.Ordinal));
    }
}
