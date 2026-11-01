using System.Globalization;

namespace Bullseye.Diagnostics;

/// <summary>How much of the last ten seconds some task waited for the CPU, for I/O and for memory, in percent; null where the kernel has no pressure files.</summary>
public readonly record struct PressureReading(double? Cpu, double? Io, double? Memory);

/// <summary>Pressure stall information (PSI): the container's own cgroup files first, the host's <c>/proc/pressure</c> otherwise.</summary>
public static class PressureReader
{
    private const string CgroupDirectory = "/sys/fs/cgroup";

    /// <summary>The <c>avg10</c> of the <c>some</c> line of a pressure file; null when there is no text, no such line or no figure.</summary>
    public static double? ParseSomeAvg10(string? text)
    {
        foreach (string line in (text ?? string.Empty).Split('\n'))
        {
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || parts[0] != "some")
            {
                continue;
            }

            foreach (string part in parts)
            {
                if (part.StartsWith("avg10=", StringComparison.Ordinal))
                {
                    return double.TryParse(part["avg10=".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) && value >= 0
                        ? value
                        : null;
                }
            }

            return null;
        }

        return null;
    }

    /// <summary>Reads the pressure of the CPU, I/O and memory; each is null where the kernel gives none.</summary>
    public static PressureReading Read() => new(ReadOne("cpu"), ReadOne("io"), ReadOne("memory"));

    private static double? ReadOne(string resource) =>
        ParseSomeAvg10(HostFiles.Read($"{CgroupDirectory}/{resource}.pressure"))
        ?? ParseSomeAvg10(HostFiles.Read($"/proc/pressure/{resource}"));
}
