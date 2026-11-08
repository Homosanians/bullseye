using System.Buffers.Binary;

namespace Bullseye.Media.Mp4;

/// <summary>
/// One top-level box of a segment. A fragment is reported once, as its moof: <paramref name="Size"/> then covers
/// the moof and the mdat that follows it, and <paramref name="TrackId"/> is the track of the moof's single traf
/// (null for a moof with no traf or several, and for every other box). <paramref name="Type"/> is the four
/// characters as a big-endian number; see <see cref="TopLevelBoxes.FourCc"/>.
/// </summary>
public readonly record struct TopLevelBox(long Offset, long Size, uint Type, uint? TrackId);   // TrackId: the moof's single traf, else null

/// <summary>
/// The walk over a segment file's top-level boxes, for the index (each audio fragment's place), index recovery and
/// the playback views (D19: the video-only view leaves out the fragments of track 2, and <see cref="MuxedInitSegment.WithoutAudio"/>
/// is valid only together with that).
/// </summary>
public static class TopLevelBoxes
{
    public static readonly uint Ftyp = FourCc("ftyp");
    public static readonly uint Moov = FourCc("moov");
    public static readonly uint Moof = FourCc("moof");
    public static readonly uint Mdat = FourCc("mdat");
    public static readonly uint Free = FourCc("free");
    public static readonly uint Skip = FourCc("skip");

    // A moof is read whole to find its traf; a real one is a few kilobytes.
    /// <summary>The largest moof box a reader of segments takes; one larger is a damaged file.</summary>
    public const long MaxMoofSize = 16 * 1024 * 1024;

    private static readonly uint Traf = FourCc("traf");
    private static readonly uint Tfhd = FourCc("tfhd");

    /// <summary>The four characters of a box type as the big-endian number <see cref="TopLevelBox.Type"/> holds.</summary>
    public static uint FourCc(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Length == 4
            ? (uint)((type[0] << 24) | (type[1] << 16) | (type[2] << 8) | type[3])
            : throw new ArgumentException("A box type has four characters.", nameof(type));
    }

    /// <summary>Walks a segment's top-level boxes; a moof's mdat is reported as part of the same fragment. Stops at the last whole box.</summary>
    /// <remarks>
    /// The stream must be seekable; the walk starts at its first byte and seeks before each read, so the caller may
    /// read between steps. <c>free</c> and <c>skip</c> boxes (expired audio, D18) are passed over without being
    /// reported. A moof counts as whole only with its whole mdat behind it; a box that states size 0 (to the end of
    /// the file) is never whole in a file that may still grow. The stream's length is read again at each step, so
    /// the walk of a growing file reaches what was written while it ran.
    /// </remarks>
    /// <exception cref="InvalidDataException">A box states a size smaller than its header.</exception>
    public static IEnumerable<TopLevelBox> Walk(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            throw new ArgumentException("The walk needs a seekable stream.", nameof(stream));
        }

        return WalkSeekable(stream);
    }

    private static IEnumerable<TopLevelBox> WalkSeekable(Stream stream, bool withFree = false)
    {
        long at = 0;
        while (Read(stream, at) is { } box)
        {
            if (withFree || (box.Type != Free && box.Type != Skip))
            {
                yield return box;
            }

            at += box.Size;
        }
    }

    /// <summary>
    /// Every top-level box of a segment, as <see cref="Walk"/> reports them, and its <c>free</c> and <c>skip</c> boxes
    /// too: for recovery, which tells expired audio (D18) by the free boxes where its fragments were.
    /// </summary>
    /// <exception cref="InvalidDataException">A box states a size smaller than its header.</exception>
    public static IEnumerable<TopLevelBox> WalkWithFree(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            throw new ArgumentException("The walk needs a seekable stream.", nameof(stream));
        }

        return WalkSeekable(stream, withFree: true);
    }

    /// <summary>
    /// The one top-level box at <paramref name="at"/>, as <see cref="Walk"/> reports it (a moof with its mdat, a free box
    /// as itself), or null when it is not whole in the stream. For a caller that checks what is at an offset before it
    /// writes there.
    /// </summary>
    /// <exception cref="InvalidDataException">The box states a size smaller than its header, or a moof states more than 16 MiB.</exception>
    public static TopLevelBox? BoxAt(Stream stream, long at)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(at);
        return stream.CanSeek ? Read(stream, at) : throw new ArgumentException("Reading a box needs a seekable stream.", nameof(stream));
    }

    private static TopLevelBox? Read(Stream stream, long at)
    {
        if (!TryHeader(stream, at, out long size, out uint type))
        {
            return null;
        }

        if (type != Moof)
        {
            return new TopLevelBox(at, size, type, null);
        }

        if (size > MaxMoofSize)
        {
            throw new InvalidDataException($"The moof at {at} states {size} bytes.");
        }

        byte[] moof = new byte[size];
        stream.Seek(at, SeekOrigin.Begin);
        stream.ReadExactly(moof);
        uint? trackId = SingleTrafTrack(moof);
        long whole = size;
        if (!TryReadHeader(stream, at + size, out long dataSize, out uint dataType))
        {
            return null; // what follows the moof is not there yet
        }

        if (dataType == Mdat)
        {
            if (dataSize > stream.Length - (at + size))
            {
                return null; // the mdat is not all there yet
            }

            whole += dataSize;
        }

        return new TopLevelBox(at, whole, Moof, trackId);
    }

    /// <summary>
    /// The boxes that fill <paramref name="data"/>, a run of boxes in memory (an init segment, or a box's children after
    /// its header): start, size and type of each. Unlike the walk of a file, it takes only whole boxes with a 32-bit size
    /// of at least their header, filling the run to its last byte; anything else is not one this project writes.
    /// </summary>
    /// <exception cref="InvalidDataException">A box is cut short, states less than its header (0 and 1 among them), or bytes too few for a header are left.</exception>
    internal static List<(int Start, int Size, string Type)> Children(ReadOnlySpan<byte> data)
    {
        var boxes = new List<(int, int, string)>();
        int at = 0;
        while (at < data.Length)
        {
            if (data.Length - at < 8)
            {
                throw new InvalidDataException($"A box header at {at} runs past the end.");
            }

            uint size = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            if (size < 8 || size > data.Length - at)
            {
                throw new InvalidDataException($"The box at {at} states {size} bytes of {data.Length - at} left.");
            }

            boxes.Add((at, (int)size, System.Text.Encoding.ASCII.GetString(data.Slice(at + 4, 4))));
            at += (int)size;
        }

        return boxes;
    }

    /// <summary>Reads the header of the box at <paramref name="at"/>; false when the box is not whole in the stream.</summary>
    private static bool TryHeader(Stream stream, long at, out long size, out uint type) =>
        TryReadHeader(stream, at, out size, out type) && size <= stream.Length - at;

    /// <summary>
    /// Reads the header of the box at <paramref name="at"/>; false when the header itself is not all there. A box
    /// of size 0 (to the end of the file) is given the largest size, so it is never whole.
    /// </summary>
    private static bool TryReadHeader(Stream stream, long at, out long size, out uint type)
    {
        size = 0;
        type = 0;
        long length = stream.Length;
        if (length - at < 8)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[16];
        stream.Seek(at, SeekOrigin.Begin);
        stream.ReadExactly(header[..8]);
        size = BinaryPrimitives.ReadUInt32BigEndian(header);
        type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        int headerSize = 8;
        if (size == 1)
        {
            if (length - at < 16)
            {
                return false;
            }

            stream.ReadExactly(header[8..16]);
            ulong large = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
            size = large > long.MaxValue ? long.MaxValue : (long)large;
            headerSize = 16;
        }
        else if (size == 0)
        {
            size = long.MaxValue; // to the end of the file: never known to be whole while the file may grow
        }

        if (size < headerSize)
        {
            throw new InvalidDataException($"The box at {at} states {size} bytes, less than its header.");
        }

        return true;
    }

    /// <summary>The track id of the moof's one traf, or null when it has none or several.</summary>
    private static uint? SingleTrafTrack(ReadOnlySpan<byte> moof)
    {
        uint? found = null;
        int trafs = 0;
        int at = 8;
        while (moof.Length - at >= 8)
        {
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(moof[at..]), int.MaxValue);
            if (size < 8 || size > moof.Length - at)
            {
                return null;
            }

            if (BinaryPrimitives.ReadUInt32BigEndian(moof[(at + 4)..]) == Traf)
            {
                trafs++;
                found = TfhdTrack(moof.Slice(at, size));
            }

            at += size;
        }

        return trafs == 1 ? found : null;
    }

    private static uint? TfhdTrack(ReadOnlySpan<byte> traf)
    {
        int at = 8;
        while (traf.Length - at >= 8)
        {
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(traf[at..]), int.MaxValue);
            if (size < 8 || size > traf.Length - at)
            {
                return null;
            }

            if (BinaryPrimitives.ReadUInt32BigEndian(traf[(at + 4)..]) == Tfhd && size >= 16)
            {
                return BinaryPrimitives.ReadUInt32BigEndian(traf[(at + 12)..]);
            }

            at += size;
        }

        return null;
    }
}
