using System.Globalization;
using System.Security.Cryptography;

namespace Bullseye.Security;

/// <summary>
/// A secret key kept in a file of its own, outside every database, so that a copy of a database
/// alone opens nothing. The file is made on first use with random bytes.
/// <para>
/// Two processes that start at once agree on one key. Making the file is done under a lock: a file
/// beside it, <c>&lt;path&gt;.lock</c>, opened so that nobody else can open it. Whoever holds the
/// lock looks again, and only when the file is still not there writes it under another name,
/// flushes it to disk and moves it into place. The move alone would not do: on Unix it is a look
/// followed by a rename, and two starters could both see nothing and both rename, the second
/// replacing a key the first already uses. A file that is there is never replaced, so it is read
/// without the lock, and a key directory that cannot be written to works once the files are in it.
/// The lock file stays for good: removing it would let two starters each hold a lock file of their
/// own. A lock is held by an open file and by nothing else, so a starter that dies leaves a lock
/// file that the next one simply opens.
/// </para>
/// <para>
/// On Unix the key file and the lock file are for their owner only (0600), and so is the directory
/// when this makes it (0700). What is already there is used as it is and never changed, wider or
/// not; <see cref="IsOpenToOthers"/> tells, so that a host can warn. On Windows there are no modes:
/// files get the access rules of the directory they are made in.
/// </para>
/// <para>
/// What is not covered. The directory entry cannot be flushed to disk from .NET without calling the
/// operating system directly, so a power cut within moments of the first start can lose the file
/// though not corrupt it; the next start then makes a new key, and what was sealed under the lost
/// one in those moments does not open. And the lock rests on the runtime's file locking: with
/// <c>DOTNET_SYSTEM_IO_DISABLEFILELOCKING</c> set, or on a file system that has no locks, it excludes nobody.
/// </para>
/// </summary>
public static class KeyFile
{
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode Others =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>How long to wait between two tries for the lock.</summary>
    private const int LockRetryMilliseconds = 50;

    /// <summary>How many times the lock is tried: with the wait between tries, half a minute.</summary>
    private const int LockAttempts = 600;

    /// <summary>The key in the file at <paramref name="path"/>, made first when there is no such file.</summary>
    /// <exception cref="InvalidDataException">The file is there and does not hold <paramref name="length"/> bytes.</exception>
    /// <exception cref="IOException">The file had to be made, and the lock beside it stayed taken or could not be opened.</exception>
    public static byte[] LoadOrCreate(string path, int length = 32)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 16);
        string full = Path.GetFullPath(path);
        CreateOnce(full, () => RandomNumberGenerator.GetBytes(length));

        byte[] key = File.ReadAllBytes(full);
        if (key.Length == length)
        {
            return key;
        }

        int found = key.Length;
        CryptographicOperations.ZeroMemory(key);
        throw new InvalidDataException($"The key file {full} holds {found} bytes, not {length}. It is left as it is; restore it from a backup or remove it to make a new key.");
    }

    /// <summary>
    /// The key in the file at <paramref name="path"/>, made first when there is no such file, for a key whose loss costs little: a file that
    /// is not a key (another length) is copied to <c>&lt;path&gt;.unusable-&lt;ms&gt;</c> and replaced, under the file's own lock, so that
    /// two processes that find it damaged at once replace it once.
    /// </summary>
    /// <returns>The key, and where the file that was not one is now; null when none was set aside by this call.</returns>
    /// <exception cref="IOException">The file could not be read or written, or the lock beside it stayed taken.</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be read or written.</exception>
    public static (byte[] Key, string? SetAside) LoadOrReplace(string path, TimeProvider time, int length = 32) => LoadOrReplace(path, time, length, LoadOrCreate);

    /// <param name="load">How the file is read: <see cref="LoadOrCreate"/>, but for a test whose file cannot be read a second time.</param>
    internal static (byte[] Key, string? SetAside) LoadOrReplace(string path, TimeProvider time, int length, Func<string, int, byte[]> load)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(load);
        try
        {
            return (load(path, length), null);
        }
        catch (InvalidDataException)
        {
            string stamp = time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            string? aside = null;
            byte[] made = [];
            bool replaced = ReplaceWhenStale(
                path,
                current =>
                {
                    if (current.Length == length)
                    {
                        return false;
                    }

                    aside = $"{path}.unusable-{stamp}";
                    for (int again = 2; File.Exists(aside); again++)
                    {
                        aside = $"{path}.unusable-{stamp}-{again.ToString(CultureInfo.InvariantCulture)}";
                    }

                    File.WriteAllBytes(aside, current);
                    return true;
                },
                () =>
                {
                    // A copy: what is given to be written is wiped afterwards.
                    byte[] key = RandomNumberGenerator.GetBytes(length);
                    made = [.. key];
                    return key;
                });

            // The key just written is not read back: were that to fail, nobody would learn where the old file is now.
            return (replaced ? made : load(path, length), aside);
        }
    }

    /// <summary>
    /// Makes the file at <paramref name="path"/> from what <paramref name="create"/> gives, unless it
    /// is already there: the way every secret file that several processes may make at once is made.
    /// <paramref name="create"/> is called at most once, under the lock, and only when the file is
    /// to be written; what it gives is wiped afterwards. Read the file after this returns: it holds
    /// what the first maker wrote, which need not be what this call would have written.
    /// </summary>
    /// <returns>True when this call wrote the file, false when it was there.</returns>
    /// <exception cref="IOException">The lock beside the file stayed taken for half a minute, or could not be opened for another reason, which is told at once.</exception>
    public static bool CreateOnce(string path, Func<byte[]> create) => CreateOnce(path, create, LockAttempts);

    internal static bool CreateOnce(string path, Func<byte[]> create, int lockAttempts)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(create);
        string full = Path.GetFullPath(path);
        if (File.Exists(full))
        {
            return false;
        }

        string directory = Path.GetDirectoryName(full)!;
        CreateOwnerOnlyDirectory(directory);
        using FileStream? held = TakeLock(full, lockAttempts, stopWhenMade: true);
        if (held is null || File.Exists(full))
        {
            return false;
        }

        // Under the lock nothing else of ours makes this file, so "without replacing" guards only against a stranger.
        WriteInPlace(full, directory, create, overwrite: false);
        return true;
    }

    /// <summary>
    /// Replaces the file at <paramref name="path"/> with what <paramref name="create"/> gives when,
    /// read under the lock, <paramref name="isStale"/> says it must go (a certificate near its end):
    /// the same lock as <see cref="CreateOnce(string, Func{byte[]})"/>, so of several processes that
    /// find the file stale at once one replaces it and the others, looking again under the lock,
    /// find the new one fresh. A file that is not there is made. The new file is written under
    /// another name, flushed and moved over the old one, so a reader sees the old file or the new
    /// one and never a part. What was read and what was given are wiped afterwards.
    /// </summary>
    /// <returns>True when this call wrote the file.</returns>
    /// <exception cref="IOException">The lock stayed taken for half a minute, or could not be opened.</exception>
    public static bool ReplaceWhenStale(string path, Func<byte[], bool> isStale, Func<byte[]> create) =>
        ReplaceWhenStale(path, isStale, create, LockAttempts);

    internal static bool ReplaceWhenStale(string path, Func<byte[], bool> isStale, Func<byte[]> create, int lockAttempts)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(isStale);
        ArgumentNullException.ThrowIfNull(create);
        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full)!;
        CreateOwnerOnlyDirectory(directory);
        using FileStream held = TakeLock(full, lockAttempts, stopWhenMade: false)!;
        if (File.Exists(full))
        {
            byte[] current = File.ReadAllBytes(full);
            try
            {
                if (!isStale(current))
                {
                    return false;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(current);
            }
        }

        WriteInPlace(full, directory, create, overwrite: true);
        return true;
    }

    /// <summary>Writes what <paramref name="create"/> gives under another name, flushes it and moves it to <paramref name="full"/>. Called with the lock held.</summary>
    private static void WriteInPlace(string full, string directory, Func<byte[]> create, bool overwrite)
    {
        RemoveLeftovers(directory, Path.GetFileName(full));
        byte[] content = create();
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = OpenOwnerOnly(temporary, FileMode.CreateNew))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, full, overwrite);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// True when, on Unix, anyone but the owner may read, write or enter the file or directory at
    /// <paramref name="path"/>. Always false on Windows, where there is no mode to look at.
    /// </summary>
    public static bool IsOpenToOthers(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & Others) != 0;
    }

    /// <summary>Makes the directory for its owner only when it is not there. One that is there is left as it is.</summary>
    private static void CreateOwnerOnlyDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        // The mode goes to every directory the call makes, and only the last one is the key directory.
        if (Path.GetDirectoryName(directory) is { Length: > 0 } parent)
        {
            Directory.CreateDirectory(parent);
        }

        Directory.CreateDirectory(directory, OwnerOnlyDirectory);
    }

    private static FileStream OpenOwnerOnly(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnlyFile;
        }

        return new FileStream(path, options);
    }

    /// <summary>
    /// Opens the lock file so that no one else can, trying again while someone else has it.
    /// Null, when <paramref name="stopWhenMade"/>, once the file the lock is for has appeared meanwhile: then there is nothing left to do under it.
    /// </summary>
    private static FileStream? TakeLock(string full, int attempts, bool stopWhenMade)
    {
        string lockPath = full + ".lock";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return OpenOwnerOnly(lockPath, FileMode.OpenOrCreate);
            }
            catch (UnauthorizedAccessException denied)
            {
                throw new UnauthorizedAccessException(CannotOpen(lockPath, denied), denied);
            }
            catch (IOException held)
            {
                // Only "someone else has it" is worth waiting for. A full disk or a directory that is gone will not pass.
                if (!IsTakenByAnother(held))
                {
                    throw new IOException(CannotOpen(lockPath, held), held);
                }

                if (stopWhenMade && File.Exists(full))
                {
                    return null;
                }

                if (attempt >= attempts)
                {
                    throw new IOException($"The lock {lockPath} stayed taken through {attempts} tries, {LockRetryMilliseconds} ms apart. Another process has it open: one that is making the file beside it and has not finished, or one that has no business with it.", held);
                }
            }

            Thread.Sleep(LockRetryMilliseconds);
        }
    }

    private static string CannotOpen(string lockPath, Exception cause) =>
        $"The lock file {lockPath} could not be opened, so the file beside it was not made: {cause.Message}";

    /// <summary>
    /// True when opening the lock file failed because another open holds it, and for no other reason.
    /// The runtime gives no type for this, only the operating system's number in <c>HResult</c>:
    /// on Windows a sharing violation (32) or a lock violation (33) as an HRESULT, elsewhere the
    /// raw <c>EWOULDBLOCK</c> that taking the file lock answered with, which is 11 on Linux and 35
    /// on macOS and the BSDs.
    /// </summary>
    private static bool IsTakenByAnother(IOException error)
    {
        const int SharingViolation = unchecked((int)0x80070020);
        const int LockViolation = unchecked((int)0x80070021);
        const int WouldBlockOnLinux = 11;
        const int WouldBlockElsewhere = 35;

        if (error.GetType() != typeof(IOException))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return error.HResult is SharingViolation or LockViolation;
        }

        return error.HResult == (OperatingSystem.IsLinux() ? WouldBlockOnLinux : WouldBlockElsewhere);
    }

    /// <summary>Removes what a start that died half way left under another name. Called with the lock held.</summary>
    private static void RemoveLeftovers(string directory, string fileName)
    {
        foreach (string leftover in Directory.EnumerateFiles(directory, fileName + ".*.tmp"))
        {
            try
            {
                File.Delete(leftover);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // It is in nobody's way; the next file made here tries again.
            }
        }
    }
}
