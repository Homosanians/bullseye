using System.Globalization;

namespace Bullseye.Ai.Host;

/// <summary>The GPU's busy fraction (0..1) and the memory the AI host holds on it; -1 for a figure the kernel does not give.</summary>
public readonly record struct GpuReading(double Busy, long MemoryBytes);

/// <summary>
/// GPU busy and GPU memory as displayed figures (D11), never a control input. Read from the DRM fdinfo of the AI host's own
/// render-node descriptors in <c>/proc/self/fdinfo/</c>: the busy fraction is the change of the busiest <c>drm-engine-*</c> over
/// the wall time since the last read, and the memory the sum of the <c>drm-memory-*</c> regions (<c>drm-resident-*</c> on newer
/// kernels). Where the kernel reports none
/// (another system, a driver without fdinfo, no device open yet) each figure is <see cref="Unavailable"/>, never a guess.
/// </summary>
/// <remarks>One instance for the process, read by whoever asks for the status; the reads are serialised.</remarks>
public sealed class GpuFigures
{
    public const double Unavailable = -1;

    private const string Proc = "/proc/self";

    private readonly Func<IReadOnlyList<string>?> _read;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private Dictionary<string, double>? _lastEngines;
    private long _lastAt;

    /// <param name="read">The fdinfo texts of the process's descriptors; null when there are none to read.</param>
    public GpuFigures(Func<IReadOnlyList<string>?> read, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(time);
        _read = read;
        _time = time;
    }

    /// <summary>The figures of this process, from its render-node descriptors; unavailable off Linux.</summary>
    public static GpuFigures ForThisProcess(TimeProvider time) => new(OperatingSystem.IsLinux() ? ReadRenderNodes : () => null, time);

    /// <summary>
    /// The figures now. The busy fraction needs an earlier read to measure against, so the first read gives it as
    /// <see cref="Unavailable"/>.
    /// </summary>
    public GpuReading Read()
    {
        // The read and its time together, so two status reads at once never pair one's figures with the other's time.
        lock (_gate)
        {
            DrmUsage? usage = Parse(_read() ?? []);
            long now = _time.GetTimestamp();
            double busy = Unavailable;
            if (usage is not null && _lastEngines is not null)
            {
                double wallNs = _time.GetElapsedTime(_lastAt, now).TotalMilliseconds * 1_000_000;
                if (wallNs > 0)
                {
                    double most = -1;
                    foreach ((string engine, double ns) in usage.EngineNs)
                    {
                        if (_lastEngines.TryGetValue(engine, out double before) && ns >= before)
                        {
                            most = Math.Max(most, (ns - before) / wallNs);
                        }
                    }

                    busy = most < 0 || !double.IsFinite(most) ? Unavailable : Math.Clamp(most, 0, 1);
                }
            }

            _lastEngines = usage?.EngineNs;
            _lastAt = now;
            return new GpuReading(busy, usage?.MemoryBytes ?? -1);
        }
    }

    /// <summary>
    /// The DRM usage in fdinfo texts: each client (<c>drm-client-id</c>) once, however many descriptors it is open on. Engine
    /// time is divided by the engine's units (<c>drm-engine-capacity-*</c>). Null when no text is a DRM client's.
    /// </summary>
    internal static DrmUsage? Parse(IEnumerable<string> fdinfos)
    {
        var clients = new HashSet<string>(StringComparer.Ordinal);
        var engines = new Dictionary<string, double>(StringComparer.Ordinal);
        long memory = 0;
        bool anyMemory = false;
        bool any = false;
        foreach (string text in fdinfos)
        {
            Dictionary<string, string> fields = Fields(text);
            if (!fields.ContainsKey("drm-driver"))
            {
                continue;
            }

            string client = fields.GetValueOrDefault("drm-client-id") ?? ("fd:" + clients.Count.ToString(CultureInfo.InvariantCulture));
            if (!clients.Add(fields.GetValueOrDefault("drm-pdev", string.Empty) + "/" + client))
            {
                continue;
            }

            any = true;

            // drm-memory-* is the older name; newer kernels print drm-resident-* (with drm-total-*) instead. One family per client,
            // so a region is never counted twice.
            string memoryKey = fields.Keys.Any(key => key.StartsWith("drm-memory-", StringComparison.Ordinal)) ? "drm-memory-" : "drm-resident-";
            foreach ((string key, string value) in fields)
            {
                if (key.StartsWith("drm-engine-", StringComparison.Ordinal) && !key.StartsWith("drm-engine-capacity-", StringComparison.Ordinal)
                    && Number(value, out double ns, out _))
                {
                    string engine = key["drm-engine-".Length..];
                    double units = fields.TryGetValue("drm-engine-capacity-" + engine, out string? capacity) && Number(capacity, out double c, out _) && c > 0 ? c : 1;
                    engines[engine] = engines.GetValueOrDefault(engine) + (ns / units);
                }
                else if (key.StartsWith(memoryKey, StringComparison.Ordinal) && Number(value, out double amount, out string unit))
                {
                    anyMemory = true;
                    memory += (long)(amount * unit switch
                    {
                        "KiB" => 1024,
                        "MiB" => 1024 * 1024,
                        "GiB" => 1024L * 1024 * 1024,
                        _ => 1,
                    });
                }
            }
        }

        return any ? new DrmUsage(engines, anyMemory ? memory : -1) : null;
    }

    private static Dictionary<string, string> Fields(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in text.Split('\n'))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                fields[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        return fields;
    }

    // "25662044495 ns", "2048 KiB", "2": the number and its unit, if any. "NaN" or "Infinity" is no number.
    private static bool Number(string value, out double number, out string unit)
    {
        int space = value.IndexOf(' ', StringComparison.Ordinal);
        unit = space < 0 ? string.Empty : value[(space + 1)..].Trim();
        return double.TryParse(space < 0 ? value : value[..space], NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }

    // The fdinfo of each descriptor open on a DRM render node (/dev/dri/renderD*). A descriptor closed between the listing and
    // the read is passed over.
    private static List<string>? ReadRenderNodes()
    {
        string fds = Path.Combine(Proc, "fd");
        if (!Directory.Exists(fds))
        {
            return null;
        }

        var texts = new List<string>();
        try
        {
            foreach (string fd in Directory.EnumerateFileSystemEntries(fds))
            {
                try
                {
                    if (new FileInfo(fd).LinkTarget is { } target && target.StartsWith("/dev/dri/renderD", StringComparison.Ordinal))
                    {
                        texts.Add(File.ReadAllText(Path.Combine(Proc, "fdinfo", Path.GetFileName(fd))));
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Closed since, or not ours to read.
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return texts;
    }

    internal sealed record DrmUsage(Dictionary<string, double> EngineNs, long MemoryBytes);
}
