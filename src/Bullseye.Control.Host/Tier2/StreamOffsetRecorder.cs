using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// The cameras' stored sub-to-main offsets (1f Task 8). Its SQLite form reads and writes the control database's
/// <c>camera_stream_offsets</c>, which 1f Task 10's migration creates (PR 179); until then this is the seam.
/// </summary>
public interface IStreamOffsetStore
{
    StreamOffsetRecord? Find(string cameraId);

    /// <summary>Replaces the camera's record.</summary>
    void Put(StreamOffsetRecord record);
}

/// <summary>
/// Keeps what an offset job measured (1f Task 8): a reading becomes the camera's offset, its drift from the one before stored beside
/// it; an answer without a reading (nothing moved, no footage, refused, failed) leaves the stored offset alone.
/// </summary>
public sealed class StreamOffsetRecorder(IStreamOffsetStore store, TimeProvider time)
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
