using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Microsoft.Data.Sqlite;

namespace Bullseye.Media.Storage;

/// <summary>Where one keyframe of a segment is: its time from the segment's start and the byte offset of its fragment.</summary>
public readonly record struct KeyframeEntry(uint TimeOffsetTicks, uint ByteOffset);

/// <summary>One segment as the index knows it. It covers [start, start + duration).</summary>
public sealed record IndexedSegment(SegmentId Id, long DurationTicks, long SizeBytes, bool Open)
{
    public DateTimeOffset EndUtc => Id.StartUtc.AddTicks(DurationTicks * 1000 / 9);
}

/// <summary>Half-open: from <paramref name="Start"/> up to, not including, <paramref name="End"/>.</summary>
public readonly record struct TimeRange(DateTimeOffset Start, DateTimeOffset End);

/// <summary>The footage of one stream from the start of its oldest segment to the end of its newest.</summary>
public readonly record struct FootageExtent(StreamRole Stream, DateTimeOffset Oldest, DateTimeOffset Newest);

/// <summary>
/// What one stream's closed rows add up to, and what part of it was written lately (<see cref="SegmentIndex.StreamUsage"/>).
/// <paramref name="WindowBytes"/>, <paramref name="WindowFirst"/> and <paramref name="WindowCovered"/> (the time those rows cover, gaps
/// left out) are of the rows that start at or after the moment asked for; zero and null for a stream whose window was not asked for.
/// </summary>
public readonly record struct StreamUsage(
    string CameraId,
    StreamRole Stream,
    long Segments,
    long Bytes,
    DateTimeOffset? Oldest,
    DateTimeOffset? NewestEnd,
    long WindowBytes,
    DateTimeOffset? WindowFirst,
    TimeSpan WindowCovered);

/// <summary>Why footage that reached the recorder was not stored. The numbers are stored in the index: never change one.</summary>
public enum DropCause
{
    /// <summary>A write to the store failed (the disk is full or failing).</summary>
    StorageFailure = 1,

    /// <summary>The write queue was full: the disk was too slow to take the footage.</summary>
    WriterBehind = 2,

    /// <summary>The MP4 writer refused a group of pictures (no parameter sets, a broken one, not a frame).</summary>
    GroupRefused = 3,

    /// <summary>A group of pictures grew past the largest the recorder keeps before a keyframe.</summary>
    GroupOversize = 4,

    /// <summary>A keyframe on its own whose length nothing tells.</summary>
    LoneKeyframe = 5,

    /// <summary>
    /// The stream delivered no frame for a second or more while the connection stayed up (a camera whose encoder stalls).
    /// The segment goes on and its file is untouched, but the footage has a hole there. Not a drop: coverage cuts the hole
    /// out of its stream's ranges, and the list of drops leaves it out.
    /// </summary>
    Stall = 6,
}

/// <summary>
/// One stream in one bucket of <see cref="SegmentIndex.Days"/>: footage inside it with dropped stretches not counted, the holes
/// that start inside it, the dropped time, and its first and last moment with footage (null when it has none).
/// </summary>
#pragma warning disable CA1711 // A day of one stream (the contract's FootageDayStream), not a System.IO.Stream.
public readonly record struct DayStream(StreamRole Stream, long RecordedMs, int Holes, long DroppedMs, DateTimeOffset? First, DateTimeOffset? Last);
#pragma warning restore CA1711

/// <summary>Footage of one stream that reached the recorder and was dropped, and why.</summary>
public readonly record struct DropRange(string CameraId, StreamRole Stream, DateTimeOffset Start, DateTimeOffset End, DropCause Cause);

/// <summary>
/// How many closed segments the index holds as rows, their bytes, and the bytes of the segments that are
/// in memory only: the ones being written and the ones whose row is still waiting to be written.
/// </summary>
public readonly record struct IndexTotals(long Segments, long ClosedBytes, long OpenBytes);

/// <summary>
/// The index of one recordings location: a SQLite file at its root. Closed segments are rows;
/// the segments being written are kept in memory and become rows when they close, so the disk
/// sees one small write per segment.
/// <para>
/// The files are the truth and the index is a copy of what they say: a segment's path carries camera,
/// stream and start, and its fragments carry the length. Only keyframe offsets and drops are recorded
/// here and nowhere else. What follows from that, for a crash or a power failure at any moment:
/// </para>
/// <list type="bullet">
/// <item>A file without a row (the segments open at a crash; a row whose commit the power failure took
/// back; a file written while the index was away) gets its row from <see cref="AddMissing"/>.</item>
/// <item>A row without a file (retention deleted the file and the removal of the row did not reach the
/// disk) stays until somebody who looked for that file and did not find it says so, with
/// <see cref="Removed"/> or <see cref="Forget"/>: retention when its delete finds nothing, playback when
/// the store has no such segment. The index never drops a row on its own. That a listing does not show
/// a file proves nothing (a volume that is not mounted, a camera directory that was moved, renamed or
/// turned into a link all list as "nothing there"), and a row dropped in error makes the totals too
/// small, on which retention would then delete newer footage to make room that is not needed.</item>
/// <item>The index file missing or without tables: a new one is made and filled from the files.</item>
/// <item>The index file not a database, or damaged: it is moved aside with its log files, never
/// deleted, and a new one is made and filled from the files.</item>
/// <item>The index file of another schema version, or another program's database: refused with a
/// <see cref="SegmentIndexException"/>, and not changed.</item>
/// </list>
/// <para>
/// So the index can claim a segment whose file is gone, until a reader or retention reports it, and a
/// reader that opens a segment's file must be ready to find none. It lacks no footage the store could
/// list once <see cref="IsComplete"/> is true. The index never deletes, writes or renames a segment.
/// </para>
/// <para>
/// Threading: every member may be called from any thread, at the same time as any other; the one rule is
/// that the calls for one segment (<see cref="Opened"/>, <see cref="Grown"/>, <see cref="Closed"/>) come in
/// that order, one at a time, as one recorder makes them. The recorders of a volume report from pool
/// threads, each in its own order and all at once, and retention, playback and the reconcile call in beside
/// them. The segments in memory are guarded by one lock, held for a dictionary step; the database has one
/// connection that writes, and every use of it (closing a row, a removal, a drop, a scan's batch) takes a
/// second lock, so the file has one writer and a scan holds that lock for one batch of rows at a time. A
/// writer call can wait about a second for the database (<see cref="Closed"/>, <see cref="Dropped"/>) when a
/// foreign program holds it. The readers may be called from any thread at any time and never wait for a write:
/// each borrows a read-only connection of its own, and the file is in write-ahead-log mode. A lock file
/// beside the index keeps a second index, in this or another process, from opening the same file.
/// </para>
/// </summary>
public sealed class SegmentIndex : IDisposable
{
    public const string FileName = "index.sqlite";

    /// <summary>
    /// No row is longer than this: two hours, in 90 kHz ticks. The settings allow segments of ten minutes
    /// at most and the recorder-only host an hour, so nothing real comes near it. A range query relies on
    /// it to bound how far back it looks, which is why a length beyond it is cut when it is written.
    /// </summary>
    internal const long MaxSegmentTicks = 2L * 3_600 * MediaTime.ClockRate;

    /// <summary>
    /// No drop row is longer than this: a day. A longer drop is written as several rows that follow each
    /// other and is read back as one, so that a range read of drops can bound how far back it looks.
    /// </summary>
    internal const long MaxDropMs = 24L * 3_600_000;

    /// <summary>A drop of more than this many days is cut there. Nothing real comes near it; it keeps one call from writing rows without end.</summary>
    internal const int MaxDropRows = 400;

    /// <summary>After a row could not be written, the writing thread does not try again for this long, so that it is held up at most one busy wait in this time.</summary>
    internal static readonly TimeSpan RetryWritesEvery = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The most segments one footage lookup (<see cref="NextFootage"/>, <see cref="PreviousFootage"/>) reads: some 34
    /// hours of one-minute segments, enough for ten ranges of a camera that records an hour at a time, and still one
    /// short read (about a millisecond on the small box) however long the run it lands in.
    /// </summary>
    internal const int FootageRows = 2_048;

    private const long MaxSegmentMs = MaxSegmentTicks / (MediaTime.ClockRate / 1000);

    /// <summary>How many rows a scan writes under one hold of the write lock, in one transaction.</summary>
    private const int ScanBatch = 500;

    /// <summary>More keyframes than this in one segment are not remembered: an hour of half-second GOPs is 7,200.</summary>
    private const int MaxKeyframes = 65_536;

    private const int MaxIdleReaders = 8;

    private readonly string _path;
    private readonly SqliteConnection _writer;
    private readonly FileStream _lock;
    private readonly TimeProvider _time;
    private readonly ConcurrentBag<SqliteConnection> _idleReaders = [];
    private readonly Lock _openGate = new();
    private readonly Lock _writeGate = new();
    private readonly Lock _scanGate = new();

    /// <summary>The segments being written, and the closed ones whose row is not written yet (<see cref="OpenSegment.Closed"/>). Guarded by <see cref="_openGate"/>.</summary>
    private readonly Dictionary<SegmentId, OpenSegment> _open = [];

    /// <summary>The segments removed while a scan runs, so that the scan does not put back one it read just before. Guarded by the write lock.</summary>
    private HashSet<SegmentId>? _removedDuringScan;

    /// <summary>When the last write of a closed segment failed; meaningful while <see cref="_lastWriteFailure"/> is not null. Guarded by the write lock.</summary>
    private long _failedAt;

    private int _pendingWrites;
    private volatile Exception? _lastWriteFailure;
    private volatile bool _complete;
    private volatile bool _disposed;

    /// <summary>The moment of <see cref="WholeBefore"/> in unix milliseconds, <see cref="long.MinValue"/> for none. Read and written with <see cref="Volatile"/>.</summary>
    private long _wholeBeforeMs = long.MinValue;

    /// <summary>True once a page-by-page check of the file passed in this process (at the open or by <see cref="Verify"/>), false again when one found it damaged.</summary>
    private volatile bool _checked;

    private volatile bool _foundDamaged;

    /// <summary>The start, in unix milliseconds, of the oldest segment without a row that the running scan left to its writer; <see cref="long.MaxValue"/> for none. Touched by the scan only, under the scan lock.</summary>
    private long _oldestLeftMs = long.MaxValue;

    /// <summary>The segments retention is deleting, or deleted while their row stayed (<see cref="Removing"/>).</summary>
    private readonly ConcurrentDictionary<SegmentId, byte> _removing = new();

    private SegmentIndex(string path, SqliteConnection writer, FileStream held, TimeProvider time)
    {
        _path = path;
        _writer = writer;
        _lock = held;
        _time = time;
    }

    /// <summary>
    /// True when the index's totals account for everything on disk: a reconcile (<see cref="AddMissing"/>)
    /// has run since this index was opened and its listing did not fail. False from the moment the index
    /// is opened (files written or lost rows since the last run are not known yet; a rebuild has not
    /// finished) until that reconcile has run, and false again after a reconcile that reported a listing
    /// failure. While it is false there can be footage on disk that the totals do not count, so retention
    /// must not delete for space on these figures: it would free room by the index's count and not by the disk's.
    /// </summary>
    public bool IsComplete => _complete;

    /// <summary>
    /// A moment before which this index lacks no segment, even while it is not <see cref="IsComplete"/>: every segment the
    /// store holds that starts before it has its row. Null when nothing is known that far: the file is new or was rebuilt,
    /// no moment was ever marked (<see cref="MarkWholeBefore"/>), the file has not passed a page-by-page check in this
    /// process (it is checked at the open with <c>verify</c>, else by <see cref="Verify"/>) or failed one, or the moment
    /// marked is later than the clock was at the open (the clock was set back since).
    /// <para>
    /// Why it holds from one run to the next: a row leaves the index only when its file is gone (<see cref="Removed"/>), and
    /// a reconcile only ever adds, so what was true of the segments before the moment when it was marked stays true. What a
    /// later run records starts after its own start, which is after the moment; what it loses (a report, the tail at a
    /// crash) is therefore after the moment too. A file put on the volume by anything but the recorder, or put back after
    /// retention removed it, is not covered: it gets its row from the next reconcile. A file that is gone while its row
    /// stays is no different from a whole index: a reader of it finds none.
    /// </para>
    /// </summary>
    public DateTimeOffset? WholeBefore =>
        _checked && Volatile.Read(ref _wholeBeforeMs) is var ms and not long.MinValue ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    /// <summary>
    /// Keeps, in the index file, that every segment the store holds that starts before <paramref name="moment"/> has its row
    /// (<see cref="WholeBefore"/>). The caller must know it to be so: a reconcile whose listing was clean, with the segments it
    /// left to their writers (<see cref="IndexRecovery.OldestLeftToWriters"/>) taken off; or a stop after which every
    /// report of the recorders reached the index. The closed segments waiting for their row are written first, and the
    /// moment is moved back to the start of the oldest segment still held in memory (open, or waiting because its row
    /// could not be written), which has no row. Written after every row before it, in the same file, so a power failure
    /// that takes back the moment's write took back nothing it vouches for, and one that keeps it kept those rows.
    /// </summary>
    /// <returns>The moment kept.</returns>
    /// <exception cref="SqliteException">The moment could not be written; the one kept before stays.</exception>
    public DateTimeOffset MarkWholeBefore(DateTimeOffset moment)
    {
        WritePending(force: true);
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (OldestInMemory() is { } oldest && oldest < moment)
            {
                moment = oldest;
            }

            long ms = moment.ToUnixTimeMilliseconds();
            using SqliteCommand write = Command(transaction: null, SegmentIndexSql.WriteMeta);
            write.Parameters.AddWithValue("$key", SegmentIndexSql.WholeBeforeKey);
            write.Parameters.AddWithValue("$value", ms.ToString(CultureInfo.InvariantCulture));
            write.ExecuteNonQuery();
            Volatile.Write(ref _wholeBeforeMs, ms);
            return DateTimeOffset.FromUnixTimeMilliseconds(ms);
        }
    }

    /// <summary>The start of the oldest segment held in memory: open, or closed and waiting for its row. Null when there is none.</summary>
    private DateTimeOffset? OldestInMemory()
    {
        lock (_openGate)
        {
            return _open.Count == 0 ? null : _open.Keys.Min(key => key.StartUtc);
        }
    }

    /// <summary>
    /// Reads the moment kept by <see cref="MarkWholeBefore"/> in an earlier run. One later than <paramref name="now"/> (the clock
    /// was set back since) is not taken and is removed from the file: what this run records may be stamped before it, and once
    /// the clock is put right again the moment would vouch for that too. Nothing is vouched for until a reconcile keeps a new one.
    /// The removal is synced to the disk at once: the log is otherwise synced only at a checkpoint, and a power failure before
    /// one would bring the moment back. A moment that cannot be read or removed costs the trust and nothing else: the index is
    /// opened as it is, never moved aside for it, and the failure is answered for the caller to tell.
    /// </summary>
    /// <summary>Test seam, for the flow that sets it only: called as a moment later than the clock is about to be removed; a <see cref="SqliteException"/> it throws is taken as the removal failing.</summary>
    internal static readonly AsyncLocal<Action?> BeforeForgetWholeBefore = new();

    private SqliteException? LoadWholeBefore(DateTimeOffset now)
    {
        lock (_writeGate)
        {
            try
            {
                using SqliteCommand read = Command(transaction: null, SegmentIndexSql.ReadMeta);
                read.Parameters.AddWithValue("$key", SegmentIndexSql.WholeBeforeKey);
                if (read.ExecuteScalar() is not string text)
                {
                    return null;
                }

                if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ms)
                    && ms >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds()
                    && ms <= now.ToUnixTimeMilliseconds())
                {
                    Volatile.Write(ref _wholeBeforeMs, ms);
                    return null;
                }

                BeforeForgetWholeBefore.Value?.Invoke();
                using SqliteCommand full = Command(transaction: null, "PRAGMA synchronous = FULL;");
                full.ExecuteNonQuery();
                try
                {
                    using SqliteCommand forget = Command(transaction: null, SegmentIndexSql.ForgetMeta);
                    forget.Parameters.AddWithValue("$key", SegmentIndexSql.WholeBeforeKey);
                    forget.ExecuteNonQuery();
                }
                finally
                {
                    using SqliteCommand normal = Command(transaction: null, "PRAGMA synchronous = NORMAL;");
                    normal.ExecuteNonQuery();
                }

                return null;
            }
            catch (SqliteException error)
            {
                Volatile.Write(ref _wholeBeforeMs, long.MinValue);
                return error;
            }
        }
    }

    /// <summary>How many rows the last footage lookup on this index read from the database: for the scale tests, which pin that a lookup reads the rows near its moment and no more. Not synchronised; a test reads it after its own call.</summary>
    internal int LastFootageRows { get; private set; }

    /// <summary>How many closed segments are waiting in memory for their row because writing it failed. They are still found by every reader.</summary>
    public int PendingWrites => Volatile.Read(ref _pendingWrites);

    /// <summary>Why the last attempt to write a closed segment's row failed; null when the last attempt succeeded. For the host's log and health.</summary>
    public Exception? LastWriteFailure => _lastWriteFailure;

    /// <summary>
    /// Opens the index at <paramref name="path"/>, making or replacing it as the class comment says.
    /// With <paramref name="fill"/> the index is reconciled with the store before the call returns
    /// (<see cref="AddMissing"/>), whether it is new or not; that reads every file that has no row,
    /// which for a new index on a full volume takes long. A caller that must not wait (the media core,
    /// which records meanwhile) passes <c>false</c> and runs <see cref="AddMissing"/> itself, at every start.
    /// <para>
    /// With <paramref name="verify"/> the file is checked page by page before it is used
    /// (<c>PRAGMA quick_check</c>), which reads all of it: seconds for a full volume's index, more on a
    /// cold disk. A caller that must not wait for that either passes <c>false</c> and runs
    /// <see cref="Verify"/> later, off the start path. A file that is not a database at all is found either way.
    /// </para>
    /// </summary>
    /// <param name="recovery">
    /// What was done. A listing that failed part way does not fail the call: it is in
    /// <see cref="IndexRecovery.ListingFailure"/>, and the index holds what could be listed.
    /// </param>
    /// <exception cref="SegmentIndexException">
    /// The file is of another schema version or is not a segment index (it was not changed), or another
    /// index, in this process or another, has this file open.
    /// </exception>
    /// <param name="setAsideUnopenable">
    /// True: a file that SQLite refuses to open or to write for the file's own sake (no permission on it, it cannot be
    /// opened, it is read-only: <c>PERM</c>, <c>CANTOPEN</c>, <c>READONLY</c>) is moved aside, once and under the lock, and
    /// a new index is made, as for a damaged one. That is the file of another user after the owner of a volume changed.
    /// When the move or the new file fails too, the first failure is thrown. False: such a file is a <see cref="SqliteException"/>.
    /// </param>
    /// <exception cref="SqliteException">The file could not be opened or written: no access, a full or failing disk, held by a foreign program.</exception>
    public static SegmentIndex OpenOrRebuild(string path, ISegmentStore store, TimeProvider time, out IndexRecovery recovery, bool fill = true, bool verify = true, bool setAsideUnopenable = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        // Before the file is looked at, let alone moved aside: it may be another index's, in use.
        FileStream held = Hold(full);
        SegmentIndex index;
        bool made;
        string? setAside = null;
        try
        {
            try
            {
                (index, made, setAside) = Open(full, held, time, verify);
            }
            catch (SqliteException error) when (setAsideUnopenable && IsUnopenable(error) && File.Exists(full))
            {
                // Once: a new file that cannot be made either is the directory's fault, not the file's.
                string aside;
                try
                {
                    aside = SetAside(full, time, withDatabase: true);
                    (index, made, _) = Open(full, held, time, verify);
                }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException or SqliteException)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
                    throw;
                }

                setAside = aside;
            }
        }
        catch
        {
            held.Dispose();
            throw;
        }

        try
        {
            // Only a file that was there and usable vouches for anything; a new one starts with nothing known.
            index._checked = verify && !made;
            SqliteException? wholeBeforeFailure = made ? null : index.LoadWholeBefore(time.GetUtcNow());

            IndexRecovery reconciled = fill ? index.AddMissing(store) : new IndexRecovery(Rebuilt: false, Added: 0, Removed: 0, SetAside: null);
            recovery = reconciled with { Rebuilt = made, SetAside = setAside, WholeBeforeFailure = wholeBeforeFailure };
            return index;
        }
        catch
        {
            index.Dispose();
            throw;
        }
    }

    /// <summary>Looks at the file and opens it, moving a damaged one aside first. Called with the lock held.</summary>
    private static (SegmentIndex Index, bool Made, string? SetAside) Open(string full, FileStream held, TimeProvider time, bool verify)
    {
        string? setAside = null;
        IndexFileState state = SegmentIndexSchema.Inspect(full, verify);
        if (state == IndexFileState.Damaged)
        {
            setAside = SetAside(full, time, withDatabase: true);
        }
        else if (state == IndexFileState.Missing && (File.Exists(full + "-wal") || File.Exists(full + "-shm")))
        {
            // The log of a database that is gone: left in place it would be read as the log of the new one.
            setAside = SetAside(full, time, withDatabase: false);
        }

        bool made = state != IndexFileState.Usable;
        return (new SegmentIndex(full, SegmentIndexSchema.OpenWriter(full, create: made), held, time), made, setAside);
    }

    /// <summary>SQLite's PERM (3), READONLY (8) and CANTOPEN (14), extended codes included: the file, not the disk and not another program.</summary>
    private static bool IsUnopenable(SqliteException error) => (error.SqliteErrorCode & 0xFF) is 3 or 8 or 14;

    /// <summary>
    /// Takes the lock file beside the index, which the index keeps open, shared with nobody, for as long
    /// as it lives. The file is removed when it is closed; one that a killed process left is simply taken.
    /// </summary>
    private static FileStream Hold(string path)
    {
        string name = path + SegmentIndexSchema.LockSuffix;
        try
        {
            return new FileStream(name, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new SegmentIndexException(
                $"The segment index at {path} is in use: its lock file {name} is held by another index, in this process or another, or cannot be made. One recordings location has one index.",
                error);
        }
    }

    /// <summary>
    /// Moves the file, and the files that belong to it (its log, its shared memory, the note that a check
    /// found it damaged), to a name beside it. The log files go first: if the move is cut short, what
    /// stays is a database without its log, which the next start looks at afresh. Without the database
    /// (there is none), the result is the name its log files were moved under, with <c>-wal</c> and <c>-shm</c> added.
    /// </summary>
    private static string SetAside(string path, TimeProvider time, bool withDatabase)
    {
        string[] suffixes = ["-wal", "-shm", SegmentIndexSchema.DamagedSuffix];
        string stamp = time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        string target = $"{path}.unusable-{stamp}";
        for (int again = 2; File.Exists(target) || suffixes.Any(suffix => File.Exists(target + suffix)); again++)
        {
            target = $"{path}.unusable-{stamp}-{again.ToString(CultureInfo.InvariantCulture)}";
        }

        foreach (string suffix in suffixes)
        {
            if (File.Exists(path + suffix))
            {
                File.Move(path + suffix, target + suffix);
            }
        }

        if (withDatabase)
        {
            File.Move(path, target);
        }

        return target;
    }

    /// <summary>The recorder began a segment: its file exists and holds <paramref name="sizeBytes"/> of header.</summary>
    public void Opened(SegmentId id, long sizeBytes)
    {
        SegmentId key = Key(id);
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_openGate)
        {
            if (_open.TryGetValue(key, out OpenSegment? before) && before.Closed)
            {
                Interlocked.Decrement(ref _pendingWrites);
            }

            _open[key] = new OpenSegment { SizeBytes = Math.Max(0, sizeBytes) };
        }
    }

    /// <summary>A fragment was appended: the segment now has this size and length, and a keyframe at the place given.</summary>
    public void Grown(SegmentId id, long sizeBytes, long durationTicks, KeyframeEntry keyframe) => Grown(id, sizeBytes, durationTicks, keyframe, audio: null);

    /// <summary>
    /// The segment grew: it now has this size and length, a keyframe at the place given unless <paramref name="keyframe"/>
    /// is null (only audio was appended), and, when <paramref name="audio"/> is not null, this audio track so far. The audio
    /// is the whole track up to now, not what was added, so a growth left out loses nothing a later one does not carry.
    /// </summary>
    public void Grown(SegmentId id, long sizeBytes, long durationTicks, KeyframeEntry? keyframe, SegmentAudioInfo? audio)
    {
        SegmentId key = Key(id);
        lock (_openGate)
        {
            if (_open.TryGetValue(key, out OpenSegment? open) && !open.Closed)
            {
                open.SizeBytes = Math.Max(0, sizeBytes);
                open.DurationTicks = Math.Clamp(durationTicks, 0, MaxSegmentTicks);
                if (keyframe is { } entry && open.Keyframes.Count < MaxKeyframes)
                {
                    open.Keyframes.Add(entry);
                }

                if (audio is not null)
                {
                    open.Audio = audio;
                }
            }
        }
    }

    /// <summary>
    /// The audio track of a segment: its format, the place of each fragment, the spans filled with silence and when it was
    /// expired. Null when the segment has none or is not known. A row that recovery made from the file has the fragments and
    /// no filled spans: only the recorder knew which frames were silence it wrote.
    /// </summary>
    public SegmentAudioInfo? AudioOf(SegmentId id)
    {
        SegmentId key = Key(id);
        lock (_openGate)
        {
            if (_open.TryGetValue(key, out OpenSegment? open))
            {
                return open.Audio;
            }
        }

        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = Command(connection, SegmentIndexSql.Audio, key);
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var format = new AudioFormat(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), (byte[])reader.GetValue(3));
            DateTimeOffset? expired = reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4));
            return new SegmentAudioInfo(format, SegmentAudioInfo.UnpackFragments((byte[])reader.GetValue(5)), SegmentAudioInfo.UnpackFilled((byte[])reader.GetValue(6)), expired);
        }
        finally
        {
            ReturnReader(connection);
        }
    }

    /// <summary>
    /// The audio of each segment of one stream that touches [from, to) and has any, by the segment's start: its format and
    /// when it was expired, without the fragment places. One read for a whole listing, where <see cref="AudioOf(SegmentId)"/>
    /// is one per segment. A segment being written has its audio here as soon as a growth reported it.
    /// </summary>
    public IReadOnlyDictionary<DateTimeOffset, SegmentAudioSummary> AudioIn(string cameraId, StreamRole stream, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        var found = new Dictionary<DateTimeOffset, SegmentAudioSummary>();
        if (to <= from)
        {
            return found;
        }

        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = SegmentIndexSql.AudioRange;
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$stream", StreamNumber(stream));
            command.Parameters.AddWithValue("$low", from.ToUnixTimeMilliseconds() - MaxSegmentMs);
            command.Parameters.AddWithValue("$high", to.ToUnixTimeMilliseconds());
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                var format = new AudioFormat(reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), (byte[])reader.GetValue(4));
                DateTimeOffset? expired = reader.IsDBNull(5) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5));
                found[DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0))] = new SegmentAudioSummary(format, expired);
            }
        }
        finally
        {
            ReturnReader(connection);
        }

        lock (_openGate)
        {
            foreach ((SegmentId id, OpenSegment open) in _open)
            {
                if (open.Audio is { } audio && id.Stream == stream && string.Equals(id.CameraId, cameraId, StringComparison.Ordinal))
                {
                    found[id.StartUtc] = new SegmentAudioSummary(audio.Format, audio.ExpiredAt);
                }
            }
        }

        return found;
    }

    /// <summary>The audio of a segment, for whoever has a camera, stream and start in Unix milliseconds.</summary>
    public SegmentAudioInfo? AudioOf(string cameraId, StreamRole stream, long startMs) =>
        AudioOf(new SegmentId(cameraId, stream, DateTimeOffset.FromUnixTimeMilliseconds(startMs)));

    /// <summary>
    /// The closed segments of one stream whose audio is still there and that start before <paramref name="before"/>,
    /// oldest first, at most <paramref name="limit"/>: what an audio expiry (D18) looks at. A segment being written is never
    /// among them. Whether each has ended before its cutoff is for <c>AudioExpiry</c> to say.
    /// </summary>
    public IReadOnlyList<IndexedSegment> AudioToExpire(string cameraId, StreamRole stream, DateTimeOffset before, int limit)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        HashSet<SegmentId>? open = OpenIds();
        var found = new List<IndexedSegment>();
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = Command(connection, SegmentIndexSql.AudioToExpire);
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$stream", StreamNumber(stream));
            command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$limit", limit);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = new SegmentId(cameraId, stream, DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)));
                if (open is null || !open.Contains(id))
                {
                    found.Add(new IndexedSegment(id, reader.GetInt64(1), reader.GetInt64(2), Open: false));
                }
            }
        }
        finally
        {
            ReturnReader(connection);
        }

        return found;
    }

    /// <summary>
    /// The segment's audio was overwritten in place and the file made durable (D18): its row says so, from
    /// <paramref name="at"/>. A row expired already keeps its time; a segment without an audio row is skipped.
    /// </summary>
    /// <returns>True when the row was marked now.</returns>
    /// <exception cref="SqliteException">The row could not be written.</exception>
    public bool AudioExpired(SegmentId id, DateTimeOffset at)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using Lock.Scope writing = _writeGate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using SqliteCommand command = Command(_writer, SegmentIndexSql.ExpireAudio, Key(id));
        command.Parameters.AddWithValue("$expired", at.ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// The segment is finished: it becomes a row, with its keyframes, in one transaction.
    /// <para>
    /// A row that cannot be written (a foreign program holds the database, the disk is full) is not the
    /// recorder's problem, so this does not throw for it. The segment stays in memory as closed, is still
    /// found by <see cref="Find"/>, <see cref="Segments"/> and <see cref="Coverage"/> (not by the reads of
    /// closed rows, which retention uses), and counts in <see cref="IndexTotals.OpenBytes"/>. The write is
    /// tried again by the next writer call that comes at least <see cref="RetryWritesEvery"/> later and by
    /// every <see cref="AddMissing"/>; meanwhile <see cref="PendingWrites"/> and
    /// <see cref="LastWriteFailure"/> say so. The writing connection waits one second for a lock, so one
    /// call holds the writing thread for about a second at most, once per retry interval. If the process
    /// ends first, the file gets its row at the next start like any file without one.
    /// </para>
    /// </summary>
    public void Closed(SegmentId id)
    {
        SegmentId key = Key(id);
        lock (_openGate)
        {
            if (_open.TryGetValue(key, out OpenSegment? open) && !open.Closed)
            {
                open.Closed = true;
                Interlocked.Increment(ref _pendingWrites);
            }
        }

        WritePending(force: false);
    }

    /// <summary>
    /// The files of these segments are gone: their rows go, all of them or none. An id that has no row is
    /// skipped. This is the only way a row leaves the index.
    /// </summary>
    /// <exception cref="SqliteException">The rows could not be removed; none was.</exception>
    public void Removed(IReadOnlyCollection<SegmentId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ids.Count == 0)
        {
            return;
        }

        WritePending(force: false);
        using Lock.Scope writing = _writeGate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using SqliteTransaction transaction = _writer.BeginTransaction();
        using SqliteCommand segment = Command(transaction, SegmentIndexSql.DeleteSegment);
        using SqliteCommand keyframes = Command(transaction, SegmentIndexSql.DeleteKeyframes);
        using SqliteCommand audio = Command(transaction, SegmentIndexSql.DeleteAudio);
        foreach (SegmentId id in ids)
        {
            SegmentId key = Key(id);
            Bind(segment, key);
            segment.ExecuteNonQuery();
            Bind(keyframes, key);
            keyframes.ExecuteNonQuery();
            Bind(audio, key);
            audio.ExecuteNonQuery();
        }

        transaction.Commit();
        lock (_openGate)
        {
            // A closed segment whose row was still waiting to be written is gone with its file too.
            foreach (SegmentId id in ids)
            {
                SegmentId key = Key(id);
                if (_open.TryGetValue(key, out OpenSegment? open) && open.Closed)
                {
                    _open.Remove(key);
                    Interlocked.Decrement(ref _pendingWrites);
                }
            }
        }

        if (_removedDuringScan is { } removed)
        {
            foreach (SegmentId id in ids)
            {
                removed.Add(Key(id));
            }
        }

        foreach (SegmentId id in ids)
        {
            _removing.TryRemove(Key(id), out _);
        }
    }

    /// <summary>
    /// Retention is about to delete this segment's file, and its row goes only after (<see cref="Removed"/>): from now on
    /// <see cref="IsRemoving"/> says so, and a reader of footage leaves it out rather than take a file retention deleted for one
    /// gone by other means. Held in memory until <see cref="Removed"/> or <see cref="NotRemoving"/>; for a row whose removal
    /// failed that is the next pass of retention, which plans it again, finds no file and removes it.
    /// </summary>
    public void Removing(SegmentId id) => _removing.TryAdd(Key(id), 0);

    /// <summary>Retention's delete of this segment's file failed: the file is there and the segment is listed again.</summary>
    public void NotRemoving(SegmentId id) => _removing.TryRemove(Key(id), out _);

    /// <summary>
    /// The file of this segment is not there: its row goes. For a caller that went to open one segment
    /// and found the store has none, which is the only proof of absence the index accepts.
    /// </summary>
    /// <exception cref="SqliteException">The row could not be removed.</exception>
    public void Forget(SegmentId id) => Removed([id]);

    /// <summary>
    /// Footage was dropped. A drop of the same stream with the same start is the same drop, and keeps the
    /// later end. A drop longer than a day is written as a row per day, all or none
    /// (<see cref="MaxDropMs"/>), and one longer than <see cref="MaxDropRows"/> days is cut there.
    /// </summary>
    /// <exception cref="SqliteException">The drop could not be written.</exception>
    public void Dropped(DropRange drop)
    {
        RequireCameraId(drop.CameraId);
        if (!Enum.IsDefined(drop.Cause))
        {
            throw new ArgumentOutOfRangeException(nameof(drop), drop.Cause, "Unknown cause of a drop.");
        }

        long start = drop.Start.ToUnixTimeMilliseconds();
        long end = Math.Min(drop.End.ToUnixTimeMilliseconds(), start + (MaxDropRows * MaxDropMs));
        WritePending(force: false);
        using Lock.Scope writing = _writeGate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using SqliteTransaction transaction = _writer.BeginTransaction();
        using SqliteCommand command = Command(transaction, SegmentIndexSql.UpsertDrop);
        command.Parameters.AddWithValue("$camera", drop.CameraId);
        command.Parameters.AddWithValue("$stream", StreamNumber(drop.Stream));
        command.Parameters.AddWithValue("$cause", (int)drop.Cause);
        SqliteParameter from = command.Parameters.Add("$start", SqliteType.Integer);
        SqliteParameter to = command.Parameters.Add("$end", SqliteType.Integer);
        long pieceStart = start;
        do
        {
            long pieceEnd = Math.Min(end, pieceStart + MaxDropMs);
            from.Value = pieceStart;
            to.Value = pieceEnd;
            command.ExecuteNonQuery();
            pieceStart = pieceEnd;
        }
        while (pieceStart < end);

        transaction.Commit();
    }

    /// <summary>
    /// Forgets the drops that ended before <paramref name="before"/>, and says how many rows went. Nothing
    /// else removes a drop, so whoever removes old footage calls this with the start of the oldest footage kept.
    /// </summary>
    /// <exception cref="SqliteException">The drops could not be removed.</exception>
    public int ForgetDropsBefore(DateTimeOffset before)
    {
        WritePending(force: false);
        using Lock.Scope writing = _writeGate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using SqliteCommand command = Command(transaction: null, SegmentIndexSql.ForgetDrops);
        command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// The segments of one stream that touch [from, to), in order of start, open ones included. A segment
    /// without length touches the range when it starts in it. The whole answer is in memory: ask for
    /// what a player needs, not for a month.
    /// </summary>
    public IReadOnlyList<IndexedSegment> Segments(string cameraId, StreamRole stream, DateTimeOffset from, DateTimeOffset to) =>
        [.. InRange(cameraId, stream, from, to)];

    /// <summary>
    /// Whether retention is deleting this segment's file, or deleted it while its row stayed (<see cref="Removing"/>). Only a
    /// reader of footage leaves such a segment out; retention, which plans the row again, and the release of an id, which must
    /// see every row, do not.
    /// </summary>
    public bool IsRemoving(SegmentId id) => !_removing.IsEmpty && _removing.ContainsKey(Key(id));

    /// <summary>The segment as the index has it, open or closed; null when it has none.</summary>
    public IndexedSegment? Find(SegmentId id)
    {
        SegmentId key = Key(id);
        lock (_openGate)
        {
            if (_open.TryGetValue(key, out OpenSegment? open))
            {
                return new IndexedSegment(key, open.DurationTicks, open.SizeBytes, Open: !open.Closed);
            }
        }

        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = Command(connection, SegmentIndexSql.Find, key);
            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() ? new IndexedSegment(key, reader.GetInt64(0), reader.GetInt64(1), Open: false) : null;
        }
        finally
        {
            ReturnReader(connection);
        }
    }

    /// <summary>
    /// The keyframes of a segment in the order they were reported. Null when the index has none for it:
    /// the segment is not known, or its row was made from the file by <see cref="AddMissing"/>.
    /// </summary>
    public IReadOnlyList<KeyframeEntry>? Keyframes(SegmentId id)
    {
        SegmentId key = Key(id);
        lock (_openGate)
        {
            if (_open.TryGetValue(key, out OpenSegment? open))
            {
                return [.. open.Keyframes];
            }
        }

        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = Command(connection, SegmentIndexSql.Keyframes, key);
            return command.ExecuteScalar() is byte[] packed ? Unpack(packed) : null;
        }
        finally
        {
            ReturnReader(connection);
        }
    }

    /// <summary>
    /// The keyframe to show for a moment: the last at or before it in the segment holding it. Null when no segment holds the
    /// moment (it falls in a gap, or before the segment's first keyframe). A segment whose row has no keyframe offsets answers
    /// with <see cref="StillPlace.FromFile"/> set, and only the segment filled in.
    /// </summary>
    public StillPlace? KeyframeAt(string cameraId, StreamRole stream, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(cameraId);

        // The segment that starts last at or before the moment and has not ended: the same rows a player would be given.
        IndexedSegment? holder = null;
        foreach (IndexedSegment segment in InRange(cameraId, stream, at, at.AddTicks(1)))
        {
            if (segment.Id.StartUtc <= at && at < segment.EndUtc && (holder is null || segment.Id.StartUtc >= holder.Id.StartUtc))
            {
                holder = segment;
            }
        }

        if (holder is null)
        {
            // A moment past the last fragment written of the segment being written is not a gap: it is the live edge, and the
            // picture is not there yet (not "not there"). Nothing is read for it.
            return OpenSegmentStartedBy(cameraId, stream, at) is { } growing
                ? new StillPlace(growing, 0, 0, 0, growing.Id.StartUtc, FromFile: false, SegmentOpen: true)
                : null;
        }

        if (holder.Open)
        {
            // The segment is being written: no picture is made from it, so its keyframes are not copied under the writer's lock.
            return new StillPlace(holder, 0, 0, 0, holder.Id.StartUtc, FromFile: false, SegmentOpen: true);
        }

        if (Keyframes(holder.Id) is not { Count: > 0 } keyframes)
        {
            return new StillPlace(holder, 0, 0, 0, holder.Id.StartUtc, FromFile: true, holder.Open);
        }

        int found = -1;
        for (int i = 0; i < keyframes.Count; i++)
        {
            if (TimeOf(holder, keyframes[i]) <= at)
            {
                found = i;
            }
        }

        if (found < 0)
        {
            return null;
        }

        // The first fragment follows the init segment directly, and each ends where the next starts.
        long end = found + 1 < keyframes.Count ? keyframes[found + 1].ByteOffset : holder.SizeBytes;
        return new StillPlace(holder, keyframes[0].ByteOffset, keyframes[found].ByteOffset, end, TimeOf(holder, keyframes[found]), FromFile: false, holder.Open);
    }

    /// <summary>The segment of a stream being written that started at or before the moment (the newest such); null when none is.</summary>
    private IndexedSegment? OpenSegmentStartedBy(string cameraId, StreamRole stream, DateTimeOffset at)
    {
        IndexedSegment? newest = null;
        lock (_openGate)
        {
            foreach ((SegmentId id, OpenSegment open) in _open)
            {
                if (!open.Closed
                    && id.Stream == stream
                    && string.Equals(id.CameraId, cameraId, StringComparison.Ordinal)
                    && id.StartUtc <= at
                    && (newest is null || id.StartUtc > newest.Id.StartUtc))
                {
                    newest = new IndexedSegment(id, open.DurationTicks, open.SizeBytes, Open: true);
                }
            }
        }

        return newest;
    }

    /// <summary>The time of a keyframe: the segment's start and the offset in the 90 kHz clock.</summary>
    private static DateTimeOffset TimeOf(IndexedSegment segment, KeyframeEntry keyframe) =>
        segment.Id.StartUtc.AddTicks(keyframe.TimeOffsetTicks * 1000L / 9);

    /// <summary>
    /// Where footage exists in [from, to): the segments' ranges, joined where one starts within
    /// <paramref name="joinWithin"/> of the end of the one before, and cut at the range asked for.
    /// The rows are folded as they are read, so a month of a stream costs no more memory than its ranges.
    /// </summary>
    public IReadOnlyList<TimeRange> Coverage(string cameraId, StreamRole stream, DateTimeOffset from, DateTimeOffset to, TimeSpan joinWithin) =>
        JoinedCoverage(cameraId, stream, from, to, joinWithin, out _);

    /// <summary>The rows the last <see cref="Days"/> read: the segments of the stream that touch the range. For tests.</summary>
    internal int LastDaysRows { get; private set; }

    private List<TimeRange> JoinedCoverage(string cameraId, StreamRole stream, DateTimeOffset from, DateTimeOffset to, TimeSpan joinWithin, out int rows)
    {
        var ranges = new List<TimeRange>();
        rows = 0;
        foreach (IndexedSegment segment in InRange(cameraId, stream, from, to))
        {
            rows++;
            DateTimeOffset start = segment.Id.StartUtc < from ? from : segment.Id.StartUtc;
            DateTimeOffset end = segment.EndUtc > to ? to : segment.EndUtc;
            if (end <= start)
            {
                continue;
            }

            if (ranges.Count > 0 && start - ranges[^1].End <= joinWithin)
            {
                ranges[^1] = ranges[^1] with { End = end > ranges[^1].End ? end : ranges[^1].End };
            }
            else
            {
                ranges.Add(new TimeRange(start, end));
            }
        }

        return ranges;
    }

    /// <summary>
    /// The footage of one stream per bucket of time: bucket i is [boundaries[i], boundaries[i + 1]). One pass over the
    /// rows of [boundaries[0], boundaries[last]) joins them as <see cref="Coverage"/> does, the drops of the stream are cut
    /// out as coverage cuts them, and the ranges that are left are shared out among the buckets they cross (a segment that
    /// crosses a boundary counts in both). No zone is known here: the caller makes the boundaries. A hole is a gap between
    /// two ranges longer than <paramref name="joinWithin"/>; it counts in the bucket where it starts, and only after that
    /// bucket's first footage. Dropped time is what the drops of the stream (a stall is not one) took inside the bucket.
    /// </summary>
    /// <exception cref="ArgumentException">Fewer than two boundaries, or boundaries not strictly ascending.</exception>
    public IReadOnlyList<DayStream> Days(string cameraId, StreamRole stream, IReadOnlyList<DateTimeOffset> boundaries, TimeSpan joinWithin)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(boundaries);
        if (boundaries.Count < 2)
        {
            throw new ArgumentException("There must be at least two boundaries.", nameof(boundaries));
        }

        for (int i = 1; i < boundaries.Count; i++)
        {
            if (boundaries[i] <= boundaries[i - 1])
            {
                throw new ArgumentException("The boundaries must be strictly ascending.", nameof(boundaries));
            }
        }

        int buckets = boundaries.Count - 1;
        DateTimeOffset from = boundaries[0];
        DateTimeOffset to = boundaries[buckets];
        List<TimeRange> joined = JoinedCoverage(cameraId, stream, from, to, joinWithin, out int rows);
        LastDaysRows = rows;

        // The drops of this stream inside the range. All of them are cut out of the footage; a stall is a hole and not a drop.
        var cuts = new List<TimeRange>();
        var dropped = new List<TimeRange>();
        foreach (DropRange drop in Drops(cameraId, from, to))
        {
            if (drop.Stream != stream)
            {
                continue;
            }

            var clipped = new TimeRange(drop.Start < from ? from : drop.Start, drop.End > to ? to : drop.End);
            if (clipped.End <= clipped.Start)
            {
                continue;
            }

            cuts.Add(clipped);
            if (drop.Cause != DropCause.Stall)
            {
                dropped.Add(clipped);
            }
        }

        List<TimeRange> ranges = CutOut(joined, MergeOverlapping(cuts));
        List<TimeRange> droppedMerged = MergeOverlapping(dropped);

        var recorded = new long[buckets];
        var droppedTicks = new long[buckets];
        var holes = new int[buckets];
        var first = new DateTimeOffset?[buckets];
        var last = new DateTimeOffset?[buckets];
        for (int r = 0; r < ranges.Count; r++)
        {
            TimeRange range = ranges[r];
            for (int b = BucketOf(boundaries, range.Start); b < buckets && boundaries[b] < range.End; b++)
            {
                DateTimeOffset start = range.Start > boundaries[b] ? range.Start : boundaries[b];
                DateTimeOffset end = range.End < boundaries[b + 1] ? range.End : boundaries[b + 1];
                if (end <= start)
                {
                    continue;
                }

                recorded[b] += (end - start).Ticks;
                first[b] ??= start;
                last[b] = end;
            }

            if (r + 1 < ranges.Count && ranges[r + 1].Start - range.End > joinWithin)
            {
                int at = BucketOf(boundaries, range.End);
                if (at < buckets && first[at] is not null)
                {
                    holes[at]++;
                }
            }
        }

        foreach (TimeRange drop in droppedMerged)
        {
            for (int b = BucketOf(boundaries, drop.Start); b < buckets && boundaries[b] < drop.End; b++)
            {
                DateTimeOffset start = drop.Start > boundaries[b] ? drop.Start : boundaries[b];
                DateTimeOffset end = drop.End < boundaries[b + 1] ? drop.End : boundaries[b + 1];
                if (end > start)
                {
                    droppedTicks[b] += (end - start).Ticks;
                }
            }
        }

        var days = new DayStream[buckets];
        for (int b = 0; b < buckets; b++)
        {
            days[b] = new DayStream(stream, recorded[b] / TimeSpan.TicksPerMillisecond, holes[b], droppedTicks[b] / TimeSpan.TicksPerMillisecond, first[b], last[b]);
        }

        return days;
    }

    /// <summary>The index of the last boundary at or before the moment (0 when it is before the first; the last boundary's index when it is at or past the end).</summary>
    private static int BucketOf(IReadOnlyList<DateTimeOffset> boundaries, DateTimeOffset moment)
    {
        int low = 0;
        int high = boundaries.Count - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (boundaries[middle] <= moment)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    private static List<TimeRange> MergeOverlapping(List<TimeRange> ranges)
    {
        if (ranges.Count < 2)
        {
            return ranges;
        }

        ranges.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<TimeRange>(ranges.Count) { ranges[0] };
        for (int i = 1; i < ranges.Count; i++)
        {
            TimeRange range = ranges[i];
            if (range.Start <= merged[^1].End)
            {
                merged[^1] = merged[^1] with { End = range.End > merged[^1].End ? range.End : merged[^1].End };
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }

    /// <summary>The ranges with the cuts taken out; both are ascending and the cuts do not overlap. One walk, never ranges times cuts.</summary>
    private static List<TimeRange> CutOut(List<TimeRange> ranges, List<TimeRange> cuts)
    {
        if (cuts.Count == 0)
        {
            return ranges;
        }

        var left = new List<TimeRange>(ranges.Count + cuts.Count);
        int c = 0;
        foreach (TimeRange range in ranges)
        {
            DateTimeOffset start = range.Start;
            while (c < cuts.Count && cuts[c].End <= start)
            {
                c++;
            }

            for (int k = c; k < cuts.Count && cuts[k].Start < range.End; k++)
            {
                if (cuts[k].Start > start)
                {
                    left.Add(new TimeRange(start, cuts[k].Start));
                }

                if (cuts[k].End > start)
                {
                    start = cuts[k].End;
                }
            }

            if (start < range.End)
            {
                left.Add(new TimeRange(start, range.End));
            }
        }

        return left;
    }

    /// <summary>
    /// Where footage of one stream is next from <paramref name="after"/> on: up to <paramref name="count"/> ranges, oldest
    /// first, joined like <see cref="Coverage"/> joins them, so that the first range starts where footage starts again
    /// after a gap and not at the next segment of the same run. A range that holds <paramref name="after"/> starts there,
    /// as coverage is cut at the start of the range asked for. The segment being written counts with the footage it holds.
    /// <para>
    /// One search of the key and no walk: at most <see cref="FootageRows"/> segments are read from <paramref name="after"/>
    /// on, so the answer costs the same a month back as a minute back. The near edge of every range is exact; the end of
    /// the last range is as far as those rows reach, which is short of the run's true end when the run is longer. Fewer
    /// than <paramref name="count"/> ranges come back for the same reason. Empty: no footage after <paramref name="after"/>.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than one.</exception>
    public IReadOnlyList<TimeRange> NextFootage(string cameraId, StreamRole stream, DateTimeOffset after, int count, TimeSpan joinWithin)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        long afterMs = after.ToUnixTimeMilliseconds();
        IEnumerable<IndexedSegment> segments = Footage(SegmentIndexSql.Next, cameraId, stream, after, DateTimeOffset.MaxValue, newestFirst: false, command =>
        {
            // No row is longer than the bound, so none that starts earlier than this can reach past the moment.
            command.Parameters.AddWithValue("$low", afterMs - MaxSegmentMs);
            command.Parameters.AddWithValue("$after", afterMs);
        });
        var ranges = new List<TimeRange>();
        foreach (IndexedSegment segment in segments)
        {
            DateTimeOffset start = segment.Id.StartUtc < after ? after : segment.Id.StartUtc;
            DateTimeOffset end = segment.EndUtc;
            if (end <= start)
            {
                continue;
            }

            if (ranges.Count > 0 && start - ranges[^1].End <= joinWithin)
            {
                ranges[^1] = ranges[^1] with { End = end > ranges[^1].End ? end : ranges[^1].End };
            }
            else if (ranges.Count == count)
            {
                // The range after the last one asked for: the last one ends where it does.
                break;
            }
            else
            {
                ranges.Add(new TimeRange(start, end));
            }
        }

        return ranges;
    }

    /// <summary>
    /// Where footage of one stream was last before <paramref name="before"/>: up to <paramref name="count"/> ranges, oldest
    /// first, the newest of them the nearest, joined like <see cref="Coverage"/> joins them. A range that holds
    /// <paramref name="before"/> ends there. The mirror of <see cref="NextFootage"/>, with the same bound: one search of
    /// the key that reads at most <see cref="FootageRows"/> segments back, so the end of every range is exact and the
    /// start of the oldest one is as far back as those rows reach. Empty: no footage before <paramref name="before"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than one.</exception>
    public IReadOnlyList<TimeRange> PreviousFootage(string cameraId, StreamRole stream, DateTimeOffset before, int count, TimeSpan joinWithin)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);

        // The first millisecond that is not before the moment given.
        long beforeMs = before.ToUnixTimeMilliseconds();
        if (DateTimeOffset.FromUnixTimeMilliseconds(beforeMs) < before)
        {
            beforeMs++;
        }

        IEnumerable<IndexedSegment> segments = Footage(SegmentIndexSql.Previous, cameraId, stream, DateTimeOffset.MinValue, before, newestFirst: true, command => command.Parameters.AddWithValue("$before", beforeMs));
        var ranges = new List<TimeRange>();
        foreach (IndexedSegment segment in segments)
        {
            DateTimeOffset start = segment.Id.StartUtc;
            DateTimeOffset end = segment.EndUtc > before ? before : segment.EndUtc;
            if (end <= start)
            {
                continue;
            }

            if (ranges.Count > 0 && ranges[^1].Start - end <= joinWithin)
            {
                // Segments of one stream may overlap (a clock step at a reconnect): the end widens too.
                ranges[^1] = new TimeRange(start < ranges[^1].Start ? start : ranges[^1].Start, end > ranges[^1].End ? end : ranges[^1].End);
            }
            else if (ranges.Count == count)
            {
                break;
            }
            else
            {
                ranges.Add(new TimeRange(start, end));
            }
        }

        ranges.Reverse();
        return ranges;
    }

    /// <summary>
    /// The oldest start and the newest end of the footage of each stream of a camera, the segment being written included:
    /// what the summary of a recording says. Three searches of the key per stream (the oldest start, the newest start, and
    /// the largest end of the rows within one row's length of it, as rows of one stream may overlap after a clock step), so
    /// it costs no more on a full volume than on an empty one. A stream without footage is not in the answer.
    /// </summary>
    public IReadOnlyList<FootageExtent> Extent(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        var extents = new List<FootageExtent>(2);
        foreach (StreamRole stream in (StreamRole[])[StreamRole.Main, StreamRole.Sub])
        {
            DateTimeOffset? oldest = null;
            DateTimeOffset? newest = null;
            foreach (IndexedSegment segment in OpenIn(cameraId, stream, DateTimeOffset.MinValue, DateTimeOffset.MaxValue))
            {
                if (segment.DurationTicks > 0)
                {
                    oldest = oldest is { } o && o <= segment.Id.StartUtc ? o : segment.Id.StartUtc;
                    newest = newest is { } n && n >= segment.EndUtc ? n : segment.EndUtc;
                }
            }

            SqliteConnection connection = RentReader();
            try
            {
                using (SqliteCommand command = Command(connection, SegmentIndexSql.Oldest))
                {
                    command.Parameters.AddWithValue("$camera", cameraId);
                    command.Parameters.AddWithValue("$stream", StreamNumber(stream));
                    if (command.ExecuteScalar() is long start)
                    {
                        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(start);
                        oldest = oldest is { } o && o <= at ? o : at;
                    }
                }

                long? newestStart;
                using (SqliteCommand command = Command(connection, SegmentIndexSql.Newest))
                {
                    command.Parameters.AddWithValue("$camera", cameraId);
                    command.Parameters.AddWithValue("$stream", StreamNumber(stream));
                    newestStart = command.ExecuteScalar() as long?;
                }

                if (newestStart is { } latest)
                {
                    // Segments of one stream may overlap (a clock step at a reconnect), so the newest end is the
                    // largest of the rows that start within one row's length of the newest start: one more bounded search.
                    using SqliteCommand command = Command(connection, SegmentIndexSql.NewestEnd);
                    command.Parameters.AddWithValue("$camera", cameraId);
                    command.Parameters.AddWithValue("$stream", StreamNumber(stream));
                    command.Parameters.AddWithValue("$low", latest - MaxSegmentMs);
                    if (command.ExecuteScalar() is long endTicks)
                    {
                        // The end in 90 kHz ticks since the epoch, in .NET ticks as IndexedSegment.EndUtc counts it.
                        DateTimeOffset end = DateTimeOffset.UnixEpoch.AddTicks(endTicks * 1000 / 9);
                        newest = newest is { } n && n >= end ? n : end;
                    }
                }
            }
            finally
            {
                ReturnReader(connection);
            }

            if (oldest is { } first && newest is { } last)
            {
                extents.Add(new FootageExtent(stream, first, last));
            }
        }

        return extents;
    }

    /// <summary>
    /// The drops of a camera, of both streams, that touch [from, to), in order of start. The read looks
    /// back one day before <paramref name="from"/> and no further, which is enough because no row is
    /// longer; the rows of one long drop are given back as the one drop they were, as far as they were read.
    /// </summary>
    public IReadOnlyList<DropRange> Drops(string cameraId, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        var drops = new List<DropRange>();
        var lastOf = new Dictionary<(long Stream, long Cause), int>();
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = SegmentIndexSql.Drops;
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$low", from.ToUnixTimeMilliseconds() - MaxDropMs);
            command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                long number = reader.GetInt64(0);
                StreamRole stream = StreamOf(number);
                DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1));
                DateTimeOffset end = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2));
                long cause = reader.GetInt64(3);
                if (lastOf.TryGetValue((number, cause), out int last) && drops[last].End == start)
                {
                    drops[last] = drops[last] with { End = end };
                }
                else
                {
                    lastOf[(number, cause)] = drops.Count;
                    drops.Add(new DropRange(cameraId, stream, start, end, (DropCause)cause));
                }
            }
        }
        finally
        {
            ReturnReader(connection);
        }

        return drops;
    }

    /// <summary>
    /// Every closed segment, ordered by camera, stream and start, as one list. On a full volume that is
    /// millions of rows and some hundreds of megabytes: a caller that only walks them uses
    /// <see cref="ClosedSegments"/>, <see cref="ClosedBefore"/> or <see cref="OldestClosed"/>.
    /// </summary>
    public IReadOnlyList<IndexedSegment> AllClosed() => [.. ClosedSegments()];

    /// <summary>
    /// Every closed segment, ordered by camera, stream and start, read as it is asked for. It is read in
    /// pages of a few thousand rows, each a search by key that begins after the last row of the page
    /// before, so the memory is one page however many rows there are, and no read of the database stays
    /// open while the caller works on a page (an open read would keep the write-ahead log from being cut back).
    /// <para>
    /// It is therefore not one moment's picture: a segment that closes or is removed while the rows are
    /// walked is seen or not, depending on where the walk is. A segment that is open, or closed with its
    /// row not written yet, is never in it. The same holds for <see cref="ClosedBefore"/> and <see cref="OldestClosed"/>.
    /// </para>
    /// </summary>
    public IEnumerable<IndexedSegment> ClosedSegments() =>
        Paged(SegmentIndexSql.ClosedFirstPage, SegmentIndexSql.ClosedNextPage, long.MaxValue, int.MaxValue);

    /// <summary>
    /// The closed segments across all cameras and streams, oldest start first: the order in which
    /// retention frees space. The walk ends after <paramref name="maxRows"/> segments, or as soon as the
    /// segments given add up to <paramref name="maxBytes"/> or more, whichever comes first; so asking for
    /// the bytes to free gives just enough segments to free them. Read in pages along the index on the
    /// start time, like <see cref="ClosedSegments"/>.
    /// </summary>
    public IEnumerable<IndexedSegment> OldestClosed(long maxBytes = long.MaxValue, int maxRows = int.MaxValue) =>
        Paged(SegmentIndexSql.OldestFirstPage, SegmentIndexSql.OldestNextPage, maxBytes, maxRows);

    /// <summary>
    /// The closed segments of one stream that start before <paramref name="before"/>, oldest first: what
    /// has aged out for a camera whose retention is counted in days. Read in pages by key, like <see cref="ClosedSegments"/>.
    /// </summary>
    public IEnumerable<IndexedSegment> ClosedBefore(string cameraId, StreamRole stream, DateTimeOffset before)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        long streamNumber = StreamNumber(stream);

        // The first millisecond that is not before the moment given.
        long beforeMs = before.ToUnixTimeMilliseconds();
        if (DateTimeOffset.FromUnixTimeMilliseconds(beforeMs) < before)
        {
            beforeMs++;
        }

        return Walk();

        IEnumerable<IndexedSegment> Walk()
        {
            var page = new List<IndexedSegment>(SegmentIndexSql.PageSize);
            long after = long.MinValue;
            int read;
            do
            {
                page.Clear();
                HashSet<SegmentId>? open = OpenIds();
                read = 0;
                SqliteConnection connection = RentReader();
                try
                {
                    using SqliteCommand command = Command(connection, SegmentIndexSql.ClosedBefore);
                    command.Parameters.AddWithValue("$camera", cameraId);
                    command.Parameters.AddWithValue("$stream", streamNumber);
                    command.Parameters.AddWithValue("$after", after);
                    command.Parameters.AddWithValue("$before", beforeMs);
                    command.Parameters.AddWithValue("$limit", SegmentIndexSql.PageSize);
                    using SqliteDataReader reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        after = reader.GetInt64(0);
                        read++;
                        var id = new SegmentId(cameraId, stream, DateTimeOffset.FromUnixTimeMilliseconds(after));
                        if (open is null || !open.Contains(id))
                        {
                            page.Add(new IndexedSegment(id, reader.GetInt64(1), reader.GetInt64(2), Open: false));
                        }
                    }
                }
                finally
                {
                    ReturnReader(connection);
                }

                foreach (IndexedSegment segment in page)
                {
                    yield return segment;
                }
            }
            while (read == SegmentIndexSql.PageSize);
        }
    }

    /// <summary>
    /// Every stream that has at least one closed row, ordered by camera and stream: the cameras that still have footage on
    /// the volume, those that are configured and those that are not (a removed camera's footage stays until it ages out).
    /// Open segments and closed ones whose row is not written yet do not count. One search of the key per stream, so it
    /// costs no more on a full volume than on an empty one.
    /// </summary>
    public IReadOnlyList<(string CameraId, StreamRole Stream)> ClosedStreams()
    {
        var streams = new List<(string CameraId, StreamRole Stream)>();
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand first = Command(connection, SegmentIndexSql.FirstStream);
            using SqliteCommand next = Command(connection, SegmentIndexSql.NextStream);
            SqliteParameter camera = next.Parameters.Add("$camera", SqliteType.Text);
            SqliteParameter stream = next.Parameters.Add("$stream", SqliteType.Integer);
            SqliteCommand command = first;
            while (true)
            {
                using SqliteDataReader reader = command.ExecuteReader();
                if (!reader.Read())
                {
                    return streams;
                }

                string id = reader.GetString(0);
                long number = reader.GetInt64(1);
                streams.Add((id, StreamOf(number)));
                camera.Value = id;
                stream.Value = number;
                command = next;
            }
        }
        finally
        {
            ReturnReader(connection);
        }
    }

    /// <summary>
    /// The length of a segment in 90 kHz ticks as its file says, from its whole fragments, read the way a reconcile reads
    /// it: zero when nothing in it can be read, null when the store does not have it. For a caller that must not take a
    /// row's word for it, such as retention before it deletes a file whose size is not the row's.
    /// </summary>
    public static long? DurationInFile(ISegmentStore store, SegmentId id)
    {
        ArgumentNullException.ThrowIfNull(store);
        return DurationOf(store, id, out _);
    }

    private int _streamUsageReads;

    /// <summary>How many times <see cref="StreamUsage"/> has read the streams. For tests that pin how often a pass pays for it.</summary>
    public int StreamUsageReads => Volatile.Read(ref _streamUsageReads);

    private int _streamWindowReads;

    /// <summary>How many streams' windows <see cref="StreamUsage"/> has added up. For tests that pin how often a pass pays for a week of rows.</summary>
    public int StreamWindowReads => Volatile.Read(ref _streamWindowReads);

    /// <summary>
    /// For every stream that has a closed row: its rows and bytes, the oldest start and the newest end of its footage,
    /// and the bytes, first start and covered time of the rows that start at or after the moment <paramref name="windowFrom"/> gives
    /// the stream, for the streams it gives one: a caller that holds a stream's rate gives none and does not read its rows. The bytes of a stream
    /// are a read of all its rows along the key (the table is clustered on it): milliseconds for a few hundred thousand
    /// rows, and no more than the stream has. The rest are searches of the key and a read of the rows since.
    /// Open segments, and closed ones whose row is not written yet, are not in it.
    /// </summary>
    public IReadOnlyList<StreamUsage> StreamUsage(Func<string, StreamRole, DateTimeOffset?> windowFrom)
    {
        ArgumentNullException.ThrowIfNull(windowFrom);
        Interlocked.Increment(ref _streamUsageReads);
        var usage = new List<StreamUsage>();
        foreach ((string camera, StreamRole stream) in ClosedStreams())
        {
            long number = StreamNumber(stream);
            long segments = 0;
            long bytes = 0;
            long windowBytes = 0;
            long? windowFirst = null;
            long windowTicks = 0;
            DateTimeOffset? oldest = null;
            DateTimeOffset? newestEnd = null;
            SqliteConnection connection = RentReader();
            try
            {
                using (SqliteCommand command = Command(connection, SegmentIndexSql.StreamSum))
                {
                    command.Parameters.AddWithValue("$camera", camera);
                    command.Parameters.AddWithValue("$stream", number);
                    using SqliteDataReader reader = command.ExecuteReader();
                    if (reader.Read())
                    {
                        segments = reader.GetInt64(0);
                        bytes = reader.GetInt64(1);
                    }
                }

                if (windowFrom(camera, stream) is { } since)
                {
                    using SqliteCommand command = Command(connection, SegmentIndexSql.StreamSince);
                    Interlocked.Increment(ref _streamWindowReads);
                    command.Parameters.AddWithValue("$camera", camera);
                    command.Parameters.AddWithValue("$stream", number);
                    command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
                    using SqliteDataReader reader = command.ExecuteReader();
                    if (reader.Read())
                    {
                        windowBytes = reader.GetInt64(0);
                        windowFirst = reader.IsDBNull(1) ? null : reader.GetInt64(1);
                        windowTicks = reader.GetInt64(2);
                    }
                }

                using (SqliteCommand command = Command(connection, SegmentIndexSql.Oldest))
                {
                    command.Parameters.AddWithValue("$camera", camera);
                    command.Parameters.AddWithValue("$stream", number);
                    if (command.ExecuteScalar() is long start)
                    {
                        oldest = DateTimeOffset.FromUnixTimeMilliseconds(start);
                    }
                }

                long? newestStart;
                using (SqliteCommand command = Command(connection, SegmentIndexSql.Newest))
                {
                    command.Parameters.AddWithValue("$camera", camera);
                    command.Parameters.AddWithValue("$stream", number);
                    newestStart = command.ExecuteScalar() as long?;
                }

                if (newestStart is { } latest)
                {
                    using SqliteCommand command = Command(connection, SegmentIndexSql.NewestEnd);
                    command.Parameters.AddWithValue("$camera", camera);
                    command.Parameters.AddWithValue("$stream", number);
                    command.Parameters.AddWithValue("$low", latest - MaxSegmentMs);
                    if (command.ExecuteScalar() is long endTicks)
                    {
                        newestEnd = DateTimeOffset.UnixEpoch.AddTicks(endTicks * 1000 / 9);
                    }
                }
            }
            finally
            {
                ReturnReader(connection);
            }

            usage.Add(new StreamUsage(
                camera,
                stream,
                segments,
                bytes,
                oldest,
                newestEnd,
                windowBytes,
                windowFirst is { } first ? DateTimeOffset.FromUnixTimeMilliseconds(first) : null,
                TimeSpan.FromTicks(windowTicks * 1000 / 9)));
        }

        return usage;
    }

    /// <summary>
    /// The count and bytes of the closed segments, kept by the database with every change, and the bytes
    /// of the segments in memory. They account for everything on disk only while <see cref="IsComplete"/> is true.
    /// </summary>
    public IndexTotals Totals()
    {
        long segments;
        long closedBytes;
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = SegmentIndexSql.Totals;
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read())
            {
                throw new SegmentIndexException($"The segment index at {_path} has lost its totals row.");
            }

            segments = reader.GetInt64(0);
            closedBytes = reader.GetInt64(1);
        }
        finally
        {
            ReturnReader(connection);
        }

        lock (_openGate)
        {
            long openBytes = 0;
            foreach (OpenSegment open in _open.Values)
            {
                openBytes += open.SizeBytes;
            }

            return new IndexTotals(segments, closedBytes, openBytes);
        }
    }

    /// <summary>
    /// Gives a row to every segment the store lists and the index lacks, reading the length from the
    /// file's fragments. Run at every start, it is what makes a crash harmless (see the class comment).
    /// It only ever adds: a row whose file the listing does not show is left alone, because a listing
    /// that does not show a file is no proof that the file is gone. <see cref="IndexRecovery.Removed"/> is always 0.
    /// <list type="bullet">
    /// <item>Segments that are open in the index are skipped; a row that exists is never changed.</item>
    /// <item>Segments the store still has a live writer for (<see cref="ISegmentStore.IsWriting"/>) are skipped too, at
    /// the listing and again before their row is written: their file has its final name from the moment it is begun,
    /// before the recorder's report of it arrives, and a row made from it then would be short, and stay short, since a
    /// row that exists is never changed. Their recorder reports them, or, after a crash, the next start reads the whole
    /// file. They do not make the index incomplete.</item>
    /// <item>A file that cannot be read gets a row of no length, so retention still removes it by age.</item>
    /// <item>If the listing fails part way, the rows for what it did list are still written, the failure
    /// is in <see cref="IndexRecovery.ListingFailure"/>, <see cref="IsComplete"/> is false afterwards, and
    /// the call does not throw.</item>
    /// <item>A segment that retention removes while the scan runs is not put back.</item>
    /// <item>The store is only listed and read: nothing is deleted, written or renamed.</item>
    /// <item>Closed segments whose row could not be written earlier are tried again first.</item>
    /// </list>
    /// It may run on any thread while the writer side is in use, one call at a time. It writes in batches
    /// of a few hundred rows, each one transaction, so the writing thread waits for one batch at most.
    /// </summary>
    public IndexRecovery AddMissing(ISegmentStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        using Lock.Scope scanning = _scanGate.EnterScope();
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _removedDuringScan = [];
        }

        try
        {
            WritePending(force: true);
            var pending = new List<(IndexedSegment Segment, SegmentAudioInfo? Audio)>(ScanBatch);
            SegmentStoreException? failure = null;
            int added = 0;
            SqliteConnection connection = RentReader();
            try
            {
                using SqliteCommand exists = connection.CreateCommand();
                exists.CommandText = SegmentIndexSql.Exists;
                foreach (SegmentEntry entry in store.List())
                {
                    SegmentId id = Key(entry.Id);
                    if (IsOpen(id))
                    {
                        // Held in memory: the end of the scan takes it into account (OldestInMemory), if it still is.
                        continue;
                    }

                    bool writing = store.IsWriting(id);
                    Bind(exists, id);
                    if (exists.ExecuteScalar() is not null)
                    {
                        continue;
                    }

                    if (writing)
                    {
                        LeftToWriter(id);
                        continue;
                    }

                    // Read outside every lock. Null: the file went since it was listed, so it gets no row.
                    if (DurationOf(store, id, out bool hasAudio) is { } durationTicks)
                    {
                        // Only a file whose init has an audio track is read again, for its audio fragments.
                        pending.Add((new IndexedSegment(id, durationTicks, Math.Max(0, entry.SizeBytes), Open: false), hasAudio ? AudioInFile(store, id, _time.GetUtcNow()) : null));
                        if (pending.Count == ScanBatch)
                        {
                            added += InsertMissing(pending, store);
                            pending.Clear();
                        }
                    }
                }
            }
            catch (SegmentStoreException error)
            {
                // The store lists all it can and throws once at the end: what was listed is kept.
                failure = error;
            }
            finally
            {
                ReturnReader(connection);
            }

            added += InsertMissing(pending, store);
            _complete = failure is null;
            DateTimeOffset? left = _oldestLeftMs == long.MaxValue ? null : DateTimeOffset.FromUnixTimeMilliseconds(_oldestLeftMs);
            if (OldestInMemory() is { } held && (left is null || held < left))
            {
                left = held;
            }

            return new IndexRecovery(Rebuilt: false, added, Removed: 0, SetAside: null) { ListingFailure = failure, OldestLeftToWriters = left };
        }
        finally
        {
            lock (_writeGate)
            {
                _removedDuringScan = null;
            }

            _oldestLeftMs = long.MaxValue;
        }
    }

    /// <summary>
    /// Reads every page of the index once (<c>PRAGMA quick_check</c>) and says whether it is sound: the
    /// check that <see cref="OpenOrRebuild"/> makes unless it is told not to, for running later, on any
    /// thread, beside the recorder. It takes as long as the file is large and holds up no writer.
    /// <para>
    /// A damaged index is not replaced under a running recorder. A note is left beside the file
    /// (<c>index.sqlite.damaged</c>), and the next <see cref="OpenOrRebuild"/> moves the index and the note
    /// aside and builds a new one from the files. Until then this index goes on as well as it can; the
    /// caller logs the finding and may restart the process when that suits it.
    /// </para>
    /// </summary>
    /// <returns>False when the index is damaged and has been marked for replacement.</returns>
    public bool Verify()
    {
        bool sound;
        SqliteConnection connection = RentReader();
        try
        {
            sound = SegmentIndexSchema.IsSound(connection);
        }
        finally
        {
            ReturnReader(connection);
        }

        // A file found damaged once vouches for nothing until it is rebuilt, whatever a later check says.
        _foundDamaged |= !sound;
        _checked = !_foundDamaged;
        if (!sound)
        {
            File.WriteAllText(
                _path + SegmentIndexSchema.DamagedSuffix,
                "A check found this segment index damaged. It is moved aside and rebuilt from the recordings at the next start. Removing this note keeps the index as it is.\n");
        }

        return sound;
    }

    /// <summary>
    /// Closes the index. Rows still waiting are tried once more; the log is written back into the
    /// database file as the last connection closes; the lock file is released and removed.
    /// </summary>
    public void Dispose()
    {
        lock (_writeGate)
        {
            if (_disposed)
            {
                return;
            }

            WritePending(force: true);

            // The readers first: only the connection that can write copies the log back, and it does so when it is the last to close.
            _disposed = true;
            DrainReaders();
            _writer.Dispose();
            _lock.Dispose();
        }
    }

    /// <summary>
    /// Writes the rows of the closed segments that are waiting, each with its keyframes in a transaction
    /// of its own. Stops at the first that fails and remembers when, so that the next unforced call
    /// within <see cref="RetryWritesEvery"/> does not try (and wait) again. Does not throw for a failed write.
    /// </summary>
    private void WritePending(bool force)
    {
        if (Volatile.Read(ref _pendingWrites) == 0)
        {
            return;
        }

        using Lock.Scope writing = _writeGate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!force && _lastWriteFailure is not null && _time.GetElapsedTime(_failedAt) < RetryWritesEvery)
        {
            return;
        }

        List<KeyValuePair<SegmentId, OpenSegment>> waiting;
        lock (_openGate)
        {
            waiting = [.. _open.Where(entry => entry.Value.Closed)];
        }

        foreach ((SegmentId key, OpenSegment closed) in waiting)
        {
            try
            {
                // A closed segment is not changed any more, so it is read here without the lock that guards the open ones.
                using SqliteTransaction transaction = _writer.BeginTransaction();
                using (SqliteCommand segment = Command(transaction, SegmentIndexSql.UpsertSegment, key))
                {
                    segment.Parameters.AddWithValue("$duration", closed.DurationTicks);
                    segment.Parameters.AddWithValue("$size", closed.SizeBytes);
                    segment.ExecuteNonQuery();
                }

                if (closed.Keyframes.Count > 0)
                {
                    using SqliteCommand offsets = Command(transaction, SegmentIndexSql.UpsertKeyframes, key);
                    offsets.Parameters.AddWithValue("$entries", Pack(closed.Keyframes));
                    offsets.ExecuteNonQuery();
                }

                if (closed.Audio is { } audio)
                {
                    using SqliteCommand track = Command(transaction, SegmentIndexSql.UpsertAudio, key);
                    BindAudio(track, audio);
                    track.ExecuteNonQuery();
                }

                transaction.Commit();
            }
            catch (SqliteException error)
            {
                _failedAt = _time.GetTimestamp();
                _lastWriteFailure = error;
                return;
            }

            // Taken out of memory only now that the row is committed, so a reader finds the segment in one place or the other.
            lock (_openGate)
            {
                if (_open.TryGetValue(key, out OpenSegment? current) && ReferenceEquals(current, closed))
                {
                    _open.Remove(key);
                    Interlocked.Decrement(ref _pendingWrites);
                }
            }
        }

        _lastWriteFailure = null;
    }

    /// <summary>A segment without a row that the scan left to the writer that has it open: no row vouches for it.</summary>
    private void LeftToWriter(SegmentId id) => _oldestLeftMs = Math.Min(_oldestLeftMs, id.StartUtc.ToUnixTimeMilliseconds());

    /// <summary>Writes the rows of a batch that are still missing, in one transaction. Returns how many were written.</summary>
    private int InsertMissing(List<(IndexedSegment Segment, SegmentAudioInfo? Audio)> batch, ISegmentStore store)
    {
        if (batch.Count == 0)
        {
            return 0;
        }

        int added = 0;
        using Lock.Scope writing = _writeGate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using SqliteTransaction transaction = _writer.BeginTransaction();
        using SqliteCommand command = Command(transaction, SegmentIndexSql.InsertMissing);
        SqliteParameter duration = command.Parameters.Add("$duration", SqliteType.Integer);
        SqliteParameter size = command.Parameters.Add("$size", SqliteType.Integer);
        using SqliteCommand audio = Command(transaction, SegmentIndexSql.InsertMissingAudio);
        foreach ((IndexedSegment segment, SegmentAudioInfo? track) in batch)
        {
            // Removed since its file was read (and the removal holds this lock, so it is before or after, not between), or opened since.
            if (_removedDuringScan!.Contains(segment.Id) || IsOpen(segment.Id))
            {
                continue;
            }

            if (store.IsWriting(segment.Id))
            {
                LeftToWriter(segment.Id);
                continue;
            }

            Bind(command, segment.Id);
            duration.Value = segment.DurationTicks;
            size.Value = segment.SizeBytes;
            int made = command.ExecuteNonQuery();
            added += made;
            if (made > 0 && track is not null)
            {
                Bind(audio, segment.Id);
                BindAudio(audio, track);
                audio.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return added;
    }

    /// <summary>
    /// The length of a segment in 90 kHz ticks, from the whole fragments of its video track: from the
    /// first fragment's time to the end of the last. Zero when nothing can be read; null when the store
    /// no longer has the segment.
    /// <para>
    /// A fragment without a decode time reads as time 0, so the span can come out too short; then the
    /// sum of the sample durations is the length. A span no segment can have (times that are not this
    /// writer's) is not believed either, and the sum is used.
    /// </para>
    /// </summary>
    /// <summary>The audio track of a segment's file, rebuilt from its boxes (no filled spans); null when it has none or cannot be read.</summary>
    private static SegmentAudioInfo? AudioInFile(ISegmentStore store, SegmentId id, DateTimeOffset now)
    {
        try
        {
            using Stream? file = store.OpenRead(id);
            return file is null ? null : SegmentAudioInfo.Read(file, recoveredAt: now);
        }
        catch (Exception error) when (error is SegmentStoreException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <param name="hasAudio">Whether the file's init has the audio track (track 2) a muxed segment has.</param>
    private static long? DurationOf(ISegmentStore store, SegmentId id, out bool hasAudio)
    {
        hasAudio = false;
        try
        {
            using Stream? file = store.OpenRead(id);
            if (file is null)
            {
                return null;
            }

            FragmentScan scan = FragmentReader.Read(file);
            hasAudio = scan.Timescales.ContainsKey(MuxedInitSegment.AudioTrackId);
            if (scan.Fragments.Count == 0 || scan.Timescales.Count == 0)
            {
                return 0;
            }

            uint track = scan.Timescales.Keys.Min();
            uint timescale = scan.Timescales[track];
            Int128 first = long.MaxValue;
            Int128 end = long.MinValue;
            Int128 sum = 0;
            bool any = false;
            foreach (Fragment fragment in scan.Fragments)
            {
                if (fragment.TrackId != track)
                {
                    continue;
                }

                any = true;
                first = Int128.Min(first, fragment.BaseDecodeTime);
                end = Int128.Max(end, (Int128)fragment.BaseDecodeTime + fragment.Duration);
                sum += Math.Max(0, fragment.Duration);
            }

            if (!any)
            {
                return 0;
            }

            Int128 spanTicks = (end - first) * MediaTime.ClockRate / timescale;
            Int128 sumTicks = sum * MediaTime.ClockRate / timescale;
            Int128 ticks = spanTicks > MaxSegmentTicks ? sumTicks : Int128.Max(spanTicks, sumTicks);
            return (long)Int128.Clamp(ticks, 0, MaxSegmentTicks);
        }
        catch (Exception error) when (error is SegmentStoreException or IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// The segments of one stream that touch [from, to), in order of start. The ones in memory are taken
    /// first and the rows after them: a segment whose row is written in between is then reported from
    /// memory, with figures a moment old, where the other order would lose it. A segment in memory hides
    /// a row of the same id, which a scan can have made from the file before the recorder reported the segment.
    /// </summary>
    private IEnumerable<IndexedSegment> InRange(string cameraId, StreamRole stream, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        if (to <= from)
        {
            yield break;
        }

        List<IndexedSegment> open = OpenIn(cameraId, stream, from, to);
        int nextOpen = 0;
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = SegmentIndexSql.Range;
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$stream", StreamNumber(stream));

            // No row is longer than the bound, so none that starts earlier than this can reach into the range.
            command.Parameters.AddWithValue("$low", from.ToUnixTimeMilliseconds() - MaxSegmentMs);
            command.Parameters.AddWithValue("$high", to.ToUnixTimeMilliseconds());
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                var segment = new IndexedSegment(
                    new SegmentId(cameraId, stream, DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0))),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    Open: false);
                if (!Touches(segment, from, to) || open.Exists(other => other.Id == segment.Id))
                {
                    continue;
                }

                while (nextOpen < open.Count && open[nextOpen].Id.StartUtc < segment.Id.StartUtc)
                {
                    yield return open[nextOpen++];
                }

                yield return segment;
            }
        }
        finally
        {
            ReturnReader(connection);
        }

        while (nextOpen < open.Count)
        {
            yield return open[nextOpen++];
        }
    }

    private List<IndexedSegment> OpenIn(string cameraId, StreamRole stream, DateTimeOffset from, DateTimeOffset to)
    {
        var found = new List<IndexedSegment>();
        lock (_openGate)
        {
            foreach ((SegmentId id, OpenSegment open) in _open)
            {
                var segment = new IndexedSegment(id, open.DurationTicks, open.SizeBytes, Open: !open.Closed);
                if (id.Stream == stream && string.Equals(id.CameraId, cameraId, StringComparison.Ordinal) && Touches(segment, from, to))
                {
                    found.Add(segment);
                }
            }
        }

        found.Sort(static (a, b) => a.Id.StartUtc.CompareTo(b.Id.StartUtc));
        return found;
    }

    /// <summary>
    /// The rows of one stream that a footage lookup's statement gives (oldest first, or newest first), at most
    /// <see cref="FootageRows"/> of them, read as they are asked for so that a lookup that has its ranges stops reading,
    /// with the segments in memory that touch [from, to) put in their place. A segment in memory hides a row of the same
    /// id, as in <see cref="InRange"/>. When the read stopped at its limit, a segment in memory past its last row is left
    /// out: the rows between are not known, and it would make a gap that is not one.
    /// </summary>
    private IEnumerable<IndexedSegment> Footage(string sql, string cameraId, StreamRole stream, DateTimeOffset from, DateTimeOffset to, bool newestFirst, Action<SqliteCommand> bind)
    {
        LastFootageRows = 0;
        List<IndexedSegment> open = OpenIn(cameraId, stream, from, to);
        if (newestFirst)
        {
            open.Reverse();
        }

        int nextOpen = 0;
        int read = 0;
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = Command(connection, sql);
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$stream", StreamNumber(stream));
            command.Parameters.AddWithValue("$limit", FootageRows);
            bind(command);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                read++;
                LastFootageRows = read;
                var segment = new IndexedSegment(new SegmentId(cameraId, stream, DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0))), reader.GetInt64(1), reader.GetInt64(2), Open: false);
                if (open.Exists(other => other.Id == segment.Id))
                {
                    continue;
                }

                while (nextOpen < open.Count && (newestFirst ? open[nextOpen].Id.StartUtc > segment.Id.StartUtc : open[nextOpen].Id.StartUtc < segment.Id.StartUtc))
                {
                    yield return open[nextOpen++];
                }

                yield return segment;
            }
        }
        finally
        {
            ReturnReader(connection);
        }

        if (read == FootageRows)
        {
            yield break;
        }

        while (nextOpen < open.Count)
        {
            yield return open[nextOpen++];
        }
    }

    private static bool Touches(IndexedSegment segment, DateTimeOffset from, DateTimeOffset to) =>
        segment.Id.StartUtc < to && (segment.EndUtc > from || (segment.DurationTicks == 0 && segment.Id.StartUtc >= from));

    /// <summary>
    /// Walks closed rows a page at a time in the order of the two statements given (the first page, and
    /// the page after a row), until the rows end, <paramref name="maxRows"/> were given, or the rows given
    /// add up to <paramref name="maxBytes"/>.
    /// </summary>
    private IEnumerable<IndexedSegment> Paged(string firstPage, string nextPage, long maxBytes, int maxRows)
    {
        var page = new List<IndexedSegment>(SegmentIndexSql.PageSize);
        SegmentId? last = null;
        long bytes = 0;
        int rows = 0;
        while (rows < maxRows && bytes < maxBytes)
        {
            page.Clear();
            int limit = Math.Min(SegmentIndexSql.PageSize, maxRows - rows);
            int read = ReadPage(last is null ? firstPage : nextPage, last, limit, page, out SegmentId? next);
            foreach (IndexedSegment segment in page)
            {
                if (rows >= maxRows || bytes >= maxBytes)
                {
                    yield break;
                }

                yield return segment;
                rows++;
                bytes = long.MaxValue - bytes < segment.SizeBytes ? long.MaxValue : bytes + segment.SizeBytes;
            }

            if (read < limit)
            {
                yield break;
            }

            last = next;
        }
    }

    /// <summary>Reads one page of closed rows, after <paramref name="after"/> when there is one. Returns how many rows the database gave, ones in memory included.</summary>
    private int ReadPage(string sql, SegmentId? after, int limit, List<IndexedSegment> page, out SegmentId? last)
    {
        // Before the read, as in InRange: a segment whose row is written meanwhile is left out here and is in the next walk.
        HashSet<SegmentId>? open = OpenIds();
        last = after;
        int read = 0;
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = after is { } from ? Command(connection, sql, from) : Command(connection, sql);
            command.Parameters.AddWithValue("$limit", limit);
            using SqliteDataReader reader = command.ExecuteReader();
            string camera = string.Empty;
            while (reader.Read())
            {
                // One string per camera and page, not one per row.
                string name = reader.GetString(0);
                camera = string.Equals(name, camera, StringComparison.Ordinal) ? camera : name;
                var id = new SegmentId(camera, StreamOf(reader.GetInt64(1)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)));
                last = id;
                read++;
                if (open is null || !open.Contains(id))
                {
                    page.Add(new IndexedSegment(id, reader.GetInt64(3), reader.GetInt64(4), Open: false));
                }
            }
        }
        finally
        {
            ReturnReader(connection);
        }

        return read;
    }

    /// <summary>The ids in memory right now, open or waiting for their row; null when there are none.</summary>
    private HashSet<SegmentId>? OpenIds()
    {
        lock (_openGate)
        {
            return _open.Count > 0 ? [.. _open.Keys] : null;
        }
    }

    private bool IsOpen(SegmentId key)
    {
        lock (_openGate)
        {
            return _open.ContainsKey(key);
        }
    }

    private SqliteConnection RentReader()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _idleReaders.TryTake(out SqliteConnection? idle) ? idle : SegmentIndexSchema.OpenReader(_path);
    }

    private void ReturnReader(SqliteConnection connection)
    {
        if (_disposed || _idleReaders.Count >= MaxIdleReaders)
        {
            connection.Dispose();
            return;
        }

        _idleReaders.Add(connection);
        if (_disposed)
        {
            // Closed between the check and the return: nothing may keep the file open.
            DrainReaders();
        }
    }

    private void DrainReaders()
    {
        while (_idleReaders.TryTake(out SqliteConnection? idle))
        {
            idle.Dispose();
        }
    }

    /// <summary>A command on the writing connection. The caller holds the write lock.</summary>
    private SqliteCommand Command(SqliteTransaction? transaction, string sql)
    {
        SqliteCommand command = _writer.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private SqliteCommand Command(SqliteTransaction? transaction, string sql, SegmentId key)
    {
        SqliteCommand command = Command(transaction, sql);
        Bind(command, key);
        return command;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, SegmentId key)
    {
        SqliteCommand command = Command(connection, sql);
        Bind(command, key);
        return command;
    }

    /// <summary>Sets the values of a segment's audio row besides its key, adding the parameters the first time.</summary>
    private static void BindAudio(SqliteCommand command, SegmentAudioInfo audio)
    {
        if (!command.Parameters.Contains("$codec"))
        {
            command.Parameters.Add("$codec", SqliteType.Text);
            command.Parameters.Add("$rate", SqliteType.Integer);
            command.Parameters.Add("$channels", SqliteType.Integer);
            command.Parameters.Add("$configuration", SqliteType.Blob);
            command.Parameters.Add("$expired", SqliteType.Integer);
            command.Parameters.Add("$fragments", SqliteType.Blob);
            command.Parameters.Add("$filled", SqliteType.Blob);
        }

        command.Parameters["$codec"].Value = audio.Format.Codec;
        command.Parameters["$rate"].Value = audio.Format.SampleRate;
        command.Parameters["$channels"].Value = audio.Format.Channels;
        command.Parameters["$configuration"].Value = audio.Format.Configuration.ToArray();
        command.Parameters["$expired"].Value = audio.ExpiredAt is { } expired ? expired.ToUnixTimeMilliseconds() : DBNull.Value;
        command.Parameters["$fragments"].Value = SegmentAudioInfo.PackFragments(audio.Fragments);
        command.Parameters["$filled"].Value = SegmentAudioInfo.PackFilled(audio.Filled);
    }

    /// <summary>Sets the three values of a segment's key, adding the parameters the first time.</summary>
    private static void Bind(SqliteCommand command, SegmentId key)
    {
        if (!command.Parameters.Contains("$camera"))
        {
            command.Parameters.Add("$camera", SqliteType.Text);
            command.Parameters.Add("$stream", SqliteType.Integer);
            command.Parameters.Add("$start", SqliteType.Integer);
        }

        command.Parameters["$camera"].Value = key.CameraId;
        command.Parameters["$stream"].Value = StreamNumber(key.Stream);
        command.Parameters["$start"].Value = key.StartUtc.ToUnixTimeMilliseconds();
    }

    /// <summary>The id as the index keeps it: a camera id that can be a directory, and the start cut to the millisecond in UTC, like the file name.</summary>
    private static SegmentId Key(SegmentId id)
    {
        RequireCameraId(id.CameraId);
        return id with { StartUtc = DateTimeOffset.FromUnixTimeMilliseconds(id.StartUtc.ToUnixTimeMilliseconds()) };
    }

    private static void RequireCameraId(string cameraId)
    {
        if (!SegmentPath.IsValidCameraId(cameraId))
        {
            throw new ArgumentException($"Invalid camera id '{cameraId}'.", nameof(cameraId));
        }
    }

    /// <summary>The number a stream has in the file. Written out, not cast, so that reordering the enum cannot change what the rows mean.</summary>
    private static long StreamNumber(StreamRole stream) => stream switch
    {
        StreamRole.Main => 0,
        StreamRole.Sub => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(stream), stream, "Unknown stream role."),
    };

    private static StreamRole StreamOf(long number) => number switch
    {
        0 => StreamRole.Main,
        1 => StreamRole.Sub,
        _ => throw new SegmentIndexException($"The segment index holds a row of stream {number.ToString(CultureInfo.InvariantCulture)}, which this release does not know."),
    };

    /// <summary>One array per segment: for each keyframe its time offset and its byte offset, big-endian.</summary>
    private static byte[] Pack(List<KeyframeEntry> keyframes)
    {
        byte[] packed = new byte[keyframes.Count * 8];
        for (int i = 0; i < keyframes.Count; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(packed.AsSpan(i * 8), keyframes[i].TimeOffsetTicks);
            BinaryPrimitives.WriteUInt32BigEndian(packed.AsSpan((i * 8) + 4), keyframes[i].ByteOffset);
        }

        return packed;
    }

    private static KeyframeEntry[] Unpack(byte[] packed)
    {
        var keyframes = new KeyframeEntry[packed.Length / 8];
        for (int i = 0; i < keyframes.Length; i++)
        {
            keyframes[i] = new KeyframeEntry(
                BinaryPrimitives.ReadUInt32BigEndian(packed.AsSpan(i * 8)),
                BinaryPrimitives.ReadUInt32BigEndian(packed.AsSpan((i * 8) + 4)));
        }

        return keyframes;
    }

    private sealed class OpenSegment
    {
        public long SizeBytes { get; set; }

        public long DurationTicks { get; set; }

        /// <summary>The recorder has finished the segment; its row is still to be written. Nothing in it changes any more.</summary>
        public bool Closed { get; set; }

        public List<KeyframeEntry> Keyframes { get; } = [];

        /// <summary>The audio track so far, as the last growth that carried one said; null for a segment without audio.</summary>
        public SegmentAudioInfo? Audio { get; set; }
    }
}
