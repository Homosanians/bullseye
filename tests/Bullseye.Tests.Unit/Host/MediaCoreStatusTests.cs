using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>What the media core says of every stream and of the write-queue budget it shares.</summary>
public class MediaCoreStatusTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private int _delivered;

    private static CoreStream MainStream(bool recorded = true) => new(StreamRole.Main, new Uri("rtsp://192.0.2.1/main"), TimeSpan.FromSeconds(20), recorded);

    private static CoreStream SubStream(bool recorded = true) => new(StreamRole.Sub, new Uri("rtsp://192.0.2.1/sub"), TimeSpan.FromSeconds(20), recorded);

    private static CoreConfiguration Config(long version = 1, long? budget = null, WriteQueuePriority priority = WriteQueuePriority.ProtectLowQuality, params CoreStream[] streams) =>
        CoreConfiguration.Empty with
        {
            Version = version,
            WriteQueueBudgetBytes = budget,
            SlowDiskPriority = priority,
            Cameras = [new CoreCamera("gate", null, null, streams.Length > 0 ? streams : [MainStream()], CoreConfiguration.DefaultRetention)],
        };

    private static MediaCore Core(CoreConfiguration configuration, Func<RtspStreamCallbacks, CancellationToken, Task<RtspSessionEnd>> session, TimeProvider? time = null) => new(
        "volume",
        configuration,
        new InMemorySegmentStore(),
        new RecordedLogFactory(new RecordedLog()),
        time ?? TimeProvider.System,
        static () => 0,
        new MediaCoreOptions { Sessions = (_, callbacks) => cancellation => session(callbacks, cancellation) });

    private static async Task<RtspSessionEnd> Waiting(CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        }
        catch (OperationCanceledException)
        {
        }

        return new RtspSessionEnd(RtspEndReason.Canceled, 0, "ended by the test");
    }

    [Fact]
    public async Task A_stream_reports_its_picture_and_what_it_measures()
    {
        // The core's clock stands four seconds after the first frame, so the frames are what the stream sends now.
        var time = new ManualTimeProvider(StartUtc.AddSeconds(4));
        await using MediaCore core = Core(
            Config(),
            async (callbacks, cancellation) =>
            {
                callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
                for (int frame = 0; frame <= 100; frame++)
                {
                    callbacks.Video(frame % 50 == 0 ? Key(frame * F) : Delta(frame * F));
                }

                Interlocked.Increment(ref _delivered);
                return await Waiting(cancellation);
            },
            time);
        core.Start();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _delivered) == 1, Soon));

        StreamStatus status = Assert.Single(core.Status());

        Assert.Equal(("gate", StreamRole.Main, StreamState.Receiving), (status.CameraId, status.Role, status.State));
        Assert.Equal(("avc1.64001F", 640, 360), (status.Codec, status.Width, status.Height));
        Assert.Equal(25, status.Measured.FramesPerSecond!.Value, precision: 3);
        Assert.Equal(2, status.Measured.GopSeconds!.Value, precision: 3);
        Assert.Null(status.StoppedReason);
        Assert.Equal(new SlowDiskState(false, null, null, 0, 0, 0, 0, 0, null), status.SlowDisk);
        Assert.True(core.RecordedBitsPerSecond() > 0);

        // Once the newest frame is older than the stream's silence timeout, what was measured is not what it records now.
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(0, core.RecordedBitsPerSecond());
    }

    public static TheoryData<string, RtspStreamTracks, string, int, int> AudioTracks => new()
    {
        { "none", new RtspStreamTracks(VideoCodec.H264, null), string.Empty, 0, 0 },
        { "aac", new RtspStreamTracks(VideoCodec.H264, new RtspAudioTrack("AAC", 16000, new byte[] { 0x14, 0x08 })), "AAC", 16000, 1 },
        { "opus", new RtspStreamTracks(VideoCodec.H265, new RtspAudioTrack("OPUS", 48000, OpusDepacketizer.Head(2)) { Channels = 2 }), "OPUS", 48000, 2 },
        { "g726", new RtspStreamTracks(VideoCodec.H264, new RtspAudioTrack("G726-32", 8000, ReadOnlyMemory<byte>.Empty)), "G726-32", 8000, 1 },
        { "unsupported", new RtspStreamTracks(VideoCodec.H264, null) { UnsupportedAudio = "unsupported:G729" }, "unsupported:G729", 0, 0 },
    };

    [Theory]
    [MemberData(nameof(AudioTracks))]
    public async Task A_stream_reports_its_audio_codec_rate_and_channels(string name, RtspStreamTracks tracks, string codec, int rate, int channels)
    {
        await using MediaCore core = Core(
            Config(),
            async (callbacks, cancellation) =>
            {
                callbacks.Tracks(tracks);
                Interlocked.Increment(ref _delivered);
                return await Waiting(cancellation);
            });
        core.Start();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _delivered) == 1, Soon), name);

        StreamStatus status = Assert.Single(core.Status());

        Assert.Equal((codec, rate, channels, 0L), (status.AudioCodec, status.AudioSampleRate, status.AudioChannels, status.AudioFramesDropped));
    }

    [Fact]
    public async Task A_stream_that_is_not_recorded_is_measured_and_not_counted_in_what_a_day_of_footage_costs()
    {
        var time = new ManualTimeProvider(StartUtc.AddSeconds(4));
        await using MediaCore core = Core(
            Config(streams: [MainStream(recorded: false)]),
            async (callbacks, cancellation) =>
            {
                callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
                for (int frame = 0; frame <= 100; frame++)
                {
                    callbacks.Video(frame % 50 == 0 ? Key(frame * F) : Delta(frame * F));
                }

                Interlocked.Increment(ref _delivered);
                return await Waiting(cancellation);
            },
            time);
        core.Start();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _delivered) == 1, Soon));

        Assert.NotNull(Assert.Single(core.Status()).Measured.BitsPerSecond);
        Assert.Equal(0, core.RecordedBitsPerSecond());
    }

    [Fact]
    public async Task Keyframes_without_parameter_sets_are_read_for_the_picture_a_few_times_and_then_given_up_once_with_a_line()
    {
        var log = new RecordedLog();
        await using var core = new MediaCore(
            "volume",
            Config(),
            new InMemorySegmentStore(),
            new RecordedLogFactory(log),
            TimeProvider.System,
            static () => 0,
            new MediaCoreOptions
            {
                Sessions = (_, callbacks) => async cancellation =>
                {
                    callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
                    for (int frame = 0; frame < 20; frame++)
                    {
                        callbacks.Video(BareKey(frame * F));
                    }

                    // A keyframe with its parameter sets comes too late: the session's picture was given up.
                    callbacks.Video(Key(20 * F));
                    Interlocked.Increment(ref _delivered);
                    return await Waiting(cancellation);
                },
            });
        core.Start();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _delivered) == 1, Soon));

        Assert.Null(Assert.Single(core.Status()).Codec);
        Assert.True(SpinWait.SpinUntil(() => log.Lines.Any(line => line.Message.Contains("parameter sets that tell", StringComparison.Ordinal)), Soon));
        LoggedLine line = Assert.Single(log.Lines, line => line.Message.Contains("parameter sets that tell", StringComparison.Ordinal));
        Assert.Equal(("gate", "main"), (line.Properties["Camera"], line.Properties["Stream"]));
    }

    [Fact]
    public async Task A_stream_whose_login_is_refused_says_why_it_stopped()
    {
        await using MediaCore core = Core(Config(), (_, _) => Task.FromResult(new RtspSessionEnd(RtspEndReason.AuthenticationFailed, 0, "the camera answered 401")));
        core.Start();

        Assert.True(SpinWait.SpinUntil(() => core.Status()[0].State == StreamState.Stopped, Soon));

        Assert.Contains("AuthenticationFailed", core.Status()[0].StoppedReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_budget_is_a_sixteenth_of_memory_unless_set_and_follows_a_new_configuration()
    {
        await using MediaCore core = Core(Config(budget: 100L * 1024 * 1024, priority: WriteQueuePriority.Equal, streams: [MainStream(), SubStream()]), static (_, cancellation) => Waiting(cancellation));
        core.Start();
        Assert.Equal((100L * 1024 * 1024, WriteQueuePriority.Equal), (core.Budget.TotalBytes, core.Budget.Priority));

        await core.ApplyAsync(Config(version: 2, budget: null, streams: [MainStream(), SubStream()]));

        Assert.Equal(WriteQueueBudget.DefaultBytes(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes), core.Budget.TotalBytes);
        Assert.True(core.Budget.TotalBytes >= WriteQueueBudget.MinimumBytes);
        Assert.Equal(WriteQueuePriority.ProtectLowQuality, core.Budget.Priority);
    }

    [Fact]
    public async Task With_no_recorded_stream_of_the_class_the_setting_protects_no_part_of_the_budget_is_kept_for_it()
    {
        // A camera with only a main stream: there is no sub stream for a quarter to be kept for.
        await using MediaCore core = Core(Config(budget: 64L * 1024 * 1024, streams: [MainStream()]), static (_, cancellation) => Waiting(cancellation));
        core.Start();
        Assert.Equal(WriteQueuePriority.Equal, core.Budget.Priority);
        Assert.Equal((WriteQueuePriority.ProtectLowQuality, WriteQueuePriority.Equal), (core.WriteQueue().Configured, core.WriteQueue().Usage.Priority));

        // A sub stream is added: from now on main gives way first.
        await core.ApplyAsync(Config(version: 2, budget: 64L * 1024 * 1024, streams: [MainStream(), SubStream()]));
        Assert.Equal(WriteQueuePriority.ProtectLowQuality, core.Budget.Priority);

        // The sub stream is no longer recorded, on the session that runs: the setting has nothing to protect again.
        await core.ApplyAsync(Config(version: 3, budget: 64L * 1024 * 1024, streams: [MainStream(), SubStream(recorded: false)]));
        Assert.Equal(WriteQueuePriority.Equal, core.Budget.Priority);

        // Protecting high quality, with main recorded: sub gives way.
        await core.ApplyAsync(Config(version: 4, budget: 32L * 1024 * 1024, priority: WriteQueuePriority.ProtectHighQuality, streams: [MainStream(), SubStream()]));
        Assert.Equal((32L * 1024 * 1024, WriteQueuePriority.ProtectHighQuality), (core.Budget.TotalBytes, core.Budget.Priority));
    }

    [Fact]
    public async Task A_budget_or_a_priority_that_cannot_be_used_is_refused_whole_and_changes_nothing()
    {
        await using MediaCore core = Core(Config(budget: 64L * 1024 * 1024), static (_, cancellation) => Waiting(cancellation));
        core.Start();

        Assert.Throws<ArgumentException>(() => { _ = core.ApplyAsync(Config(version: 2, budget: 0)); });
        Assert.Throws<ArgumentException>(() => { _ = core.ApplyAsync(Config(version: 2, budget: -1)); });
        Assert.Throws<ArgumentException>(() => { _ = core.ApplyAsync(Config(version: 2, priority: (WriteQueuePriority)9)); });
        Assert.Throws<ArgumentException>(() => Core(Config(budget: 0), static (_, cancellation) => Waiting(cancellation)));

        Assert.Equal(64L * 1024 * 1024, core.Budget.TotalBytes);
        Assert.Equal(1, core.Configuration.Version);
    }
}
