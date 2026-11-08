using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

public sealed class StreamOffsetJobTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0.AddHours(1));
    private readonly Recording _recording = new();
    private readonly FakeTier2Family _plates = new("plates");
    private readonly Tier2ModelPool _pool;
    private readonly Tier2Executor _executor;
    private Action<EncodedUnit>? _onDecode;
    private readonly AnalysisConfiguration _configuration = new()
    {
        HwDecode = "software",
        Cameras =
        {
            new CameraAnalysis { CameraId = "gate", Modules = { "plates" } },
            new CameraAnalysis { CameraId = "yard" },
        },
    };

    public StreamOffsetJobTests()
    {
        _pool = new Tier2ModelPool([_plates], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0);
        _executor = new Tier2Executor(_pool, _recording, _ => new FakeDecoder { OnDecode = _onDecode }, null, () => _configuration, new Tier2Limits(), _time, NullLogger.Instance);
    }

    public void Dispose() => _pool.Dispose();

    [Fact]
    public async Task An_offset_job_reads_the_sub_then_the_widened_main_and_answers_their_offset_past_the_keyframes()
    {
        _recording.MainLagMs = 300;
        Tier2Job job = Job();
        job.ReadGrant = "grant-1";

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.InRange(reply.StreamOffset.OffsetMs, 280, 320);
        Assert.True(reply.StreamOffset.Score >= 0.5);
        Assert.Equal(50, reply.StreamOffset.ResolutionMs);
        Assert.Collection(
            _recording.Windows,
            sub =>
            {
                Assert.Equal(RecordedRole.Sub, sub.Role);
                Assert.Equal((T0, T0.AddSeconds(20)), (sub.From, sub.To));
                Assert.Equal("grant-1", sub.Grant);
            },
            main =>
            {
                Assert.Equal(RecordedRole.Main, main.Role);
                Assert.Equal((T0.AddSeconds(-3), T0.AddSeconds(23)), (main.From, main.To));
                Assert.Equal("grant-1", main.Grant);
            });
        Assert.Equal(0, _plates.Loads);
    }

    [Fact]
    public async Task A_window_where_nothing_moves_is_done_without_a_reading()
    {
        _recording.Still = true;

        Tier2Reply reply = await _executor.RunAsync(Job(), default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Equal(StreamOffsetJob.NoChange, reply.Reason);
        Assert.Null(reply.StreamOffset);
    }

    [Fact]
    public async Task A_sub_stream_that_is_not_recorded_is_no_footage_and_the_main_is_not_read()
    {
        _recording.NoSub = true;

        Tier2Reply reply = await _executor.RunAsync(Job(), default);

        Assert.Equal(Tier2States.NoFootage, reply.State);
        Assert.Equal("gone", reply.Reason);
        Assert.Single(_recording.Windows);
    }

    [Fact]
    public async Task An_offset_job_is_refused_for_a_camera_without_modules_a_mixed_job_or_a_long_window()
    {
        Tier2Job yard = Job();
        yard.CameraId = "yard";
        Assert.Equal(Tier2Reasons.ModuleOff, (await _executor.RunAsync(yard, default)).Reason);

        Tier2Job mixed = Job();
        mixed.Module = "plates";
        Assert.Equal(Tier2Reasons.Invalid, (await _executor.RunAsync(mixed, default)).Reason);

        Tier2Job core = Job();
        core.Klass = "detection";
        Assert.Equal(Tier2Reasons.Invalid, (await _executor.RunAsync(core, default)).Reason);

        Tier2Job longer = Job();
        longer.ToUnixMs = T0.AddSeconds(31).ToUnixTimeMilliseconds();
        Assert.Equal(Tier2Reasons.Invalid, (await _executor.RunAsync(longer, default)).Reason);

        Assert.Empty(_recording.Windows);
    }

    [Fact]
    public async Task A_stuck_offset_job_times_out_and_the_next_waits_until_its_work_really_ends()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _onDecode = _ =>
        {
            entered.Set();
            release.Wait();
        };

        Task<Tier2Reply> stuck = _executor.RunAsync(Job(), default);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        _time.Advance(new Tier2Limits().JobBound);
        Tier2Reply timedOut = await stuck.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((Tier2States.Failed, Tier2Reasons.Timeout), (timedOut.State, timedOut.Reason));

        _onDecode = null;
        Assert.Equal(Tier2Reasons.Busy, (await _executor.RunAsync(Job(), default)).Reason);

        release.Set();
        Tier2Reply next = await RetryUntilNotBusy();
        Assert.Equal(Tier2States.Done, next.State);
    }

    private async Task<Tier2Reply> RetryUntilNotBusy()
    {
        for (int i = 0; i < 200; i++)
        {
            Tier2Reply reply = await _executor.RunAsync(Job(), default);
            if (reply.Reason != Tier2Reasons.Busy)
            {
                return reply;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("The offset slot never came back.");
    }

    private static Tier2Job Job() => new()
    {
        JobId = "offset-1",
        Module = StreamOffsetJob.Module,
        CameraId = "gate",
        Klass = StreamOffsetJob.Klass,
        FromUnixMs = T0.ToUnixTimeMilliseconds(),
        ToUnixMs = T0.AddSeconds(20).ToUnixTimeMilliseconds(),
    };

    /// <summary>
    /// A camera's two recorded streams of one scene: sub at 10 fps, main at 25 fps showing each moment <see cref="MainLagMs"/> later.
    /// A frame's brightness is the unit's sequence number (the fake decoder fills its grey plane with it): bright bursts at made-up times.
    /// </summary>
    private sealed class Recording : IRecordedReader
    {
        private static readonly double[] Bursts = [700, 1900, 2600, 4100, 5300, 5800, 7400, 9100, 10_200, 11_900, 13_300, 14_000, 15_800, 17_200, 18_500];

        public List<RecordedWindow> Windows { get; } = [];

        public int MainLagMs { get; set; }

        public bool Still { get; set; }

        public bool NoSub { get; set; }

        public async IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, [EnumeratorCancellation] CancellationToken cancellation)
        {
            await Task.Yield();
            Windows.Add(window);
            bool sub = window.Role == RecordedRole.Sub;
            if (sub && NoSub)
            {
                yield return new RecordedPart(null, [], End: true, "gone", 0);
                yield break;
            }

            double frame = sub ? 100 : 40;
            int lag = sub ? 0 : MainLagMs;
            var units = new List<EncodedUnit>();
            int index = 0;
            for (double at = (window.From - T0).TotalMilliseconds; T0.AddMilliseconds(at) < window.To; at += frame, index++)
            {
                // A keyframe every second, each a quality jump of its own stream (+40), at times the other stream does not share.
                bool keyframe = index % (sub ? 10 : 25) == 0;
                double scene = at - lag;
                double brightness = (Still ? 100 : 50 + Bursts.Sum(b => 150 * Math.Exp(-Math.Pow((scene - b) / 150.0, 2)))) * 0.8 + (keyframe ? 40 : 0);
                units.Add(new EncodedUnit((ulong)Math.Clamp(brightness, 0, 255), T0.AddMilliseconds(at), keyframe, false, new byte[] { 0, 0, 1, 0x65 }));
            }

            var format = new StreamFormat(StreamFormat.H264, sub ? 640 : 1920, sub ? 360 : 1080, ReadOnlyMemory<byte>.Empty, [new byte[] { 0, 0, 1, 0x67 }]);
            yield return new RecordedPart(format, units, End: true, string.Empty, 0);
        }
    }
}
