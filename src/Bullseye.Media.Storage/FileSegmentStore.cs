using Bullseye.Media.Domain;

namespace Bullseye.Media.Storage;

/// <summary>
/// Keeps each segment as one plain file under a volume root, at the relative path
/// <see cref="SegmentPath"/> gives: <c>camera/stream/yyyy-MM-dd/HH/yyyyMMddTHHmmssfffZ.mp4</c>.
/// The file is a standard fragmented MP4 from its first moment under that name.
/// <para>
/// Names while writing: the header is written and synced to disk under the final name plus
/// <see cref="PartialSuffix"/>, and only then is the file renamed to its final name, with the
/// handle kept open for the fragments. A file named <c>.mp4</c> therefore always starts with a
/// whole header, whenever the process is killed or the power fails; a file that ends in
/// <c>.mp4.part</c> is the trace of a kill in that short window and holds no footage. The gap
/// checker looks at <c>*.mp4</c> only and so never sees one. A stale partial file is replaced when
/// its segment is begun again and is otherwise left for whoever cleans the volume. The segment
/// being written has its final name, and to a reader it looks like a file cut short after its last
/// whole fragment, which the gap checker reports as nothing worse than truncated.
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
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
            {
                throw new SegmentStoreException(SegmentStoreFailure.Io, $"Beginning segment {name} failed (Io): the file exists already.");
            }

            // No buffer in this process: each Write is one call to the operating system.
            file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 0);
            file.Write(header.Span);
            file.Flush(flushToDisk: true);

            // Not replacing: a segment that appeared in the meantime wins, and this one fails.
            File.Move(partial, path, overwrite: false);
            return new Writer(file, name);
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            file?.Dispose();
            TryDelete(partial);
            throw SegmentStoreException.From(error, $"Beginning segment {name}");
        }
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
