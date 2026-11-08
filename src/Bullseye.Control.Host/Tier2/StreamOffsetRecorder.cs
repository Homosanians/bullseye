using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// Keeps what an offset job measured (1f Task 8): a reading becomes the camera's offset, its drift from the one before stored beside
/// it; an answer without a reading (nothing moved, no footage, refused, failed) leaves the stored offset alone.
/// </summary>
public sealed class StreamOffsetRecorder(StreamOffsetStore store, TimeProvider time)
{
    /// <summary>The camera's new record, or null when the reply measured nothing.</summary>
    public StreamOffsetRecord? Record(string cameraId, Tier2Reply reply)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.StreamOffset is not { } reading)
        {
            return null;
        }

        StreamOffsetRecord next = StreamOffsets.Next(cameraId, store.Find(cameraId), TimeSpan.FromMilliseconds(reading.OffsetMs), time.GetUtcNow());
        store.Put(next);
        return next;
    }

    /// <summary>The window and offset for a module's job on the camera (<see cref="StreamOffsets.Window"/>).</summary>
    public Tier2Window Window(string cameraId, DateTimeOffset from, DateTimeOffset to) => StreamOffsets.Window(from, to, store.Find(cameraId));
}
