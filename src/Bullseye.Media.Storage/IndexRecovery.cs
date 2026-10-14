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
}

/// <summary>
/// The index file is there and is not one this release may use: it was written by another version of
/// the schema, or it is somebody else's database. The file was not changed. The message names the file
/// and says what to do.
/// </summary>
public sealed class SegmentIndexException(string message, Exception? innerException = null) : Exception(message, innerException);
