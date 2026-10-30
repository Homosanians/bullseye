using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>A closed segment whose audio is still there: an audio expiry's candidate (D18).</summary>
public readonly record struct AudioCandidate(SegmentId Id, DateTimeOffset EndUtc);

/// <summary>
/// Which segments lose their audio (D18), from the index's rows and the cutoff: pure. A segment's audio expires whole,
/// once the segment's <b>end</b> is older than its camera's <c>recording.audio_retention_days</c>; a segment that straddles
/// the cutoff keeps its audio until its end passes. Unset is the video's retention: then nothing expires early, and the
/// audio goes with its segment.
/// </summary>
public static class AudioExpiry
{
    /// <summary>
    /// The moment before which a camera's segments have ended to lose their audio, or null when the camera has no audio
    /// retention of its own (or one that is not a number of days from <see cref="RetentionLimits.MinDays"/> to
    /// <see cref="RetentionLimits.MaxDays"/>, which expires nothing).
    /// </summary>
    public static DateTimeOffset? Cutoff(CameraRetention retention, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(retention);
        return retention.AudioRetentionDays is double days && days >= RetentionLimits.MinDays && days <= RetentionLimits.MaxDays
            ? now - TimeSpan.FromDays(days)
            : null;
    }

    /// <summary>The camera's cutoff under a policy: its own entry when it has one, else the global retention.</summary>
    public static DateTimeOffset? Cutoff(RetentionPolicy policy, string cameraId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(cameraId);
        return Cutoff(policy.Cameras.TryGetValue(cameraId, out CameraRetention? own) ? own : policy.Global, now);
    }

    /// <summary>The candidates whose audio expires now, in the order given: those of a camera with a cutoff that ended before it.</summary>
    public static IReadOnlyList<SegmentId> Expiring(IEnumerable<AudioCandidate> candidates, RetentionPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(policy);
        var cutoffs = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        var expiring = new List<SegmentId>();
        foreach (AudioCandidate candidate in candidates)
        {
            if (!cutoffs.TryGetValue(candidate.Id.CameraId, out DateTimeOffset? cutoff))
            {
                cutoff = Cutoff(policy, candidate.Id.CameraId, now);
                cutoffs[candidate.Id.CameraId] = cutoff;
            }

            if (cutoff is { } before && candidate.EndUtc < before)
            {
                expiring.Add(candidate.Id);
            }
        }

        return expiring;
    }
}
