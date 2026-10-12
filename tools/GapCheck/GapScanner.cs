using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Tools.GapCheck;

/// <summary>A stretch of one stream's timeline with no recorded footage.</summary>
public sealed record Gap(string CameraId, StreamRole Stream, DateTimeOffset From, DateTimeOffset To)
{
    public TimeSpan Length => To - From;
}

/// <summary>
/// The result of scanning a recordings root. A truncated file is the normal trace of a
/// killed writer and is not a failure on its own; an unreadable file is.
/// </summary>
public sealed record GapReport(
    int Segments,
    IReadOnlyList<Gap> Gaps,
    IReadOnlyList<string> TruncatedFiles,
    IReadOnlyList<string> UnreadableFiles);

/// <summary>
/// Checks every stream under a recordings root for continuity: between consecutive
/// segment files, using the start time in each path, and between consecutive fragments
/// inside a file, using their decode times. A muxer must therefore start a new fragment
/// at every break in the timeline, so the break shows up as a jump in decode time.
/// </summary>
public static class GapScanner
{
    public static GapReport Scan(string root, TimeSpan tolerance)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);

        var gaps = new List<Gap>();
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
            DateTimeOffset? previousEnd = null;
            foreach ((SegmentId id, string file) in stream.OrderBy(segment => segment.Id.StartUtc))
            {
                string name = SegmentPath.For(id);
                FragmentScan scan;
                using (FileStream input = File.OpenRead(file))
                {
                    scan = FragmentReader.Read(input);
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

                if (previousEnd is { } end && id.StartUtc - end > tolerance)
                {
                    gaps.Add(new Gap(id.CameraId, id.Stream, end, id.StartUtc));
                }

                long first = track[0].BaseDecodeTime;
                for (int i = 1; i < track.Count; i++)
                {
                    long expected = track[i - 1].BaseDecodeTime + track[i - 1].Duration;
                    long actual = track[i].BaseDecodeTime;
                    if (ToTimeSpan(actual - expected, timescale) > tolerance)
                    {
                        gaps.Add(new Gap(
                            id.CameraId,
                            id.Stream,
                            id.StartUtc + ToTimeSpan(expected - first, timescale),
                            id.StartUtc + ToTimeSpan(actual - first, timescale)));
                    }
                }

                Fragment last = track[^1];
                previousEnd = id.StartUtc + ToTimeSpan(last.BaseDecodeTime + last.Duration - first, timescale);
            }
        }

        return new GapReport(readable, gaps, truncated, unreadable);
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
