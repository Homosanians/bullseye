using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Diagnostics;
using AiWire = Bullseye.Contracts.Ai;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost.SystemHealth;

public sealed class SampleBuilderTests
{
    private static readonly TimeSpan FiveSeconds = TimeSpan.FromSeconds(5);

    private static HostSnapshot Host(DiskCounters? disk = null, NetworkCounters? network = null, double? cpuMedia = 20, double? cpuSystem = 50) => new(
        new MemoryReading(UsedBytes: 1_000, CacheBytes: 500, TotalBytes: 4_000, SwapUsedBytes: 0, SwapTotalBytes: 1_000),
        Load1: 0.5,
        IoWait: 2,
        disk,
        network,
        new PressureReading(Cpu: 1, Io: 2, Memory: 3),
        cpuMedia,
        CpuControl: 3,
        cpuSystem);

    private static Wire.StreamStatus Stream(string camera, Wire.StreamRole role, long received, long written = 0, long slowDisk = 0, double? bitsPerSecond = null)
    {
        var stream = new Wire.StreamStatus
        {
            CameraId = camera,
            Role = role,
            FramesReceived = received,
            FramesWritten = written,
            FramesDroppedSlowDisk = slowDisk,
        };
        if (bitsPerSecond is double bits)
        {
            stream.BitsPerSecond = bits;
        }

        return stream;
    }

    private static Wire.StatusReply Media(long startedUnixMs, params Wire.StreamStatus[] streams)
    {
        var reply = new Wire.StatusReply { StartedUnixMs = startedUnixMs };
        reply.Streams.AddRange(streams);
        return reply;
    }

    private static AiWire.AiStatusReply Detection(params AiWire.CameraAnalysisStatus[] cameras)
    {
        var reply = new AiWire.AiStatusReply();
        reply.Cameras.AddRange(cameras);
        return reply;
    }

    private static AiWire.AiStatusReply Detection(string startId, params AiWire.CameraAnalysisStatus[] cameras)
    {
        AiWire.AiStatusReply reply = Detection(cameras);
        reply.StartId = startId;
        return reply;
    }

    private static AiWire.CameraAnalysisStatus Shed(string camera, long total, long hour = 1_800) =>
        new() { CameraId = camera, DecodedFps = 6, RateInForce = 5, ShedFramesHour = hour, ShedFramesTotal = total };

    [Fact]
    public void Skipped_frames_come_from_the_cumulative_counter_when_the_AI_host_reports_it()
    {
        var builder = new SampleBuilder();
        IReadOnlyDictionary<string, double?> first = builder.Build(Host(), media: null, Detection("run-1", Shed("gate", 100), Shed("yard", 40)), TimeSpan.Zero);

        // 5 s at 5 fps asks for 25 frames: gate shed 5 of them, yard none. The hourly figure is not used.
        IReadOnlyDictionary<string, double?> values = builder.Build(Host(), media: null, Detection("run-1", Shed("gate", 105), Shed("yard", 40)), FiveSeconds);

        Assert.Null(first[SeriesKey.Camera("gate", "skipped")]);
        Assert.Equal(20.0, values[SeriesKey.Camera("gate", "skipped")]);
        Assert.Equal(0.0, values[SeriesKey.Camera("yard", "skipped")]);
        Assert.Equal(60.0, values[SeriesKey.Skipped]);
    }

    private static AiWire.CameraAnalysisStatus Shadow(string camera, long early, long rescued) =>
        new() { CameraId = camera, DecodedFps = 6, RateInForce = 5, ShadowEarlyTotal = early, ShadowRescuedTotal = rescued };

    [Fact]
    public void The_shadow_confirm_counts_are_tracks_a_minute_per_camera_from_their_running_totals()
    {
        var builder = new SampleBuilder();
        IReadOnlyDictionary<string, double?> first = builder.Build(Host(), media: null, Detection("run-1", Shadow("gate", 10, 4)), TimeSpan.Zero);
        IReadOnlyDictionary<string, double?> values = builder.Build(Host(), media: null, Detection("run-1", Shadow("gate", 12, 5)), FiveSeconds);

        Assert.Null(first[SeriesKey.Camera("gate", "shadow_early")]);
        Assert.Null(first[SeriesKey.Camera("gate", "shadow_rescued")]);
        Assert.Equal(24.0, values[SeriesKey.Camera("gate", "shadow_early")]);
        Assert.Equal(12.0, values[SeriesKey.Camera("gate", "shadow_rescued")]);
    }

    [Fact]
    public void Shadow_counts_that_went_down_or_an_AI_host_that_started_again_give_no_figure()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(), media: null, Detection("run-1", Shadow("gate", 10, 4)), TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> lower = builder.Build(Host(), media: null, Detection("run-1", Shadow("gate", 3, 1)), FiveSeconds);
        IReadOnlyDictionary<string, double?> next = builder.Build(Host(), media: null, Detection("run-1", Shadow("gate", 4, 1)), FiveSeconds);
        IReadOnlyDictionary<string, double?> restarted = builder.Build(Host(), media: null, Detection("run-2", Shadow("gate", 50, 9)), FiveSeconds);
        IReadOnlyDictionary<string, double?> away = builder.Build(Host(), media: null, ai: null, FiveSeconds);

        Assert.Null(lower[SeriesKey.Camera("gate", "shadow_early")]);
        Assert.Null(lower[SeriesKey.Camera("gate", "shadow_rescued")]);
        Assert.Equal(12.0, next[SeriesKey.Camera("gate", "shadow_early")]);
        Assert.Equal(0.0, next[SeriesKey.Camera("gate", "shadow_rescued")]);
        Assert.Null(restarted[SeriesKey.Camera("gate", "shadow_early")]);
        Assert.Null(restarted[SeriesKey.Camera("gate", "shadow_rescued")]);
        Assert.False(away.ContainsKey(SeriesKey.Camera("gate", "shadow_early")) && away[SeriesKey.Camera("gate", "shadow_early")] is not null);
    }

    [Fact]
    public void A_skipped_counter_that_went_down_gives_no_figure_for_that_interval()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(), media: null, Detection("run-1", Shed("gate", 100)), TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> values = builder.Build(Host(), media: null, Detection("run-1", Shed("gate", 40)), FiveSeconds);
        IReadOnlyDictionary<string, double?> next = builder.Build(Host(), media: null, Detection("run-1", Shed("gate", 45)), FiveSeconds);

        Assert.Null(values[SeriesKey.Camera("gate", "skipped")]);
        Assert.Null(values[SeriesKey.Skipped]);
        Assert.Equal(20.0, next[SeriesKey.Camera("gate", "skipped")]);
    }

    [Fact]
    public void An_AI_host_that_started_again_gives_no_skipped_figure_even_past_its_old_total()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(), media: null, Detection("run-1", Shed("gate", 100)), TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> values = builder.Build(Host(), media: null, Detection("run-2", Shed("gate", 150)), FiveSeconds);

        Assert.Null(values[SeriesKey.Camera("gate", "skipped")]);
    }

    [Fact]
    public void Detection_cpu_is_the_AI_host_s_own_and_other_cpu_leaves_it_out()
    {
        var builder = new SampleBuilder();

        IReadOnlyDictionary<string, double?> values = builder.Build(Host(cpuMedia: 20, cpuSystem: 50), media: null, new AiWire.AiStatusReply { ProcessCpuPercent = 12 }, FiveSeconds);
        IReadOnlyDictionary<string, double?> skewed = builder.Build(Host(cpuMedia: 20, cpuSystem: 25), media: null, new AiWire.AiStatusReply { ProcessCpuPercent = 12 }, FiveSeconds);
        IReadOnlyDictionary<string, double?> unmeasured = builder.Build(Host(cpuMedia: 20, cpuSystem: 50), media: null, new AiWire.AiStatusReply(), FiveSeconds);

        Assert.Equal(12.0, values[SeriesKey.CpuDetection]);
        Assert.Equal(18.0, values[SeriesKey.CpuOther]);
        Assert.Equal(0.0, skewed[SeriesKey.CpuOther]);
        Assert.Null(unmeasured[SeriesKey.CpuDetection]);
        Assert.Equal(30.0, unmeasured[SeriesKey.CpuOther]);
    }

    [Fact]
    public void Rates_come_from_counters_between_two_samples()
    {
        var builder = new SampleBuilder();
        builder.Build(
            Host(new DiskCounters(ReadOps: 0, ReadSectors: 0, WriteOps: 0, WriteSectors: 0, IoMilliseconds: 0)),
            Media(1, Stream("gate", Wire.StreamRole.Main, received: 100, written: 100, slowDisk: 0)),
            ai: null,
            TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> values = builder.Build(
            Host(new DiskCounters(ReadOps: 0, ReadSectors: 0, WriteOps: 50, WriteSectors: 20_480, IoMilliseconds: 500)),
            Media(1, Stream("gate", Wire.StreamRole.Main, received: 225, written: 220, slowDisk: 5)),
            ai: null,
            FiveSeconds);

        Assert.Equal(25.0, values[SeriesKey.Camera("gate", "received")]);
        Assert.Equal(24.0, values[SeriesKey.Camera("gate", "written")]);
        Assert.Equal(60.0, values[SeriesKey.Camera("gate", "dropped")]);
        Assert.Equal(60.0, values[SeriesKey.Dropped]);
        Assert.Equal(20_480 * 512 / 5.0, values[SeriesKey.DiskWrite]);
        Assert.Equal(10.0, values[SeriesKey.DiskOps]);
        Assert.Equal(10.0, values[SeriesKey.DiskBusy]);
    }

    [Fact]
    public void A_counter_that_restarted_gives_no_rate_for_that_interval()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(), Media(1, Stream("gate", Wire.StreamRole.Main, received: 1_000, written: 1_000)), ai: null, TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> restarted = builder.Build(Host(), Media(1, Stream("gate", Wire.StreamRole.Main, received: 20, written: 20)), ai: null, FiveSeconds);
        IReadOnlyDictionary<string, double?> after = builder.Build(Host(), Media(1, Stream("gate", Wire.StreamRole.Main, received: 145, written: 145)), ai: null, FiveSeconds);

        Assert.Null(restarted[SeriesKey.Camera("gate", "received")]);
        Assert.Null(restarted[SeriesKey.Camera("gate", "written")]);
        Assert.Equal(25.0, after[SeriesKey.Camera("gate", "received")]);
    }

    [Fact]
    public void A_media_core_that_started_again_gives_no_rate_even_when_its_counters_passed_the_old_ones()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(), Media(1, Stream("gate", Wire.StreamRole.Main, received: 10, slowDisk: 2)), ai: null, TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> values = builder.Build(Host(), Media(2, Stream("gate", Wire.StreamRole.Main, received: 50, slowDisk: 3)), ai: null, FiveSeconds);

        Assert.Null(values[SeriesKey.Camera("gate", "received")]);
        Assert.Null(values[SeriesKey.Camera("gate", "dropped")]);
    }

    [Fact]
    public void A_camera_adds_its_streams()
    {
        var builder = new SampleBuilder();
        builder.Build(
            Host(),
            Media(1, Stream("gate", Wire.StreamRole.Main, received: 0), Stream("gate", Wire.StreamRole.Sub, received: 0)),
            ai: null,
            TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> values = builder.Build(
            Host(),
            Media(1, Stream("gate", Wire.StreamRole.Main, received: 125, bitsPerSecond: 4_000_000), Stream("gate", Wire.StreamRole.Sub, received: 50, bitsPerSecond: 500_000)),
            ai: null,
            FiveSeconds);

        Assert.Equal(35.0, values[SeriesKey.Camera("gate", "received")]);
        Assert.Equal(4_500_000.0, values[SeriesKey.Camera("gate", "in")]);
    }

    [Fact]
    public void Skipped_is_the_hourly_share_of_frames_asked_for()
    {
        var builder = new SampleBuilder();

        IReadOnlyDictionary<string, double?> values = builder.Build(
            Host(),
            media: null,
            Detection(new AiWire.CameraAnalysisStatus { CameraId = "gate", DecodedFps = 6, RateInForce = 5, ShedFramesHour = 1_800, InferenceMs = 90, DecodeMsPerFrame = 6 }),
            FiveSeconds);

        Assert.Equal(10.0, values[SeriesKey.Camera("gate", "skipped")]);
        Assert.Equal(6.0, values[SeriesKey.Camera("gate", "decoded")]);
        Assert.Equal(5.0, values[SeriesKey.Camera("gate", "analysed")]);
        Assert.Equal(30.0, values[SeriesKey.Skipped]);
        Assert.Equal(90.0, values[SeriesKey.Inference]);
        Assert.Equal(6.0, values[SeriesKey.Decode]);
    }

    [Fact]
    public void Without_detection_the_detector_figures_are_empty()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(), Media(1, Stream("gate", Wire.StreamRole.Main, received: 0)), ai: null, TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> values = builder.Build(Host(), Media(1, Stream("gate", Wire.StreamRole.Main, received: 125)), ai: null, FiveSeconds);

        Assert.Null(values[SeriesKey.Inference]);
        Assert.Null(values[SeriesKey.Decode]);
        Assert.Null(values[SeriesKey.Capacity]);
        Assert.Null(values[SeriesKey.Skipped]);
        Assert.Null(values[SeriesKey.CpuDetection]);
        Assert.Null(values[SeriesKey.Camera("gate", "decoded")]);
        Assert.Null(values[SeriesKey.Camera("gate", "analysed")]);
        Assert.Null(values[SeriesKey.Camera("gate", "skipped")]);
        Assert.Equal(25.0, values[SeriesKey.Camera("gate", "received")]);
    }

    [Fact]
    public void Io_accounting_counters_give_bytes_and_operations_a_second_and_no_busy_share()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(new DiskCounters(ReadOps: 0, ReadSectors: 0, WriteOps: 0, WriteSectors: 0, IoMilliseconds: null)), media: null, ai: null, TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> values = builder.Build(
            Host(new DiskCounters(ReadOps: 10, ReadSectors: 1_024, WriteOps: 40, WriteSectors: 20_480, IoMilliseconds: null)),
            media: null,
            ai: null,
            FiveSeconds);

        Assert.Equal(1_024 * 512 / 5.0, values[SeriesKey.DiskRead]);
        Assert.Equal(20_480 * 512 / 5.0, values[SeriesKey.DiskWrite]);
        Assert.Equal(10.0, values[SeriesKey.DiskOps]);
        Assert.Null(values[SeriesKey.DiskBusy]);
    }

    [Fact]
    public void A_missing_host_file_leaves_its_figure_empty()
    {
        var builder = new SampleBuilder();
        var nothing = new HostSnapshot(default, Load1: null, IoWait: null, Disk: null, Network: null, default, CpuMedia: null, CpuControl: null, CpuSystem: null);
        builder.Build(nothing, media: null, ai: null, TimeSpan.Zero);

        IReadOnlyDictionary<string, double?> values = builder.Build(nothing, media: null, ai: null, FiveSeconds);

        foreach (string key in new[]
        {
            SeriesKey.MemUsed, SeriesKey.MemCache, SeriesKey.Swap, SeriesKey.Load, SeriesKey.IoWait,
            SeriesKey.DiskRead, SeriesKey.DiskWrite, SeriesKey.DiskOps, SeriesKey.DiskBusy,
            SeriesKey.NetIn, SeriesKey.NetOut, SeriesKey.NetPackets, SeriesKey.NetErrors,
            SeriesKey.PressureCpu, SeriesKey.PressureIo, SeriesKey.PressureMemory,
            SeriesKey.CpuRecording, SeriesKey.CpuOther, SeriesKey.Dropped,
        })
        {
            Assert.True(values.ContainsKey(key), key);
            Assert.Null(values[key]);
        }
    }

    [Fact]
    public void Other_cpu_is_the_box_less_recording_and_never_below_zero()
    {
        var builder = new SampleBuilder();

        IReadOnlyDictionary<string, double?> values = builder.Build(Host(cpuMedia: 20, cpuSystem: 50), media: null, ai: null, FiveSeconds);
        IReadOnlyDictionary<string, double?> skewed = builder.Build(Host(cpuMedia: 30, cpuSystem: 25), media: null, ai: null, FiveSeconds);

        Assert.Equal(20.0, values[SeriesKey.CpuRecording]);
        Assert.Equal(30.0, values[SeriesKey.CpuOther]);
        Assert.Equal(0.0, skewed[SeriesKey.CpuOther]);
    }

    [Fact]
    public void A_source_that_was_away_gives_no_rate_on_its_return()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(), Media(1, Stream("gate", Wire.StreamRole.Main, received: 0)), ai: null, TimeSpan.Zero);
        builder.Build(Host(), media: null, ai: null, FiveSeconds);

        IReadOnlyDictionary<string, double?> back = builder.Build(Host(), Media(1, Stream("gate", Wire.StreamRole.Main, received: 375)), ai: null, FiveSeconds);

        Assert.Null(back[SeriesKey.Camera("gate", "received")]);
    }

    [Fact]
    public void A_camera_has_no_bitrate_unless_every_stream_reports_one()
    {
        var builder = new SampleBuilder();

        IReadOnlyDictionary<string, double?> values = builder.Build(
            Host(),
            Media(1, Stream("gate", Wire.StreamRole.Main, received: 0, bitsPerSecond: 4_000_000), Stream("gate", Wire.StreamRole.Sub, received: 0)),
            ai: null,
            FiveSeconds);

        Assert.Null(values[SeriesKey.Camera("gate", "in")]);
    }

    private static Wire.StatusReply Writes(long startedUnixMs, long writes, double seconds)
    {
        Wire.StatusReply reply = Media(startedUnixMs);
        reply.DiskWrites = writes;
        reply.DiskWriteSeconds = seconds;
        return reply;
    }

    [Fact]
    public void The_time_a_write_takes_is_the_growth_of_its_seconds_over_the_growth_of_the_writes()
    {
        var builder = new SampleBuilder();
        IReadOnlyDictionary<string, double?> first = builder.Build(Host(), Writes(1, 1_000, 2.0), ai: null, TimeSpan.Zero);

        // 50 writes took 0.6 s between the two samples: 12 ms each.
        IReadOnlyDictionary<string, double?> values = builder.Build(Host(), Writes(1, 1_050, 2.6), ai: null, FiveSeconds);

        Assert.Null(first[SeriesKey.DiskWriteTime]);
        Assert.Equal(12.0, values[SeriesKey.DiskWriteTime]!.Value, precision: 9);
    }

    [Fact]
    public void No_write_time_without_a_write_after_a_restart_or_while_the_media_core_is_away()
    {
        var builder = new SampleBuilder();
        builder.Build(Host(), Writes(1, 1_000, 2.0), ai: null, TimeSpan.Zero);

        // Nothing written: not a time of zero. A media core older than the totals reads the same.
        Assert.Null(builder.Build(Host(), Writes(1, 1_000, 2.0), ai: null, FiveSeconds)[SeriesKey.DiskWriteTime]);

        // Started again with totals below the old ones: nothing to compare with, never a negative time.
        Assert.Null(builder.Build(Host(), Writes(2, 10, 0.1), ai: null, FiveSeconds)[SeriesKey.DiskWriteTime]);
        Assert.Equal(10.0, builder.Build(Host(), Writes(2, 20, 0.2), ai: null, FiveSeconds)[SeriesKey.DiskWriteTime]!.Value, precision: 9);

        // Away, then back: the first reply after is compared with nothing.
        Assert.Null(builder.Build(Host(), media: null, ai: null, FiveSeconds)[SeriesKey.DiskWriteTime]);
        Assert.Null(builder.Build(Host(), Writes(2, 30, 0.3), ai: null, FiveSeconds)[SeriesKey.DiskWriteTime]);
    }

    [Fact]
    public void The_time_a_write_takes_keeps_its_worst_point_when_folded()
    {
        Assert.True(SeriesKey.FoldsToMax(SeriesKey.DiskWriteTime));
    }
}
