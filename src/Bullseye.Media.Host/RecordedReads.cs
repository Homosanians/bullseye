using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Media.Host;

/// <summary>
/// Where recorded reads find footage: the segments of a stream over a window, the keyframes the recorder reported for each
/// (the growth events' fragment offsets, held in memory for the segment being written), the oldest and newest footage of
/// the stream, and a read-only view of one segment as it is now. Today the segment index and the per-segment files
/// (<see cref="IndexedRecordings"/>); the per-stream ring planned for later answers the same four questions.
/// </summary>
public interface IRecordedFootage
{
    /// <summary>The segments of one stream that touch [start, until), oldest first, the one being written included.</summary>
    IReadOnlyList<IndexedSegment> Segments(string cameraId, StreamRole stream, DateTimeOffset start, DateTimeOffset until);

    /// <summary>The keyframes of a segment as the recorder reported them; null when none are known (the row was made from the file).</summary>
    IReadOnlyList<KeyframeEntry>? Keyframes(SegmentId id);

    /// <summary>The start of the oldest and the end of the newest footage of a stream, the segment being written included; null when it has none.</summary>
    (DateTimeOffset Oldest, DateTimeOffset Newest)? Extent(string cameraId, StreamRole stream);

    /// <summary>A seekable read-only view of the segment as written so far, shared with its writer and with deletion; null when it is gone.</summary>
    Stream? OpenRead(SegmentId id);
}

/// <summary>
/// What recordings may be read: in serve mode a valid grant from the control host that covers the read, and a camera the applied
/// configuration marks for tier 2 (<see cref="GrantedReadPolicy"/>). Asked before the read takes a slot and again before every batch
/// and every poll, so a grant that expires or a module switched off ends a read in flight.
/// </summary>
public interface IRecordedReadPolicy
{
    /// <summary>True when the request may be read under <paramref name="grant"/> (the token of the <see cref="ReadGrant.Header"/> header; null when none came).</summary>
    bool Allows(Wire.RecordedRead request, string? grant);
}

/// <summary>The allow-list: a camera of the applied configuration with <c>tier2_reads</c> set. Read at each call, so a push applies at once. It looks at no grant.</summary>
public sealed class Tier2CameraPolicy(Func<CoreConfiguration> configuration) : IRecordedReadPolicy
{
    public bool Allows(Wire.RecordedRead request, string? grant)
    {
        ArgumentNullException.ThrowIfNull(request);
        return configuration().Tier2Cameras.Contains(request.CameraId);
    }
}

/// <summary>
/// The scope of serve mode (spec "Recorded reads by the AI host"): a grant the control host signed, not expired, of the camera read,
/// whose window for the request's stream holds the request's window, and the allow-list (<see cref="Tier2CameraPolicy"/>) as well, but for a replay grant.
/// </summary>
public sealed class GrantedReadPolicy(ReadGrantVerifier verifier, IRecordedReadPolicy allowList) : IRecordedReadPolicy
{
    public bool Allows(Wire.RecordedRead request, string? grant)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!verifier.TryRead(grant, out ReadGrant? read))
        {
            return false;
        }

        string? stream = request.Role switch
        {
            Wire.StreamRole.Main => ReadGrant.Main,
            Wire.StreamRole.Sub => ReadGrant.Sub,
            _ => null,
        };
        // A replay grant, for one camera and span, signed for a replay a signed-in user started, reads any camera: the replay may run on any. Every
        // other kind also needs the allow-list.
        return stream is not null
            && request.FromUnixMs >= 0
            && read.Covers(request.CameraId, stream, DateTimeOffset.FromUnixTimeMilliseconds(request.FromUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(request.ToUnixMs))
            && (read.Kind == ReadGrant.Replay || allowList.Allows(request, grant));
    }
}

/// <summary>The footage of the per-segment files and their index.</summary>
public sealed class IndexedRecordings(SegmentIndex index, ISegmentStore store) : IRecordedFootage
{
    public IReadOnlyList<IndexedSegment> Segments(string cameraId, StreamRole stream, DateTimeOffset start, DateTimeOffset until) => index.Segments(cameraId, stream, start, until);

    public IReadOnlyList<KeyframeEntry>? Keyframes(SegmentId id) => index.Keyframes(id);

    public (DateTimeOffset Oldest, DateTimeOffset Newest)? Extent(string cameraId, StreamRole stream) =>
        index.Extent(cameraId).Where(extent => extent.Stream == stream).Select(extent => ((DateTimeOffset, DateTimeOffset)?)(extent.Oldest, extent.Newest)).FirstOrDefault();

    public Stream? OpenRead(SegmentId id) => store.OpenRead(id);
}

/// <summary>
/// Recorded reads (Phase 1f D4): the access units of one camera's stream over a window, for tier 2, out of the files only.
/// <para>
/// The read starts at the keyframe at or before the window's start, found by the fragment offsets the recorder's growth
/// events carry (a walk of the moof headers when the index has none), and goes on fragment by fragment, through closed
/// segments and the one being written, to the window's end. A fragment is used only when its moof and whole mdat are in
/// the file: in the open segment the last box is often half written, and that is where the written footage ends for now,
/// not a fault. With a wait the read looks again every <see cref="PollEvery"/> until the window is written or the wait is over.
/// </para>
/// <para>
/// It never takes a lock the writer takes: files are opened shared for read, write and delete, and the index's keyframes
/// of an open segment are a copy of what its report thread put there. At most <see cref="AtOnce"/> reads run on the box
/// and <see cref="PerCamera"/> per camera; the reads share <see cref="BytesPerSecond"/> (constants until Task 21 measures
/// them on the box; no setting holds them).
/// </para>
/// </summary>
public sealed class RecordedReads(IRecordedFootage footage, IRecordedReadPolicy policy, TimeProvider time)
{
    /// <summary>The most reads at once on the box.</summary>
    public const int AtOnce = 2;

    /// <summary>The most reads at once of one camera.</summary>
    public const int PerCamera = 1;

    /// <summary>The bytes a second all reads together take from the disk (D4; the spike found it ample).</summary>
    public const long BytesPerSecond = 8L * 1024 * 1024;

    /// <summary>The most background reads at once on the box: they have a lane of their own and count against nothing above.</summary>
    public const int BackgroundAtOnce = 1;

    /// <summary>The bytes a second the background lane takes, on top of the others' and well under them.</summary>
    public const long BackgroundBytesPerSecond = 1024 * 1024;

    /// <summary>The longest a read waits for footage still being written.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);

    /// <summary>How often a read that waits looks for new fragments.</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>The bytes of units a batch carries before it is sent; a larger unit goes alone. Also what an idle box reads before the rate holds a read back.</summary>
    public const int MaxBatchBytes = 1024 * 1024;

    /// <summary>Reasons a read ends short.</summary>
    public const string Gone = "gone";

    /// <inheritdoc cref="Gone"/>
    public const string NotWritten = "not_written";

    /// <inheritdoc cref="Gone"/>
    public const string Busy = "busy";

    /// <inheritdoc cref="Gone"/>
    public const string StartGone = "start_gone";

    /// <inheritdoc cref="Gone"/>
    public const string NotAllowed = "not_allowed";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _cameras = new(StringComparer.Ordinal);
    private readonly ReadPace _pace = new(BytesPerSecond, MaxBatchBytes, time);
    private readonly ReadPace _backgroundPace = new(BackgroundBytesPerSecond, MaxBatchBytes, time);
    private int _running;
    private int _background;

    /// <summary>How many background reads run now.</summary>
    public int BackgroundRunning
    {
        get
        {
            lock (_gate)
            {
                return _background;
            }
        }
    }

    /// <summary>How many reads run now, those of the background lane left out.</summary>
    public int Running
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    /// <summary>Checks a request before it is read: the service answers what this throws as INVALID_ARGUMENT, and nothing deeper.</summary>
    /// <exception cref="ArgumentException">The request cannot be used.</exception>
    public static StreamRole Validate(Wire.RecordedRead request)
    {
        ArgumentNullException.ThrowIfNull(request);
        StreamRole stream = WireMapping.ToDomain(request.Role) ?? throw new ArgumentException("The stream is main or sub.", nameof(request));
        if (string.IsNullOrEmpty(request.CameraId))
        {
            throw new ArgumentException("The camera is named.", nameof(request));
        }

        if (request.FromUnixMs < 0 || request.ToUnixMs <= request.FromUnixMs || request.ToUnixMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            throw new ArgumentException("The window starts at a moment that is not negative and ends after it.", nameof(request));
        }

        return stream;
    }

    /// <summary>Answers one read: every batch goes to <paramref name="send"/> in order, the last with <c>end</c> set.</summary>
    /// <exception cref="ArgumentException">The request cannot be used (<see cref="Validate"/>).</exception>
    /// <exception cref="IOException">A file could not be read.</exception>
    /// <exception cref="SegmentStoreException">A segment could not be opened.</exception>
    public Task ReadAsync(Wire.RecordedRead request, Func<Wire.RecordedBatch, Task> send, CancellationToken cancellation) =>
        ReadAsync(request, null, send, cancellation);

    /// <summary>Answers one read under <paramref name="grant"/>; the policy is asked again before every batch and every poll, and a read it stops ends <see cref="NotAllowed"/>.</summary>
    /// <exception cref="ArgumentException">The request cannot be used (<see cref="Validate"/>).</exception>
    /// <exception cref="IOException">A file could not be read.</exception>
    /// <exception cref="SegmentStoreException">A segment could not be opened.</exception>
    public async Task ReadAsync(Wire.RecordedRead request, string? grant, Func<Wire.RecordedBatch, Task> send, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(send);
        StreamRole stream = Validate(request);
        if (!policy.Allows(request, grant))
        {
            await send(new Wire.RecordedBatch { End = true, Reason = NotAllowed }).ConfigureAwait(false);
            return;
        }

        if (!TryEnter(request))
        {
            await send(new Wire.RecordedBatch { End = true, Reason = Busy }).ConfigureAwait(false);
            return;
        }

        try
        {
            var read = new WindowRead(this, request.CameraId, stream, request, grant, send);
            try
            {
                await read.RunAsync(cancellation).ConfigureAwait(false);
            }
            finally
            {
                read.Dispose();
            }
        }
        finally
        {
            Leave(request);
        }
    }

    private bool TryEnter(Wire.RecordedRead request)
    {
        string cameraId = request.CameraId;
        lock (_gate)
        {
            if (request.Background)
            {
                if (_background >= BackgroundAtOnce)
                {
                    return false;
                }

                _background++;
                return true;
            }

            int ofCamera = _cameras.GetValueOrDefault(cameraId);
            if (_running >= AtOnce || ofCamera >= PerCamera)
            {
                return false;
            }

            _running++;
            _cameras[cameraId] = ofCamera + 1;
            return true;
        }
    }

    private void Leave(Wire.RecordedRead request)
    {
        string cameraId = request.CameraId;
        lock (_gate)
        {
            if (request.Background)
            {
                _background--;
                return;
            }

            _running--;
            if (--_cameras[cameraId] == 0)
            {
                _cameras.Remove(cameraId);
            }
        }
    }

    /// <summary>One read in progress: where it is in each segment, and the batch being filled.</summary>
    private sealed class WindowRead(RecordedReads owner, string cameraId, StreamRole stream, Wire.RecordedRead request, string? grant, Func<Wire.RecordedBatch, Task> send) : IDisposable
    {
        private readonly DateTimeOffset _from = DateTimeOffset.FromUnixTimeMilliseconds(request.FromUnixMs);
        private readonly DateTimeOffset _to = DateTimeOffset.FromUnixTimeMilliseconds(request.ToUnixMs);
        private readonly Dictionary<SegmentId, Cursor> _cursors = [];
        private readonly HashSet<SegmentId> _finished = [];
        private Wire.RecordedBatch _batch = new();
        private int _batchBytes;
        private RecordedVideoTrack? _sent;
        private DateTimeOffset? _last;
        private int _skipped;
        private bool _startGone;
        private bool _looked;

        public async Task RunAsync(CancellationToken cancellation)
        {
            try
            {
                await PollAsync(cancellation).ConfigureAwait(false);
            }
            catch (StoppedException)
            {
                // The grant expired or the camera left tier 2 mid-read: what was gathered is dropped, and the read ends refused.
                _batch = new Wire.RecordedBatch();
                _batchBytes = 0;
                _startGone = false;
                await EndAsync(NotAllowed).ConfigureAwait(false);
            }
        }

        /// <summary>Throws <see cref="StoppedException"/> when the policy no longer lets the read go on.</summary>
        private void StillAllowed()
        {
            if (!owner.Policy.Allows(request, grant))
            {
                throw new StoppedException();
            }
        }

        private async Task PollAsync(CancellationToken cancellation)
        {
            TimeSpan wait = TimeSpan.FromMilliseconds(Math.Clamp(request.WaitMs, 0, (int)MaxWait.TotalMilliseconds));
            long deadline = owner.Time.GetTimestamp() + (long)(wait.TotalSeconds * owner.Time.TimestampFrequency);
            while (true)
            {
                StillAllowed();

                // What the index says is written is read before the files: every byte it reports is in the file by then.
                (DateTimeOffset Oldest, DateTimeOffset Newest)? extent = owner.Footage.Extent(cameraId, stream);
                if (!_looked)
                {
                    // Once, at the start: footage older than the oldest kept may have been there; what is newer is read.
                    _startGone = extent is { } atStart && _from < atStart.Oldest;
                    _looked = true;
                }

                if ((extent is { } kept && _to <= kept.Oldest) || (extent is null && _last is null && _to <= owner.Time.GetUtcNow()))
                {
                    await EndAsync(Gone).ConfigureAwait(false);
                    return;
                }

                Pass pass = await ReadWrittenAsync(cancellation).ConfigureAwait(false);
                if (pass == Pass.Gone)
                {
                    await EndAsync(Gone).ConfigureAwait(false);
                    return;
                }

                if (pass == Pass.Complete || (extent is { } written && written.Newest >= _to))
                {
                    await EndAsync(string.Empty).ConfigureAwait(false);
                    return;
                }

                await FlushAsync().ConfigureAwait(false);
                if (owner.Time.GetTimestamp() >= deadline)
                {
                    await EndAsync(NotWritten).ConfigureAwait(false);
                    return;
                }

                long left = deadline - owner.Time.GetTimestamp();
                TimeSpan pause = TimeSpan.FromSeconds(Math.Min(left, (long)(PollEvery.TotalSeconds * owner.Time.TimestampFrequency)) / (double)owner.Time.TimestampFrequency);
                await Task.Delay(pause, owner.Time, cancellation).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            foreach (Cursor cursor in _cursors.Values)
            {
                cursor.File.Dispose();
            }

            _cursors.Clear();
        }

        /// <summary>Reads every whole fragment of the window written so far.</summary>
        private async Task<Pass> ReadWrittenAsync(CancellationToken cancellation)
        {
            bool first = _last is null && _cursors.Count == 0 && _finished.Count == 0;
            foreach (IndexedSegment segment in owner.Footage.Segments(cameraId, stream, _from, _to))
            {
                if (_finished.Contains(segment.Id))
                {
                    continue;
                }

                if (!_cursors.TryGetValue(segment.Id, out Cursor? cursor))
                {
                    Stream? file = owner.Footage.OpenRead(segment.Id);
                    if (file is null)
                    {
                        return Pass.Gone;
                    }

                    try
                    {
                        cursor = Cursor.Open(file, segment, first && segment.Id.StartUtc <= _from ? _from : null, owner.Footage.Keyframes(segment.Id));
                    }
                    catch (InvalidDataException)
                    {
                        // A header this media core cannot read: the segment is passed over and its fragments counted, never asked for again.
                        _skipped += Cursor.CountFragments(file);
                        _finished.Add(segment.Id);
                        file.Dispose();
                        continue;
                    }

                    if (cursor is null)
                    {
                        // Not even the header is whole yet: looked at again on the next pass.
                        file.Dispose();
                        continue;
                    }

                    _cursors.Add(segment.Id, cursor);
                }

                first = false;
                bool pastWindow = await ReadSegmentAsync(cursor, cancellation).ConfigureAwait(false);
                if (pastWindow)
                {
                    return Pass.Complete;
                }

                if (!segment.Open)
                {
                    // A closed segment read to its end is done; its file is let go.
                    _finished.Add(segment.Id);
                    _cursors.Remove(segment.Id);
                    cursor.File.Dispose();
                }
            }

            return Pass.Partial;
        }

        /// <summary>Reads the segment's whole fragments from where the cursor is; true when one starts at or after the window's end.</summary>
        private async Task<bool> ReadSegmentAsync(Cursor cursor, CancellationToken cancellation)
        {
            while (TopLevelBoxes.BoxAt(cursor.File, cursor.Position) is { } box)
            {
                if (box.Type != TopLevelBoxes.Moof || (box.TrackId is { } track && track != cursor.Track.TrackId))
                {
                    // free, skip, and another track's fragment (the segment's audio) are passed over unread.
                    cursor.Position += box.Size;
                    continue;
                }

                await (request.Background ? owner._backgroundPace : owner._pace).TakeAsync(box.Size, cancellation).ConfigureAwait(false);
                byte[] bytes = new byte[box.Size];
                cursor.File.Position = box.Offset;
                cursor.File.ReadExactly(bytes);
                (DateTimeOffset Start, List<(DateTimeOffset At, RecordedSample Sample)> Units)? read;
                try
                {
                    read = Units(cursor, bytes, box.Offset);
                }
                catch (InvalidDataException)
                {
                    read = null;
                }

                if (read is not { } fragment)
                {
                    // A fragment that cannot be read is passed over and counted: asking again would meet the same bytes.
                    _skipped++;
                    cursor.Position += box.Size;
                    continue;
                }

                if (fragment.Start >= _to)
                {
                    return true;
                }

                cursor.Position += box.Size;
                if (_last is { } last && fragment.Start <= last)
                {
                    // The segment overlaps the one before (a clock step at a reconnect): the times sent never go back.
                    continue;
                }

                foreach ((DateTimeOffset at, RecordedSample sample) in fragment.Units)
                {
                    if (at >= _to)
                    {
                        return true;
                    }

                    await AddAsync(cursor.Track, at, sample).ConfigureAwait(false);
                }
            }

            return false;
        }

        /// <summary>The fragment's start and its units with their moments; null when it is not a fragment of the track or holds a unit over the limit.</summary>
        /// <exception cref="InvalidDataException">The fragment is damaged.</exception>
        private static (DateTimeOffset Start, List<(DateTimeOffset At, RecordedSample Sample)> Units)? Units(Cursor cursor, byte[] bytes, long offset)
        {
            if (RecordedSamples.Read(bytes, offset, cursor.Track) is not { } fragment || fragment.TrackId != cursor.Track.TrackId)
            {
                return null;
            }

            var units = new List<(DateTimeOffset, RecordedSample)>(fragment.Samples.Count);
            foreach (RecordedSample sample in fragment.Samples)
            {
                if (sample.AnnexB.Length > Wire.RecordedReadLimits.MaxUnitBytes)
                {
                    return null;
                }

                units.Add((cursor.TimeOf(sample.DecodeTime), sample));
            }

            return (cursor.TimeOf(fragment.BaseDecodeTime), units);
        }

        private async Task AddAsync(RecordedVideoTrack track, DateTimeOffset at, RecordedSample sample)
        {
            bool newSets = _sent is null || _sent.Codec != track.Codec || !_sent.ParameterSets.AsSpan().SequenceEqual(track.ParameterSets);
            if (newSets || (_batch.Units.Count > 0 && _batchBytes + sample.AnnexB.Length > MaxBatchBytes))
            {
                await FlushAsync().ConfigureAwait(false);
            }

            if (newSets)
            {
                _batch.Codec = track.Codec == VideoCodec.H264 ? "h264" : "h265";
                _batch.ParameterSets = Google.Protobuf.ByteString.CopyFrom(track.ParameterSets);
                _sent = track;
            }

            _batch.Units.Add(new Wire.RecordedUnit { PtsUnixMs = at.ToUnixTimeMilliseconds(), Keyframe = sample.Keyframe, AnnexB = Google.Protobuf.UnsafeByteOperations.UnsafeWrap(sample.AnnexB) });
            _batchBytes += sample.AnnexB.Length;
            _last = at;
        }

        private async Task FlushAsync()
        {
            if (_batch.Units.Count == 0)
            {
                return;
            }

            StillAllowed();
            Wire.RecordedBatch full = _batch;
            _batch = new Wire.RecordedBatch();
            _batchBytes = 0;
            await send(full).ConfigureAwait(false);
        }

        private Task EndAsync(string reason)
        {
            _batch.End = true;
            _batch.Reason = reason.Length == 0 && _startGone ? StartGone : reason;
            _batch.FragmentsSkipped = _skipped;
            Wire.RecordedBatch last = _batch;
            _batch = new Wire.RecordedBatch();
            return send(last);
        }

        private sealed class StoppedException : Exception
        {
        }

        private enum Pass
        {
            /// <summary>Everything written was read; the window may go on past it.</summary>
            Partial,

            /// <summary>A fragment at or after the window's end was reached.</summary>
            Complete,

            /// <summary>A segment the index named is not there any more.</summary>
            Gone,
        }
    }

    private IRecordedFootage Footage => footage;

    private IRecordedReadPolicy Policy => policy;

    private TimeProvider Time => time;

    /// <summary>Where a read is in one segment's file.</summary>
    private sealed class Cursor
    {
        private Cursor(Stream file, IndexedSegment segment, RecordedVideoTrack track, long position, long firstDecodeTime)
        {
            File = file;
            Segment = segment;
            Track = track;
            Position = position;
            FirstDecodeTime = firstDecodeTime;
        }

        public Stream File { get; }

        public IndexedSegment Segment { get; }

        public RecordedVideoTrack Track { get; }

        public long Position { get; set; }

        /// <summary>The decode time of the segment's first fragment: the segment's start, as <see cref="StillSlicer"/> counts it.</summary>
        public long FirstDecodeTime { get; }

        /// <summary>The moment of a decode time of this segment, in the recorder's 90 kHz clock.</summary>
        /// <exception cref="InvalidDataException">The time cannot be one of the segment's (more than a day past its start): a damaged fragment.</exception>
        public DateTimeOffset TimeOf(long decodeTime)
        {
            Int128 ticks = decodeTime <= FirstDecodeTime ? 0 : (Int128)(decodeTime - FirstDecodeTime) * 1000 / 9;
            return ticks <= TimeSpan.TicksPerDay
                ? Segment.Id.StartUtc.AddTicks((long)ticks)
                : throw new InvalidDataException("A fragment's time is outside its segment.");
        }

        /// <summary>How many fragments a segment's file holds now, counted by their box headers; at least one.</summary>
        public static int CountFragments(Stream file)
        {
            try
            {
                return Math.Max(1, TopLevelBoxes.Walk(file).Count(box => box.Type == TopLevelBoxes.Moof));
            }
            catch (InvalidDataException)
            {
                return 1;
            }
        }

        /// <summary>
        /// A cursor at the fragment of the keyframe at or before <paramref name="seekTo"/> (null: the first fragment).
        /// The keyframes the recorder reported find it; without them (or past 4 GiB, where the index's offsets saturate)
        /// the moof headers are walked. Null while the file's header (ftyp and moov) or its first fragment is not whole.
        /// </summary>
        /// <exception cref="InvalidDataException">The header holds no video track this reader knows.</exception>
        public static Cursor? Open(Stream file, IndexedSegment segment, DateTimeOffset? seekTo, IReadOnlyList<KeyframeEntry>? keyframes)
        {
            long initEnd = 0;
            RecordedVideoTrack? track = null;
            while (TopLevelBoxes.BoxAt(file, initEnd) is { } box && box.Type != TopLevelBoxes.Moof)
            {
                initEnd += box.Size;
                if (box.Type == TopLevelBoxes.Moov)
                {
                    byte[] init = new byte[initEnd];
                    file.Position = 0;
                    file.ReadExactly(init);
                    track = RecordedSamples.VideoTrack(init) ?? throw new InvalidDataException("The recording's header holds no video track this reader knows.");
                    break;
                }
            }

            if (track is null)
            {
                return null;
            }

            // The first fragment's time is the segment's start.
            List<(long Offset, long DecodeTime)> heads = Heads(file, segment.Id.StartUtc, initEnd, track.TrackId, keyframes, seekTo, out long firstDecodeTime);
            if (heads.Count == 0)
            {
                return null;
            }

            var cursor = new Cursor(file, segment, track, heads[0].Offset, firstDecodeTime);
            if (seekTo is { } at)
            {
                foreach ((long offset, long decodeTime) in heads)
                {
                    if (cursor.TimeOf(decodeTime) <= at)
                    {
                        cursor.Position = offset;
                    }
                }
            }

            return cursor;
        }

        /// <summary>
        /// Where the video fragments start and their decode times: from the reported keyframes when they are usable (they
        /// start at the first fragment and none saturates), else by walking the moof headers from <paramref name="initEnd"/>,
        /// up to the first fragment past <paramref name="seekTo"/> (only the first fragment without one).
        /// </summary>
        private static List<(long Offset, long DecodeTime)> Heads(Stream file, DateTimeOffset start, long initEnd, uint videoTrack, IReadOnlyList<KeyframeEntry>? keyframes, DateTimeOffset? seekTo, out long firstDecodeTime)
        {
            firstDecodeTime = 0;
            var heads = new List<(long, long)>();
            if (keyframes is { Count: > 0 } && keyframes[0].ByteOffset == initEnd && keyframes.All(entry => entry.ByteOffset != uint.MaxValue && entry.TimeOffsetTicks != uint.MaxValue))
            {
                firstDecodeTime = keyframes[0].TimeOffsetTicks;
                heads.AddRange(keyframes.Select(entry => ((long)entry.ByteOffset, (long)entry.TimeOffsetTicks)));
                return heads;
            }

            long at = initEnd;
            while (TopLevelBoxes.BoxAt(file, at) is { } box)
            {
                if (box.Type == TopLevelBoxes.Moof && (box.TrackId is null || box.TrackId == videoTrack) && MoofHead(file, box.Offset) is { } head && head.TrackId == videoTrack)
                {
                    if (heads.Count == 0)
                    {
                        firstDecodeTime = head.BaseDecodeTime;
                    }

                    heads.Add((box.Offset, head.BaseDecodeTime));
                    long past = head.BaseDecodeTime - firstDecodeTime;
                    if (seekTo is not { } moment || start.AddTicks(past * 1000 / 9) > moment)
                    {
                        break;
                    }
                }

                at += box.Size;
            }

            return heads;
        }

        private static (uint TrackId, long BaseDecodeTime)? MoofHead(Stream file, long offset)
        {
            Span<byte> header = stackalloc byte[8];
            file.Position = offset;
            if (file.ReadAtLeast(header, 8, throwOnEndOfStream: false) < 8)
            {
                return null;
            }

            uint size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || size > TopLevelBoxes.MaxMoofSize)
            {
                return null;
            }

            byte[] moof = new byte[size];
            file.Position = offset;
            return file.ReadAtLeast(moof, moof.Length, throwOnEndOfStream: false) < moof.Length ? null : RecordedSamples.Head(moof);
        }
    }

    /// <summary>
    /// The shared read rate, a token bucket: the bytes read are paid for at <c>bytesPerSecond</c>, and a read waits only for
    /// what is owed past <c>burstBytes</c>, so the first batch of an idle box goes at once and a long read settles at the rate.
    /// </summary>
    internal sealed class ReadPace(long bytesPerSecond, long burstBytes, TimeProvider time)
    {
        private readonly Lock _gate = new();
        private double _paidUntil;

        public async Task TakeAsync(long bytes, CancellationToken cancellation)
        {
            double wait;
            double cost;
            lock (_gate)
            {
                double now = time.GetTimestamp();
                double perByte = time.TimestampFrequency / (double)bytesPerSecond;
                cost = bytes * perByte;
                _paidUntil = Math.Max(_paidUntil, now) + cost;
                wait = _paidUntil - now - (burstBytes * perByte);
            }

            if (wait <= 0)
            {
                return;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(wait / time.TimestampFrequency), time, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The bytes are not read: what they would have cost is given back to the reads that go on.
                lock (_gate)
                {
                    _paidUntil -= cost;
                }

                throw;
            }
        }
    }
}
