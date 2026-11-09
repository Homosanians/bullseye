using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Enumeration;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Microsoft.Win32.SafeHandles;

namespace Bullseye.Media.Storage;

/// <summary>
/// Keeps each segment as one plain file under a volume root, at the relative path
/// <see cref="SegmentPath"/> gives: <c>camera/stream/yyyy-MM-dd/HH/yyyyMMddTHHmmssfffZ.mp4</c>.
/// The file is a standard fragmented MP4 from its first moment under that name.
/// <para>
/// Names while writing: the header is written and synced to disk under the final name plus
/// <see cref="PartialSuffix"/>, and only then is the file closed, moved to its final name and
/// opened again under that name for the fragments (a file moved while open cannot be reached by
/// its new name on some shared file systems, such as a Windows folder bind-mounted into Docker
/// Desktop, until the handle closes). On Unix .NET renames when nothing is at the final name, and
/// only if the rename is refused does it link or copy and then remove the old name; a crash inside
/// that fallback can leave both names, header only, and the start removes the partial one. A file named <c>.mp4</c> therefore always starts with a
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

    /// <summary>A segment's path has five parts; the file is the fifth, below four directories.</summary>
    private const int FileLevel = 4;

    /// <summary>How often <see cref="Begin"/> makes a directory again that <see cref="Delete"/> removed under it.</summary>
    private const int DirectoryRaceRetries = 20;

    /// <summary>Added to the file name until the header is on disk.</summary>
    public const string PartialSuffix = ".part";

    /// <param name="root">The volume root. It is created when the first segment is begun.</param>
    public FileSegmentStore(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    /// <summary>Test seam: called with the partial file's path just before it is moved to its final name.</summary>
    internal Action<string>? BeforeMove { get; init; }

    /// <summary>Test seam: called with the final path just before the file is opened again for the fragments.</summary>
    internal Action<string>? BeforeReopen { get; init; }

    /// <summary>Test seam: called with the final path each time opening it again is put off because another handle holds it.</summary>
    internal Action<string>? ReopenInUse { get; init; }

    /// <summary>Test seam: called with a directory's path each time it is about to be read; what it throws counts as the read's error.</summary>
    internal Action<string>? ReadingDirectory { get; init; }

    /// <summary>Test seam: called with the segment's directory each time it is about to be made; what it throws counts as the make's error.</summary>
    internal Action<string>? MakingDirectory { get; init; }

    /// <summary>Test seam: punches a range out of a file in the place of <see cref="HolePunch.TryPunch"/>; false is a refusal.</summary>
    internal Func<SafeFileHandle, long, long, bool>? Punch { get; init; }

    /// <summary>Test seam: called once as <see cref="RecoverPartialFiles"/> begins, before it lists anything.</summary>
    internal Action? RecoveryBegins { get; init; }

    /// <summary>Test seam: called with how many free box headers an audio expiry has written so far, after each one; what it throws stops the expiry there.</summary>
    internal Action<int>? AfterFreeHeader { get; init; }

    private static readonly byte[] Zeros = new byte[64 * 1024];

    /// <summary>
    /// Segments (by relative name) that have a live writer: added by <see cref="Begin"/>, removed when the
    /// writer completes, fails or is disposed; and, for as long as it works, a segment whose audio
    /// <see cref="ExpireAudio"/> overwrites. A concurrent dictionary because streams begin and finish
    /// segments on their own threads while retention deletes and lists on another; every operation on
    /// it is atomic, and no decision depends on more than one key.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _open = new(StringComparer.Ordinal);

    /// <summary>
    /// Begins a segment. Only the root may be a link: if the camera, stream, day or hour directory is
    /// a link (or is spelled differently from the segment path on a case-insensitive file system), the
    /// call fails with <see cref="SegmentStoreFailure.Refused"/> and writes nothing, for links are never
    /// followed. While the writer lives the segment is marked as open in this store, and
    /// <see cref="Delete"/> refuses it. A directory that <see cref="Delete"/> removes under this call
    /// (an hour or day it found empty) is made again, a few times.
    /// </summary>
    public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header)
    {
        // An id that cannot be a path is the caller's bug and is thrown as it is.
        string name = SegmentPath.For(id);
        string path = Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));
        string partial = path + PartialSuffix;
        FileStream? file = null;
        bool marked = false;
        bool made = false;
        bool renamed = false;
        bool begun = false;
        try
        {
            if (!_open.TryAdd(name, 0))
            {
                throw new SegmentStoreException(SegmentStoreFailure.Io, $"Beginning segment {name} failed (Io): the segment is being written already.");
            }

            marked = true;
            for (int attempt = 1; file is null; attempt++)
            {
                try
                {
                    PathState state;
                    string reason;
                    try
                    {
                        state = Inspect(name, out _, out reason);
                    }
                    catch (SegmentStoreException error) when (error.InnerException is { } cause)
                    {
                        throw SegmentStoreException.From(cause, $"Beginning segment {name}");
                    }

                    if (state == PathState.Blocked)
                    {
                        throw new SegmentStoreException(SegmentStoreFailure.Refused, $"Beginning segment {name} refused: {reason}.");
                    }

                    if (!MakeDirectory(Path.GetDirectoryName(path)!, last: attempt >= DirectoryRaceRetries))
                    {
                        BackOff(attempt);
                        continue;
                    }

                    if (File.Exists(path))
                    {
                        throw new SegmentStoreException(SegmentStoreFailure.Io, $"Beginning segment {name} failed (Io): the file exists already.");
                    }

                    // CreateNew, never Create: a partial file that is already there may be a whole segment whose
                    // rename did not reach the disk before the power failed, and it must not be emptied.
                    // No buffer in this process: each Write is one call to the operating system.
                    file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 0);
                    made = true;
                }
                catch (Exception error) when ((error is DirectoryNotFoundException or FileNotFoundException or UnauthorizedAccessException || IsElementNotFound(error)) && attempt < DirectoryRaceRetries)
                {
                    // Delete removes an hour directory, then its day, the moment the last file goes, which can fall
                    // between making the directories and creating the file in them. Make them again. On Windows a
                    // directory that is being removed answers with "access denied" or "element not found", not "not
                    // found", and elsewhere creating a file in a directory that has just gone can be reported as the
                    // file not found; a real refusal comes back every time and is thrown on the last attempt.
                    BackOff(attempt);
                }
            }

            file.Write(header.Span);
            file.Flush(flushToDisk: true);

            // Closed before the move and opened again under the final name: on some shared file systems (a Windows
            // folder bind-mounted into Docker Desktop, 9p) a file moved while a handle is open on it cannot be found
            // by its new name until that handle closes, so the open segment could not be read while it was written.
            file.Dispose();
            file = null;
            BeforeMove?.Invoke(partial);

            // Not replacing: a segment that appeared in the meantime wins, and this one fails.
            File.Move(partial, path, overwrite: false);
            renamed = true;

            // Still marked as open: Delete and the scan for missing rows (IsWriting, see SegmentIndex.AddMissing) keep
            // away from it between the two handles.
            BeforeReopen?.Invoke(path);
            file = Reopen(path, header.Length, ReopenInUse);
            if (file is null)
            {
                // Not the header this call wrote, or more than it: not this call's to remove. The start scan judges it.
                renamed = false;
                made = false;
                throw new SegmentStoreException(SegmentStoreFailure.Io, $"Beginning segment {name} failed (Io): the file changed between closing it and opening it again; it is left as it is.");
            }

            var writer = new Writer(file, name, _open);
            begun = true;
            return writer;
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            throw SegmentStoreException.From(error, $"Beginning segment {name}");
        }
        finally
        {
            // Whatever went wrong, a storage failure or not: the handle is closed, and the file goes if this
            // call made it: the partial file, or after the rename the final one, which holds this call's
            // header only. One that was there before is not this call's to remove.
            if (!begun)
            {
                file?.Dispose();
                if (renamed)
                {
                    TryDelete(path);
                }
                else if (made)
                {
                    TryDelete(partial);
                }

                if (marked)
                {
                    _open.TryRemove(name, out _);
                }
            }
        }
    }

    /// <summary>
    /// Walks the five levels of the layout (camera, stream, day, hour, file) by hand instead of
    /// asking the file system for everything below the root, so that a link is never followed:
    /// a directory or a file that is a symbolic link or a junction is skipped, and so is anything
    /// that does not sit where a segment's path puts it. Directories and files that vanish while
    /// the walk is on (retention, a rename) are skipped. A directory that cannot be read does not
    /// stop the walk: everything else is still returned, and after the last entry one
    /// <see cref="SegmentStoreException"/> says which directories failed (its inner exception is an
    /// <see cref="AggregateException"/> of the individual failures), so that a caller who rebuilds an
    /// index from the listing knows that footage may be missing from it.
    /// <para>
    /// Sizes come from the directory listing, which on Windows can lag behind a file that is open for
    /// writing: for the segments this store has open the size is asked of the file itself.
    /// </para>
    /// </summary>
    public IEnumerable<SegmentEntry> List()
    {
        List<SegmentStoreException>? failures = null;
        var pending = new Stack<(string Directory, int Depth, string Relative)>();
        pending.Push((Root, 0, string.Empty));
        while (pending.Count > 0)
        {
            (string directory, int depth, string relative) = pending.Pop();
            FileSystemInfo[] children;
            try
            {
                children = ReadDirectory(directory, "*");
            }
            catch (SegmentStoreException error)
            {
                (failures ??= []).Add(error);
                continue;
            }

            foreach (FileSystemInfo child in children)
            {
                if (IsLink(child))
                {
                    continue;
                }

                if (depth < FileLevel)
                {
                    if (child is DirectoryInfo && (depth > 0 || SegmentPath.IsValidCameraId(child.Name)))
                    {
                        pending.Push((child.FullName, depth + 1, relative + child.Name + "/"));
                    }

                    continue;
                }

                SegmentEntry? entry = null;
                try
                {
                    if (child is FileInfo file)
                    {
                        entry = TryEntry(file, relative + file.Name);
                    }
                }
                catch (SegmentStoreException error)
                {
                    (failures ??= []).Add(error);
                }

                if (entry is { } found)
                {
                    yield return found;
                }
            }
        }

        if (failures is not null)
        {
            throw new SegmentStoreException(
                failures[0].Failure,
                $"Listing the segments failed in {failures.Count} place(s), so footage may be missing from the result: {string.Join("; ", failures.Select(failure => failure.Message))}",
                new AggregateException(failures));
        }
    }

    /// <summary>
    /// A stream over the segment, or null when there is no such segment. A link anywhere on the
    /// path, a name spelled differently, or a directory in the place of the file, is not a segment of
    /// this store: null, never a read through it.
    /// </summary>
    public Stream? OpenRead(SegmentId id)
    {
        string name = SegmentPath.For(id);
        try
        {
            if (Inspect(name, out string path, out _) != PathState.File)
            {
                return null;
            }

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

    /// <inheritdoc />
    public bool IsWriting(SegmentId id) => _open.ContainsKey(SegmentPath.For(id));

    /// <summary>
    /// Removes the file at the segment's path and nothing else. The path is built from the id alone
    /// (<see cref="SegmentPath.For"/> refuses an id that is not a camera, stream and time), and each
    /// level below the root is looked at first: a link, a name spelled differently, or a directory
    /// where the file should be, is refused with <see cref="SegmentStoreFailure.Refused"/> and not
    /// touched. A segment that has a live writer in this store is refused with
    /// <see cref="SegmentStoreFailure.InUse"/>: deleting it would lose what the writer appends from
    /// then on without telling it. A <c>.mp4.part</c> file is another name and is never reached. The
    /// hour and the day directory are removed afterwards only if they are empty (no recursive delete
    /// anywhere), so a directory with content stays.
    /// <para>
    /// A file that is open elsewhere: readers made by <see cref="OpenRead"/> share delete, so the call
    /// succeeds. On Linux the name goes at once and the holders go on with a file nobody can reach. On
    /// Windows 11 with NTFS, as tested, the name is also free at once. On a file system or Windows
    /// version where it is not (older Windows, FAT, exFAT, a network share are possible), the file may
    /// stay "delete pending" until the last handle closes, and beginning the same segment again would
    /// fail until then; that was not tested. A program that opened the file without sharing delete
    /// makes the call fail on Windows, with the segment still there and the cause in the exception, so
    /// the caller keeps its record of the file and tries again; on Linux that program does not stop the
    /// delete. The set of live writers is this store's own: a writer in another process is not known.
    /// </para>
    /// <para>
    /// Between the check and the delete another process with write access to the volume could swap a
    /// directory for a link. The volume is the recorder's own; the check is not a defence against that.
    /// </para>
    /// </summary>
    public void Delete(SegmentId id)
    {
        string name = SegmentPath.For(id);
        if (_open.ContainsKey(name))
        {
            throw new SegmentStoreException(SegmentStoreFailure.InUse, $"Deleting segment {name} refused: the segment is being written.");
        }

        string path;
        try
        {
            switch (Inspect(name, out path, out string reason))
            {
                case PathState.Missing:
                    return;
                case PathState.Blocked:
                    throw new SegmentStoreException(SegmentStoreFailure.Refused, $"Deleting segment {name} refused: {reason}.");
                case PathState.Directory:
                    throw new SegmentStoreException(SegmentStoreFailure.Refused, $"Deleting segment {name} refused: it is a directory, not a file.");
            }

            File.Delete(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            throw SegmentStoreException.From(error, $"Deleting segment {name}");
        }

        // The hour and the day directory go when they are empty; the stream and camera directories stay.
        // Emptiness is asked first: removing a directory that has content costs an exception.
        string? directory = Path.GetDirectoryName(path);
        for (int level = 0; level < 2 && directory is not null; level++)
        {
            try
            {
                using (IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator())
                {
                    if (entries.MoveNext())
                    {
                        break;
                    }
                }

                Directory.Delete(directory, recursive: false);
            }
            catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
            {
                // Gone already, or filled again meanwhile: either way there is nothing more to tidy.
                break;
            }

            directory = Path.GetDirectoryName(directory);
        }
    }

    /// <summary>
    /// Overwrites each audio fragment in place with a <c>free</c> box of its size (D18), in the order that keeps the file
    /// playable whenever the process stops:
    /// <list type="number">
    /// <item>every place is checked first, and nothing is written unless each holds a whole track-2 fragment (moof and
    /// mdat) of exactly its size, or a free box of exactly its size (an expiry stopped halfway, which this one finishes);</item>
    /// <item>the 8-byte free header is written at the start of each fragment, sized to the whole range, and the file is
    /// synced: from here each range is one free box that every reader skips;</item>
    /// <item>only then are the bodies zeroed: punched out with <see cref="HolePunch"/> where the filesystem allows, else
    /// written as zeros, and the file is synced again.</item>
    /// </list>
    /// The file's size, every video byte and every keyframe offset stay. The segment's path is checked as
    /// <see cref="Delete"/> checks it, and a segment being written is refused with <see cref="SegmentStoreFailure.InUse"/>.
    /// </summary>
    public AudioExpiryOutcome ExpireAudio(SegmentId id, IReadOnlyList<AudioFragmentPlace> fragments)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        string name = SegmentPath.For(id);

        // Marked as open while the expiry works, in one atomic step with the check: Begin cannot take the segment, and
        // Delete refuses it, until the file is closed again. So this may run on any thread, never the writing one (its
        // syncs and zeros would hold up every camera's video).
        if (!_open.TryAdd(name, 0))
        {
            throw new SegmentStoreException(SegmentStoreFailure.InUse, $"Expiring the audio of segment {name} refused: the segment is being written.");
        }

        try
        {
            switch (Inspect(name, out string path, out string reason))
            {
                case PathState.Missing:
                    throw new SegmentStoreException(SegmentStoreFailure.Io, $"Expiring the audio of segment {name} failed: the segment is not there.");
                case PathState.Blocked:
                    throw new SegmentStoreException(SegmentStoreFailure.Refused, $"Expiring the audio of segment {name} refused: {reason}.");
                case PathState.Directory:
                    throw new SegmentStoreException(SegmentStoreFailure.Refused, $"Expiring the audio of segment {name} refused: it is a directory, not a file.");
                default:
                    using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0))
                    {
                        return Overwrite(file, name, fragments);
                    }
            }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new SegmentStoreException(SegmentStoreFailure.Io, $"Expiring the audio of segment {name} failed: the segment is not there.", error);
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            throw SegmentStoreException.From(error, $"Expiring the audio of segment {name}");
        }
        finally
        {
            _open.TryRemove(name, out _);
        }
    }

    private AudioExpiryOutcome Overwrite(FileStream file, string name, IReadOnlyList<AudioFragmentPlace> fragments)
    {
        List<AudioFragmentPlace> places = [.. fragments.OrderBy(place => place.Offset)];
        var headed = new bool[places.Count];
        long length = file.Length;
        long end = 0;
        for (int i = 0; i < places.Count; i++)
        {
            AudioFragmentPlace place = places[i];
            if (place.Size < 8 || place.Offset < end || place.Offset > length - place.Size)
            {
                throw Refused(place, "is outside the file or overlaps another");
            }

            TopLevelBox? box;
            try
            {
                box = TopLevelBoxes.BoxAt(file, place.Offset);
            }
            catch (InvalidDataException error)
            {
                throw new SegmentStoreException(SegmentStoreFailure.Refused, $"Expiring the audio of segment {name} refused: the fragment at {place.Offset} cannot be read.", error);
            }

            if (box is { } found && found.Size == place.Size && found.Type == TopLevelBoxes.Moof && found.TrackId == MuxedInitSegment.AudioTrackId)
            {
                headed[i] = false;
            }
            else if (box is { } done && done.Size == place.Size && (done.Type == TopLevelBoxes.Free || done.Type == TopLevelBoxes.Skip))
            {
                headed[i] = true;
            }
            else
            {
                throw Refused(place, "holds no audio fragment and no free box of its size");
            }

            end = place.Offset + place.Size;
        }

        // First every header, then a sync: each range is one free box before any of its bytes is zeroed.
        Span<byte> header = stackalloc byte[8];
        "free"u8.CopyTo(header[4..]);
        int written = 0;
        for (int i = 0; i < places.Count; i++)
        {
            if (!headed[i])
            {
                BinaryPrimitives.WriteUInt32BigEndian(header, (uint)places[i].Size);
                file.Seek(places[i].Offset, SeekOrigin.Begin);
                file.Write(header);
                AfterFreeHeader?.Invoke(++written);
            }
        }

        if (written > 0)
        {
            file.Flush(flushToDisk: true);
        }

        Func<SafeFileHandle, long, long, bool> punch = Punch ?? HolePunch.TryPunch;
        bool freed = true;
        foreach (AudioFragmentPlace place in places)
        {
            long body = place.Offset + 8;
            long bodyLength = place.Size - 8;
            if (bodyLength > 0 && !punch(file.SafeFileHandle, body, bodyLength))
            {
                freed = false;
                file.Seek(body, SeekOrigin.Begin);
                for (long left = bodyLength; left > 0; left -= Zeros.Length)
                {
                    file.Write(Zeros, 0, (int)Math.Min(left, Zeros.Length));
                }
            }
        }

        file.Flush(flushToDisk: true);
        return new AudioExpiryOutcome(places.Count, freed);

        SegmentStoreException Refused(AudioFragmentPlace place, string what) =>
            new(SegmentStoreFailure.Refused, $"Expiring the audio of segment {name} refused: the place at {place.Offset} of {place.Size} bytes {what}.");
    }

    private enum PathState
    {
        /// <summary>Nothing at the segment's path, or a level above it is missing or is a file.</summary>
        Missing,

        /// <summary>A regular file.</summary>
        File,

        /// <summary>A link at some level or at the file, or a name that is spelled differently.</summary>
        Blocked,

        /// <summary>A directory where the file should be.</summary>
        Directory,
    }

    /// <summary>
    /// Looks at each level between the root and the file, without following anything and with the
    /// spelling the file system reports. The root itself may be a link: the operator chose it.
    /// </summary>
    private PathState Inspect(string name, out string path, out string reason)
    {
        string[] parts = name.Split('/');
        string directory = Root;
        reason = string.Empty;
        for (int level = 0; level <= FileLevel; level++)
        {
            string part = parts[level];
            path = Path.Combine(directory, part);
            FileSystemInfo? entry = null;
            bool exact = false;
            foreach (FileSystemInfo candidate in ReadDirectory(directory, part))
            {
                if (string.Equals(candidate.Name, part, StringComparison.Ordinal))
                {
                    entry = candidate;
                    exact = true;
                    break;
                }

                if (string.Equals(candidate.Name, part, StringComparison.OrdinalIgnoreCase))
                {
                    entry = candidate;
                }
            }

            if (entry is null)
            {
                return PathState.Missing;
            }

            if (!exact)
            {
                reason = $"'{entry.Name}' is in the way of '{part}' (the name is spelled differently)";
                return PathState.Blocked;
            }

            if (IsLink(entry))
            {
                reason = $"a link is in the way at '{part}', and links are not followed";
                return PathState.Blocked;
            }

            if (level == FileLevel)
            {
                return entry is DirectoryInfo ? PathState.Directory : PathState.File;
            }

            if (entry is not DirectoryInfo)
            {
                return PathState.Missing;
            }

            directory = path;
        }

        path = directory;
        return PathState.Missing;
    }

    /// <summary>
    /// Makes the segment's directories. False, to be tried again, when the directory was there as <c>mkdir</c> was
    /// asked for it and gone a moment later: on Linux and macOS .NET then reports the directory as an existing file
    /// (EEXIST, an <see cref="IOException"/> with the errno as its HResult), for it asks whether the name is a
    /// directory only after <c>mkdir</c> answered, and <see cref="Delete"/> may remove the emptied hour in between.
    /// Windows takes a directory that goes at that moment as made, and the file that follows answers "not found".
    /// A file that really is in the way is still there when asked, and is thrown at once; so is every error on the
    /// last attempt.
    /// </summary>
    private bool MakeDirectory(string directory, bool last)
    {
        try
        {
            MakingDirectory?.Invoke(directory);
            Directory.CreateDirectory(directory);
            return true;
        }
        catch (IOException error) when (!last && IsExistsAndGone(error, directory))
        {
            return false;
        }
    }

    /// <summary>EEXIST (17 on Linux and macOS) for a name that is neither a directory nor a file once asked again.</summary>
    /// <remarks>Windows reports its errors as HRESULTs (0x8007....), so a plain 17 is never one of its own.</remarks>
    private static bool IsExistsAndGone(IOException error, string directory) =>
        error.GetType() == typeof(IOException)
        && error.HResult == 17
        && !Directory.Exists(directory)
        && !File.Exists(directory);

    /// <summary>Gives the thread that is removing a directory a moment: a yield first, a millisecond once that has not been enough.</summary>
    private static void BackOff(int attempt)
    {
        if (attempt < 8)
        {
            Thread.Yield();
        }
        else
        {
            Thread.Sleep(1);
        }
    }

    /// <summary>A symbolic link or a junction. The link lookup is a system call, so it is asked only of entries that say they are reparse points.</summary>
    private static bool IsLink(FileSystemInfo entry)
    {
        try
        {
            // An entry removed since the directory was read has no attributes to ask for: on some systems the
            // answer is every flag at once. It is not a link; whoever reads it next finds it gone.
            FileAttributes attributes = entry.Attributes;
            return attributes != (FileAttributes)(-1)
                && (attributes & FileAttributes.ReparsePoint) != 0
                && entry.LinkTarget is not null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// What lies in a directory and matches <paramref name="pattern"/>; nothing when the directory is not
    /// there (any more). On Windows a directory that is being removed answers "access denied", or "element not
    /// found" when it goes while it is being read: that counts as gone if it is gone afterwards, and is retried a
    /// few times if not; a refusal that stays is thrown.
    /// </summary>
    private FileSystemInfo[] ReadDirectory(string directory, string pattern)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                ReadingDirectory?.Invoke(directory);
                return [.. new DirectoryInfo(directory).EnumerateFileSystemInfos(pattern)];
            }
            catch (Exception error) when (error is DirectoryNotFoundException or FileNotFoundException)
            {
                return [];
            }
            catch (Exception error) when ((error is UnauthorizedAccessException || IsElementNotFound(error)) && !Directory.Exists(directory))
            {
                return [];
            }
            catch (Exception error) when ((error is UnauthorizedAccessException || IsElementNotFound(error)) && attempt < DirectoryRaceRetries)
            {
                BackOff(attempt);
            }
            catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
            {
                throw SegmentStoreException.From(error, $"Reading directory {directory}");
            }
        }
    }

    private SegmentEntry? TryEntry(FileInfo file, string name)
    {
        if (!file.Name.EndsWith(SegmentExtension, StringComparison.Ordinal) || !SegmentPath.TryParse(name, out SegmentId id))
        {
            return null;
        }

        try
        {
            if (!_open.ContainsKey(name))
            {
                // Where the directory listing does not carry the size, reading it asks the file system, and a
                // delete may have removed the file since: that segment is gone, like one never listed.
                return new SegmentEntry(id, file.Length);
            }

            // An open segment is asked afresh: the size in the directory listing can lag behind a file being written.
            file.Refresh();
            return file.Exists ? new SegmentEntry(id, file.Length) : null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            throw SegmentStoreException.From(error, $"Listing segment {name}");
        }
    }

    /// <summary>
    /// Deals with the <c>.mp4.part</c> files a crash or a power failure left under the root. It lists
    /// the whole volume, which on a full one takes minutes, so the media core runs it beside the
    /// recording, before its first reconcile (never on the start path). A partial file in which a
    /// reader finds a header and at least one whole fragment is footage: it gets its final name, unless
    /// a file of that name exists, in which case both are left as they are and the partial file is
    /// reported. A partial file without a whole fragment is removed. Only files at a segment's path are
    /// looked at. Each is handled under the segment's open mark, taken in one step with the check as
    /// <see cref="Begin"/> takes it: a partial file that a <see cref="Begin"/> of this store is writing
    /// (its header, before the rename) is left alone, and no <see cref="Begin"/> can take the segment
    /// while its old partial file is handled. Never throws for a file it cannot handle: that file is
    /// reported and the rest are still done. <paramref name="stopping"/> ends the listing at its next entry.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="stopping"/> was cancelled.</exception>
    public PartialFileRecovery RecoverPartialFiles(CancellationToken stopping = default)
    {
        var restored = new List<string>();
        var removed = new List<string>();
        var failed = new List<string>();
        RecoveryBegins?.Invoke();
        string[] partials;
        try
        {
            partials = Directory.Exists(Root) ? [.. ListPartialFiles(stopping).Order(StringComparer.Ordinal)] : [];
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            return new PartialFileRecovery(restored, removed, [Root]);
        }

        foreach (string partial in partials)
        {
            stopping.ThrowIfCancellationRequested();
            string name = Path.GetRelativePath(Root, partial).Replace('\\', '/');
            string finalName = name[..^PartialSuffix.Length];
            if (!SegmentPath.TryParse(finalName, out SegmentId id))
            {
                continue;
            }

            // Being begun by this store, header and all: not a trace of a crash. Its Begin renames it in a moment.
            string mark = SegmentPath.For(id);
            if (!_open.TryAdd(mark, 0))
            {
                continue;
            }

            try
            {
                if (!File.Exists(partial))
                {
                    // Renamed by a Begin that finished between the listing and the mark.
                    continue;
                }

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
            finally
            {
                _open.TryRemove(mark, out _);
            }
        }

        return new PartialFileRecovery(restored, removed, failed);
    }

    /// <summary>Every <c>.mp4.part</c> file under the root, as full paths; <paramref name="stopping"/> is looked at for every entry, matching or not.</summary>
    private FileSystemEnumerable<string> ListPartialFiles(CancellationToken stopping)
    {
        const string Suffix = SegmentExtension + PartialSuffix;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 };
        return new FileSystemEnumerable<string>(Root, (ref FileSystemEntry entry) => entry.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                stopping.ThrowIfCancellationRequested();
                return !entry.IsDirectory && entry.FileName.EndsWith(Suffix, StringComparison.Ordinal);
            },
        };
    }

    private static bool HoldsWholeFragment(string file)
    {
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        FragmentScan scan = FragmentReader.Read(input);
        return scan.Timescales.Count > 0 && scan.Fragments.Count > 0;
    }

    /// <summary>
    /// The file just moved to its final name, opened again for the fragments and placed at its end. Never made anew
    /// (a missing file fails, it does not become an empty one without a header), and it must hold the header and nothing
    /// else: null for a file of another length, which is left to the caller to keep. A program that holds it without
    /// sharing write for a moment (a virus scanner, an indexer, a sync client) is waited for a few times; a file that is
    /// not there is not.
    /// </summary>
    private static FileStream? Reopen(string path, int headerLength, Action<string>? inUse)
    {
        for (int attempt = 1; ; attempt++)
        {
            FileStream file;
            try
            {
                file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 0);
            }
            catch (IOException error) when (IsInUse(error) && attempt < DirectoryRaceRetries)
            {
                inUse?.Invoke(path);
                BackOff(attempt);
                continue;
            }

            try
            {
                if (file.Length != headerLength)
                {
                    file.Dispose();
                    return null;
                }

                file.Seek(0, SeekOrigin.End);
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// Another handle keeps the file from being opened: a sharing or lock violation on Windows, the advisory lock .NET
    /// takes elsewhere (EWOULDBLOCK). Not a file that is missing.
    /// </summary>
    private static bool IsInUse(IOException error) =>
        error is not (FileNotFoundException or DirectoryNotFoundException)
        && (OperatingSystem.IsWindows() ? (error.HResult & 0xFFFF) is 32 or 33 : error.HResult is 11 or 35);

    /// <summary>
    /// ERROR_NOT_FOUND (1168, "Element not found"): what Windows can answer when a directory is removed while it is
    /// being read or made, one more way of saying it is gone. No errno elsewhere has that number.
    /// </summary>
    private static bool IsElementNotFound(Exception error) =>
        error is IOException and not (FileNotFoundException or DirectoryNotFoundException) && (error.HResult & 0xFFFF) == 1168;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (SegmentStoreException.IsFileSystemError(error))
        {
            // The volume that refused the write may refuse this too. A partial file left behind is not a segment. A
            // final file left behind holds a header only: the scan at start gives it a row of no length, and retention
            // removes it by age.
        }
    }

    private sealed class Writer(FileStream file, string name, ConcurrentDictionary<string, byte> live) : ISegmentWriter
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
                // The segment must be disposed now; it counts as closed for Delete from here on.
                live.TryRemove(name, out _);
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
            finally
            {
                if (open is not null)
                {
                    live.TryRemove(name, out _);
                }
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
