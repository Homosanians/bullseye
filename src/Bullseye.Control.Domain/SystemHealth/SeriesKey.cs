namespace Bullseye.Control.Domain.SystemHealth;

/// <summary>The names of the system figures kept in <see cref="MetricHistory"/>.</summary>
public static class SeriesKey
{
    public const string CpuRecording = "cpu.recording";
    public const string CpuDetection = "cpu.detection";
    public const string CpuOther = "cpu.other";
    public const string IoWait = "cpu.iowait";
    public const string Load = "load.1";
    public const string MemUsed = "mem.used";
    public const string MemCache = "mem.cache";
    public const string Swap = "mem.swap";
    public const string DiskWrite = "disk.write";
    public const string DiskRead = "disk.read";
    public const string DiskOps = "disk.ops";
    public const string DiskBusy = "disk.busy";

    /// <summary>The milliseconds one write of recorded footage took, on average, as the media core timed it.</summary>
    public const string DiskWriteTime = "disk.write_ms";
    public const string NetIn = "net.in";
    public const string NetOut = "net.out";
    public const string NetPackets = "net.packets";
    public const string NetErrors = "net.errors";
    public const string PressureCpu = "psi.cpu";
    public const string PressureIo = "psi.io";
    public const string PressureMemory = "psi.memory";
    public const string Inference = "detector.inference";
    public const string Decode = "detector.decode";
    public const string Capacity = "detector.capacity";
    public const string Skipped = "lost.skipped";
    public const string Dropped = "lost.dropped";

    /// <summary>One camera's figure: <c>in</c>, <c>received</c>, <c>written</c>, <c>dropped</c>, <c>decoded</c>, <c>analysed</c> or <c>skipped</c>.</summary>
    public static string Camera(string cameraId, string figure) => $"cam.{cameraId}.{figure}";

    /// <summary>Losses, pressure and the time a write takes fold to their worst point; every other figure to its mean.</summary>
    public static bool FoldsToMax(string key) =>
        key == DiskWriteTime
        || key.StartsWith("lost.", StringComparison.Ordinal)
        || key.StartsWith("psi.", StringComparison.Ordinal)
        || key.EndsWith(".dropped", StringComparison.Ordinal)
        || key.EndsWith(".skipped", StringComparison.Ordinal);
}
