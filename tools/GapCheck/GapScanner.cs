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

/// <summary>
/// One sample, usually a frame, that lasts much longer than the stream's typical one: the
/// trace of a camera or an encoder that froze and then went on. The recorder keeps such a
/// frame as one stretched sample, so it is not a gap in the timeline.
/// </summary>
public sealed record Stall(
    string CameraId,
    StreamRole Stream,
    DateTimeOffset Start,
    TimeSpan Length,
    TimeSpan TypicalInterval);

/// <summary>A stream whose stall detection reached a bound on what it remembers, so its stalls may be incomplete.</summary>
public sealed record StallLimit(string CameraId, StreamRole Stream);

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
    /// <summary>
    /// Samples much longer than their stream's typical one. Not a recording fault by themselves,
    /// so they do not affect <see cref="IsClean"/>.
    /// </summary>
    public IReadOnlyList<Stall> Stalls { get; init; } = [];

    /// <summary>The streams whose stall detection reached a bound; see <see cref="GapScanner"/>.</summary>
    public IReadOnlyList<StallLimit> StallLimits { get; init; } = [];

    /// <summary>The last line gapcheck prints. The stalls count comes last so that readers of the older line still parse it.</summary>
    public string Summary() => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"{Segments} segments, {Gaps.Count} gaps, {Overlaps.Count} overlaps, {TruncatedFiles.Count} truncated, {UnreadableFiles.Count} unreadable, {Stalls.Count} stalls");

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
/// <para>
/// Stalls are found separately from gaps. Per stream, the typical interval is the median sample
/// duration over every scanned segment; a sample longer than the larger of the stall factor times that
/// interval and the stall floor is a stall. The reader reports only the longest sample of each
/// fragment, so at most one stall is found per fragment. A stream whose rate changes for good must not
/// report every frame after the change: when three consecutive fragments have a median sample that is
/// itself long, of similar length (within a factor of two of the one before), the first two are reported and
/// the third makes that median the new typical interval. A long sample among short ones is a freeze and is
/// reported every time, however often it repeats. When a fragment's median is back within twice the stream's
/// overall typical interval, the pace returns to that. Memory per stream does not grow with its length: see
/// <c>StreamSamples</c>.
/// </para>
/// </summary>
public static class GapScanner
{
    /// <param name="root">The recordings root.</param>
    /// <param name="tolerance">Differences up to this are ignored.</param>
    /// <param name="expectedFrom">When given, a stream that starts later than this has a gap at its start.</param>
    /// <param name="expectedTo">When given, a stream that ends earlier than this has a gap at its end.</param>
    /// <param name="stallFactor">A sample is a stall when it lasts more than this many times the stream's typical interval (at least 1).</param>
    /// <param name="stallFloor">...and also more than this; null means 250 ms.</param>
    /// <param name="includeCamera">When given, only the cameras it answers true for are scanned: other cameras' footage under the same root is left out.</param>
    public static GapReport Scan(
        string root,
        TimeSpan tolerance,
        DateTimeOffset? expectedFrom = null,
        DateTimeOffset? expectedTo = null,
        double stallFactor = GapCheckOptions.DefaultStallFactor,
        TimeSpan? stallFloor = null,
        int maxStallBuckets = GapCheckOptions.DefaultMaxStallBuckets,
        int maxStallEvents = GapCheckOptions.DefaultMaxStallEvents,
        Func<string, bool>? includeCamera = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        if (!double.IsFinite(stallFactor) || stallFactor < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stallFactor), stallFactor, "The stall factor must be a finite number of at least 1.");
        }

        TimeSpan floor = stallFloor ?? GapCheckOptions.DefaultStallFloor;
        ArgumentOutOfRangeException.ThrowIfLessThan(floor, TimeSpan.Zero, nameof(stallFloor));

        var gaps = new List<Gap>();
        var overlaps = new List<Overlap>();
        var coverage = new List<Coverage>();
        var stalls = new List<Stall>();
        var stallLimits = new List<StallLimit>();
        var truncated = new List<string>();
        var unreadable = new List<string>();
        var segments = new List<(SegmentId Id, string File)>();

        foreach (string file in Directory.EnumerateFiles(root, "*.mp4", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (SegmentPath.TryParse(relative, out SegmentId id))
            {
                if (includeCamera is null || includeCamera(id.CameraId))
                {
                    segments.Add((id, file));
                }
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
            var samples = new StreamSamples(stallFactor, floor.TotalSeconds, maxStallBuckets, maxStallEvents);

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
                CollectSamples(scan, track, id.StartUtc, timescale, samples);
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

            FindStalls(camera, role, samples, stalls);
            if (samples.Truncated)
            {
                stallLimits.Add(new StallLimit(camera, role));
            }
        }

        return new GapReport(readable, gaps, overlaps, coverage, truncated, unreadable) { Stalls = stalls, StallLimits = stallLimits };
    }

    private static void CollectSamples(
        FragmentScan scan,
        List<Fragment> track,
        DateTimeOffset segmentStart,
        uint timescale,
        StreamSamples samples)
    {
        uint trackId = track[0].TrackId;
        List<FragmentSampleStats> stats = [.. scan.SampleStats.Where(item => item.TrackId == trackId)];
        if (stats.Count != track.Count)
        {
            return;
        }

        long first = track[0].BaseDecodeTime;
        foreach (FragmentSampleStats item in stats)
        {
            samples.Add(
                segmentStart + ToTimeSpan(item.LongestStart - first, timescale),
                (double)item.LongestDuration / timescale,
                [.. item.DurationCounts.Select(entry => ((double)entry.Duration / timescale, entry.Count))]);
        }
    }

    private static void FindStalls(string camera, StreamRole role, StreamSamples samples, List<Stall> stalls)
    {
        double global = samples.Typical();
        if (global <= 0)
        {
            return;
        }

        double typical = global;
        double previousMedian = 0;
        int previousIndex = -2;
        int run = 0;
        foreach (SampleEvent item in samples.Events)
        {
            if (item.Median <= 2 * global)
            {
                // The camera is back at its usual pace.
                typical = global;
            }

            double threshold = Math.Max(samples.Factor * typical, samples.Floor);
            if (item.Longest <= threshold)
            {
                run = 0;
                previousIndex = -2;
                continue;
            }

            // A long sample in a fragment whose median sample is long too is a slower pace; a long sample among
            // short ones is a freeze, and a freeze is always reported, however often it repeats.
            if (item.Median > threshold)
            {
                bool continues = run > 0 && item.Index == previousIndex + 1 && item.Median <= previousMedian * 2 && item.Median >= previousMedian / 2;
                run = continues ? run + 1 : 1;
                previousMedian = item.Median;
                previousIndex = item.Index;
                if (run >= 3)
                {
                    // Three fragments in a row at this pace: it is the camera's pace now, not a freeze.
                    typical = item.Median;
                    run = 0;
                    continue;
                }
            }
            else
            {
                run = 0;
                previousIndex = -2;
            }

            stalls.Add(new Stall(camera, role, item.Start, TimeSpan.FromSeconds(item.Longest), TimeSpan.FromSeconds(typical)));
        }
    }

    /// <summary>The duration that half of all samples, counted by number, do not exceed.</summary>
    private static double WeightedMedian(IEnumerable<(double Seconds, long Count)> entries)
    {
        var list = entries.OrderBy(entry => entry.Seconds).ToList();
        long total = list.Sum(entry => entry.Count);
        if (total == 0)
        {
            return 0;
        }

        long seen = 0;
        foreach ((double seconds, long count) in list)
        {
            seen += count;
            if (seen * 2 >= total)
            {
                return seconds;
            }
        }

        return 0;
    }

    private readonly record struct SampleEvent(int Index, DateTimeOffset Start, double Longest, double Median);

    /// <summary>
    /// What stall detection keeps of one stream, in a space that does not grow with the number of
    /// fragments: a histogram of sample durations (0.1 ms steps, at most 4096 distinct values), and
    /// an event for each fragment that holds a sample long against the stream's pace so far or
    /// whose median sample differs from the previous event's by more than a factor of two (at most 100000).
    /// </summary>
    private sealed class StreamSamples(double factor, double floor, int maxBuckets, int maxEvents)
    {
        private const int RefreshEvery = 64;

        private readonly Dictionary<long, long> _histogram = [];
        private double _running;
        private double _lastMedian;
        private int _index;

        public double Factor { get; } = factor;

        public double Floor { get; } = floor;

        public List<SampleEvent> Events { get; } = [];

        /// <summary>True once something was left out because a bound was reached.</summary>
        public bool Truncated { get; private set; }

        public void Add(DateTimeOffset start, double longest, (double Seconds, long Count)[] counts)
        {
            foreach ((double seconds, long count) in counts)
            {
                long key = (long)Math.Round(seconds * 10_000);
                if (_histogram.TryGetValue(key, out long have))
                {
                    _histogram[key] = have + count;
                }
                else if (_histogram.Count < maxBuckets)
                {
                    _histogram[key] = count;
                }
                else
                {
                    Truncated = true;
                }
            }

            if (_index % RefreshEvery == 0)
            {
                _running = Typical();
            }

            double median = WeightedMedian(counts);
            bool isLong = longest > Math.Max(Floor, _running * Factor / 2);
            bool changed = _lastMedian <= 0 || median > _lastMedian * 2 || median < _lastMedian / 2;
            if (isLong || changed)
            {
                if (Events.Count < maxEvents)
                {
                    Events.Add(new SampleEvent(_index, start, longest, median));
                    _lastMedian = median;
                }
                else
                {
                    Truncated = true;
                }
            }

            _index++;
        }

        public double Typical() => WeightedMedian(_histogram.Select(pair => (pair.Key / 10_000.0, pair.Value)));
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
