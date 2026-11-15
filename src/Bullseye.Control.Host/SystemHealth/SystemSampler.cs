using System.Diagnostics.CodeAnalysis;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Diagnostics;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.SystemHealth;

/// <summary>
/// Every <see cref="Interval"/>, reads the host files, the media core's status and the AI host's status, turns them into one
/// point per series (<see cref="SampleBuilder"/>), adds it to the <see cref="MetricHistory"/> and keeps the facts for the system
/// page (<see cref="SystemFacts"/>). Each closed minute is appended to the <see cref="HistoryFile"/>, which is loaded at start and
/// compacted once a day. A media core or AI host that does not answer leaves its figures empty and is logged once per outage;
/// nothing a sample does stops the sampling. A removed camera's series are forgotten.
/// <para>The disk figures are of the device that holds the recordings (<see cref="ControlOptions.RecordingsDirectory"/>); where no
/// device of <c>/proc/diskstats</c> holds them (a ZFS dataset or an overlay in a container), of the container's own I/O accounting,
/// without a busy share.</para>
/// </summary>
public sealed class SystemSampler(
    MetricHistory history,
    HistoryFile file,
    SystemFacts facts,
    IMediaCore media,
    IAiHost ai,
    CameraStore cameras,
    CpuMeter cpu,
    ControlOptions options,
    TimeProvider time,
    ILogger<SystemSampler> log) : BackgroundService
{
    /// <summary>How often a sample is taken.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>How often the history file is compacted to <see cref="HistoryFile.Keep"/>.</summary>
    public static readonly TimeSpan CompactEvery = TimeSpan.FromDays(1);

    private const string CameraPrefix = "cam.";

    /// <summary>The container's own I/O (cgroup v2), read when the recordings sit on no device of <c>/proc/diskstats</c>.</summary>
    private const string IoStatFile = "/sys/fs/cgroup/io.stat";

    private readonly SampleBuilder _builder = new();
    private readonly MediaWindow _window = new();
    private HashSet<string> _cameras = new(StringComparer.Ordinal);
    private string? _device;
    private bool _containerIo;
    private string? _processor;
    private long[]? _cpuLine;
    private long? _mediaAsked;
    private long? _aiAsked;
    private long? _hostAsked;
    private long _lastCompact;
    private bool _mediaFailing;
    private bool _aiFailing;
    private bool _sampleFailing;
    private bool _keepFailing;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start: the load reads a week of minutes.
        await Task.Yield();
        Start();
        try
        {
            using var timer = new PeriodicTimer(Interval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await SampleOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            history.MinuteClosed -= Keep;
        }
    }

    /// <summary>
    /// Loads the kept minutes (before any sample, so they go in oldest first) without the series of cameras that are gone,
    /// compacts the file, and starts keeping each closed minute. The file never holds the minute open now: a minute is written
    /// only when a sample of a later minute closes it, so after a restart its newest record is before the current minute (unless
    /// the wall clock was stepped back), and no minute is loaded twice.
    /// </summary>
    internal void Start()
    {
        try
        {
            _processor = LoadReader.ParseProcessor(HostFiles.Read("/proc/cpuinfo"));
            _device = DiskReader.DeviceFor(options.RecordingsDirectory, HostFiles.Read("/proc/self/mountinfo"));
            if (_device is null && HostFiles.Read(IoStatFile) is not null)
            {
                _containerIo = true;
                SystemSamplerLog.ContainerDisk(log, options.RecordingsDirectory);
            }
            else if (_device is null)
            {
                SystemSamplerLog.NoDisk(log, options.RecordingsDirectory);
            }

            _cameras = CameraIds();
            int loaded = file.LoadInto(history, key => !TryCameraOf(key, out string? camera) || _cameras.Contains(camera));
            if (loaded > 0)
            {
                SystemSamplerLog.Loaded(log, loaded, options.DataDirectory);
            }

            Compact();
        }
        catch (Exception error)
        {
            SystemSamplerLog.SampleFailed(log, error.Message);
        }

        history.MinuteClosed += Keep;
    }

    /// <summary>One sample, and the daily compaction when it is due. Never throws but for <paramref name="cancellation"/>.</summary>
    internal async Task SampleOnceAsync(CancellationToken cancellation)
    {
        try
        {
            // Each source is stamped just before it is asked: its figures are of a moment between that stamp and the end of
            // the sample, so the time from the previous sample's stamp to the end of this one is the longest its totals can
            // have counted. A rate over it is never more than the true one, however late a reply or a host file read came.
            long mediaAsked = time.GetTimestamp();
            Wire.StatusReply? status = await ReadMediaAsync(cancellation).ConfigureAwait(false);
            long aiAsked = time.GetTimestamp();
            AiStatusReply? detection = await ReadAiAsync(cancellation).ConfigureAwait(false);
            long hostAsked = time.GetTimestamp();
            HostSnapshot host = ReadHost(status);

            long stamp = time.GetTimestamp();
            var elapsed = new SampleIntervals(Since(_hostAsked, stamp), Since(_mediaAsked, stamp), Since(_aiAsked, stamp));
            IReadOnlyDictionary<string, double?> values = _builder.Build(host, status, detection, elapsed);
            _mediaAsked = mediaAsked;
            _aiAsked = aiAsked;
            _hostAsked = hostAsked;

            HashSet<string> now = CameraIds();
            foreach (string removed in _cameras.Where(camera => !now.Contains(camera)).ToArray())
            {
                string prefix = $"{CameraPrefix}{removed}.";
                history.Forget(key => key.StartsWith(prefix, StringComparison.Ordinal));
            }

            _cameras = now;

            // The media core can list a camera for a pass after it was removed: its figures are left out, not brought back.
            var kept = new Dictionary<string, double?>(values.Count, StringComparer.Ordinal);
            foreach ((string key, double? value) in values)
            {
                if (!TryCameraOf(key, out string? camera) || now.Contains(camera))
                {
                    kept[key] = value;
                }
            }

            long unixMs = time.GetUtcNow().ToUnixTimeMilliseconds();
            history.Add(unixMs, kept);
            facts.Set(new SystemFactsReading(host, status, detection, _processor, ReadLinkBitsPerSecond(), unixMs, _window.Add(unixMs, status), stamp));
            if (time.GetElapsedTime(_lastCompact) >= CompactEvery)
            {
                Compact();
            }

            if (_sampleFailing)
            {
                _sampleFailing = false;
                SystemSamplerLog.SampleBack(log);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            if (!_sampleFailing)
            {
                _sampleFailing = true;
                SystemSamplerLog.SampleFailed(log, error.Message);
            }
        }
    }

    private async Task<Wire.StatusReply?> ReadMediaAsync(CancellationToken cancellation)
    {
        try
        {
            Wire.StatusReply status = await media.GetStatusAsync(cancellation).ConfigureAwait(false);
            if (_mediaFailing)
            {
                _mediaFailing = false;
                SystemSamplerLog.MediaBack(log);
            }

            return status;
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            if (!_mediaFailing)
            {
                _mediaFailing = true;
                SystemSamplerLog.MediaFailed(log, error.Message);
            }

            return null;
        }
    }

    /// <summary>The time from <paramref name="asked"/> to <paramref name="stamp"/>; zero on the first sample.</summary>
    private TimeSpan Since(long? asked, long stamp) => asked is long before ? time.GetElapsedTime(before, stamp) : TimeSpan.Zero;

    /// <summary>The AI host's status; null when detection is off or it is away (the client says so without throwing).</summary>
    private async Task<AiStatusReply?> ReadAiAsync(CancellationToken cancellation)
    {
        try
        {
            AiStatusReply? status = await ai.StatusAsync(cancellation).ConfigureAwait(false);
            if (_aiFailing)
            {
                _aiFailing = false;
                SystemSamplerLog.AiBack(log);
            }

            return status;
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            if (!_aiFailing)
            {
                _aiFailing = true;
                SystemSamplerLog.AiFailed(log, error.Message);
            }

            return null;
        }
    }

    private HostSnapshot ReadHost(Wire.StatusReply? status)
    {
        long[]? cpuLine = LoadReader.ReadCpuLine();
        double? ioWait = _cpuLine is long[] before && cpuLine is long[] after ? LoadReader.ParseIoWaitShare((before, after)) : null;
        _cpuLine = cpuLine;
        (double? control, double? system) = cpu.Read();
        return new HostSnapshot(
            MemoryReader.Read(),
            LoadReader.ParseLoad1(HostFiles.Read("/proc/loadavg")),
            ioWait,
            ReadDisk(),
            NetworkReader.Read(),
            PressureReader.Read(),
            status is { HasProcessCpuPercent: true } ? status.ProcessCpuPercent : null,
            control,
            system ?? (status is { HasSystemCpuPercent: true } ? status.SystemCpuPercent : null));
    }

    /// <summary>The recordings disk's counters: its <c>/proc/diskstats</c> line, else the container's <c>io.stat</c>, else none.</summary>
    private DiskCounters? ReadDisk() =>
        _device is string device ? DiskReader.Parse(HostFiles.Read("/proc/diskstats"), device)
        : _containerIo ? DiskReader.ParseIoStat(HostFiles.Read(IoStatFile))
        : null;

    /// <summary>The fastest link of the physical interfaces (those <see cref="NetworkReader.Read"/> counts); null where none says.</summary>
    private static long? ReadLinkBitsPerSecond()
    {
        const string Interfaces = "/sys/class/net";
        if (!Directory.Exists(Interfaces))
        {
            return null;
        }

        long? fastest = null;
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(Interfaces))
            {
                if (Directory.Exists(Path.Combine(directory, "device"))
                    && NetworkReader.ParseLinkBitsPerSecond(HostFiles.Read(Path.Combine(directory, "speed"))) is long speed)
                {
                    fastest = Math.Max(fastest ?? 0, speed);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return fastest;
    }

    private HashSet<string> CameraIds() => cameras.List().Select(camera => camera.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>The camera of a <c>cam.{id}.{figure}</c> key; false for a box key. A figure holds no dot, so the id may.</summary>
    private static bool TryCameraOf(string key, [NotNullWhen(true)] out string? camera)
    {
        int figure = key.LastIndexOf('.');
        if (key.StartsWith(CameraPrefix, StringComparison.Ordinal) && figure > CameraPrefix.Length)
        {
            camera = key[CameraPrefix.Length..figure];
            return true;
        }

        camera = null;
        return false;
    }

    private void Compact()
    {
        _lastCompact = time.GetTimestamp();
        try
        {
            file.Compact();
        }
        catch (Exception error)
        {
            SystemSamplerLog.CompactFailed(log, error.Message);
        }
    }

    /// <summary>Appends a closed minute to the file; a failure is logged once until a minute is kept again, never thrown into the sample.</summary>
    private void Keep(long unixMs, IReadOnlyDictionary<string, double?> values)
    {
        try
        {
            file.Append(unixMs, values);
            _keepFailing = false;
        }
        catch (Exception error)
        {
            if (!_keepFailing)
            {
                _keepFailing = true;
                SystemSamplerLog.KeepFailed(log, error.Message);
            }
        }
    }
}
