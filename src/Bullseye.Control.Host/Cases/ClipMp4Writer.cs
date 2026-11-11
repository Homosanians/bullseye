using System.Buffers;
using System.Buffers.Binary;
using Bullseye.Control.Host.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Cases;

/// <summary>
/// Joins the recorded segments of one stream into one regular (not fragmented) MP4 for a span, by copy: nothing is decoded or
/// encoded. A regular MP4 has its duration and sample tables in one moov, so every player shows its length and seeks in it, the
/// Windows player among them.
/// <para>
/// Each segment is a file of its own: an init (ftyp + moov), then moof + mdat fragments whose <c>tfdt</c> counts from the
/// segment's first frame. A fragment starts on a keyframe, so the clip is cut at fragment edges: it opens on the fragment that
/// holds <c>from</c> and stops before the first one that starts at <c>to</c> or later.
/// </para>
/// <para>
/// The file is ftyp, then one mdat per fragment kept, then the moov last. Each mdat is written as the fragment is read, so the
/// response streams; only the sample tables (some bytes a frame) are kept until the end, where the moov is built from them: the
/// init's moov with its sample description as it was, its durations set and its fragment boxes (mvex) left out. A hole in the
/// recording is added to the duration of the frame before it, so the clip's time stays the time of day.
/// </para>
/// <para>
/// A segment whose init differs from the first (the camera's resolution or codec changed) ends the file there; the segments
/// from it on are given back, for another file. A fragment whose mdat is not whole (the end of a segment still being written) is
/// left out. Only the video track is written: the other tracks of an init (a segment's audio) are left out, their fragments
/// passed over, and the result says how many tracks were left out.
/// </para>
/// </summary>
public static class ClipMp4Writer
{
    /// <summary>The largest moof read; the recorder's are a few kB.</summary>
    public const int MaxMoofBytes = 4 * 1024 * 1024;

    /// <summary>The largest fragment held while it is read whole; a recorded group of pictures is a few MB.</summary>
    public const int MaxMdatBytes = 128 * 1024 * 1024;

    private const int MaxInitBytes = 1024 * 1024;

    private static readonly uint Ftyp = FourCc("ftyp");
    private static readonly uint Moov = FourCc("moov");
    private static readonly uint Moof = FourCc("moof");
    private static readonly uint Mdat = FourCc("mdat");

    /// <summary>What a write made, and the segments it did not reach because their init differs.</summary>
    /// <param name="Fragments">The fragments written; 0 when the span holds no footage, and nothing was written.</param>
    /// <param name="Samples">The frames written.</param>
    /// <param name="Rest">The segments from the first whose init differs on, in order; empty when the span was written whole.</param>
    /// <param name="OtherTracks">The tracks of the init besides the video track, which were left out.</param>
    public sealed record Result(int Fragments, int Samples, IReadOnlyList<Wire.Segment> Rest, int OtherTracks = 0);

    /// <summary>
    /// Writes the clip of <paramref name="from"/> to <paramref name="to"/> to the stream <paramref name="output"/> gives. The
    /// stream is asked for only when the first fragment is kept, with the time of that fragment's start, so a span with no footage
    /// writes nothing at all.
    /// </summary>
    /// <exception cref="MediaUnavailableException">The media core does not answer, or the file of a segment it lists is not there.</exception>
    public static async Task<Result> WriteAsync(
        string cameraId,
        string stream,
        IReadOnlyList<Wire.Segment> segments,
        DateTimeOffset from,
        DateTimeOffset to,
        SegmentReader reader,
        Func<DateTimeOffset, CancellationToken, ValueTask<Stream>> output,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);

        Wire.Segment[] ordered = [.. segments.OrderBy(each => each.StartUnixMs)];
        var clip = new Clip(output, from.ToUnixTimeMilliseconds(), to.ToUnixTimeMilliseconds());
        int index = 0;
        for (; index < ordered.Length; index++)
        {
            Wire.Segment segment = ordered[index];
            Stream? body = await reader.OpenAsync(cameraId, stream, segment.StartUnixMs, cancellation).ConfigureAwait(false);
            if (body is null)
            {
                if (await StillListedAsync(reader, cameraId, stream, segment, cancellation).ConfigureAwait(false))
                {
                    // The index has it and its file is not there (removed outside the recorder, a volume that lists nothing
                    // just now): the clip would be shorter than the footage the box says it keeps, without a word.
                    throw new MediaUnavailableException("A segment of the clip is in the recordings index, and its file could not be read.") { SegmentFileMissing = true };
                }

                // Removed by retention since it was listed: its row went with its file.
                continue;
            }

            Outcome outcome;
            await using (body.ConfigureAwait(false))
            {
                outcome = await clip.AddSegmentAsync(body, segment.StartUnixMs, cancellation).ConfigureAwait(false);
            }

            if (outcome == Outcome.Done)
            {
                index = ordered.Length;
                break;
            }

            if (outcome == Outcome.OtherInit)
            {
                break;
            }
        }

        await clip.FinishAsync(cancellation).ConfigureAwait(false);
        return new Result(clip.Fragments, clip.Samples, ordered[index..], clip.OtherTracks);
    }

    /// <summary>Whether the media core still lists <paramref name="segment"/>: asked again for the one millisecond it starts at.</summary>
    private static async Task<bool> StillListedAsync(SegmentReader reader, string cameraId, string stream, Wire.Segment segment, CancellationToken cancellation)
    {
        DateTimeOffset start = DateTimeOffset.FromUnixTimeMilliseconds(segment.StartUnixMs);
        IReadOnlyList<Wire.Segment> listed = await reader.ListAsync(cameraId, stream, start, start.AddMilliseconds(1), cancellation).ConfigureAwait(false);
        return listed.Any(each => each.StartUnixMs == segment.StartUnixMs);
    }

    private static uint FourCc(string name) => BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(name));

    private enum Outcome
    {
        /// <summary>The segment was read to its end; the next may hold more of the span.</summary>
        More,

        /// <summary>A fragment starts at <c>to</c> or later: the clip is whole.</summary>
        Done,

        /// <summary>The segment's init differs from the clip's: it belongs in another file.</summary>
        OtherInit,
    }

    /// <summary>The clip being written: the init it took, where its timeline is, and the sample tables of what it wrote.</summary>
    private sealed class Clip(Func<DateTimeOffset, CancellationToken, ValueTask<Stream>> open, long fromMs, long toMs)
    {
        private readonly SampleTables _tables = new();
        private byte[]? _init;
        private byte[]? _ftyp;
        private byte[]? _moov;
        private Track _track;
        private Stream? _output;
        private long _position;
        private long _endTicks = long.MinValue;

        public int Fragments { get; private set; }

        /// <summary>The tracks of the init besides the video track; 0 until an init is taken.</summary>
        public int OtherTracks => _init is null ? 0 : _track.OtherTracks;

        public int Samples => _tables.Count;

        /// <summary>Adds what of one segment falls in the span.</summary>
        public async Task<Outcome> AddSegmentAsync(Stream body, long segmentStartMs, CancellationToken cancellation)
        {
            byte[]? ftyp = null;
            byte[]? init = null;
            byte[]? moov = null;
            byte[] header = new byte[16];
            while (true)
            {
                if (await ReadHeaderAsync(body, header, cancellation).ConfigureAwait(false) is not { } box)
                {
                    return Outcome.More;
                }

                if (box.Type == Ftyp || box.Type == Moov)
                {
                    if (box.PayloadSize is not { } size || size > MaxInitBytes)
                    {
                        return Outcome.More;
                    }

                    byte[] whole = new byte[box.HeaderSize + size];
                    header.AsSpan(0, box.HeaderSize).CopyTo(whole);
                    if (!await TryReadAsync(body, whole.AsMemory(box.HeaderSize), cancellation).ConfigureAwait(false))
                    {
                        return Outcome.More;
                    }

                    if (box.Type == Ftyp)
                    {
                        ftyp = whole;
                    }
                    else
                    {
                        init = [.. ftyp ?? [], .. whole];
                        moov = whole;
                    }

                    continue;
                }

                if (box.Type != Moof)
                {
                    // Anything else between fragments (styp, sidx, a free box) is skipped; an mdat with no moof before it too.
                    if (box.PayloadSize is not { } skip || !await TrySkipAsync(body, skip, cancellation).ConfigureAwait(false))
                    {
                        return Outcome.More;
                    }

                    continue;
                }

                if (init is null || moov is null)
                {
                    // A fragment with no init before it cannot be read.
                    return Outcome.More;
                }

                if (_init is null)
                {
                    if (Track.Of(moov) is not { } track)
                    {
                        // Not one track this writer knows how to carry.
                        return Outcome.More;
                    }

                    _init = init;
                    _ftyp = ftyp;
                    _moov = moov;
                    _track = track;
                }
                else if (!_init.AsSpan().SequenceEqual(init))
                {
                    return Outcome.OtherInit;
                }

                if (box.PayloadSize is not { } moofSize || moofSize > MaxMoofBytes)
                {
                    return Outcome.More;
                }

                byte[] moof = new byte[box.HeaderSize + moofSize];
                header.AsSpan(0, box.HeaderSize).CopyTo(moof);
                if (!await TryReadAsync(body, moof.AsMemory(box.HeaderSize), cancellation).ConfigureAwait(false))
                {
                    return Outcome.More;
                }

                if (await ReadHeaderAsync(body, header, cancellation).ConfigureAwait(false) is not { } mdat || mdat.Type != Mdat || mdat.PayloadSize is not { } mdatSize || mdatSize > MaxMdatBytes)
                {
                    return Outcome.More;
                }

                if (Fragment.TrackOf(moof) is { } other && other != _track.Id)
                {
                    // Another track's fragment (a segment's audio, D3): it is not written, and the video goes on after it.
                    if (!await TrySkipAsync(body, mdatSize, cancellation).ConfigureAwait(false))
                    {
                        return Outcome.More;
                    }

                    continue;
                }

                if (!Fragment.TryParse(moof, _track, out Fragment fragment)
                    || fragment.DataOffset < moof.Length + mdat.HeaderSize
                    || fragment.DataOffset - moof.Length - mdat.HeaderSize + fragment.DataSize > mdatSize)
                {
                    return Outcome.More;
                }

                uint timescale = _track.Timescale;
                long start = (segmentStartMs * timescale / 1000) + fragment.DecodeTime;
                long end = start + fragment.Duration;
                long fromTicks = fromMs * timescale / 1000;
                long toTicks = toMs * timescale / 1000;

                // A segment's start is a whole millisecond, its first frame is not: edges a millisecond apart are the same edge.
                long slack = Math.Max(1, timescale / 1000);
                if (start >= toTicks)
                {
                    return Outcome.Done;
                }

                // Before the span, or over what was already written (segments that overlap): read past it.
                if (end <= fromTicks || (_output is not null && start < _endTicks - slack))
                {
                    if (!await TrySkipAsync(body, mdatSize, cancellation).ConfigureAwait(false))
                    {
                        return Outcome.More;
                    }

                    continue;
                }

                byte[] data = ArrayPool<byte>.Shared.Rent((int)mdatSize);
                try
                {
                    // Read whole first: a fragment cut off at the end of a segment still being written is left out, never sent half.
                    if (!await TryReadAsync(body, data.AsMemory(0, (int)mdatSize), cancellation).ConfigureAwait(false))
                    {
                        return Outcome.More;
                    }

                    if (_output is null)
                    {
                        _output = await open(DateTimeOffset.FromUnixTimeMilliseconds(start * 1000 / timescale), cancellation).ConfigureAwait(false);
                        byte[] head = _ftyp ?? DefaultFtyp();
                        await WriteAsync(head, cancellation).ConfigureAwait(false);
                    }
                    else if (start - _endTicks > slack)
                    {
                        // A hole in the recording: the frame before it is shown until the footage goes on.
                        _tables.Stretch(start - _endTicks);
                    }

                    int sampleStart = (int)(fragment.DataOffset - moof.Length - mdat.HeaderSize);
                    byte[] mdatHeader = new byte[8];
                    BinaryPrimitives.WriteUInt32BigEndian(mdatHeader, checked((uint)(8 + fragment.DataSize)));
                    BinaryPrimitives.WriteUInt32BigEndian(mdatHeader.AsSpan(4), Mdat);
                    await WriteAsync(mdatHeader, cancellation).ConfigureAwait(false);
                    _tables.AddChunk(_position, fragment.Samples);
                    await WriteAsync(data.AsMemory(sampleStart, (int)fragment.DataSize), cancellation).ConfigureAwait(false);
                    Fragments++;
                    _endTicks = end;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(data);
                }
            }
        }

        /// <summary>Writes the moov, when anything was written.</summary>
        public async Task FinishAsync(CancellationToken cancellation)
        {
            if (_output is null || _moov is null)
            {
                return;
            }

            byte[] moov = MovieBox.Build(_moov, _track, _tables);
            await WriteAsync(moov, cancellation).ConfigureAwait(false);
        }

        private async Task WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellation)
        {
            await _output!.WriteAsync(bytes, cancellation).ConfigureAwait(false);
            _position += bytes.Length;
        }
    }

    /// <summary>An ftyp for an init that came without one.</summary>
    private static byte[] DefaultFtyp()
    {
        var w = new BoxBuilder();
        w.Begin("ftyp");
        w.Ascii("isom");
        w.U32(512);
        w.Ascii("isom");
        w.Ascii("iso2");
        w.Ascii("mp41");
        w.End();
        return w.ToArray();
    }

    /// <summary>
    /// The video track of an init: its id, its timescale, the movie's, the defaults its trex gives fragments, where its trak box
    /// starts in the moov, and how many other tracks the init holds (left out of the clip).
    /// </summary>
    private readonly record struct Track(uint Id, uint Timescale, uint MovieTimescale, uint DefaultDuration, uint DefaultSize, uint DefaultFlags, int BoxStart, int OtherTracks)
    {
        public static Track? Of(ReadOnlySpan<byte> moov)
        {
            uint trak = FourCc("trak");
            List<(uint Type, int Start, int Length, int HeaderSize)> traks = Children(moov, 8, moov.Length).FindAll(child => child.Type == trak);
            if (traks.Count == 0 || Find(moov, 8, moov.Length, ["mvhd"]) is not { } mvhd)
            {
                return null;
            }

            // The video one; a lone track is taken as it is.
            (uint Type, int Start, int Length, int HeaderSize) chosen = traks[0];
            if (traks.Count > 1)
            {
                int video = -1;
                for (int each = 0; each < traks.Count && video < 0; each++)
                {
                    if (Find(moov, traks[each].Start + traks[each].HeaderSize, traks[each].Start + traks[each].Length, ["mdia", "hdlr"]) is { Length: >= 20 } hdlr
                        && BinaryPrimitives.ReadUInt32BigEndian(moov[(hdlr.Start + 16)..]) == FourCc("vide"))
                    {
                        video = each;
                    }
                }

                if (video < 0)
                {
                    return null;
                }

                chosen = traks[video];
            }

            int from = chosen.Start + chosen.HeaderSize;
            int to = chosen.Start + chosen.Length;
            if (Find(moov, from, to, ["tkhd"]) is not { } tkhd
                || Find(moov, from, to, ["mdia", "mdhd"]) is not { } mdhd
                || Find(moov, from, to, ["mdia", "minf", "stbl", "stsd"]) is null)
            {
                return null;
            }

            uint movieTimescale = TimescaleIn(moov.Slice(mvhd.Start, mvhd.Length));
            uint timescale = TimescaleIn(moov.Slice(mdhd.Start, mdhd.Length));
            ReadOnlySpan<byte> trackHeader = moov.Slice(tkhd.Start, tkhd.Length);
            int idAt = trackHeader.Length > 8 && trackHeader[8] == 1 ? 12 + 16 : 12 + 8;
            if (movieTimescale == 0 || timescale == 0 || trackHeader.Length < idAt + 4)
            {
                return null;
            }

            uint id = BinaryPrimitives.ReadUInt32BigEndian(trackHeader[idAt..]);
            uint duration = 0;
            uint size = 0;
            uint flags = 0;
            if (Find(moov, 8, moov.Length, ["mvex"]) is { } mvex)
            {
                uint trexType = FourCc("trex");
                foreach ((uint type, int start, int length, _) in Children(moov, mvex.Start + 8, mvex.Start + mvex.Length))
                {
                    if (type == trexType && length >= 32 && BinaryPrimitives.ReadUInt32BigEndian(moov[(start + 12)..]) == id)
                    {
                        duration = BinaryPrimitives.ReadUInt32BigEndian(moov[(start + 20)..]);
                        size = BinaryPrimitives.ReadUInt32BigEndian(moov[(start + 24)..]);
                        flags = BinaryPrimitives.ReadUInt32BigEndian(moov[(start + 28)..]);
                        break;
                    }
                }
            }

            return new Track(id, timescale, movieTimescale, duration, size, flags, chosen.Start, traks.Count - 1);
        }

        /// <summary>The timescale of an mvhd or mdhd, after its creation and modification times; 0 when it cannot be read.</summary>
        private static uint TimescaleIn(ReadOnlySpan<byte> box)
        {
            int at = box.Length > 8 ? (box[8] == 1 ? 12 + 16 : 12 + 8) : -1;
            return at < 0 || box.Length < at + 4 ? 0 : BinaryPrimitives.ReadUInt32BigEndian(box[at..]);
        }
    }

    /// <summary>One frame as a trun gives it.</summary>
    private readonly record struct Sample(uint Duration, uint Size, bool Sync, int CompositionOffset);

    /// <summary>
    /// The sample tables of the clip so far: sizes, run-length durations, keyframes, composition offsets when any is not zero,
    /// and one chunk per fragment. Some bytes a frame; nothing of the pictures.
    /// </summary>
    private sealed class SampleTables
    {
        private readonly List<uint> _sizes = [];
        private readonly List<(uint Count, uint Delta)> _durations = [];
        private readonly List<uint> _sync = [];
        private readonly List<(uint Count, int Offset)> _offsets = [];
        private readonly List<long> _chunks = [];
        private readonly List<(uint FirstChunk, uint Samples)> _chunkRuns = [];
        private bool _anyOffset;

        /// <summary>The last frame's duration, held back so a hole can still be added to it.</summary>
        private ulong? _last;

        public int Count => _sizes.Count;

        public void AddChunk(long offset, IReadOnlyList<Sample> samples)
        {
            _chunks.Add(offset);
            uint count = (uint)samples.Count;
            if (_chunkRuns.Count == 0 || _chunkRuns[^1].Samples != count)
            {
                _chunkRuns.Add(((uint)_chunks.Count, count));
            }

            foreach (Sample sample in samples)
            {
                _sizes.Add(sample.Size);
                if (sample.Sync)
                {
                    _sync.Add((uint)_sizes.Count);
                }

                Push(sample.Duration);
                _anyOffset |= sample.CompositionOffset != 0;
                if (_offsets.Count > 0 && _offsets[^1].Offset == sample.CompositionOffset)
                {
                    _offsets[^1] = (_offsets[^1].Count + 1, sample.CompositionOffset);
                }
                else
                {
                    _offsets.Add((1, sample.CompositionOffset));
                }
            }
        }

        /// <summary>Adds a hole's ticks to the last frame's duration.</summary>
        public void Stretch(long ticks)
        {
            if (_last is { } last)
            {
                _last = Math.Min(last + (ulong)ticks, uint.MaxValue);
            }
        }

        /// <summary>The sum of the frames' durations, in the track's ticks.</summary>
        public ulong Duration => _durations.Aggregate(0UL, (sum, run) => sum + ((ulong)run.Count * run.Delta)) + (_last ?? 0);

        public void Write(BoxBuilder w)
        {
            List<(uint Count, uint Delta)> durations = [.. _durations];
            if (_last is { } last)
            {
                Append(durations, (uint)last);
            }

            w.BeginFull("stts", 0, 0);
            w.U32((uint)durations.Count);
            foreach ((uint count, uint delta) in durations)
            {
                w.U32(count);
                w.U32(delta);
            }

            w.End();

            if (_anyOffset)
            {
                bool negative = _offsets.Any(run => run.Offset < 0);
                w.BeginFull("ctts", negative ? 1 : 0, 0);
                w.U32((uint)_offsets.Count);
                foreach ((uint count, int offset) in _offsets)
                {
                    w.U32(count);
                    w.U32(unchecked((uint)offset));
                }

                w.End();
            }

            if (_sync.Count < _sizes.Count)
            {
                w.BeginFull("stss", 0, 0);
                w.U32((uint)_sync.Count);
                foreach (uint number in _sync)
                {
                    w.U32(number);
                }

                w.End();
            }

            w.BeginFull("stsc", 0, 0);
            w.U32((uint)_chunkRuns.Count);
            foreach ((uint firstChunk, uint samples) in _chunkRuns)
            {
                w.U32(firstChunk);
                w.U32(samples);
                w.U32(1); // sample description index
            }

            w.End();

            w.BeginFull("stsz", 0, 0);
            w.U32(0); // every sample has its own size
            w.U32((uint)_sizes.Count);
            foreach (uint size in _sizes)
            {
                w.U32(size);
            }

            w.End();

            bool wide = _chunks.Count > 0 && _chunks[^1] > uint.MaxValue;
            w.BeginFull(wide ? "co64" : "stco", 0, 0);
            w.U32((uint)_chunks.Count);
            foreach (long chunk in _chunks)
            {
                if (wide)
                {
                    w.U64((ulong)chunk);
                }
                else
                {
                    w.U32((uint)chunk);
                }
            }

            w.End();
        }

        private void Push(uint duration)
        {
            if (_last is { } last)
            {
                Append(_durations, (uint)last);
            }

            _last = duration;
        }

        private static void Append(List<(uint Count, uint Delta)> runs, uint delta)
        {
            if (runs.Count > 0 && runs[^1].Delta == delta)
            {
                runs[^1] = (runs[^1].Count + 1, delta);
            }
            else
            {
                runs.Add((1, delta));
            }
        }
    }

    /// <summary>Builds the clip's moov from the init's.</summary>
    private static class MovieBox
    {
        public static byte[] Build(byte[] source, Track track, SampleTables tables)
        {
            ulong mediaDuration = tables.Duration;
            ulong movieDuration = mediaDuration * track.MovieTimescale / track.Timescale;
            var w = new BoxBuilder();
            w.Begin("moov");
            Copy(w, source, 8, source.Length, mediaDuration, movieDuration, tables, track.BoxStart);
            w.End();
            return w.ToArray();
        }

        /// <summary>Copies the children between <paramref name="from"/> and <paramref name="to"/>, as a regular file needs them.</summary>
        private static void Copy(BoxBuilder w, ReadOnlySpan<byte> source, int from, int to, ulong mediaDuration, ulong movieDuration, SampleTables tables, int videoTrakAt)
        {
            foreach ((_, int start, int length, int headerSize) in Children(source, from, to))
            {
                ReadOnlySpan<byte> box = source.Slice(start, length);
                string name = System.Text.Encoding.ASCII.GetString(box.Slice(4, 4));
                switch (name)
                {
                    case "mvex":
                    case "edts":
                        // Fragments are gone, and the clip starts at its first frame.
                        break;
                    case "trak" when start != videoTrakAt:
                        // Another track (audio): left out for now.
                        break;
                    case "trak":
                    case "mdia":
                    case "minf":
                        w.Begin(name);
                        Copy(w, source, start + headerSize, start + length, mediaDuration, movieDuration, tables, videoTrakAt);
                        w.End();
                        break;
                    case "stbl":
                        w.Begin(name);
                        if (Find(source, start + headerSize, start + length, ["stsd"]) is { } stsd)
                        {
                            w.Bytes(source.Slice(stsd.Start, stsd.Length));
                        }

                        tables.Write(w);
                        w.End();
                        break;
                    case "mvhd":
                        Header(w, box, headerSize, idFields: 4, movieDuration);
                        break;
                    case "mdhd":
                        Header(w, box, headerSize, idFields: 4, mediaDuration);
                        break;
                    case "tkhd":
                        Header(w, box, headerSize, idFields: 8, movieDuration);
                        break;
                    default:
                        w.Bytes(box);
                        break;
                }
            }
        }

        /// <summary>
        /// Writes an mvhd, mdhd or tkhd as version 1 with <paramref name="duration"/>: the times, then the timescale (or the track id
        /// and a reserved word: <paramref name="idFields"/> bytes), then the duration, then the rest as it was.
        /// </summary>
        private static void Header(BoxBuilder w, ReadOnlySpan<byte> box, int headerSize, int idFields, ulong duration)
        {
            ReadOnlySpan<byte> body = box[headerSize..];
            bool wide = body[0] == 1;
            int times = wide ? 16 : 8;
            int durationSize = wide ? 8 : 4;
            ReadOnlySpan<byte> clock = body.Slice(4, times);
            ReadOnlySpan<byte> ids = body.Slice(4 + times, idFields);
            ReadOnlySpan<byte> rest = body[(4 + times + idFields + durationSize)..];
            w.BeginFull(System.Text.Encoding.ASCII.GetString(box.Slice(4, 4)), 1, (int)(BinaryPrimitives.ReadUInt32BigEndian(body) & 0xFFFFFF));
            if (wide)
            {
                w.Bytes(clock);
            }
            else
            {
                w.U64(BinaryPrimitives.ReadUInt32BigEndian(clock));
                w.U64(BinaryPrimitives.ReadUInt32BigEndian(clock[4..]));
            }

            w.Bytes(ids);
            w.U64(duration);
            w.Bytes(rest);
            w.End();
        }
    }

    /// <summary>Nested boxes into a growing buffer; a box's size is filled in when it ends.</summary>
    private sealed class BoxBuilder
    {
        private readonly Stack<int> _starts = new();
        private byte[] _buffer = new byte[4096];
        private int _length;

        public void Begin(string type)
        {
            _starts.Push(_length);
            U32(0);
            Ascii(type);
        }

        public void BeginFull(string type, int version, int flags)
        {
            Begin(type);
            U32((uint)((version << 24) | flags));
        }

        public void End()
        {
            int start = _starts.Pop();
            BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(start), _length - start);
        }

        public void U32(uint value) => BinaryPrimitives.WriteUInt32BigEndian(Take(4), value);

        public void U64(ulong value) => BinaryPrimitives.WriteUInt64BigEndian(Take(8), value);

        public void Ascii(string text) => System.Text.Encoding.ASCII.GetBytes(text, Take(text.Length));

        public void Bytes(ReadOnlySpan<byte> data) => data.CopyTo(Take(data.Length));

        public byte[] ToArray() => _buffer.AsSpan(0, _length).ToArray();

        private Span<byte> Take(int count)
        {
            if (_length + count > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
            }

            Span<byte> taken = _buffer.AsSpan(_length, count);
            _length += count;
            return taken;
        }
    }

    /// <summary>A box's type, how long its header is, and its payload's size; null size: it runs to the end of the file.</summary>
    private readonly record struct BoxHeader(uint Type, int HeaderSize, long? PayloadSize);

    /// <summary>The next box header into <paramref name="header"/>; null at the end of the stream or when it is cut off.</summary>
    private static async Task<BoxHeader?> ReadHeaderAsync(Stream body, byte[] header, CancellationToken cancellation)
    {
        if (!await TryReadAsync(body, header.AsMemory(0, 8), cancellation).ConfigureAwait(false))
        {
            return null;
        }

        ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
        uint type = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        if (size == 0)
        {
            return new BoxHeader(type, 8, null);
        }

        if (size == 1)
        {
            if (!await TryReadAsync(body, header.AsMemory(8, 8), cancellation).ConfigureAwait(false))
            {
                return null;
            }

            size = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
            return size < 16 || size > long.MaxValue ? null : new BoxHeader(type, 16, (long)size - 16);
        }

        return size < 8 ? null : new BoxHeader(type, 8, (long)size - 8);
    }

    /// <summary>Fills <paramref name="buffer"/>; false when the stream ends first.</summary>
    private static async Task<bool> TryReadAsync(Stream body, Memory<byte> buffer, CancellationToken cancellation)
    {
        int read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);
        return read == buffer.Length;
    }

    private static async Task<bool> TrySkipAsync(Stream body, long count, CancellationToken cancellation)
    {
        byte[] scratch = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (count > 0)
            {
                int read = await body.ReadAsync(scratch.AsMemory(0, (int)Math.Min(count, scratch.Length)), cancellation).ConfigureAwait(false);
                if (read == 0)
                {
                    return false;
                }

                count -= read;
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    /// <summary>The whole boxes between <paramref name="from"/> and <paramref name="to"/>; it stops at one that does not fit.</summary>
    private static List<(uint Type, int Start, int Length, int HeaderSize)> Children(ReadOnlySpan<byte> data, int from, int to)
    {
        var children = new List<(uint, int, int, int)>();
        int at = from;
        while (at + 8 <= to)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 4)..]);
            int headerSize = 8;
            if (size == 1 && at + 16 <= to)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data[(at + 8)..]);
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = to - at;
            }

            if (size < headerSize || at + size > to)
            {
                break;
            }

            children.Add((type, at, (int)size, headerSize));
            at += (int)size;
        }

        return children;
    }

    /// <summary>The box at the end of <paramref name="path"/>, looked for among the children between <paramref name="from"/> and <paramref name="to"/>.</summary>
    private static (int Start, int Length)? Find(ReadOnlySpan<byte> data, int from, int to, ReadOnlySpan<string> path)
    {
        uint wanted = FourCc(path[0]);
        foreach ((uint type, int start, int length, int headerSize) in Children(data, from, to))
        {
            if (type == wanted)
            {
                return path.Length == 1 ? (start, length) : Find(data, start + headerSize, start + length, path[1..]);
            }
        }

        return null;
    }

    /// <summary>What a moof says about its fragment: its decode time, its frames, and where their bytes start.</summary>
    private readonly record struct Fragment(long DecodeTime, long Duration, long DataOffset, long DataSize, Sample[] Samples)
    {
        private const uint BaseDataOffsetPresent = 0x01;
        private const uint DescriptionIndexPresent = 0x02;
        private const uint DefaultDurationPresent = 0x08;
        private const uint DefaultSizePresent = 0x10;
        private const uint DefaultFlagsPresent = 0x20;
        private const uint DataOffsetPresent = 0x01;
        private const uint FirstFlagsPresent = 0x04;
        private const uint DurationPresent = 0x100;
        private const uint SizePresent = 0x200;
        private const uint FlagsPresent = 0x400;
        private const uint CompositionPresent = 0x800;
        private const uint NonSync = 0x10000;

        /// <summary>
        /// Reads the one traf's tfhd, tfdt and one trun. False for a moof this writer does not know how to carry: more than one
        /// traf or trun, another track, or a base data offset of its own (the recorder's count from the moof).
        /// </summary>
        /// <summary>The track of a moof's one traf (its tfhd's track id); null for a moof with no traf, several, or no tfhd.</summary>
        public static uint? TrackOf(byte[] moof)
        {
            ReadOnlySpan<byte> data = moof;
            if (Children(data, 8, data.Length).FindAll(child => child.Type == FourCc("traf")) is not [var traf])
            {
                return null;
            }

            return Children(data, traf.Start + traf.HeaderSize, traf.Start + traf.Length).Find(child => child.Type == FourCc("tfhd")) is { Length: >= 16 } tfhd
                ? BinaryPrimitives.ReadUInt32BigEndian(data[(tfhd.Start + 12)..])
                : null;
        }

        public static bool TryParse(byte[] moof, Track track, out Fragment fragment)
        {
            fragment = default;
            ReadOnlySpan<byte> data = moof;
            List<(uint Type, int Start, int Length, int HeaderSize)> trafs = Children(data, 8, data.Length).FindAll(child => child.Type == FourCc("traf"));
            if (trafs.Count != 1)
            {
                return false;
            }

            (_, int trafStart, int trafLength, int trafHeader) = trafs[0];
            List<(uint Type, int Start, int Length, int HeaderSize)> children = Children(data, trafStart + trafHeader, trafStart + trafLength);
            if (children.FindAll(child => child.Type == FourCc("trun")) is not [var trun] || trun.Length < 16
                || children.Find(child => child.Type == FourCc("tfdt")) is not { Length: >= 16 } tfdt
                || children.Find(child => child.Type == FourCc("tfhd")) is not { Length: >= 16 } tfhd)
            {
                return false;
            }

            bool wide = data[tfdt.Start + 8] == 1;
            if (tfdt.Length < (wide ? 20 : 16))
            {
                return false;
            }

            long decodeTime = wide
                ? (long)BinaryPrimitives.ReadUInt64BigEndian(data[(tfdt.Start + 12)..])
                : BinaryPrimitives.ReadUInt32BigEndian(data[(tfdt.Start + 12)..]);

            uint tfhdFlags = BinaryPrimitives.ReadUInt32BigEndian(data[(tfhd.Start + 8)..]) & 0xFFFFFF;
            if ((tfhdFlags & BaseDataOffsetPresent) != 0 || BinaryPrimitives.ReadUInt32BigEndian(data[(tfhd.Start + 12)..]) != track.Id)
            {
                return false;
            }

            uint defaultDuration = track.DefaultDuration;
            uint defaultSize = track.DefaultSize;
            uint defaultFlags = track.DefaultFlags;
            int at = tfhd.Start + 16 + ((tfhdFlags & DescriptionIndexPresent) != 0 ? 4 : 0);
            int tfhdEnd = tfhd.Start + tfhd.Length;
            if (!Optional(data, tfhdFlags, DefaultDurationPresent, ref at, tfhdEnd, ref defaultDuration)
                || !Optional(data, tfhdFlags, DefaultSizePresent, ref at, tfhdEnd, ref defaultSize)
                || !Optional(data, tfhdFlags, DefaultFlagsPresent, ref at, tfhdEnd, ref defaultFlags))
            {
                return false;
            }

            uint trunFlags = BinaryPrimitives.ReadUInt32BigEndian(data[(trun.Start + 8)..]) & 0xFFFFFF;
            uint count = BinaryPrimitives.ReadUInt32BigEndian(data[(trun.Start + 12)..]);
            int cursor = trun.Start + 16;
            int trunEnd = trun.Start + trun.Length;

            // With no data offset the frames start right after the moof: in its mdat's payload.
            uint dataOffset = 0;
            uint firstFlags = 0;
            if (!Optional(data, trunFlags, DataOffsetPresent, ref cursor, trunEnd, ref dataOffset)
                || !Optional(data, trunFlags, FirstFlagsPresent, ref cursor, trunEnd, ref firstFlags))
            {
                return false;
            }

            int perSample = 4 * System.Numerics.BitOperations.PopCount(trunFlags & (DurationPresent | SizePresent | FlagsPresent | CompositionPresent));
            if (count == 0 || cursor + ((long)count * perSample) > trunEnd)
            {
                return false;
            }

            var samples = new Sample[count];
            long duration = 0;
            long size = 0;
            for (int sample = 0; sample < count; sample++)
            {
                uint sampleDuration = defaultDuration;
                uint sampleSize = defaultSize;
                uint sampleFlags = sample == 0 && (trunFlags & FirstFlagsPresent) != 0 ? firstFlags : defaultFlags;
                uint offset = 0;
                _ = Optional(data, trunFlags, DurationPresent, ref cursor, trunEnd, ref sampleDuration)
                    && Optional(data, trunFlags, SizePresent, ref cursor, trunEnd, ref sampleSize)
                    && Optional(data, trunFlags, FlagsPresent, ref cursor, trunEnd, ref sampleFlags)
                    && Optional(data, trunFlags, CompositionPresent, ref cursor, trunEnd, ref offset);
                samples[sample] = new Sample(sampleDuration, sampleSize, (sampleFlags & NonSync) == 0, unchecked((int)offset));
                duration += sampleDuration;
                size += sampleSize;
            }

            long start = (trunFlags & DataOffsetPresent) != 0 ? dataOffset : moof.Length + 8;
            fragment = new Fragment(decodeTime, duration, start, size, samples);
            return true;
        }

        /// <summary>Reads a field that is there when <paramref name="flag"/> is set; false when it runs past <paramref name="end"/>.</summary>
        private static bool Optional(ReadOnlySpan<byte> data, uint flags, uint flag, ref int at, int end, ref uint value)
        {
            if ((flags & flag) == 0)
            {
                return true;
            }

            if (at + 4 > end)
            {
                return false;
            }

            value = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            at += 4;
            return true;
        }
    }
}
