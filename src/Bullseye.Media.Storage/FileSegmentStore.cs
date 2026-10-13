using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Storage;

/// <summary>
/// Keeps each segment as one plain file under a volume root, at the relative path
/// <see cref="SegmentPath"/> gives: <c>camera/stream/yyyy-MM-dd/HH/yyyyMMddTHHmmssfffZ.mp4</c>.
/// The file is a standard fragmented MP4 from its first moment under that name.
/// <para>
/// Names while writing: the header is written and synced to disk under the final name plus
/// <see cref="PartialSuffix"/>, and only then is the file renamed to its final name, with the
/// handle kept open for the fragments. A file named <c>.mp4</c> therefore always starts with a
/// whole header, whenever the process is killed or the power fails. A file that ends in
/// <c>.mp4.part</c> is normally the trace of a kill in that short window and holds a header at
/// most. After a power failure on a file system that does not keep a rename in order with the
/// writes after it, it can also be a whole segment whose rename was lost. So a partial file is
/// never written over: beginning a segment whose partial file exists fails, and
/// <see cref="RecoverPartialFiles"/>, which the host runs at start, gives a partial file with footage
/// its final name and removes one without. The gap checker looks at <c>*.mp4</c> only, so it sees a
/// partial file only once it has been recovered. The segment being written has its final name, and
/// to a reader it looks like a file cut short after its last whole fragment, which the gap checker
/// reports as nothing worse than truncated.
/// </para>
/// <para>
/// Durability: every appended fragment goes to the operating system in one unbuffered write
/// before <see cref="ISegmentWriter.Append"/> returns, so killing the process loses at most the
/// fragment in flight; the file is synced to disk when the segment completes. Between those two
/// points a power failure can lose what the operating system had not written yet. The directory
/// entry is not synced on its own.
/// </para>
/// <para>
/// Sharing: the file is open for others to read, rename and delete while it is written, so a
/// scan or a later retention pass is never refused.
/// </para>
/// <para>
/// Errors: disk full, a read-only volume, a refused write and every other I/O error are reported
/// as <see cref="SegmentStoreException"/>. A segment whose file exists already is refused, never replaced.
/// </para>
/// </summary>
public sealed class FileSegmentStore : ISegmentStore
{
    private const string SegmentExtension = ".mp4";

    /// <summary>Added to the file name until the header is on disk.</summary>
    public const string PartialSuffix = ".part";

    /// <param name="root">The volume root. It is created when the first segment is begun.</param>
    public FileSegmentStore(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header)
    {
        // An id that cannot be a path is the caller's bug and is thrown as it is.
        string name = SegmentPath.For(id);
        string path = Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));
        string partial = path + PartialSuffix;
        FileStream? file = null;
        bool begun = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
            {
                throw new SegmentStoreException(SegmentStoreFailure.Io, $"Beginning segment {name} failed (Io): the file exists already.");
            }

            // CreateNew, never Create: a partial file that is already there may be a whole segment whose
            // rename did not reach the disk before the power failed, and it must not be emptied.
            // No buffer in this process: each Write is one call to the operating system.
            file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 0);
            file.Write(header.Span);
            file.Flush(flushToDisk: true);

            // Not replacing: a segment that appeared in the meantime wins, and this one fails.
            File.Move(partial, path, overwrite: false);
            var writer = new Writer(file, name);
            begun = true;
            return writer;
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            throw SegmentStoreException.From(error, $"Beginning segment {name}");
        }
        finally
        {
            // Whatever went wrong, a storage failure or not: the handle is closed, and the partial file
            // goes if this call made it. One that was there before is not this call's to remove.
            if (!begun && file is not null)
            {
                file.Dispose();
                TryDelete(partial);
            }
        }
    }

    public IEnumerable<SegmentEntry> List()
    {
        if (!Directory.Exists(Root))
        {
            yield break;
        }

        IEnumerator<string> files;
        try
        {
            files = Directory.EnumerateFiles(Root, "*" + SegmentExtension, SearchOption.AllDirectories).GetEnumerator();
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            throw SegmentStoreException.From(error, "Listing the segments");
        }

        using (files)
        {
            while (true)
            {
                SegmentEntry? entry = null;
                try
                {
                    if (!files.MoveNext())
                    {
                        yield break;
                    }

                    string name = Path.GetRelativePath(Root, files.Current).Replace('\\', '/');
                    if (SegmentPath.TryParse(name, out SegmentId id))
                    {
                        entry = new SegmentEntry(id, new FileInfo(files.Current).Length);
                    }
                }
                catch (FileNotFoundException)
                {
                    // Deleted between the listing and the look: not there any more.
                }
                catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
                {
                    throw SegmentStoreException.From(error, "Listing the segments");
                }

                if (entry is { } found)
                {
                    yield return found;
                }
            }
        }
    }

    public Stream? OpenRead(SegmentId id)
    {
        string name = SegmentPath.For(id);
        string path = Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            // The writer keeps the file open for writing, and retention may delete it while it is read.
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 64 * 1024, FileOptions.SequentialScan);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            throw SegmentStoreException.From(error, $"Opening segment {name}");
        }
    }

    public void Delete(SegmentId id)
    {
        string name = SegmentPath.For(id);
        string path = Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            throw SegmentStoreException.From(error, $"Deleting segment {name}");
        }

        // The hour and the day directory go when they are empty; the stream and camera directories stay.
        string? directory = Path.GetDirectoryName(path);
        for (int level = 0; level < 2 && directory is not null; level++)
        {
            try
            {
                Directory.Delete(directory, recursive: false);
            }
            catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
            {
                // Not empty, or already gone: either way there is nothing more to tidy.
                break;
            }

            directory = Path.GetDirectoryName(directory);
        }
    }

    /// <summary>
    /// Deals with the <c>.mp4.part</c> files a crash or a power failure left under the root. Meant
    /// to run once, before anything records. A partial file in which a reader finds a header and at
    /// least one whole fragment is footage: it gets its final name, unless a file of that name
    /// exists, in which case both are left as they are and the partial file is reported. A partial
    /// file without a whole fragment is removed. Only files at a segment's path are looked at.
    /// Never throws for a file it cannot handle: that file is reported and the rest are still done.
    /// </summary>
    public PartialFileRecovery RecoverPartialFiles()
    {
        var restored = new List<string>();
        var removed = new List<string>();
        var failed = new List<string>();
        string[] partials;
        try
        {
            partials = Directory.Exists(Root)
                ? [.. Directory.EnumerateFiles(Root, "*" + SegmentExtension + PartialSuffix, SearchOption.AllDirectories).Order(StringComparer.Ordinal)]
                : [];
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            return new PartialFileRecovery(restored, removed, [Root]);
        }

        foreach (string partial in partials)
        {
            string name = Path.GetRelativePath(Root, partial).Replace('\\', '/');
            string finalName = name[..^PartialSuffix.Length];
            if (!SegmentPath.TryParse(finalName, out _))
            {
                continue;
            }

            try
            {
                string path = partial[..^PartialSuffix.Length];
                if (HoldsWholeFragment(partial))
                {
                    if (File.Exists(path))
                    {
                        failed.Add(name);
                        continue;
                    }

                    File.Move(partial, path, overwrite: false);
                    restored.Add(finalName);
                }
                else
                {
                    File.Delete(partial);
                    removed.Add(name);
                }
            }
            catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
            {
                failed.Add(name);
            }
        }

        return new PartialFileRecovery(restored, removed, failed);
    }

    private static bool HoldsWholeFragment(string file)
    {
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        FragmentScan scan = FragmentReader.Read(input);
        return scan.Timescales.Count > 0 && scan.Fragments.Count > 0;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            // The volume that refused the write may refuse this too. The name still marks the file as not a segment.
        }
    }

    private sealed class Writer(FileStream file, string name) : ISegmentWriter
    {
        private FileStream? _file = file;

        public void Append(ReadOnlyMemory<byte> fragment)
        {
            FileStream open = Open("Appending to");
            try
            {
                open.Write(fragment.Span);
            }
            catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
            {
                throw SegmentStoreException.From(error, $"Appending to segment {name}");
            }
        }

        public void Complete()
        {
            FileStream open = Open("Completing");
            try
            {
                open.Flush(flushToDisk: true);
            }
            catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
            {
                throw SegmentStoreException.From(error, $"Completing segment {name}");
            }
            finally
            {
                Dispose();
            }
        }

        public void Dispose()
        {
            FileStream? open = _file;
            _file = null;
            try
            {
                open?.Dispose();
            }
            catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
            {
                // Closing writes nothing new: every fragment already went to the operating system.
            }
        }

        private FileStream Open(string doing) =>
            _file ?? throw new SegmentStoreException(SegmentStoreFailure.Io, $"{doing} segment {name} failed (Io): the segment is closed.");
    }
}

/// <summary>
/// What <see cref="FileSegmentStore.RecoverPartialFiles"/> did, as paths relative to the root:
/// the segments that got their final name, the partial files removed for holding no whole
/// fragment, and the partial files it could not deal with (the final name is taken, or the file
/// system refused).
/// </summary>
public sealed record PartialFileRecovery(IReadOnlyList<string> Restored, IReadOnlyList<string> Removed, IReadOnlyList<string> Failed);
