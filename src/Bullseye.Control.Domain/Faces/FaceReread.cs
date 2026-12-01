namespace Bullseye.Control.Domain.Faces;

/// <summary>The best face the dense re-read found in one frame of a track.</summary>
/// <param name="At">The frame's moment, on the track's timeline.</param>
/// <param name="SizePx">The face's height in the main frame's pixels.</param>
/// <param name="Quality">Its quality, 0 to 1.</param>
/// <param name="Cut">Whether the person's box touched an edge of the picture in that frame.</param>
/// <param name="Native">Whether the head crop reached the detector at its own resolution, not shrunk.</param>
public sealed record RereadFrame(DateTimeOffset At, int SizePx, double Quality, bool Cut, bool Native);

/// <summary>A sampled track: its span, and the largest face and best quality the normal passes read of it (0 for none).</summary>
public sealed record RereadTrack(string ObjectId, string CameraId, DateTimeOffset Start, DateTimeOffset End, int NormalSizePx, double NormalQuality);

/// <summary>
/// What the dense re-read found on one camera, next to what the normal passes read of the same tracks. Medians are over the tracks with a
/// face (null with none); the rest are counts of tracks.
/// </summary>
/// <param name="Settled">Sampled tracks whose every job has ended.</param>
/// <param name="Best80">Tracks whose best obtainable face is at least <see cref="FaceEnrolment.LeastSizePx"/>.</param>
/// <param name="Normal80">Tracks the normal passes read at that size.</param>
/// <param name="Gained">Tracks that could reach it and were not read at it: what the normal passes lose.</param>
/// <param name="WhereMedian">Where in the track the best face was, as a fraction of its span (0 its start, 1 its end).</param>
/// <param name="BestCut">Tracks whose best face was in a frame where the person's box touched an edge.</param>
/// <param name="Native">Tracks whose best face was read at the head crop's own resolution.</param>
public sealed record RereadCamera(
    string CameraId,
    int Tracks,
    int Settled,
    double? BestHeightMedian,
    double? BestQualityMedian,
    int Best80,
    double? NormalHeightMedian,
    int Normal80,
    int Gained,
    double? WhereMedian,
    int BestCut,
    int Native);

/// <summary>
/// The dense re-read of a sample of person tracks: every half second of each, the head crop at its own resolution,
/// to learn the best face each track could give. Which tracks, which moments, in which jobs, and the counts of what came back. Pure.
/// </summary>
public static class FaceReread
{
    /// <summary>The time between two moments read: the first pass's scan step.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    /// <summary>The most moments of one track: a minute at <see cref="Step"/>; a longer track's moments are spread over it.</summary>
    public const int MostMoments = 120;

    /// <summary>The most moments of one job, so each job stays well inside the AI host's time for one.</summary>
    public const int MomentsPerJob = 10;

    /// <summary>Up to <paramref name="count"/> tracks, newest first, taking each camera's newest left in turn, so every camera is sampled.</summary>
    public static IReadOnlyList<T> Spread<T>(IReadOnlyList<T> newestFirst, Func<T, string> camera, int count)
    {
        ArgumentNullException.ThrowIfNull(newestFirst);
        ArgumentNullException.ThrowIfNull(camera);
        Queue<T>[] queues = [.. newestFirst.GroupBy(camera, StringComparer.Ordinal).Select(group => new Queue<T>(group))];
        var taken = new List<T>(Math.Min(count, newestFirst.Count));
        while (taken.Count < count && queues.Any(queue => queue.Count > 0))
        {
            foreach (Queue<T> queue in queues.Where(queue => queue.Count > 0))
            {
                taken.Add(queue.Dequeue());
                if (taken.Count == count)
                {
                    break;
                }
            }
        }

        return taken;
    }

    /// <summary>The moments read of a track: from its start every <see cref="Step"/> to its end; at most <see cref="MostMoments"/>, spread evenly.</summary>
    public static IReadOnlyList<DateTimeOffset> Moments(DateTimeOffset start, DateTimeOffset end)
    {
        if (end < start)
        {
            return [];
        }

        long span = (end - start).Ticks;
        int count = (int)Math.Min(MostMoments, (span / Step.Ticks) + 1);
        long step = count > 1 && count == MostMoments ? span / (count - 1) : Step.Ticks;
        return [.. Enumerable.Range(0, count).Select(i => start.AddTicks(i * step))];
    }

    /// <summary>The moments in jobs of at most <see cref="MomentsPerJob"/>, in order.</summary>
    public static IReadOnlyList<IReadOnlyList<DateTimeOffset>> Jobs(IReadOnlyList<DateTimeOffset> moments)
    {
        ArgumentNullException.ThrowIfNull(moments);
        return [.. moments.Chunk(MomentsPerJob).Select(chunk => (IReadOnlyList<DateTimeOffset>)chunk)];
    }

    /// <summary>The counts of each camera's sampled tracks, cameras in id order: the best obtainable face (largest, then best quality) against the normal read.</summary>
    public static IReadOnlyList<RereadCamera> Of(IEnumerable<(RereadTrack Track, IReadOnlyList<RereadFrame> Frames, bool Settled)> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return [.. tracks.GroupBy(each => each.Track.CameraId, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
        {
            var all = group.ToList();
            var found = all.Where(each => each.Frames.Count > 0)
                .Select(each => (each.Track, Best: each.Frames.OrderByDescending(frame => frame.SizePx).ThenByDescending(frame => frame.Quality).First(),
                    Quality: each.Frames.Max(frame => frame.Quality)))
                .ToList();
            int floor = FaceEnrolment.LeastSizePx;
            return new RereadCamera(
                group.Key,
                all.Count,
                all.Count(each => each.Settled),
                FaceCoverage.Median([.. found.Select(each => (double)each.Best.SizePx)]),
                FaceCoverage.Median([.. found.Select(each => each.Quality)]),
                found.Count(each => each.Best.SizePx >= floor),
                FaceCoverage.Median([.. all.Where(each => each.Track.NormalSizePx > 0).Select(each => (double)each.Track.NormalSizePx)]),
                all.Count(each => each.Track.NormalSizePx >= floor),
                found.Count(each => each.Best.SizePx >= floor && each.Track.NormalSizePx < floor),
                FaceCoverage.Median([.. found.Select(each => Where(each.Track, each.Best.At))]),
                found.Count(each => each.Best.Cut),
                found.Count(each => each.Best.Native));
        })];
    }

    /// <summary>Where in the track a moment lies, from 0 at its start to 1 at its end.</summary>
    private static double Where(RereadTrack track, DateTimeOffset at)
    {
        double span = (track.End - track.Start).TotalMilliseconds;
        return span <= 0 ? 0 : Math.Clamp((at - track.Start).TotalMilliseconds / span, 0, 1);
    }
}
