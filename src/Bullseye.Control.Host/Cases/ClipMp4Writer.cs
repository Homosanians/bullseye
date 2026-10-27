using System.Buffers;
using System.Buffers.Binary;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Cases;

/// <summary>
/// Joins the recorded segments of one stream into one fragmented MP4 for a span, by copy: nothing is decoded or encoded.
/// <para>
/// Each segment is a file of its own: an init (ftyp + moov), then moof + mdat fragments whose <c>tfdt</c> counts from the
/// segment's first frame. The clip takes the init of the first segment once, then the fragments that overlap the span, with
/// their sequence numbers counted again from 1 and their <c>tfdt</c> moved onto one timeline that starts at the first fragment
/// kept. A fragment starts on a keyframe, so the clip is cut at fragment edges: it opens on the fragment that holds
/// <c>from</c> and stops before the first one that starts at <c>to</c> or later. A hole in the recording stays a jump in
/// <c>tfdt</c>, as the recorder wrote it.
/// </para>
/// <para>
/// Only the moof is changed, in place: the sizes stay, and the sample offsets count from the moof (default-base-is-moof), so they
/// still hold. A segment whose init differs from the first (the camera's resolution or codec changed) ends the clip there.
/// A fragment whose mdat is not whole (the end of a segment still being written) is left out.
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

    /// <summary>
    /// Writes the clip of <paramref name="from"/> to <paramref name="to"/> to the stream <paramref name="output"/> gives. The
    /// stream is asked for only when the first fragment is kept, so a span with no footage writes nothing at all.
    /// </summary>
    /// <returns>The number of fragments written; 0 when the span holds no footage.</returns>
    /// <exception cref="Media.MediaUnavailableException">The media core does not answer.</exception>
    public static async Task<int> WriteAsync(
        string cameraId,
        string stream,
        IReadOnlyList<Wire.Segment> segments,
        DateTimeOffset from,
        DateTimeOffset to,
        SegmentReader reader,
        Func<Stream> output,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);

        var clip = new Clip(output, from.ToUnixTimeMilliseconds(), to.ToUnixTimeMilliseconds());
        foreach (Wire.Segment segment in segments.OrderBy(each => each.StartUnixMs))
        {
            Stream? body = await reader.OpenAsync(cameraId, stream, segment.StartUnixMs, cancellation).ConfigureAwait(false);
            if (body is null)
            {
                // Removed since it was listed.
                continue;
            }

            await using (body.ConfigureAwait(false))
            {
                if (!await clip.AddSegmentAsync(body, segment.StartUnixMs, cancellation).ConfigureAwait(false))
                {
                    break;
                }
            }
        }

        return clip.Written;
    }

    private static uint FourCc(string name) => BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(name));

    /// <summary>The clip being written: the init it took, where its timeline starts and ends, and how many fragments it has.</summary>
    private sealed class Clip(Func<Stream> open, long fromMs, long toMs)
    {
        private byte[]? _init;
        private uint _timescale;
        private Stream? _output;
        private long _originTicks;
        private long _endTicks = long.MinValue;

        public int Written { get; private set; }

        /// <summary>Adds what of one segment falls in the span.</summary>
        /// <returns>False when the clip is done: past <c>to</c>, or the init changed.</returns>
        public async Task<bool> AddSegmentAsync(Stream body, long segmentStartMs, CancellationToken cancellation)
        {
            byte[]? ftyp = null;
            byte[]? init = null;
            uint timescale = 0;
            byte[] header = new byte[16];
            while (true)
            {
                if (await ReadHeaderAsync(body, header, cancellation).ConfigureAwait(false) is not { } box)
                {
                    return true;
                }

                if (box.Type == Ftyp || box.Type == Moov)
                {
                    if (box.PayloadSize is not { } size || size > MaxInitBytes)
                    {
                        return true;
                    }

                    byte[] whole = new byte[box.HeaderSize + size];
                    header.AsSpan(0, box.HeaderSize).CopyTo(whole);
                    if (!await TryReadAsync(body, whole.AsMemory(box.HeaderSize), cancellation).ConfigureAwait(false))
                    {
                        return true;
                    }

                    if (box.Type == Ftyp)
                    {
                        ftyp = whole;
                    }
                    else
                    {
                        init = [.. ftyp ?? [], .. whole];
                        timescale = TimescaleOf(whole);
                    }

                    continue;
                }

                if (box.Type != Moof)
                {
                    // Anything else between fragments (styp, sidx, a free box) is skipped; an mdat with no moof before it too.
                    if (box.PayloadSize is not { } skip || !await TrySkipAsync(body, skip, cancellation).ConfigureAwait(false))
                    {
                        return true;
                    }

                    continue;
                }

                if (init is null || timescale == 0)
                {
                    // A fragment with no init before it cannot be read.
                    return true;
                }

                if (_init is null)
                {
                    _init = init;
                    _timescale = timescale;
                }
                else if (!_init.AsSpan().SequenceEqual(init))
                {
                    return false;
                }

                if (box.PayloadSize is not { } moofSize || moofSize > MaxMoofBytes)
                {
                    return true;
                }

                byte[] moof = new byte[box.HeaderSize + moofSize];
                header.AsSpan(0, box.HeaderSize).CopyTo(moof);
                if (!await TryReadAsync(body, moof.AsMemory(box.HeaderSize), cancellation).ConfigureAwait(false))
                {
                    return true;
                }

                if (await ReadHeaderAsync(body, header, cancellation).ConfigureAwait(false) is not { } mdat || mdat.Type != Mdat || mdat.PayloadSize is not { } mdatSize || mdatSize > MaxMdatBytes)
                {
                    return true;
                }

                if (!Fragment.TryParse(moof, out Fragment fragment))
                {
                    return true;
                }

                long start = (segmentStartMs * _timescale / 1000) + fragment.DecodeTime;
                long end = start + fragment.Duration;
                long fromTicks = fromMs * _timescale / 1000;
                long toTicks = toMs * _timescale / 1000;
                if (start >= toTicks)
                {
                    return false;
                }

                // Before the span, or over what was already written (segments that overlap): read past it.
                if (end <= fromTicks || start < _endTicks)
                {
                    if (!await TrySkipAsync(body, mdatSize, cancellation).ConfigureAwait(false))
                    {
                        return true;
                    }

                    continue;
                }

                byte[] data = ArrayPool<byte>.Shared.Rent((int)mdatSize);
                try
                {
                    // Read whole first: a fragment cut off at the end of a segment still being written is left out, never sent half.
                    if (!await TryReadAsync(body, data.AsMemory(0, (int)mdatSize), cancellation).ConfigureAwait(false))
                    {
                        return true;
                    }

                    if (_output is null)
                    {
                        _output = open();
                        _originTicks = start;
                        await _output.WriteAsync(_init, cancellation).ConfigureAwait(false);
                    }

                    Written++;
                    fragment.Rewrite(moof, (uint)Written, (ulong)(start - _originTicks));
                    await _output.WriteAsync(moof, cancellation).ConfigureAwait(false);
                    await _output.WriteAsync(header.AsMemory(0, mdat.HeaderSize), cancellation).ConfigureAwait(false);
                    await _output.WriteAsync(data.AsMemory(0, (int)mdatSize), cancellation).ConfigureAwait(false);
                    _endTicks = end;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(data);
                }
            }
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

    /// <summary>The video track's timescale from the moov's mdhd; 0 when there is none.</summary>
    private static uint TimescaleOf(ReadOnlySpan<byte> moov)
    {
        if (Find(moov, 8, moov.Length, ["trak", "mdia", "mdhd"]) is not { } mdhd)
        {
            return 0;
        }

        ReadOnlySpan<byte> box = moov.Slice(mdhd.Start, mdhd.Length);
        int version = box.Length > 8 ? box[8] : -1;
        int at = version switch
        {
            0 => 8 + 4 + 8,
            1 => 8 + 4 + 16,
            _ => -1,
        };
        return at < 0 || box.Length < at + 4 ? 0 : BinaryPrimitives.ReadUInt32BigEndian(box[at..]);
    }

    /// <summary>The box at the end of <paramref name="path"/>, looked for among the children between <paramref name="from"/> and <paramref name="to"/>.</summary>
    private static (int Start, int Length)? Find(ReadOnlySpan<byte> data, int from, int to, ReadOnlySpan<string> path)
    {
        uint wanted = FourCc(path[0]);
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
                return null;
            }

            if (type == wanted)
            {
                return path.Length == 1 ? (at, (int)size) : Find(data, at + headerSize, at + (int)size, path[1..]);
            }

            at += (int)size;
        }

        return null;
    }

    /// <summary>What a moof says about its fragment, and where its sequence number and decode time are.</summary>
    private readonly record struct Fragment(int SequenceAt, int DecodeTimeAt, bool WideDecodeTime, long DecodeTime, long Duration)
    {
        private const uint DefaultDurationPresent = 0x08;
        private const uint DurationPresent = 0x100;
        private const uint SizePresent = 0x200;
        private const uint FlagsPresent = 0x400;
        private const uint CompositionPresent = 0x800;
        private const uint DataOffsetPresent = 0x01;
        private const uint FirstFlagsPresent = 0x04;

        /// <summary>Reads mfhd, and the one traf's tfhd, tfdt and trun. False for a moof this writer does not know how to carry.</summary>
        public static bool TryParse(byte[] moof, out Fragment fragment)
        {
            fragment = default;
            ReadOnlySpan<byte> data = moof;
            if (Find(data, 8, data.Length, ["mfhd"]) is not { } mfhd || mfhd.Length < 16
                || Find(data, 8, data.Length, ["traf", "tfdt"]) is not { } tfdt
                || Find(data, 8, data.Length, ["traf", "tfhd"]) is not { } tfhd || tfhd.Length < 16
                || Find(data, 8, data.Length, ["traf", "trun"]) is not { } trun || trun.Length < 16)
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
            uint defaultDuration = 0;
            if ((tfhdFlags & DefaultDurationPresent) != 0)
            {
                // base-data-offset (8 bytes) and sample-description-index (4) come before it when present.
                int at = tfhd.Start + 16 + ((tfhdFlags & 0x01) != 0 ? 8 : 0) + ((tfhdFlags & 0x02) != 0 ? 4 : 0);
                if (at + 4 > tfhd.Start + tfhd.Length)
                {
                    return false;
                }

                defaultDuration = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            }

            uint trunFlags = BinaryPrimitives.ReadUInt32BigEndian(data[(trun.Start + 8)..]) & 0xFFFFFF;
            uint count = BinaryPrimitives.ReadUInt32BigEndian(data[(trun.Start + 12)..]);
            int cursor = trun.Start + 16 + ((trunFlags & DataOffsetPresent) != 0 ? 4 : 0) + ((trunFlags & FirstFlagsPresent) != 0 ? 4 : 0);
            int perSample = 4 * (int)System.Numerics.BitOperations.PopCount(trunFlags & (DurationPresent | SizePresent | FlagsPresent | CompositionPresent));
            if (cursor + ((long)count * perSample) > trun.Start + trun.Length)
            {
                return false;
            }

            long duration = 0;
            if ((trunFlags & DurationPresent) != 0)
            {
                for (uint sample = 0; sample < count; sample++)
                {
                    duration += BinaryPrimitives.ReadUInt32BigEndian(data[(cursor + ((int)sample * perSample))..]);
                }
            }
            else
            {
                duration = (long)defaultDuration * count;
            }

            fragment = new Fragment(mfhd.Start + 12, tfdt.Start + 12, wide, decodeTime, duration);
            return true;
        }

        /// <summary>Writes the new sequence number and decode time into <paramref name="moof"/>.</summary>
        public void Rewrite(byte[] moof, uint sequence, ulong decodeTime)
        {
            BinaryPrimitives.WriteUInt32BigEndian(moof.AsSpan(SequenceAt), sequence);
            if (WideDecodeTime)
            {
                BinaryPrimitives.WriteUInt64BigEndian(moof.AsSpan(DecodeTimeAt), decodeTime);
            }
            else
            {
                // A 32-bit tfdt holds some 13 hours at 90 kHz; a clip is at most half an hour.
                BinaryPrimitives.WriteUInt32BigEndian(moof.AsSpan(DecodeTimeAt), (uint)decodeTime);
            }
        }
    }
}
