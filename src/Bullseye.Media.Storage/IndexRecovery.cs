namespace Bullseye.Media.Storage;

/// <summary>
/// What opening or reconciling the index did. <paramref name="Rebuilt"/>: the index was made new
/// from the files. <paramref name="Added"/>: rows made for segments that had none.
/// <paramref name="Removed"/>: rows dropped because their file is gone.
/// <paramref name="SetAside"/>: where an index file that could not be used was moved to.
/// </summary>
public sealed record IndexRecovery(bool Rebuilt, int Added, int Removed, string? SetAside)
{
    /// <summary>
    /// Not null when the store could not list everything it holds (<see cref="ISegmentStore.List"/> threw
    /// after its last readable entry). What it did list is in the index; footage that lies where the
    /// listing could not look may have no row yet, and no row was dropped in that pass. The caller logs
    /// this and runs <see cref="SegmentIndex.AddMissing"/> again later.
    /// </summary>
    public SegmentStoreException? ListingFailure { get; init; }

    /// <summary>
    /// The start of the oldest segment a reconcile left without a row to the writer that has it: a recorder's segment held
    /// in memory (open, or closed and waiting for its row), or a file the store had a live writer for. Null when it left
    /// none. Every other segment the listing showed has its row, so with a clean listing nothing starting before both this
    /// and the moment the listing began lacks one (<see cref="SegmentIndex.MarkWholeBefore"/>).
    /// </summary>
    public DateTimeOffset? OldestLeftToWriters { get; init; }

    /// <summary>
    /// Not null when the open could not read the kept moment (<see cref="SegmentIndex.WholeBefore"/>), or could not remove one
    /// later than the clock. The index is opened all the same and vouches for no moment; the caller logs this.
    /// </summary>
    public Microsoft.Data.Sqlite.SqliteException? WholeBeforeFailure { get; init; }
}

/// <summary>
/// The index file is there and is not one this release may use: it was written by another version of
/// the schema, or it is somebody else's database. The file was not changed. The message names the file
/// and says what to do.
/// </summary>
public sealed class SegmentIndexException(string message, Exception? innerException = null) : Exception(message, innerException);
