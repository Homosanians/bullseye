using System.Diagnostics;
using System.Globalization;

namespace Bullseye.Tools.AiSpike;

/// <summary>Process and machine figures read from /proc and the Process class.</summary>
internal static class Sys
{
    public static double RssMb()
    {
        try
        {
            foreach (string line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
                {
                    return double.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture) / 1024.0;
                }
            }
        }
        catch (IOException)
        {
        }

        return Process.GetCurrentProcess().WorkingSet64 / 1048576.0;
    }

    public static TimeSpan CpuTime() => Process.GetCurrentProcess().TotalProcessorTime;

    /// <summary>Sum of the drm-memory-* figures of every DRM file this process holds open (KiB lines of fdinfo), in MB; null when there is none.</summary>
    public static double? DrmMemoryMb()
    {
        double kib = 0;
        bool any = false;
        try
        {
            foreach (string fd in Directory.EnumerateFiles("/proc/self/fdinfo"))
            {
                string[] lines;
                try
                {
                    lines = File.ReadAllLines(fd);
                }
                catch (IOException)
                {
                    continue;
                }

                if (!lines.Any(l => l.StartsWith("drm-driver:", StringComparison.Ordinal)))
                {
                    continue;
                }

                foreach (string l in lines.Where(l => l.StartsWith("drm-memory-", StringComparison.Ordinal) || l.StartsWith("drm-total-", StringComparison.Ordinal)))
                {
                    string[] p = l.Split(':', 2)[1].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length > 0 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    {
                        string unit = p.Length > 1 ? p[1] : "KiB";
                        kib += unit switch { "MiB" => v * 1024, "GiB" => v * 1048576, "B" => v / 1024, _ => v };
                        any = true;
                    }
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return any ? kib / 1024.0 : null;
    }

    public static string Percentiles(List<double> ms)
    {
        ms.Sort();
        double P(double q) => ms[Math.Min(ms.Count - 1, (int)(q * ms.Count))];
        return $"p50={P(0.50):0.0}ms p95={P(0.95):0.0}ms";
    }

    public static double Percentile(List<double> sorted, double q) => sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
}
