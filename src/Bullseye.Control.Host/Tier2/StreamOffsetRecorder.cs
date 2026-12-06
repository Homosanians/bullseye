using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Tier2;

/// <summary>What one offset job's answer changed: the camera's new record and whether its drift warns.</summary>
public sealed record StreamOffsetUpdate(StreamOffsetRecord Record, TimeSpan Resolution, bool Warns);

/// <summary>
/// Keeps what offset jobs answer: a reading becomes the camera's offset, its drift from the one before stored beside it;
/// an answer without a reading (nothing moved, no footage, refused, failed) leaves the stored offset alone and backs the next attempt
/// off (<see cref="StreamOffsets.RetryAfter"/>). The attempts are counted in memory: after a restart a camera is tried once more at once.
/// </summary>
public sealed class StreamOffsetRecorder(StreamOffsetStore store, TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTimeOffset Last, int Fruitless)> _attempts = new(StringComparer.Ordinal);

    /// <summary>Whether the camera's offset job should be queued now (<see cref="StreamOffsets.Due"/>).</summary>
    public bool Due(string cameraId)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        (DateTimeOffset Last, int Fruitless)? attempt;
        lock (_gate)
        {
            attempt = _attempts.TryGetValue(cameraId, out var held) ? held : null;
        }

        return StreamOffsets.Due(store.Find(cameraId), attempt?.Last, attempt?.Fruitless ?? 0, time.GetUtcNow());
    }

    /// <summary>An attempt that measured nothing: an answer without a reading, or an offset job that got no answer (its footage gone before it ran, or the answer lost). The next waits <see cref="StreamOffsets.RetryAfter"/>.</summary>
    public void Missed(string cameraId)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            int fruitless = _attempts.TryGetValue(cameraId, out var held) ? held.Fruitless : 0;
            _attempts[cameraId] = (now, fruitless + 1);
        }
    }

    /// <summary>
    /// The camera's new record, or null when the reply measured nothing or the camera was removed while its job ran (the store refuses
    /// a row for a camera that is not configured).
    /// </summary>
    public StreamOffsetUpdate? Record(string cameraId, Tier2Reply reply)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.StreamOffset is not { } reading)
        {
            Missed(cameraId);
            return null;
        }

        DateTimeOffset now = time.GetUtcNow();

        lock (_gate)
        {
            _attempts[cameraId] = (now, 0);
        }

        StreamOffsetRecord next = StreamOffsets.Next(cameraId, store.Find(cameraId), TimeSpan.FromMilliseconds(reading.OffsetMs), now);
        if (!store.Put(next))
        {
            lock (_gate)
            {
                _attempts.Remove(cameraId);
            }

            return null;
        }

        TimeSpan resolution = TimeSpan.FromMilliseconds(reading.ResolutionMs);
        return new StreamOffsetUpdate(next, resolution, StreamOffsets.Warns(next, resolution));
    }

    /// <summary>The window, offset and moment widening for a module's job on the camera (<see cref="StreamOffsets.Window"/>).</summary>
    public Tier2Window Window(string cameraId, DateTimeOffset from, DateTimeOffset to) => StreamOffsets.Window(from, to, store.Find(cameraId));
}
