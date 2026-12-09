using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics;

/// <summary>
/// Deletes old host log files by age, and only these exact names: in the logs directory a rotated
/// <c>&lt;source&gt;.N.jsonl</c> older than the days; in its <c>crash/</c> folder a <c>*.crash.json</c> older than the days
/// and every <c>*.dmp</c> but the newest. The live <c>&lt;source&gt;.jsonl</c>, every other name, every folder below
/// <c>crash/</c>, a <c>crash/</c> that is a link to somewhere else, and any file that is itself a link are never touched.
/// A file that cannot be deleted is skipped; a missing directory is nothing to do. If the logs directory itself is a link it
/// is followed, as the place the host was given, and the same exact-name scoping applies inside it.
/// </summary>
public static partial class HostLogPruner
{
    /// <summary>The folder of the logs directory the crash reports and dumps are written to.</summary>
    public const string CrashFolder = "crash";

    private const string CrashReportSuffix = ".crash.json";
    private const string DumpSuffix = ".dmp";

    /// <summary>
    /// Deletes the old files in <paramref name="logsDirectory"/> as of <paramref name="now"/>: a file goes when its last write
    /// is more than <paramref name="days"/> days before it. Returns the paths actually deleted.
    /// </summary>
    public static IReadOnlyList<string> Prune(string logsDirectory, DateTimeOffset now, int days)
    {
        ArgumentException.ThrowIfNullOrEmpty(logsDirectory);
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);

        var deleted = new List<string>();
        var logs = new DirectoryInfo(logsDirectory);
        if (!logs.Exists)
        {
            return deleted;
        }

        DateTime before = (now - TimeSpan.FromDays(days)).UtcDateTime;
        foreach (FileInfo file in Files(logs))
        {
            if (RotatedLog().IsMatch(file.Name) && file.LastWriteTimeUtc < before)
            {
                Delete(file, deleted);
            }
        }

        var crash = new DirectoryInfo(Path.Combine(logs.FullName, CrashFolder));
        if (!crash.Exists || IsLink(crash))
        {
            return deleted;
        }

        var dumps = new List<FileInfo>();
        foreach (FileInfo file in Files(crash))
        {
            if (Named(file, CrashReportSuffix))
            {
                if (file.LastWriteTimeUtc < before)
                {
                    Delete(file, deleted);
                }
            }
            else if (Named(file, DumpSuffix))
            {
                dumps.Add(file);
            }
        }

        // The newest dump stays whatever its age; of two written at the same time, the later name.
        foreach (FileInfo dump in dumps.OrderByDescending(file => file.LastWriteTimeUtc).ThenByDescending(file => file.Name, StringComparer.Ordinal).Skip(1))
        {
            Delete(dump, deleted);
        }

        return deleted;
    }

    /// <summary>The plain files directly in <paramref name="directory"/>, no links; none when it cannot be read.</summary>
    private static List<FileInfo> Files(DirectoryInfo directory)
    {
        try
        {
            return [.. directory.EnumerateFiles("*", SearchOption.TopDirectoryOnly).Where(file => !IsLink(file))];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>A name with something before <paramref name="suffix"/>, matched exactly (the file system's own patterns match longer extensions too).</summary>
    private static bool Named(FileInfo file, string suffix) =>
        file.Name.Length > suffix.Length && file.Name.EndsWith(suffix, StringComparison.Ordinal);

    private static bool IsLink(FileSystemInfo entry) =>
        entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.LinkTarget is not null;

    private static void Delete(FileInfo file, List<string> deleted)
    {
        try
        {
            file.Delete();
            deleted.Add(file.FullName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Locked or refused: left for the next run.
        }
    }

    [GeneratedRegex(@"^(control|media|ai|supervisor)\.[1-9][0-9]*\.jsonl\z", RegexOptions.CultureInvariant)]
    private static partial Regex RotatedLog();
}
