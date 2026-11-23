using System.Globalization;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// How much memory this box has for the Intelligence page's note (1d Q13): the smaller of the container's limit from its cgroup
/// (<c>memory.max</c>) and the machine's <c>MemTotal</c> from <c>/proc/meminfo</c>, or the one that can be read. Inside a container
/// <c>/proc/meminfo</c> shows the host's memory, so without a limit the figure is approximate. Null where neither can be read (not Linux).
/// </summary>
public sealed class BoxMemory(Func<long?> bytes)
{
    /// <summary>
    /// The plan's constant (Q13), not a setting: detection needs an Analysis-tier box, about 6 GiB. Below it the page says so; nothing is
    /// blocked.
    /// </summary>
    public const long AnalysisTierBytes = 6L * 1024 * 1024 * 1024;

    private const long Megabyte = 1024 * 1024;

    /// <summary>The box's memory in bytes; null when it cannot be told.</summary>
    public long? Bytes() => bytes();

    /// <summary>The note for a box under the Analysis tier; null for one at or above it, or when its memory cannot be told.</summary>
    public string? Note() => Bytes() is { } total && total < AnalysisTierBytes
        ? string.Create(CultureInfo.InvariantCulture, $"Detection needs an Analysis-tier server (about {AnalysisTierBytes / Megabyte} MB of memory; this one has {total / Megabyte})")
        : null;

    /// <summary>This machine's memory, read as the class says.</summary>
    public static long? Read() => FromTexts(ReadText("/sys/fs/cgroup/memory.max"), ReadText("/proc/meminfo"));

    /// <summary>
    /// From the texts of <c>memory.max</c> and <c>/proc/meminfo</c>, either of which may be missing: the smaller of the two, since a
    /// container's limit set above the machine's memory gives no more of it.
    /// </summary>
    public static long? FromTexts(string? cgroupMax, string? meminfo) =>
        (ParseCgroupMax(cgroupMax), ParseMemTotal(meminfo)) switch
        {
            ({ } limit, { } total) => Math.Min(limit, total),
            (var limit, var total) => limit ?? total,
        };

    /// <summary>A cgroup v2 <c>memory.max</c>: a number of bytes, or <c>max</c> for none (null).</summary>
    public static long? ParseCgroupMax(string? text) =>
        text is not null && long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long limit) && limit > 0 ? limit : null;

    /// <summary>The <c>MemTotal:</c> line of <c>/proc/meminfo</c>, in kB there, in bytes here.</summary>
    public static long? ParseMemTotal(string? text)
    {
        foreach (string line in (text ?? string.Empty).Split('\n'))
        {
            if (!line.StartsWith("MemTotal:", StringComparison.Ordinal))
            {
                continue;
            }

            string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length >= 2 && long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long kilobytes) ? kilobytes * 1024 : null;
        }

        return null;
    }

    private static string? ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
