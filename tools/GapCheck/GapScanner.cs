using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Tools.GapCheck;

/// <summary>A stretch of one stream's timeline with no recorded footage.</summary>
public sealed record Gap(string CameraId, StreamRole Stream, DateTimeOffset From, DateTimeOffset To)
{
    public TimeSpan Length => To - From;
}

/// <summary>A stretch of one stream's timeline that was recorded twice, or where time stepped backward.</summary>
public sealed record Overlap(string CameraId, StreamRole Stream, DateTimeOffset From, DateTimeOffset To)
{
    public TimeSpan Length => To - From;
}

/// <summary>The first recorded instant and the last one of a stream.</summary>
public sealed record Coverage(string CameraId, StreamRole Stream, DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// The result of scanning a recordings root. A truncated file is the normal trace of a
/// killed writer, and of the file still being written; it is not a failure on its own.
/// Gaps, overlaps and unreadable files are.
/// </summary>
public sealed record GapReport(
    int Segments,
    IReadOnlyList<Gap> Gaps,
    IReadOnlyList<Overlap> Overlaps,
    IReadOnlyList<Coverage> Coverage,
    IReadOnlyList<string> TruncatedFiles,
    IReadOnlyList<string> UnreadableFiles)
{
    public bool IsClean => Gaps.Count == 0 && Overlaps.Count == 0 && UnreadableFiles.Count == 0;
}

/// <summary>
/// Checks every stream under a recordings root for continuity: between consecutive
/// segment files, using the start time in each path, and between consecutive fragments
/// inside a file, using their decode times. A muxer must therefore start a new fragment
/// at every break in the timeline, name each file by the timeline time of its first
/// fragment, and keep video as the lowest-numbered track. Only <c>*.mp4</c> files are read: a file
/// store names a segment <c>.mp4.part</c> until its header is on disk; the store itself renames or removes
/// what a crash leaves under that name when the host next starts.
/// </summary>
public static class GapScanner
{
    /// <param name="root">The recordings root.</param>
    /// <param name="tolerance">Differences up to this are ignored.</param>
    /// <param name="expectedFrom">When given, a stream that starts later than this has a gap at its start.</param>
    /// <param name="expectedTo">When given, a stream that ends earlier than this has a gap at its end.</param>
    public static GapReport Scan(
        string root,
        TimeSpan tolerance,
        DateTimeOffset? expectedFrom = null,
        DateTimeOffset? expectedTo = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);

        var gaps = new List<Gap>();
        var overlaps = new List<Overlap>();
        var coverage = new List<Coverage>();
        var truncated = new List<string>();
        var unreadable = new List<string>();
        var segments = new List<(SegmentId Id, string File)>();

        foreach (string file in Directory.EnumerateFiles(root, "*.mp4", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (SegmentPath.TryParse(relative, out SegmentId id))
            {
                segments.Add((id, file));
            }
            else
            {
                unreadable.Add(relative);
            }
        }

        int readable = 0;
        var streams = segments
            .GroupBy(segment => (segment.Id.CameraId, segment.Id.Stream))
            .OrderBy(group => group.Key.CameraId, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Stream);

        foreach (var stream in streams)
        {
            (string camera, StreamRole role) = stream.Key;
            DateTimeOffset? firstStart = null;
            DateTimeOffset? latestEnd = null;

            foreach ((SegmentId id, string file) in stream.OrderBy(segment => segment.Id.StartUtc))
            {
                string name = SegmentPath.For(id);
                FragmentScan scan;
                try
                {
                    // The recorder holds the newest file open for writing; sharing everything lets the scan read it anyway.
                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    scan = FragmentReader.Read(input);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Retention or a rotating writer can delete or lock a file while the scan runs.
                    unreadable.Add(name);
                    continue;
                }

                if (scan.Fragments.Count == 0)
                {
                    // A writer killed before its first fragment was complete leaves a header and
                    // nothing else. Anything without even a header is not a recording.
                    (scan.Timescales.Count > 0 ? truncated : unreadable).Add(name);
                    continue;
                }

                if (!TrySelectTrack(scan, out List<Fragment> track, out uint timescale))
                {
                    unreadable.Add(name);
                    continue;
                }

                readable++;
                if (scan.Truncated)
                {
                    truncated.Add(name);
                }

                firstStart ??= id.StartUtc;
                if (latestEnd is { } end)
                {
                    if (id.StartUtc - end > tolerance)
                    {
                        gaps.Add(new Gap(camera, role, end, id.StartUtc));
                    }
                    else if (end - id.StartUtc > tolerance)
                    {
                        overlaps.Add(new Overlap(camera, role, id.StartUtc, end));
                    }
                }

                long first = track[0].BaseDecodeTime;
                for (int i = 1; i < track.Count; i++)
                {
                    long expected = track[i - 1].BaseDecodeTime + track[i - 1].Duration;
                    long actual = track[i].BaseDecodeTime;
                    TimeSpan step = ToTimeSpan(actual - expected, timescale);
                    if (step > tolerance)
                    {
                        gaps.Add(new Gap(
                            camera,
                            role,
                            id.StartUtc + ToTimeSpan(expected - first, timescale),
                            id.StartUtc + ToTimeSpan(actual - first, timescale)));
                    }
                    else if (-step > tolerance)
                    {
                        overlaps.Add(new Overlap(
                            camera,
                            role,
                            id.StartUtc + ToTimeSpan(actual - first, timescale),
                            id.StartUtc + ToTimeSpan(expected - first, timescale)));
                    }
                }

                Fragment last = track[^1];
                DateTimeOffset thisEnd = id.StartUtc + ToTimeSpan(last.BaseDecodeTime + last.Duration - first, timescale);
                if (latestEnd is null || thisEnd > latestEnd)
                {
                    latestEnd = thisEnd;
                }
            }

            if (firstStart is { } from && latestEnd is { } to)
            {
                coverage.Add(new Coverage(camera, role, from, to));
                if (expectedFrom is { } wantedFrom && from - wantedFrom > tolerance)
                {
                    gaps.Add(new Gap(camera, role, wantedFrom, from));
                }

                if (expectedTo is { } wantedTo && wantedTo - to > tolerance)
                {
                    gaps.Add(new Gap(camera, role, to, wantedTo));
                }
            }
        }

        return new GapReport(readable, gaps, overlaps, coverage, truncated, unreadable);
    }

    /// <summary>Continuity is judged on the lowest-numbered track, which is the video track.</summary>
    private static bool TrySelectTrack(FragmentScan scan, out List<Fragment> track, out uint timescale)
    {
        track = [];
        uint trackId = scan.Fragments.Min(fragment => fragment.TrackId);
        if (!scan.Timescales.TryGetValue(trackId, out timescale) || timescale == 0)
        {
            return false;
        }

        track = [.. scan.Fragments.Where(fragment => fragment.TrackId == trackId)];
        return true;
    }

    private static TimeSpan ToTimeSpan(long ticks, uint timescale) => TimeSpan.FromSeconds((double)ticks / timescale);
}
