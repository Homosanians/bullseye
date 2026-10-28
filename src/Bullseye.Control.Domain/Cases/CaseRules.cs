namespace Bullseye.Control.Domain.Cases;

/// <summary>
/// The limits of cases and clips (D10, D11), and the one calculation they need: which footage must be kept.
/// Pure: no clock, no store.
/// </summary>
public static class CaseRules
{
    /// <summary>The shortest clip.</summary>
    public static readonly TimeSpan MinClip = TimeSpan.FromSeconds(1);

    /// <summary>The longest clip.</summary>
    public static readonly TimeSpan MaxClip = TimeSpan.FromHours(6);

    /// <summary>Clips in one case.</summary>
    public const int MaxClipsPerCase = 100;

    /// <summary>Cases on one box.</summary>
    public const int MaxCases = 1000;

    /// <summary>Clips on one box, over all cases: the media core takes at most this many locked ranges.</summary>
    public const int MaxClipsPerBox = 10_000;

    /// <summary>Characters in a case's title.</summary>
    public const int MaxTitle = 200;

    /// <summary>Characters in a case's summary.</summary>
    public const int MaxSummary = 10_000;

    /// <summary>Characters in a clip's note.</summary>
    public const int MaxNote = 2_000;

    /// <summary>The one line of copy about how long footage in a case is kept; the archive's README says it as it is.</summary>
    public const string RetentionCopy = "Footage in a case is kept while the case is open: until you close it, remove the clip or delete the case.";

    /// <summary>Whether a clip of this length is allowed: <see cref="MinClip"/> to <see cref="MaxClip"/>, both included.</summary>
    public static bool IsClipLength(TimeSpan length) => length >= MinClip && length <= MaxClip;

    /// <summary>
    /// The locked ranges for the media core: clips merged per camera where they overlap or touch, sorted by camera and then by
    /// start. The end of a range is exclusive, so a clip that ends where the next begins touches it and they merge.
    /// </summary>
    public static IReadOnlyList<(string CameraId, DateTimeOffset Start, DateTimeOffset End)> LockedRanges(IEnumerable<(string CameraId, DateTimeOffset Start, DateTimeOffset End)> clips)
    {
        ArgumentNullException.ThrowIfNull(clips);
        var merged = new List<(string CameraId, DateTimeOffset Start, DateTimeOffset End)>();
        foreach ((string cameraId, DateTimeOffset start, DateTimeOffset end) in clips
            .Where(clip => clip.End > clip.Start)
            .OrderBy(clip => clip.CameraId, StringComparer.Ordinal)
            .ThenBy(clip => clip.Start)
            .ThenBy(clip => clip.End))
        {
            if (merged.Count > 0 && merged[^1].CameraId == cameraId && start <= merged[^1].End)
            {
                if (end > merged[^1].End)
                {
                    merged[^1] = (cameraId, merged[^1].Start, end);
                }

                continue;
            }

            merged.Add((cameraId, start, end));
        }

        return merged;
    }
}
