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

/// <summary>Footage of one stream that was dropped because the disk was too slow.</summary>
public readonly record struct DropRange(string CameraId, StreamRole Stream, DateTimeOffset Start, DateTimeOffset End);

/// <summary>How many closed segments the index holds, their bytes, and the bytes of the segments being written.</summary>
public readonly record struct IndexTotals(long Segments, long ClosedBytes, long OpenBytes);

/// <summary>
/// The index of one recordings location: a SQLite file at its root. Closed segments are rows;
/// the segments being written are kept in memory and become rows when they close, so the disk
/// sees one small write per segment.
/// <para>
/// The files are the truth and the index is a copy of what they say: a segment's path carries camera,
/// stream and start, and its fragments carry the length. Nothing but keyframe offsets is recorded here
/// and nowhere else, and those are only a help for seeking (a rebuilt row has none). What follows from
/// that, for a crash or a power failure at any moment:
/// </para>
/// <list type="bullet">
/// <item>A file without a row (the segments open at a crash; a row whose commit the power failure took
/// back; a file written while the index was away) gets its row from <see cref="AddMissing"/>.</item>
/// <item>A row without a file (retention deleted the file and the removal of the row did not reach the
/// disk) is dropped by <see cref="AddMissing"/>, and only after the store has said, for that very
/// segment, that it is not there. No row is dropped in a pass whose listing failed.</item>
/// <item>The index file missing or without tables: a new one is made and filled from the files.</item>
/// <item>The index file not a database, or damaged: it is moved aside with its log files, never
/// deleted, and a new one is made and filled from the files.</item>
/// <item>The index file of another schema version, or another program's database: refused with a
/// <see cref="SegmentIndexException"/>, and not changed.</item>
/// </list>
/// <para>
/// So after <see cref="OpenOrRebuild"/> with <c>fill: true</c>, or after the <see cref="AddMissing"/>
/// that a caller with <c>fill: false</c> runs, the index claims no footage the store does not have and
/// lacks none it has, as far as the store could list. Between two such passes a row can outlive its
/// file only if the removal was lost to a power failure; a reader that opens a segment's file must
/// still be ready to find it gone. The index never deletes, writes or renames a segment.
/// </para>
/// <para>
/// Threading: the writer side (Opened, Grown, Closed, Removed, Dropped) is called from one
/// thread at a time, the volume's writing thread. <see cref="AddMissing"/> may run on any other
/// thread meanwhile. There is one connection that writes, and every use of it takes one lock, so
/// the file has one writer; a scan holds that lock for a batch of rows at a time. The readers may be
/// called from any thread at any time and never wait for a write: each borrows a read-only connection
/// of its own, and the file is in write-ahead-log mode.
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

    private const long MaxSegmentMs = MaxSegmentTicks / (MediaTime.ClockRate / 1000);

    /// <summary>How many rows a scan writes or drops under one hold of the write lock, in one transaction.</summary>
    private const int ScanBatch = 500;

    /// <summary>More keyframes than this in one segment are not remembered: an hour of half-second GOPs is 7,200.</summary>
    private const int MaxKeyframes = 65_536;

    private const int MaxIdleReaders = 8;

    private readonly string _path;
    private readonly SqliteConnection _writer;
    private readonly ConcurrentBag<SqliteConnection> _idleReaders = [];
    private readonly Lock _openGate = new();
    private readonly Lock _writeGate = new();
    private readonly Lock _scanGate = new();
    private readonly Dictionary<SegmentId, OpenSegment> _open = [];

    /// <summary>The segments removed while a scan runs, so that the scan does not put back one it read just before. Guarded by the write lock.</summary>
    private HashSet<SegmentId>? _removedDuringScan;

    private volatile bool _disposed;

    private SegmentIndex(string path, SqliteConnection writer)
    {
        _path = path;
        _writer = writer;
    }

    /// <summary>
    /// Opens the index at <paramref name="path"/>, making or replacing it as the class comment says.
    /// With <paramref name="fill"/> the index is reconciled with the store before the call returns
    /// (<see cref="AddMissing"/>), whether it is new or not; that reads every file that has no row,
    /// which for a new index on a full volume takes long. A caller that must not wait (the media core,
    /// which records meanwhile) passes <c>false</c> and runs <see cref="AddMissing"/> itself, at every start.
    /// <para>
    /// The file is checked page by page before it is used (<c>PRAGMA quick_check</c>), which reads all of it.
    /// </para>
    /// </summary>
    /// <param name="recovery">
    /// What was done. A listing that failed part way does not fail the call: it is in
    /// <see cref="IndexRecovery.ListingFailure"/>, and the index holds what could be listed.
    /// </param>
    /// <exception cref="SegmentIndexException">The file is of another schema version or is not a segment index. It was not changed.</exception>
    /// <exception cref="SqliteException">The file could not be opened or written: no access, a full or failing disk, held by another process.</exception>
    public static SegmentIndex OpenOrRebuild(string path, ISegmentStore store, TimeProvider time, out IndexRecovery recovery, bool fill = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        IndexFileState state = SegmentIndexSchema.Inspect(full);
        string? setAside = null;
        if (state == IndexFileState.Damaged)
        {
            setAside = SetAside(full, time, withDatabase: true);
        }
        else if (state == IndexFileState.Missing && (File.Exists(full + "-wal") || File.Exists(full + "-shm")))
        {
            // The log of a database that is gone: left in place it would be read as the log of the new one.
            SetAside(full, time, withDatabase: false);
        }

        bool made = state != IndexFileState.Usable;
        var index = new SegmentIndex(full, SegmentIndexSchema.OpenWriter(full, create: made));
        try
        {
            IndexRecovery reconciled = fill ? index.AddMissing(store) : new IndexRecovery(Rebuilt: false, Added: 0, Removed: 0, SetAside: null);
            recovery = reconciled with { Rebuilt = made, SetAside = setAside };
            return index;
        }
        catch
        {
            index.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Moves the file, and the log files that belong to it, to a name beside it. The log files go first:
    /// if the move is cut short, what stays is a database without its log, which the next start looks at afresh.
    /// </summary>
    private static string SetAside(string path, TimeProvider time, bool withDatabase)
    {
        string stamp = time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        string target = $"{path}.unusable-{stamp}";
        for (int again = 2; File.Exists(target) || File.Exists(target + "-wal") || File.Exists(target + "-shm"); again++)
        {
            target = $"{path}.unusable-{stamp}-{again.ToString(CultureInfo.InvariantCulture)}";
        }

        foreach (string suffix in (string[])["-wal", "-shm"])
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
            _open[key] = new OpenSegment { SizeBytes = Math.Max(0, sizeBytes) };
        }
    }

    /// <summary>A fragment was appended: the segment now has this size and length, and a keyframe at the place given.</summary>
    public void Grown(SegmentId id, long sizeBytes, long durationTicks, KeyframeEntry keyframe)
    {
        SegmentId key = Key(id);
        lock (_openGate)
        {
            if (_open.TryGetValue(key, out OpenSegment? open))
            {
                open.SizeBytes = Math.Max(0, sizeBytes);
                open.DurationTicks = Math.Clamp(durationTicks, 0, MaxSegmentTicks);
                if (open.Keyframes.Count < MaxKeyframes)
                {
                    open.Keyframes.Add(keyframe);
                }
            }
        }
    }

    /// <summary>
    /// The segment is finished: it becomes a row. If the row cannot be written the exception is the
    /// caller's to log; the segment is no longer open either way, and the next <see cref="AddMissing"/>
    /// gives its file a row.
    /// </summary>
    public void Closed(SegmentId id)
    {
        SegmentId key = Key(id);
        long durationTicks;
        long sizeBytes;
        byte[] keyframes;
        OpenSegment? open;
        lock (_openGate)
        {
            if (!_open.TryGetValue(key, out open))
            {
                return;
            }

            durationTicks = open.DurationTicks;
            sizeBytes = open.SizeBytes;
            keyframes = Pack(open.Keyframes);
        }

        try
        {
            using Lock.Scope writing = _writeGate.EnterScope();
            ObjectDisposedException.ThrowIf(_disposed, this);
            using SqliteTransaction transaction = _writer.BeginTransaction();
            using (SqliteCommand segment = Command(transaction, SegmentIndexSql.UpsertSegment, key))
            {
                segment.Parameters.AddWithValue("$duration", durationTicks);
                segment.Parameters.AddWithValue("$size", sizeBytes);
                segment.ExecuteNonQuery();
            }

            if (keyframes.Length > 0)
            {
                using SqliteCommand offsets = Command(transaction, SegmentIndexSql.UpsertKeyframes, key);
                offsets.Parameters.AddWithValue("$entries", keyframes);
                offsets.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        finally
        {
            // Only once the row is there, so a reader finds the segment in one place or the other.
            lock (_openGate)
            {
                if (_open.TryGetValue(key, out OpenSegment? current) && ReferenceEquals(current, open))
                {
                    _open.Remove(key);
                }
            }
        }
    }

    /// <summary>The files of these segments are gone: their rows go, all of them or none. An id that has no row is skipped.</summary>
    public void Removed(IReadOnlyCollection<SegmentId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ids.Count == 0)
        {
            return;
        }

        using Lock.Scope writing = _writeGate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using SqliteTransaction transaction = _writer.BeginTransaction();
        using SqliteCommand segment = Command(transaction, SegmentIndexSql.DeleteSegment);
        using SqliteCommand keyframes = Command(transaction, SegmentIndexSql.DeleteKeyframes);
        foreach (SegmentId id in ids)
        {
            SegmentId key = Key(id);
            Bind(segment, key);
            segment.ExecuteNonQuery();
            Bind(keyframes, key);
            keyframes.ExecuteNonQuery();
        }

        transaction.Commit();
        if (_removedDuringScan is { } removed)
        {
            foreach (SegmentId id in ids)
            {
                removed.Add(Key(id));
            }
        }
    }

    /// <summary>Footage was dropped. A drop of the same stream with the same start is the same drop, and keeps the later end.</summary>
    public void Dropped(DropRange drop)
    {
        RequireCameraId(drop.CameraId);
        using Lock.Scope writing = _writeGate.EnterScope();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using SqliteCommand command = Command(transaction: null, SegmentIndexSql.UpsertDrop);
        command.Parameters.AddWithValue("$camera", drop.CameraId);
        command.Parameters.AddWithValue("$stream", StreamNumber(drop.Stream));
        command.Parameters.AddWithValue("$start", drop.Start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", drop.End.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Forgets the drops that ended before <paramref name="before"/>, and says how many. Nothing else
    /// removes a drop, so whoever removes old footage calls this with the age of the oldest footage kept.
    /// </summary>
    public int ForgetDropsBefore(DateTimeOffset before)
    {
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

    /// <summary>The segment as the index has it, open or closed; null when it has none.</summary>
    public IndexedSegment? Find(SegmentId id)
    {
        SegmentId key = Key(id);
        lock (_openGate)
        {
            if (_open.TryGetValue(key, out OpenSegment? open))
            {
                return new IndexedSegment(key, open.DurationTicks, open.SizeBytes, Open: true);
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
    /// Where footage exists in [from, to): the segments' ranges, joined where one starts within
    /// <paramref name="joinWithin"/> of the end of the one before, and cut at the range asked for.
    /// The rows are folded as they are read, so a month of a stream costs no more memory than its ranges.
    /// </summary>
    public IReadOnlyList<TimeRange> Coverage(string cameraId, StreamRole stream, DateTimeOffset from, DateTimeOffset to, TimeSpan joinWithin)
    {
        var ranges = new List<TimeRange>();
        foreach (IndexedSegment segment in InRange(cameraId, stream, from, to))
        {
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

    /// <summary>The drops of a camera, of both streams, that touch [from, to), in order of start.</summary>
    public IReadOnlyList<DropRange> Drops(string cameraId, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        var drops = new List<DropRange>();
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = SegmentIndexSql.Drops;
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                drops.Add(new DropRange(
                    cameraId,
                    StreamOf(reader.GetInt64(0)),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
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
    /// millions of rows and some hundreds of megabytes: a caller that only walks them uses <see cref="ClosedSegments"/>.
    /// </summary>
    public IReadOnlyList<IndexedSegment> AllClosed() => [.. ClosedSegments()];

    /// <summary>
    /// Every closed segment, ordered by camera, stream and start, read as it is asked for: what a
    /// retention snapshot is made of. It is read in pages of a few thousand rows, each a search by key
    /// that begins after the last row of the page before, so the memory is one page however many rows
    /// there are, and no read of the database stays open while the caller works on a page (an open read
    /// would keep the write-ahead log from being cut back).
    /// <para>
    /// It is therefore not one moment's picture: a segment that closes or is removed while the rows are
    /// walked is seen or not, depending on where the walk is. A segment that is open is never in it.
    /// </para>
    /// </summary>
    public IEnumerable<IndexedSegment> ClosedSegments()
    {
        var page = new List<IndexedSegment>(SegmentIndexSql.PageSize);
        SegmentId? last = null;
        while (true)
        {
            page.Clear();
            int read = ReadClosedPage(last, page, out SegmentId? next);
            foreach (IndexedSegment segment in page)
            {
                yield return segment;
            }

            if (read < SegmentIndexSql.PageSize)
            {
                yield break;
            }

            last = next;
        }
    }

    /// <summary>The count and bytes of the closed segments, kept by the database with every change, and the bytes of the open ones.</summary>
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
    /// Makes the index agree with the store, in both directions, and despite its name: it gives a row to
    /// every segment the store lists and the index lacks, reading the length from the file's fragments,
    /// and it drops every row whose segment the store neither listed nor, asked for that one segment,
    /// can open. Run at every start, it is what makes a crash harmless (see the class comment).
    /// <list type="bullet">
    /// <item>Segments that are open in the index are skipped; a row that exists is never changed.</item>
    /// <item>A file that cannot be read gets a row of no length, so retention still removes it by age.</item>
    /// <item>If the listing fails part way, the rows for what it did list are still written, no row is
    /// dropped, and the failure is in <see cref="IndexRecovery.ListingFailure"/>; the call does not throw.</item>
    /// <item>A segment that retention removes while the scan runs is not put back, and one that closes
    /// while the scan runs keeps its row.</item>
    /// <item>The store is only listed and read: nothing is deleted, written or renamed.</item>
    /// </list>
    /// It may run on any thread while the writer side is in use, one call at a time. It keeps one number
    /// per listed segment in memory (about 45 MB for 5.5 million) and writes in batches of a few hundred
    /// rows, each one transaction, so the writing thread waits for one batch at most.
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
            var listed = new Dictionary<(string Camera, StreamRole Stream), List<long>>();
            var pending = new List<IndexedSegment>(ScanBatch);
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
                    if (!listed.TryGetValue((id.CameraId, id.Stream), out List<long>? starts))
                    {
                        listed.Add((id.CameraId, id.Stream), starts = []);
                    }

                    starts.Add(id.StartUtc.ToUnixTimeMilliseconds());
                    if (IsOpen(id))
                    {
                        continue;
                    }

                    Bind(exists, id);
                    if (exists.ExecuteScalar() is not null)
                    {
                        continue;
                    }

                    // Read outside every lock. Null: the file went since it was listed, so it gets no row.
                    if (DurationOf(store, id) is { } durationTicks)
                    {
                        pending.Add(new IndexedSegment(id, durationTicks, Math.Max(0, entry.SizeBytes), Open: false));
                        if (pending.Count == ScanBatch)
                        {
                            added += InsertMissing(pending);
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

            added += InsertMissing(pending);

            // A listing that failed says nothing about the segments it did not reach: their rows stay.
            int removed = failure is null ? RemoveRowsWithoutFile(store, listed) : 0;
            return new IndexRecovery(Rebuilt: false, added, removed, SetAside: null) { ListingFailure = failure };
        }
        finally
        {
            lock (_writeGate)
            {
                _removedDuringScan = null;
            }
        }
    }

    /// <summary>Closes the index. The log is written back into the database file as the last connection closes.</summary>
    public void Dispose()
    {
        lock (_writeGate)
        {
            if (_disposed)
            {
                return;
            }

            // The readers first: only the connection that can write copies the log back, and it does so when it is the last to close.
            _disposed = true;
            DrainReaders();
            _writer.Dispose();
        }
    }

    /// <summary>Writes the rows of a batch that are still missing, in one transaction. Returns how many were written.</summary>
    private int InsertMissing(List<IndexedSegment> batch)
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
        foreach (IndexedSegment segment in batch)
        {
            // Removed since its file was read (and the removal holds this lock, so it is before or after, not between), or opened since.
            if (_removedDuringScan!.Contains(segment.Id) || IsOpen(segment.Id))
            {
                continue;
            }

            Bind(command, segment.Id);
            duration.Value = segment.DurationTicks;
            size.Value = segment.SizeBytes;
            added += command.ExecuteNonQuery();
        }

        transaction.Commit();
        return added;
    }

    /// <summary>
    /// Drops the rows whose segment was not in the listing and which the store, asked for that one
    /// segment, does not have. A segment that closed after the listing passed its directory has a row
    /// and was not listed: it has a file, so it stays. A store that cannot answer leaves the row.
    /// </summary>
    private int RemoveRowsWithoutFile(ISegmentStore store, Dictionary<(string Camera, StreamRole Stream), List<long>> listed)
    {
        foreach (List<long> starts in listed.Values)
        {
            starts.Sort();
        }

        int removed = 0;
        var gone = new List<SegmentId>(ScanBatch);
        foreach (IndexedSegment segment in ClosedSegments())
        {
            SegmentId id = segment.Id;
            if (listed.TryGetValue((id.CameraId, id.Stream), out List<long>? starts) && starts.BinarySearch(id.StartUtc.ToUnixTimeMilliseconds()) >= 0)
            {
                continue;
            }

            if (!IsMissing(store, id))
            {
                continue;
            }

            gone.Add(id);
            if (gone.Count == ScanBatch)
            {
                Removed(gone);
                removed += gone.Count;
                gone.Clear();
            }
        }

        Removed(gone);
        return removed + gone.Count;
    }

    /// <summary>True only when the store says the segment is not there. An id the store cannot take, or a store that fails, is not a "no".</summary>
    private static bool IsMissing(ISegmentStore store, SegmentId id)
    {
        try
        {
            using Stream? file = store.OpenRead(id);
            return file is null;
        }
        catch (Exception error) when (error is SegmentStoreException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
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
    private static long? DurationOf(ISegmentStore store, SegmentId id)
    {
        try
        {
            using Stream? file = store.OpenRead(id);
            if (file is null)
            {
                return null;
            }

            FragmentScan scan = FragmentReader.Read(file);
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
    /// The segments of one stream that touch [from, to), in order of start. The open ones are taken
    /// first and the rows after them: a segment that closes in between is then reported as open, with
    /// figures a moment old, where the other order would lose it. A segment that is open hides a row of
    /// the same id, which a scan can have made from the file before the recorder reported the segment.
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
                var segment = new IndexedSegment(id, open.DurationTicks, open.SizeBytes, Open: true);
                if (id.Stream == stream && string.Equals(id.CameraId, cameraId, StringComparison.Ordinal) && Touches(segment, from, to))
                {
                    found.Add(segment);
                }
            }
        }

        found.Sort(static (a, b) => a.Id.StartUtc.CompareTo(b.Id.StartUtc));
        return found;
    }

    private static bool Touches(IndexedSegment segment, DateTimeOffset from, DateTimeOffset to) =>
        segment.Id.StartUtc < to && (segment.EndUtc > from || (segment.DurationTicks == 0 && segment.Id.StartUtc >= from));

    /// <summary>Reads the next page of closed rows after <paramref name="after"/>. Returns how many rows the database gave, open ones included.</summary>
    private int ReadClosedPage(SegmentId? after, List<IndexedSegment> page, out SegmentId? last)
    {
        // Before the read, as in InRange: a segment that closes meanwhile is left out here and is in the next walk.
        HashSet<SegmentId>? open = null;
        lock (_openGate)
        {
            if (_open.Count > 0)
            {
                open = [.. _open.Keys];
            }
        }

        last = after;
        int read = 0;
        SqliteConnection connection = RentReader();
        try
        {
            using SqliteCommand command = after is { } from
                ? Command(connection, SegmentIndexSql.ClosedNextPage, from)
                : Command(connection, SegmentIndexSql.ClosedFirstPage);
            command.Parameters.AddWithValue("$limit", SegmentIndexSql.PageSize);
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

        public List<KeyframeEntry> Keyframes { get; } = [];
    }
}
