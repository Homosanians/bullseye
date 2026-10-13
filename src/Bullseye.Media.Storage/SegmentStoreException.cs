namespace Bullseye.Media.Storage;

/// <summary>Why a store could not keep what it was given.</summary>
public enum SegmentStoreFailure
{
    /// <summary>Any other I/O error: a failed disk, a path that is not a directory, a segment that exists already.</summary>
    Io,

    /// <summary>The volume, or the quota on it, has no room left.</summary>
    DiskFull,

    /// <summary>The volume is read-only or write-protected, or the process may not write there.</summary>
    ReadOnly,

    /// <summary>
    /// The store would not do it, whatever the disk says: a link or a name spelled differently in the
    /// path of a segment (links are never followed, so nothing is written, read or removed through one).
    /// </summary>
    Refused,

    /// <summary>The segment is being written, and a segment that is being written is not deleted.</summary>
    InUse,
}

/// <summary>
/// The one exception a segment store throws when storing fails. A caller catches this, gives up
/// the segment and goes on; whatever else escapes a store is a bug, not a full or failing disk.
/// </summary>
public sealed class SegmentStoreException(SegmentStoreFailure failure, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    // The numbers .NET puts in IOException.HResult: 0x8007xxxx with a Win32 error on Windows, the raw errno elsewhere.
    private const int Win32Facility = unchecked((int)0x80070000);
    private const int Win32HandleDiskFull = 0x27;
    private const int Win32DiskFull = 0x70;
    private const int Win32WriteProtect = 0x13;
    private const int Win32DiskQuotaExceeded = 0x50F;
    private const int ErrnoNoSpace = 28;
    private const int ErrnoReadOnlyFileSystem = 30;
    private const int ErrnoQuotaLinux = 122;
    private const int ErrnoQuotaBsd = 69;

    public SegmentStoreFailure Failure { get; } = failure;

    /// <summary>True for the exceptions the file system raises when it cannot do what was asked.</summary>
    public static bool IsFileSystemError(Exception error) => error is IOException or UnauthorizedAccessException;

    /// <summary>Sorts a file-system exception by what the operator has to do about it.</summary>
    /// <param name="error">An <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>.</param>
    /// <param name="windows">Whether the error code in the exception is a Windows one; otherwise it is an errno.</param>
    public static SegmentStoreFailure Classify(Exception error, bool windows)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is UnauthorizedAccessException)
        {
            return SegmentStoreFailure.ReadOnly;
        }

        int code = error.HResult;
        if (windows)
        {
            return (code & unchecked((int)0xFFFF0000)) != Win32Facility
                ? SegmentStoreFailure.Io
                : (code & 0xFFFF) switch
                {
                    Win32DiskFull or Win32HandleDiskFull or Win32DiskQuotaExceeded => SegmentStoreFailure.DiskFull,
                    Win32WriteProtect => SegmentStoreFailure.ReadOnly,
                    _ => SegmentStoreFailure.Io,
                };
        }

        return code switch
        {
            ErrnoNoSpace or ErrnoQuotaLinux or ErrnoQuotaBsd => SegmentStoreFailure.DiskFull,
            ErrnoReadOnlyFileSystem => SegmentStoreFailure.ReadOnly,
            _ => SegmentStoreFailure.Io,
        };
    }

    /// <summary>Wraps a file-system exception raised while <paramref name="doing"/> something to a segment.</summary>
    public static SegmentStoreException From(Exception error, string doing)
    {
        ArgumentNullException.ThrowIfNull(error);
        SegmentStoreFailure failure = Classify(error, OperatingSystem.IsWindows());
        return new SegmentStoreException(failure, $"{doing} failed ({failure}): {error.Message}", error);
    }
}
