using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core without sockets: a stand-in for the RTSP session delivers two groups of
/// pictures and then waits, obediently or not, for the stop.
/// </summary>
public sealed class MediaCoreTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);

    private readonly RecordedLog _log = new();
    private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _delivered;

    public void Dispose()
    {
        _never.TrySetResult();
    }

    private static HostConfiguration Configuration(params string[] cameras) => new(
        "volume",
        TimeSpan.FromSeconds(60),
        HostConfiguration.DefaultGopCacheBytes,
        new LogRuleSet(LogLevel.Trace),
        [.. cameras.Select(camera => new CameraConfiguration(camera, null, [new StreamConfiguration(StreamRole.Main, new Uri("rtsp://192.0.2.1/" + camera))]))]);

    /// <summary>A session that delivers four frames and then waits for the stop; one that is not obedient never returns.</summary>
    private Func<RtspStreamOptions, RtspStreamCallbacks, RtspSessionRunner> Sessions(Func<string, bool> obedient) =>
        (options, callbacks) => async cancellation =>
        {
            callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
            foreach (AccessUnit unit in (AccessUnit[])[Key(0), Delta(F), Key(2 * F), Delta(3 * F)])
            {
                callbacks.Video(unit);
            }

            Interlocked.Increment(ref _delivered);
            if (obedient(options.CameraId))
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            }

            await _never.Task;
            return new RtspSessionEnd(RtspEndReason.Canceled, 4, "released by the test");
        };

    /// <summary>A core whose stop waits as long as <paramref name="stopTimeout"/> for the receivers and the writer: long by default, so an orderly stop under load is never cut short; <see cref="Short"/> where a test needs the wait to run out.</summary>
    private MediaCore NewCore(ISegmentStore store, Func<string, bool> obedient, string[] cameras, TimeSpan? stopTimeout = null) => new(
        Configuration(cameras),
        store,
        new RecordedLogFactory(_log),
        TimeProvider.System,
        static _ => null,
        static () => 64L * 1024 * 1024,
        new MediaCoreOptions { ReceiverStopTimeout = stopTimeout ?? Soon, WriterStopTimeout = stopTimeout ?? Soon, StopBudget = stopTimeout is null ? Soon * 3 : TimeSpan.FromSeconds(8), Sessions = Sessions(obedient) });

    private void StartAndDeliver(MediaCore core)
    {
        core.Start();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _delivered) >= core.Streams.Count, Soon));
    }

    [Fact]
    public async Task Stopping_ends_every_stream_and_completes_every_open_segment()
    {
        var store = new InMemorySegmentStore();
        await using MediaCore core = NewCore(store, static _ => true, ["gate", "yard"]);
        StartAndDeliver(core);
        Assert.Null(core.StoppedCleanly);

        bool clean = await core.StopAsync().WaitAsync(Soon);

        Assert.True(clean);
        Assert.True(core.StoppedCleanly);
        Assert.Equal(2, store.Segments.Count);
        Assert.All(store.Segments, segment => Assert.True(segment.Completed && segment.Fragments == 2));
        Assert.All(core.Streams, stream => Assert.Equal(StreamState.Stopped, stream.State));
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_receiver_that_does_not_stop_is_given_up_on_and_its_segment_is_completed_all_the_same()
    {
        var store = new InMemorySegmentStore();
        await using MediaCore core = NewCore(store, static camera => camera != "stuck", ["gate", "stuck"], Short);
        StartAndDeliver(core);

        bool clean = await core.StopAsync().WaitAsync(Soon);

        Assert.False(clean);
        Assert.False(core.StoppedCleanly);
        Assert.Equal(["gate", "stuck"], store.Segments.Select(segment => segment.Id.CameraId).Order());
        Assert.All(store.Segments, segment => Assert.True(segment.Completed && segment.Fragments == 2));
        LoggedLine error = Assert.Single(_log.At(LogLevel.Error));
        Assert.Contains("stuck/main", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Frames_a_receiver_delivers_after_the_stop_gave_up_on_it_are_not_recorded()
    {
        var store = new InMemorySegmentStore();
        RtspStreamCallbacks? late = null;
        var options = new MediaCoreOptions
        {
            ReceiverStopTimeout = Short,
            WriterStopTimeout = Short,
            Sessions = (_, callbacks) => async _ =>
            {
                late = callbacks;
                callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
                Interlocked.Increment(ref _delivered);
                await _never.Task;
                return new RtspSessionEnd(RtspEndReason.Canceled, 0, "released by the test");
            },
        };
        await using var core = new MediaCore(Configuration("stuck"), store, new RecordedLogFactory(_log), TimeProvider.System, static _ => null, null, options);
        StartAndDeliver(core);
        await core.StopAsync().WaitAsync(Soon);

        late!.Video(Key(0));
        late.Video(Key(F));

        Assert.Equal(0, core.Streams[0].FramesReceived);
        Assert.Empty(store.Segments);
    }

    [Fact]
    public async Task A_writing_thread_stuck_on_the_disk_makes_the_stop_unclean_and_does_not_hold_it_up_for_long()
    {
        using var disk = new ManualResetEventSlim();
        var store = new FaultInjectingSegmentStore();
        store.FailWhen = _ =>
        {
            disk.Wait(Soon);
            return false;
        };
        await using MediaCore core = NewCore(store, static _ => true, ["gate"], Short);
        StartAndDeliver(core);

        bool clean = await core.StopAsync().WaitAsync(Soon);
        disk.Set();

        Assert.False(clean);
        Assert.False(core.StoppedCleanly);
        Assert.Contains(_log.At(LogLevel.Error), line => line.Message.Contains("writing thread did not finish", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stopping_and_then_disposing_with_a_stuck_writing_thread_waits_for_it_only_once()
    {
        using var disk = new ManualResetEventSlim();
        var store = new FaultInjectingSegmentStore();
        store.FailWhen = _ =>
        {
            disk.Wait(Soon);
            return false;
        };
        var core = NewCore(store, static _ => true, ["gate"], Short);
        StartAndDeliver(core);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool clean = await core.StopAsync().WaitAsync(Soon);
        await core.DisposeAsync();
        TimeSpan total = watch.Elapsed;
        disk.Set();

        // Stopping gives the writer 200 ms; disposal used to join its thread for another 5 s.
        Assert.False(clean);
        Assert.False(core.StoppedCleanly);
        Assert.True(total < TimeSpan.FromSeconds(3), $"stop and disposal took {total}");
    }

    [Fact]
    public async Task The_whole_stop_stays_within_its_budget_however_long_the_parts_are_allowed_to_take()
    {
        using var disk = new ManualResetEventSlim();
        var store = new FaultInjectingSegmentStore();
        store.FailWhen = _ =>
        {
            disk.Wait(Soon);
            return false;
        };
        var options = new MediaCoreOptions
        {
            ReceiverStopTimeout = TimeSpan.FromMilliseconds(600),
            WriterStopTimeout = Soon,
            StopBudget = TimeSpan.FromMilliseconds(900),
            Sessions = Sessions(static camera => camera != "stuck"),
        };

        // On a clock the test moves: what is asserted is what the core allotted, not what a busy machine made of it.
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var core = new MediaCore(Configuration("gate", "stuck"), store, new RecordedLogFactory(_log), time, static _ => null, null, options);
        StartAndDeliver(core);

        Task<bool> stopping = core.StopAsync();
        Assert.Equal(TimeSpan.FromMilliseconds(600), await time.NextDelayAsync().WaitAsync(Soon)); // the receivers' share

        // The obedient receiver ends on its own once told; only then does the receivers' share run out. Moving the clock
        // first would, on a busy machine, give up on it too: two "did not stop" lines.
        // Waited for by the very task the stop judges, not by the state its pipeline sets a little before that task completes.
        Task gate = core.RunOf("gate", StreamRole.Main)!;
        await gate.WaitAsync(Soon);
        time.Advance(TimeSpan.FromMilliseconds(600));
        bool clean = await stopping.WaitAsync(Soon);
        await core.DisposeAsync().AsTask().WaitAsync(Soon);
        disk.Set();

        Assert.False(clean);
        Assert.False(core.StoppedCleanly);
        LoggedLine receiver = Assert.Single(_log.At(LogLevel.Error), line => line.Message.Contains("did not stop", StringComparison.Ordinal));
        Assert.Contains("stuck/main", receiver.Message, StringComparison.Ordinal);
        Assert.Equal(0.6, (double)receiver.Properties["Seconds"]!, 3);
        LoggedLine writer = Assert.Single(_log.At(LogLevel.Error), line => line.Message.Contains("writing thread did not finish", StringComparison.Ordinal));
        Assert.Equal(0.3, (double)writer.Properties["Seconds"]!, 3); // what was left of 900 ms, not the 10 s it was allowed
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(-1)]
    public void A_stop_budget_that_is_zero_negative_or_infinite_is_refused_with_a_clear_message(int milliseconds)
    {
        TimeSpan budget = milliseconds == -1 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(milliseconds);
        var options = new MediaCoreOptions { StopBudget = budget };

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new MediaCore(
            Configuration("gate"), new InMemorySegmentStore(), new RecordedLogFactory(_log), TimeProvider.System, static _ => null, null, options));

        Assert.Contains("StopBudget must be a finite time greater than zero", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_default_budget_is_eight_seconds_and_the_default_parts_fit_in_it()
    {
        var options = new MediaCoreOptions();

        Assert.Equal(TimeSpan.FromSeconds(8), options.StopBudget);
        Assert.True(options.ReceiverStopTimeout + options.WriterStopTimeout <= options.StopBudget);
    }

    [Fact]
    public async Task The_status_is_one_information_line_per_stream_with_its_counts_and_the_working_set()
    {
        var store = new InMemorySegmentStore();
        await using MediaCore core = NewCore(store, static _ => true, ["gate", "yard"]);
        StartAndDeliver(core);
        await core.StopAsync().WaitAsync(Soon);

        core.LogStatus();

        LoggedLine[] status = [.. _log.At(LogLevel.Information).Where(line => line.Properties.ContainsKey("WorkingSetMegabytes"))];
        Assert.Equal(["gate", "yard"], status.Select(line => (string)line.Properties["Camera"]!));
        Assert.All(status, line =>
        {
            Assert.Equal("gate/main: Stopped; 4 frames received, 4 written, 0 dropped, 1 segments completed, 0 storage failures, 0 reconnects; process working set 64 MB".Replace("gate", (string)line.Properties["Camera"]!, StringComparison.Ordinal), line.Message);
        });
    }

    [Fact]
    public async Task Stopping_twice_gives_the_first_answer_again()
    {
        await using MediaCore core = NewCore(new InMemorySegmentStore(), static camera => camera != "stuck", ["stuck"], Short);
        StartAndDeliver(core);

        Assert.False(await core.StopAsync().WaitAsync(Soon));
        Assert.False(await core.StopAsync().WaitAsync(Soon));
    }
}

/// <summary>Hands every category the same recording logger.</summary>
internal sealed class RecordedLogFactory(RecordedLog log) : ILoggerFactory
{
    public void AddProvider(ILoggerProvider provider)
    {
    }

    public ILogger CreateLogger(string categoryName) => log;

    public void Dispose()
    {
    }
}
