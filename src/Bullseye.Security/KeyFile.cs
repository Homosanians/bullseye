using System.Security.Cryptography;

namespace Bullseye.Security;

/// <summary>
/// A secret key kept in a file of its own, outside every database, so that a copy of a database
/// alone opens nothing. The file is made on first use with random bytes and, on Unix, readable
/// by its owner only. Two processes that start at once agree on one key: the file is written
/// under another name and moved into place without replacing, and the loser reads the winner's.
/// <para>
/// On Windows there is no file mode: the file gets the access rules of the directory it is made in.
/// A file that is already there is read as it is, whatever its mode; this never widens or narrows it.
/// </para>
/// </summary>
public static class KeyFile
{
    /// <summary>The key in the file at <paramref name="path"/>, made first when there is no such file.</summary>
    /// <exception cref="InvalidDataException">The file is there and does not hold <paramref name="length"/> bytes.</exception>
    public static byte[] LoadOrCreate(string path, int length = 32)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 16);
        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            byte[] made = RandomNumberGenerator.GetBytes(length);
            try
            {
                Create(full, made);
            }
            finally
            {
                // What is used is what the file holds, read below: another process may have made it first.
                CryptographicOperations.ZeroMemory(made);
            }
        }

        byte[] key = File.ReadAllBytes(full);
        if (key.Length == length)
        {
            return key;
        }

        int found = key.Length;
        CryptographicOperations.ZeroMemory(key);
        throw new InvalidDataException($"The key file {full} holds {found} bytes, not {length}. It is left as it is; restore it from a backup or remove it to make a new key.");
    }

    /// <summary>Writes <paramref name="content"/> to <paramref name="path"/> unless a file is already there.</summary>
    internal static void Create(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temporary, path, overwrite: false);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another process made the file first; its content is the one both will use.
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
