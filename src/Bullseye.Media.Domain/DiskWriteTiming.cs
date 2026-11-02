namespace Bullseye.Media.Domain;

/// <summary>Running totals of <see cref="DiskWriteTiming"/> at one instant.</summary>
/// <param name="Writes">The writes of recorded footage handed to the file system: segment headers (a store may flush a new segment at once) and fragments.</param>
/// <param name="Seconds">How long those writes took, with the flushes to disk that close each segment.</param>
public readonly record struct DiskWriteTotals(long Writes, double Seconds);

/// <summary>
/// How long the recorders' writes to the recordings disk take, all streams together. A write that lands in the file system's cache
/// returns at once; one that waits for the disk (the cache is full of data not yet written, or a segment is flushed) does not. So the
/// time a write takes, on average, is what the disk costs the writing thread, measured where it is felt and on any file system.
/// The flushes count in <see cref="DiskWriteTotals.Seconds"/> and not in <see cref="DiskWriteTotals.Writes"/>, so a segment's flush is
/// spread over its writes. Thread-safe.
/// </summary>
public sealed class DiskWriteTiming(TimeProvider time)
{
    private long _writes;
    private long _ticks;

    /// <summary>A timestamp to pass to <see cref="Wrote"/> or <see cref="Flushed"/> once the call has returned.</summary>
    public long Start() => time.GetTimestamp();

    /// <summary>A write that began at <paramref name="started"/> has returned, or failed.</summary>
    public void Wrote(long started)
    {
        Interlocked.Increment(ref _writes);
        Add(started);
    }

    /// <summary>A flush to disk that began at <paramref name="started"/> has returned, or failed.</summary>
    public void Flushed(long started) => Add(started);

    public DiskWriteTotals Snapshot()
    {
        long ticks = Interlocked.Read(ref _ticks);
        return new DiskWriteTotals(Interlocked.Read(ref _writes), (double)ticks / time.TimestampFrequency);
    }

    private void Add(long started) => Interlocked.Add(ref _ticks, Math.Max(0, time.GetTimestamp() - started));
}
