using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Diagnostics;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.SystemHealth;

/// <summary>
/// What the host files said at one sample. The I/O wait is already a share (from two <c>/proc/stat</c> readings); the disk and
/// network are running totals that <see cref="SampleBuilder"/> turns into rates. CPU figures are percent of the whole box:
/// the media core's own process, this control host's process, and the box. Any figure the host does not give is null.
/// </summary>
public readonly record struct HostSnapshot(
    MemoryReading Memory,
    double? Load1,
    double? IoWait,
    DiskCounters? Disk,
    NetworkCounters? Network,
    PressureReading Pressure,
    double? CpuMedia,
    double? CpuControl,
    double? CpuSystem);

/// <summary>
/// How long each source's running totals were counting since the previous sample: the host files, the media core's status and
/// the AI host's status. Each is the longest it can have been, from just before the previous sample asked that source to the end
/// of this sample, so a reply that came late (or a sample that ran over its five seconds, the next tick following at once) never
/// shows a whole stall's frames as if they came in a fraction of a second.
/// </summary>
public readonly record struct SampleIntervals(TimeSpan Host, TimeSpan Media, TimeSpan Ai);

/// <summary>
/// Turns one sample of the host, the media core and the AI host into one point per series (<see cref="SeriesKey"/>). It keeps
/// the previous running totals (disk, network, per stream the frames received, written and dropped, and per camera the frames
/// the AI host shed) to turn them into rates over <c>elapsed</c>. A total that went down (a restart), a media core or AI host
/// that started again, a source that was away for
/// the previous sample, or no time passed: no rate for that interval, never a negative or a spike. Not thread-safe: one
/// sampler calls it.
/// </summary>
internal sealed class SampleBuilder
{
    private const double SecondsAMinute = 60;
    private const double SecondsAnHour = 3600;

    private readonly Dictionary<(string Camera, Wire.StreamRole Role), StreamCounters> _streams = [];
    private DiskCounters? _disk;
    private NetworkCounters? _network;
    private long? _mediaStarted;

    // The media core's running totals of disk writes and their seconds, of the media core run in _mediaStarted.
    private (long Writes, double Seconds)? _diskWrites;

    // Per camera, the AI host's running total of frames shed, of the AI host run in _aiStarted.
    private Dictionary<string, long> _shedTotals = new(StringComparer.Ordinal);

    // The shadow confirm rule's running totals (tracks it would have confirmed sooner, tracks it would have added) at the last sample.
    private Dictionary<string, (long Early, long Rescued)> _shadowTotals = new(StringComparer.Ordinal);
    private string? _aiStarted;

    /// <summary>One sample, with one interval for all three sources (each read at the same moment).</summary>
    public IReadOnlyDictionary<string, double?> Build(HostSnapshot host, Wire.StatusReply? media, AiStatusReply? ai, TimeSpan elapsed) =>
        Build(host, media, ai, new SampleIntervals(elapsed, elapsed, elapsed));

    /// <summary>One sample, each source's running totals turned into rates over that source's own interval.</summary>
    public IReadOnlyDictionary<string, double?> Build(HostSnapshot host, Wire.StatusReply? media, AiStatusReply? ai, SampleIntervals elapsed)
    {
        var values = new Dictionary<string, double?>(StringComparer.Ordinal);
        AddHost(values, host, ai, elapsed.Host);
        string[] cameras = AddMedia(values, media, elapsed.Media);
        AddDetection(values, ai, cameras, elapsed.Ai);
        return values;
    }

    private void AddHost(Dictionary<string, double?> values, HostSnapshot host, AiStatusReply? ai, TimeSpan elapsed)
    {
        values[SeriesKey.CpuRecording] = host.CpuMedia;

        // The AI host's own process, as it reports it; an older one does not, and its share then stays in "other".
        double? detection = ai is { HasProcessCpuPercent: true } ? ai.ProcessCpuPercent : null;
        values[SeriesKey.CpuDetection] = detection;

        // The box and the processes are read over slightly different windows, so the difference is kept from going below zero.
        values[SeriesKey.CpuOther] = host.CpuSystem is double system && host.CpuMedia is double recording ? Math.Max(0, system - recording - (detection ?? 0)) : null;
        values[SeriesKey.IoWait] = host.IoWait;
        values[SeriesKey.Load] = host.Load1;
        values[SeriesKey.MemUsed] = host.Memory.UsedBytes;
        values[SeriesKey.MemCache] = host.Memory.CacheBytes;
        values[SeriesKey.Swap] = host.Memory.SwapUsedBytes;

        DiskRates? disk = _disk is DiskCounters diskBefore && host.Disk is DiskCounters diskAfter ? DiskReader.Rate(diskBefore, diskAfter, elapsed) : null;
        _disk = host.Disk;
        values[SeriesKey.DiskRead] = disk?.ReadBytesPerSecond;
        values[SeriesKey.DiskWrite] = disk?.WriteBytesPerSecond;
        values[SeriesKey.DiskOps] = disk?.OpsPerSecond;
        values[SeriesKey.DiskBusy] = disk?.BusyPercent;

        NetworkRates? network = _network is NetworkCounters networkBefore && host.Network is NetworkCounters networkAfter ? NetworkReader.Rate(networkBefore, networkAfter, elapsed) : null;
        _network = host.Network;
        values[SeriesKey.NetIn] = network?.InBitsPerSecond;
        values[SeriesKey.NetOut] = network?.OutBitsPerSecond;
        values[SeriesKey.NetPackets] = network?.PacketsPerSecond;

        // Errors and drops together, a minute.
        values[SeriesKey.NetErrors] = network is NetworkRates n ? (n.ErrorsAdded + n.DropsAdded) / elapsed.TotalSeconds * SecondsAMinute : null;

        values[SeriesKey.PressureCpu] = host.Pressure.Cpu;
        values[SeriesKey.PressureIo] = host.Pressure.Io;
        values[SeriesKey.PressureMemory] = host.Pressure.Memory;
    }

    /// <summary>Adds the per-camera recording figures and the box's dropped frames; returns the cameras the media core listed.</summary>
    private string[] AddMedia(Dictionary<string, double?> values, Wire.StatusReply? media, TimeSpan elapsed)
    {
        if (media is null)
        {
            // Away: the next reply has nothing to be compared with.
            _streams.Clear();
            _mediaStarted = null;
            values[SeriesKey.Dropped] = null;
            _diskWrites = null;
            values[SeriesKey.DiskWriteTime] = null;
            return [];
        }

        if (_mediaStarted != media.StartedUnixMs)
        {
            // Started again: its totals began from zero, even where they have already passed the old ones.
            _streams.Clear();
            _mediaStarted = media.StartedUnixMs;
            _diskWrites = null;
        }

        var seen = new Dictionary<(string Camera, Wire.StreamRole Role), StreamCounters>();
        var cameras = new Dictionary<string, CameraFigures>(StringComparer.Ordinal);
        foreach (Wire.StreamStatus stream in media.Streams)
        {
            var counters = new StreamCounters(
                stream.FramesReceived,
                stream.FramesWritten,
                stream.FramesDroppedSlowDisk + stream.FramesDroppedTooLarge + stream.FramesDroppedWriterStopped);
            seen[(stream.CameraId, stream.Role)] = counters;
            StreamRates? rates = _streams.TryGetValue((stream.CameraId, stream.Role), out StreamCounters before) ? Rate(before, counters, elapsed) : null;

            CameraFigures camera = cameras.GetValueOrDefault(stream.CameraId) ?? new CameraFigures();
            cameras[stream.CameraId] = camera;
            camera.Add(rates, stream.HasBitsPerSecond ? stream.BitsPerSecond : null);
        }

        _streams.Clear();
        foreach ((var key, StreamCounters counters) in seen)
        {
            _streams[key] = counters;
        }

        double dropped = 0;
        bool anyDropped = false;
        foreach ((string id, CameraFigures camera) in cameras)
        {
            values[SeriesKey.Camera(id, "in")] = camera.In;
            values[SeriesKey.Camera(id, "received")] = camera.Received;
            values[SeriesKey.Camera(id, "written")] = camera.Written;
            values[SeriesKey.Camera(id, "dropped")] = camera.Dropped;
            if (camera.Dropped is double d)
            {
                dropped += d;
                anyDropped = true;
            }
        }

        values[SeriesKey.Dropped] = anyDropped || cameras.Count == 0 ? dropped : null;
        values[SeriesKey.DiskWriteTime] = WriteMilliseconds(media);
        return [.. cameras.Keys];
    }

    /// <summary>
    /// The milliseconds a write to the recordings disk took over the interval, on average, its share of the segment flushes included.
    /// Null with no write in it (nothing recorded, or a media core older than the totals) or totals that went down.
    /// </summary>
    private double? WriteMilliseconds(Wire.StatusReply media)
    {
        (long Writes, double Seconds) now = (media.DiskWrites, media.DiskWriteSeconds);
        (long Writes, double Seconds)? before = _diskWrites;
        _diskWrites = now;
        if (before is not { } b)
        {
            return null;
        }

        long writes = now.Writes - b.Writes;
        double seconds = now.Seconds - b.Seconds;
        return writes > 0 && seconds >= 0 && double.IsFinite(seconds) ? seconds / writes * 1000 : null;
    }

    private void AddDetection(Dictionary<string, double?> values, AiStatusReply? ai, string[] recorded, TimeSpan elapsed)
    {
        foreach (string camera in recorded)
        {
            values[SeriesKey.Camera(camera, "decoded")] = null;
            values[SeriesKey.Camera(camera, "analysed")] = null;
            values[SeriesKey.Camera(camera, "skipped")] = null;
            values[SeriesKey.Camera(camera, SeriesKey.ShadowEarly)] = null;
            values[SeriesKey.Camera(camera, SeriesKey.ShadowRescued)] = null;
        }

        values[SeriesKey.Inference] = null;
        values[SeriesKey.Decode] = null;
        values[SeriesKey.Capacity] = null;
        values[SeriesKey.Skipped] = null;
        if (ai is null)
        {
            // Away: the next reply has nothing to be compared with.
            _shedTotals.Clear();
            _shadowTotals.Clear();
            _aiStarted = null;
            return;
        }

        if (_aiStarted != ai.StartId)
        {
            // Started again: its totals began from zero, even where they have already passed the old ones.
            _shedTotals.Clear();
            _shadowTotals.Clear();
            _aiStarted = ai.StartId;
        }

        var totals = new Dictionary<string, long>(StringComparer.Ordinal);
        var shadowTotals = new Dictionary<string, (long Early, long Rescued)>(StringComparer.Ordinal);
        double shedAMinute = 0;
        bool anyShed = false;
        foreach (CameraAnalysisStatus camera in ai.Cameras)
        {
            bool asked = camera.RateInForce > 0;
            values[SeriesKey.Camera(camera.CameraId, "decoded")] = camera.DecodedFps;
            values[SeriesKey.Camera(camera.CameraId, "analysed")] = asked ? Math.Min(camera.DecodedFps, camera.RateInForce) : null;

            (double? skipped, double? shed) = Shed(camera, asked, elapsed, totals);
            values[SeriesKey.Camera(camera.CameraId, "skipped")] = skipped;

            (double? early, double? rescued) = Shadow(camera, elapsed, shadowTotals);
            values[SeriesKey.Camera(camera.CameraId, SeriesKey.ShadowEarly)] = early;
            values[SeriesKey.Camera(camera.CameraId, SeriesKey.ShadowRescued)] = rescued;
            if (shed is double frames)
            {
                shedAMinute += frames;
                anyShed = true;
            }
        }

        _shedTotals = totals;
        _shadowTotals = shadowTotals;

        values[SeriesKey.Inference] = MeanOfMeasured(ai.Cameras.Select(camera => camera.InferenceMs));
        values[SeriesKey.Decode] = MeanOfMeasured(ai.Cameras.Select(camera => camera.DecodeMsPerFrame));

        // The estimate is how many cameras the box can analyse; 0 until the AI host works it out.
        values[SeriesKey.Capacity] = ai.CapacityEstimate > 0 ? ai.Cameras.Count(camera => camera.RateInForce > 0) * 100.0 / ai.CapacityEstimate : null;
        values[SeriesKey.Skipped] = anyShed || ai.Cameras.Count == 0 ? shedAMinute : null;
    }

    /// <summary>
    /// A camera's skipped frames: the share of the asked-for frames it skipped, and frames a minute. From the running total over the
    /// interval when the AI host reports one (none on its first sample, or when it went down: the camera started again); else
    /// from the last hour's count, as an AI host before the total reported it.
    /// </summary>
    private (double? Percent, double? AMinute) Shed(CameraAnalysisStatus camera, bool asked, TimeSpan elapsed, Dictionary<string, long> totals)
    {
        if (!camera.HasShedFramesTotal)
        {
            return (asked ? camera.ShedFramesHour / (camera.RateInForce * SecondsAnHour) * 100 : null, camera.ShedFramesHour / SecondsAMinute);
        }

        totals[camera.CameraId] = camera.ShedFramesTotal;
        if (elapsed <= TimeSpan.Zero || !_shedTotals.TryGetValue(camera.CameraId, out long before) || camera.ShedFramesTotal < before)
        {
            return (null, null);
        }

        double seconds = elapsed.TotalSeconds;
        long shed = camera.ShedFramesTotal - before;
        return (asked ? shed / (camera.RateInForce * seconds) * 100 : null, shed / seconds * SecondsAMinute);
    }

    /// <summary>
    /// A camera's shadow confirm counts as tracks a minute over the interval, from their running totals: none on the camera's first sample, or
    /// when a total went down (its analysis started again).
    /// </summary>
    private (double? Early, double? Rescued) Shadow(CameraAnalysisStatus camera, TimeSpan elapsed, Dictionary<string, (long Early, long Rescued)> totals)
    {
        (long Early, long Rescued) now = (camera.ShadowEarlyTotal, camera.ShadowRescuedTotal);
        totals[camera.CameraId] = now;
        if (elapsed <= TimeSpan.Zero || !_shadowTotals.TryGetValue(camera.CameraId, out (long Early, long Rescued) before)
            || now.Early < before.Early || now.Rescued < before.Rescued)
        {
            return (null, null);
        }

        double perMinute = SecondsAMinute / elapsed.TotalSeconds;
        return ((now.Early - before.Early) * perMinute, (now.Rescued - before.Rescued) * perMinute);
    }

    /// <summary>The mean of the figures above zero (a camera not measured yet reports 0); null when there is none.</summary>
    private static double? MeanOfMeasured(IEnumerable<double> figures)
    {
        double[] measured = figures.Where(figure => figure > 0).ToArray();
        return measured.Length == 0 ? null : measured.Average();
    }

    private static StreamRates? Rate(StreamCounters before, StreamCounters after, TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero || after.Received < before.Received || after.Written < before.Written || after.Dropped < before.Dropped)
        {
            return null;
        }

        double seconds = elapsed.TotalSeconds;
        return new StreamRates(
            (after.Received - before.Received) / seconds,
            (after.Written - before.Written) / seconds,
            (after.Dropped - before.Dropped) / seconds * SecondsAMinute);
    }

    private readonly record struct StreamCounters(long Received, long Written, long Dropped);

    /// <summary>Frames a second received and written, frames a minute dropped.</summary>
    private readonly record struct StreamRates(double Received, double Written, double DroppedAMinute);

    /// <summary>A camera's streams summed; a figure is null for the interval when any of its streams has none.</summary>
    private sealed class CameraFigures
    {
        private bool _whole = true;
        private bool _allBits = true;
        private double _bits;
        private double _received;
        private double _written;
        private double _dropped;

        public double? In => _allBits ? _bits : null;

        public double? Received => _whole ? _received : null;

        public double? Written => _whole ? _written : null;

        public double? Dropped => _whole ? _dropped : null;

        public void Add(StreamRates? rates, double? bitsPerSecond)
        {
            if (bitsPerSecond is double bits)
            {
                _bits += bits;
            }
            else
            {
                _allBits = false;
            }

            if (rates is not StreamRates r)
            {
                _whole = false;
                return;
            }

            _received += r.Received;
            _written += r.Written;
            _dropped += r.DroppedAMinute;
        }
    }
}
