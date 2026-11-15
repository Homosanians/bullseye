using System.Collections.Concurrent;

namespace Bullseye.Control.Host.Tier2;

/// <summary>What made a scene job: one of the scene triggers, and the event behind it (the track's, or the motion episode's), if any.</summary>
public sealed record SceneOrigin(string Trigger, string? EventId);

/// <summary>
/// What made each queued scene job, by job id, from the <see cref="SceneScheduler"/> to the ingest that stores the scene (1g D7: nothing
/// about a scene is held in the queue, so its trigger is held here). In memory only: a job that outlives a restart of the control host is
/// stored as an interval scene with no event. Holds at most <see cref="Cap"/> jobs, the oldest let go first. May be used from several
/// threads at once.
/// </summary>
public sealed class SceneJobOrigins
{
    /// <summary>The most jobs remembered: far more than the queue holds of scenes at once.</summary>
    public const int Cap = 4096;

    private readonly ConcurrentDictionary<string, SceneOrigin> _byJob = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _order = new();

    /// <summary>Remembers what made a job.</summary>
    public void Remember(string jobId, SceneOrigin origin)
    {
        ArgumentException.ThrowIfNullOrEmpty(jobId);
        ArgumentNullException.ThrowIfNull(origin);
        if (_byJob.TryAdd(jobId, origin))
        {
            _order.Enqueue(jobId);
        }

        while (_byJob.Count > Cap && _order.TryDequeue(out string? oldest))
        {
            _byJob.TryRemove(oldest, out _);
        }
    }

    /// <summary>What made the job; null when it is not known (made before a restart, or let go).</summary>
    public SceneOrigin? Find(string jobId)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        return _byJob.GetValueOrDefault(jobId);
    }

    /// <summary>Lets a job go once its scene is stored.</summary>
    public void Forget(string jobId)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        _byJob.TryRemove(jobId, out _);
    }
}
