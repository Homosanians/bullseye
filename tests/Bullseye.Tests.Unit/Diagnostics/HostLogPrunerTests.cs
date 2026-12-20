using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.ControlHost;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>
/// Old host log files go by age; the live files, every name that is not exactly a rotated log, a crash report or a dump, and
/// anything outside the logs directory or deeper than <c>crash/</c> are never deleted.
/// </summary>
public sealed class HostLogPrunerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private const int Days = 7;
    private static readonly string[] Sources = ["control", "media", "ai", "supervisor"];

    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-prune-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Logs => Path.Combine(_root, "logs");

    private string Crash => Path.Combine(Logs, "crash");

    public HostLogPrunerTests() => Directory.CreateDirectory(Logs);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Old_rotated_files_go()
    {
        string old = Aged(Path.Combine(Logs, "media.2.jsonl"), 8);
        string young = Aged(Path.Combine(Logs, "media.1.jsonl"), 6);

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.Equal([old], deleted);
    }

    [Fact]
    public void Every_source_rotates_away()
    {
        string[] paths = [.. Sources.Select(source => Aged(Path.Combine(Logs, source + ".12.jsonl"), 8))];

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.All(paths, path => Assert.False(File.Exists(path)));
        Assert.Equal(paths.Order(StringComparer.Ordinal), deleted.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_live_file_is_never_deleted()
    {
        string[] live = [.. Sources.Select(source => Aged(Path.Combine(Logs, source + ".jsonl"), 100))];

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, 1);

        Assert.All(live, path => Assert.True(File.Exists(path)));
        Assert.Empty(deleted);
    }

    [Fact]
    public void Files_that_do_not_match_are_never_deleted()
    {
        string[] kept =
        [
            Aged(Path.Combine(Logs, "notes.txt"), 100),
            Aged(Path.Combine(Logs, "media.jsonl.bak"), 100),
            Aged(Path.Combine(Logs, "camera.1.jsonl"), 100),
            Aged(Path.Combine(Logs, "media.1.jsonl.tmp"), 100),
            Aged(Path.Combine(Logs, "media.0.jsonl"), 100),
            Aged(Path.Combine(Logs, "media.01.jsonl"), 100),
            Aged(Path.Combine(Logs, "MEDIA.2.jsonl"), 100),
            Aged(Path.Combine(Logs, "x.media.2.jsonl"), 100),
            Aged(Path.Combine(Logs, "x.dmp"), 100),
            Aged(Path.Combine(Logs, "x.crash.json"), 100),
            Aged(Path.Combine(Crash, "media.2.jsonl"), 100),
            Aged(Path.Combine(Crash, "a.dmpx"), 100),
            Aged(Path.Combine(Crash, "a.crash.json.bak"), 100),
            Aged(Path.Combine(Crash, "a.crash.jsonx"), 100),
            Aged(Path.Combine(Crash, "sub", "old.crash.json"), 100),
            Aged(Path.Combine(Crash, "sub", "old.dmp"), 100),
            Aged(Path.Combine(Logs, "other", "media.2.jsonl"), 100),
        ];
        string folder = Path.Combine(Logs, "media.3.jsonl");
        Directory.CreateDirectory(folder);
        Directory.SetLastWriteTimeUtc(folder, (Now - TimeSpan.FromDays(100)).UtcDateTime);

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.All(kept, path => Assert.True(File.Exists(path), path));
        Assert.True(Directory.Exists(folder));
        Assert.Empty(deleted);
    }

    [Fact]
    public void Only_the_newest_dump_stays()
    {
        string oldest = Aged(Path.Combine(Crash, "media-1.dmp"), 3);
        string newest = Aged(Path.Combine(Crash, "media-2.dmp"), 1);
        string middle = Aged(Path.Combine(Crash, "ai-1.dmp"), 2);

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.True(File.Exists(newest));
        Assert.False(File.Exists(oldest));
        Assert.False(File.Exists(middle));
        Assert.Equal(new List<string> { middle, oldest }.Order(StringComparer.Ordinal), deleted.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Dumps_of_the_same_time_keep_exactly_one()
    {
        Aged(Path.Combine(Crash, "a.dmp"), 2);
        Aged(Path.Combine(Crash, "b.dmp"), 2);

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.Single(Directory.GetFiles(Crash));
        Assert.Single(deleted);
    }

    [Fact]
    public void Crash_reports_follow_the_days()
    {
        string old = Aged(Path.Combine(Crash, "media-20260601.crash.json"), 8);
        string young = Aged(Path.Combine(Crash, "media-20260610.crash.json"), 6);

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.Equal([old], deleted);
    }

    [Fact]
    public void A_file_from_the_future_is_kept()
    {
        string future = Aged(Path.Combine(Logs, "media.3.jsonl"), -30);
        string report = Aged(Path.Combine(Crash, "media.crash.json"), -30);

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.True(File.Exists(future));
        Assert.True(File.Exists(report));
        Assert.Empty(deleted);
    }

    [Fact]
    public void Pruning_twice_deletes_nothing_more()
    {
        Aged(Path.Combine(Logs, "media.2.jsonl"), 8);
        Aged(Path.Combine(Logs, "ai.1.jsonl"), 6);
        Aged(Path.Combine(Crash, "media.crash.json"), 8);
        Aged(Path.Combine(Crash, "a.dmp"), 3);
        Aged(Path.Combine(Crash, "b.dmp"), 1);

        IReadOnlyList<string> first = HostLogPruner.Prune(Logs, Now, Days);
        string[] left = Directory.GetFiles(Logs, "*", SearchOption.AllDirectories);
        IReadOnlyList<string> second = HostLogPruner.Prune(Logs, Now, Days);

        Assert.Equal(3, first.Count);
        Assert.Empty(second);
        Assert.Equal(left.Order(StringComparer.Ordinal), Directory.GetFiles(Logs, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_missing_directory_is_no_error()
    {
        Assert.Empty(HostLogPruner.Prune(Path.Combine(_root, "absent"), Now, Days));
    }

    [Fact]
    public void A_missing_crash_folder_is_no_error()
    {
        string old = Aged(Path.Combine(Logs, "media.2.jsonl"), 8);

        Assert.Equal([old], HostLogPruner.Prune(Logs, Now, Days));
    }

    [Fact]
    public void A_crash_folder_that_links_elsewhere_is_not_pruned()
    {
        string outside = Path.Combine(_root, "outside");
        string report = Aged(Path.Combine(outside, "media.crash.json"), 100);
        string first = Aged(Path.Combine(outside, "a.dmp"), 100);
        string second = Aged(Path.Combine(outside, "b.dmp"), 50);
        IdentityDeletionTests.Link(Crash, outside);

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.True(File.Exists(report));
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.Empty(deleted);
        Directory.Delete(Crash);
    }

    [Fact]
    public void A_file_that_cannot_be_deleted_is_skipped()
    {
        string locked = Aged(Path.Combine(Logs, "media.2.jsonl"), 8);
        string other = Aged(Path.Combine(Logs, "media.3.jsonl"), 8);

        IReadOnlyList<string> deleted;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            deleted = HostLogPruner.Prune(Logs, Now, Days);
        }

        Assert.False(File.Exists(other));
        Assert.Contains(other, deleted);
        if (OperatingSystem.IsWindows())
        {
            // Elsewhere an open file can be deleted; here the lock holds, and the file is skipped, not reported.
            Assert.True(File.Exists(locked));
            Assert.Equal([other], deleted);
        }
    }

    [LinkTimeFact]
    public void A_file_link_with_a_matching_name_is_never_deleted()
    {
        // The pruner reads a link's own time, so each link is itself backdated 100 days: then, without the link rule, the
        // rotated-log link and the crash-report link would be old enough to go, and the dump link would be an older dump than
        // y.dmp and go too. Each of the three fails on its own if the rule is lost.
        string outside = Path.Combine(_root, "outside");
        string[] targets =
        [
            Aged(Path.Combine(outside, "log.txt"), 100),
            Aged(Path.Combine(outside, "dump.bin"), 100),
            Aged(Path.Combine(outside, "report.txt"), 100),
        ];
        string[] links =
        [
            Path.Combine(Logs, "media.2.jsonl"),
            Path.Combine(Crash, "x.dmp"),
            Path.Combine(Crash, "x.crash.json"),
        ];
        Directory.CreateDirectory(Crash);
        for (int index = 0; index < links.Length; index++)
        {
            File.CreateSymbolicLink(links[index], targets[index]);
            LinkTimes.Backdate(links[index], (Now - TimeSpan.FromDays(100)).UtcDateTime);
            Assert.Equal((Now - TimeSpan.FromDays(100)).UtcDateTime, new FileInfo(links[index]).LastWriteTimeUtc);
        }

        string newer = Aged(Path.Combine(Crash, "y.dmp"), 1);

        IReadOnlyList<string> deleted = HostLogPruner.Prune(Logs, Now, Days);

        Assert.Empty(deleted);
        Assert.True(File.Exists(newer));
        Assert.All(links, link => Assert.NotNull(new FileInfo(link).LinkTarget));
        Assert.All(targets, target =>
        {
            Assert.Equal("{}\n", File.ReadAllText(target));
            Assert.Equal((Now - TimeSpan.FromDays(100)).UtcDateTime, File.GetLastWriteTimeUtc(target));
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void Days_out_of_range_change_nothing(int days)
    {
        Aged(Path.Combine(Logs, "media.2.jsonl"), 100);
        Aged(Path.Combine(Logs, "media.jsonl"), 100);
        Aged(Path.Combine(Crash, "a.crash.json"), 100);
        Aged(Path.Combine(Crash, "a.dmp"), 100);
        Aged(Path.Combine(Crash, "b.dmp"), 1);
        string[] before = Directory.GetFiles(Logs, "*", SearchOption.AllDirectories);

        IReadOnlyList<string>? deleted = null;
        Exception? refused = Record.Exception(() => deleted = HostLogPruner.Prune(Logs, Now, days));

        Assert.True(refused is ArgumentOutOfRangeException || deleted is { Count: 0 }, refused?.ToString() ?? $"{deleted?.Count} deleted");
        Assert.Equal(before.Order(StringComparer.Ordinal), Directory.GetFiles(Logs, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Days_below_one_are_refused()
    {
        Aged(Path.Combine(Logs, "media.2.jsonl"), 8);

        Assert.Throws<ArgumentOutOfRangeException>(() => HostLogPruner.Prune(Logs, Now, 0));
        Assert.True(File.Exists(Path.Combine(Logs, "media.2.jsonl")));
    }

    /// <summary>Writes a file <paramref name="days"/> days before <see cref="Now"/>; a negative age is in the future.</summary>
    private static string Aged(string path, int days)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}\n");
        File.SetLastWriteTimeUtc(path, (Now - TimeSpan.FromDays(days)).UtcDateTime);
        return path;
    }
}

/// <summary>A test that needs a file link whose own last write time can be set in the past.</summary>
internal sealed class LinkTimeFactAttribute : FactAttribute
{
    public LinkTimeFactAttribute()
    {
        Skip = LinkTimes.SkipReason;
    }
}

/// <summary>Sets a link's own last write time, not its target's; probed once, so a system that cannot is a skip, not a pass.</summary>
internal static class LinkTimes
{
    private static readonly Lazy<string?> Reason = new(Probe);

    public static string? SkipReason => Reason.Value;

    /// <summary>
    /// On Windows through <see cref="File.SetLastWriteTimeUtc"/>, which the probe checks lands on the link; elsewhere through
    /// <c>touch -h</c>, which sets the link itself (the runtime's own setter follows a link there).
    /// </summary>
    public static void Backdate(string link, DateTime utc)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetLastWriteTimeUtc(link, utc);
            return;
        }

        var start = new System.Diagnostics.ProcessStartInfo("touch")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-h");
        start.ArgumentList.Add("-d");
        start.ArgumentList.Add("@" + new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(link);
        using var touch = System.Diagnostics.Process.Start(start)!;
        touch.WaitForExit();
        if (touch.ExitCode != 0)
        {
            throw new IOException("touch -h failed: " + touch.StandardError.ReadToEnd());
        }
    }

    private static string? Probe()
    {
        if (Storage.Links.FileLinkSkipReason is { } noLink)
        {
            return noLink;
        }

        string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-linktime-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var targetTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var linkTime = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string target = Path.Combine(directory, "target");
            string link = Path.Combine(directory, "link");
            File.WriteAllText(target, "x");
            File.SetLastWriteTimeUtc(target, targetTime);
            File.CreateSymbolicLink(link, target);
            Backdate(link, linkTime);
            return new FileInfo(link).LastWriteTimeUtc == linkTime && File.GetLastWriteTimeUtc(target) == targetTime
                ? null
                : "A link's own last write time cannot be set here apart from its target's, so a link would never look old.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            return "A link's own last write time cannot be set here (" + error.GetType().Name + ").";
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
