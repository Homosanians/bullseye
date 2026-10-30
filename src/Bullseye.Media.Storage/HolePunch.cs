using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bullseye.Media.Storage;

/// <summary>
/// Gives a range of a file back to the filesystem (D18): <c>fallocate(FALLOC_FL_PUNCH_HOLE | FALLOC_FL_KEEP_SIZE)</c>
/// on Linux, a syscall made through libc. The range then reads as zeros and the file keeps its size. Elsewhere, and
/// where the filesystem or the C library refuses, nothing is done and the caller writes the zeros itself.
/// </summary>
public static class HolePunch
{
    /// <summary><c>FALLOC_FL_KEEP_SIZE | FALLOC_FL_PUNCH_HOLE</c>, from linux/falloc.h.</summary>
    private const int PunchHoleKeepSize = 0x01 | 0x02;

    /// <summary>
    /// Whether this system can punch holes at all: 64-bit Linux only, where <c>off_t</c> is 64 bits as the P/Invoke passes it.
    /// A 32-bit system (arm32 glibc has a 32-bit <c>off_t</c> for <c>fallocate</c>) is not asked, and the zeros are written. A
    /// filesystem may still refuse.
    /// </summary>
    public static bool Possible => OperatingSystem.IsLinux() && IntPtr.Size == 8;

    /// <summary>
    /// Punches the range out of the file. True when the filesystem took it: the range reads as zeros and its whole blocks
    /// are free. False when it was refused (a filesystem without hole punching, a system that is not Linux, a C library
    /// without <c>fallocate</c>); then the range is as it was.
    /// </summary>
    public static bool TryPunch(SafeFileHandle file, long offset, long length)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (!Possible || length == 0)
        {
            return false;
        }

        bool added = false;
        try
        {
            file.DangerousAddRef(ref added);
            return Native.Fallocate((int)file.DangerousGetHandle(), PunchHoleKeepSize, offset, length) == 0;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            if (added)
            {
                file.DangerousRelease();
            }
        }
    }

    private static class Native
    {
        [DllImport("libc", EntryPoint = "fallocate", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static extern int Fallocate(int descriptor, int mode, long offset, long length);
    }
}
