namespace Bullseye.Media.Host;

/// <summary>What the filesystem that holds the recordings says: its size, and what is free for this process.</summary>
public readonly record struct VolumeFigures(long TotalBytes, long FreeBytes)
{
    /// <summary>
    /// Asks the filesystem that holds <paramref name="root"/>. Null when it cannot be asked or answers what cannot be
    /// (no size, more free than its size), as a network share may: the caller then says so and uses the configured
    /// limit alone. On Linux the figures are those of the filesystem the directory is on, mount point or not; on
    /// Windows those of its drive, so a volume mounted in a folder is not seen.
    /// </summary>
    public static VolumeFigures? Read(string root)
    {
        try
        {
            var drive = new DriveInfo(Path.GetFullPath(root));
            long total = drive.TotalSize;
            long free = drive.AvailableFreeSpace;
            return total > 0 && free >= 0 && free <= total ? new VolumeFigures(total, free) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
