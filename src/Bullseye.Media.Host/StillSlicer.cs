using System.Buffers;
using System.Buffers.Binary;
using Bullseye.Media.Storage;

namespace Bullseye.Media.Host;

/// <summary>
/// Cuts the bytes a picture needs out of a segment file: the init segment and the one fragment that starts with the chosen
/// keyframe. It only copies and reads box headers: nothing is decoded, padded or joined, and no byte is written that the file
/// did not hold, so the slice plays as a small fragmented MP4 of its own.
/// </summary>
public static class StillSlicer
{
    /// <summary>The most bytes a slice (the init segment and the fragment together) may have.</summary>
    public const long MaxBytes = 4 * 1024 * 1024;

    /// <summary>The most bytes of one <c>moof</c> box that are read to find its time.</summary>
    private const int MaxMoofBytes = 1024 * 1024;

    private const int CopyBufferBytes = 64 * 1024;

    private const uint Moof = 0x6D6F6F66;
    private const uint Mdat = 0x6D646174;
    private const uint Traf = 0x74726166;
    private const uint Tfdt = 0x74666474;
    private const uint Tfhd = 0x74666864;

    /// <summary>How many bytes the slice of a place has: its init segment and its fragment.</summary>
    public static long LengthOf(StillPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        return place.InitLength + (place.FragmentEnd - place.FragmentStart);
    }

    /// <summary>True when the place holds no slice (empty, or its offsets are not in order).</summary>
    public static bool Empty(StillPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        return place.InitLength <= 0 || place.FragmentEnd <= place.FragmentStart || place.FragmentStart < place.InitLength;
    }

    /// <summary>True when the slice is longer than <see cref="MaxBytes"/>.</summary>
    public static bool TooLarge(StillPlace place) => LengthOf(place) > MaxBytes;

    /// <summary>Copies [0, InitLength) and [FragmentStart, FragmentEnd) of the file to the destination, nothing else.</summary>
    /// <exception cref="InvalidDataException">The place is empty or over <see cref="MaxBytes"/>, or the file is shorter than the index said.</exception>
    public static async Task CopyAsync(Stream file, StillPlace place, Stream destination, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(destination);
        if (Empty(place) || TooLarge(place))
        {
            throw new InvalidDataException("The slice is empty or larger than a still may be.");
        }

        // A buffer of its own, not a pooled one: the media path pools nothing (a test holds it to that).
        byte[] buffer = new byte[CopyBufferBytes];
        await CopyRangeAsync(file, 0, place.InitLength, destination, buffer, cancellation).ConfigureAwait(false);
        await CopyRangeAsync(file, place.FragmentStart, place.FragmentEnd, destination, buffer, cancellation).ConfigureAwait(false);
    }

    private static async Task CopyRangeAsync(Stream file, long from, long to, Stream destination, byte[] buffer, CancellationToken cancellation)
    {
        file.Position = from;
        long left = to - from;
        while (left > 0)
        {
            int read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                throw new InvalidDataException("The file is shorter than the index said.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
            left -= read;
        }
    }

    /// <summary>
    /// For a row without keyframe offsets: walks the top-level boxes by their headers, reading each <c>moof</c> for its
    /// <c>tfdt</c> (the time) and skipping every <c>mdat</c> unread, and returns the place of the last fragment that starts at or
    /// before the moment. The time of a fragment is the segment's start and its distance from the first fragment's decode time,
    /// which is what the recorder wrote as the keyframe's offset. Null when the file has no such fragment.
    /// The video is the track of the first fragment, which the recorder always writes first; the fragments of any other
    /// track (a segment's audio, D3) are passed over with their mdat, as are <c>free</c> boxes.
    /// </summary>
    /// <param name="file">The segment's file, seekable.</param>
    /// <param name="segment">The segment, as the index has it.</param>
    /// <param name="at">The moment.</param>
    /// <param name="timescale">The track's timescale, which the recorder writes as 90,000.</param>
    public static StillPlace? FromFile(Stream file, IndexedSegment segment, DateTimeOffset at, uint timescale)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(segment);
        if (timescale == 0)
        {
            return null;
        }

        long length = segment.SizeBytes > 0 ? Math.Min(file.Length, segment.SizeBytes) : file.Length;
        long initLength = -1;
        long firstDecodeTime = 0;
        uint videoTrack = 0;
        StillPlace? found = null;
        long offset = 0;
        Span<byte> header = stackalloc byte[16];
        while (offset + 8 <= length)
        {
            file.Position = offset;
            if (file.ReadAtLeast(header[..8], 8, throwOnEndOfStream: false) < 8)
            {
                break;
            }

            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            int headerSize = 8;
            if (size == 1)
            {
                if (file.ReadAtLeast(header.Slice(8, 8), 8, throwOnEndOfStream: false) < 8)
                {
                    break;
                }

                size = unchecked((long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = length - offset;
            }

            if (size < headerSize || size > length - offset)
            {
                break;
            }

            if (type != Moof)
            {
                offset += size;
                continue;
            }

            // A fragment is a moof and the mdat that follows it directly; one whose mdat is not whole is not used.
            long moofEnd = offset + size;
            if (size - headerSize > MaxMoofBytes
                || moofEnd + 8 > length
                || !TryDecodeTime(file, offset + headerSize, size - headerSize, out long decodeTime, out uint track))
            {
                break;
            }

            file.Position = moofEnd;
            if (file.ReadAtLeast(header[..8], 8, throwOnEndOfStream: false) < 8 || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != Mdat)
            {
                break;
            }

            long mdatSize = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (mdatSize < 8 || mdatSize > length - moofEnd)
            {
                break;
            }

            if (initLength < 0)
            {
                initLength = offset;
                firstDecodeTime = decodeTime;
                videoTrack = track;
            }
            else if (track != videoTrack)
            {
                // Another track's fragment: its time is not the picture's.
                offset = moofEnd + mdatSize;
                continue;
            }

            DateTimeOffset time = TimeOfFragment(segment, decodeTime, firstDecodeTime, timescale);
            if (time > at)
            {
                break;
            }

            found = new StillPlace(segment, initLength, offset, moofEnd + mdatSize, time, FromFile: true, segment.Open);
            offset = moofEnd + mdatSize;
        }

        return found;
    }

    /// <summary>
    /// The moment a fragment starts: the segment's start plus its decode time past the first fragment's, in the track's timescale.
    /// A time that cannot be a moment of a segment (a negative one, or more than a day) is a damaged file, never an overflow.
    /// </summary>
    private static DateTimeOffset TimeOfFragment(IndexedSegment segment, long decodeTime, long firstDecodeTime, uint timescale)
    {
        if (decodeTime < 0 || firstDecodeTime < 0)
        {
            throw new InvalidDataException("A fragment's time is damaged.");
        }

        Int128 ticks = decodeTime <= firstDecodeTime ? 0 : (Int128)(decodeTime - firstDecodeTime) * 10_000_000L / timescale;
        if (ticks > TimeSpan.TicksPerDay)
        {
            throw new InvalidDataException("A fragment's time is outside its segment.");
        }

        return segment.Id.StartUtc.AddTicks((long)ticks);
    }

    /// <summary>The <c>baseMediaDecodeTime</c> and the track of the first <c>traf</c> of a <c>moof</c> whose body starts at <paramref name="start"/>.</summary>
    private static bool TryDecodeTime(Stream file, long start, long bodyLength, out long decodeTime, out uint track)
    {
        decodeTime = 0;
        track = 0;
        byte[] body = new byte[bodyLength];
        file.Position = start;
        if (file.ReadAtLeast(body, body.Length, throwOnEndOfStream: false) < body.Length)
        {
            return false;
        }

        if (!TryBox(body, Traf, out ReadOnlySpan<byte> traf) || !TryBox(traf, Tfdt, out ReadOnlySpan<byte> tfdt) || !ReadTfdt(tfdt, out decodeTime))
        {
            return false;
        }

        // tfhd: version and flags, then the track id. A traf without one is read as track 0, as every fragment of such a file is.
        if (TryBox(traf, Tfhd, out ReadOnlySpan<byte> tfhd) && tfhd.Length >= 8)
        {
            track = BinaryPrimitives.ReadUInt32BigEndian(tfhd[4..]);
        }

        return true;
    }

    private static bool ReadTfdt(ReadOnlySpan<byte> payload, out long decodeTime)
    {
        decodeTime = 0;
        if (payload.Length < 8)
        {
            return false;
        }

        if (payload[0] == 1)
        {
            if (payload.Length < 12)
            {
                return false;
            }

            decodeTime = unchecked((long)BinaryPrimitives.ReadUInt64BigEndian(payload[4..]));
            return true;
        }

        decodeTime = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
        return true;
    }

    /// <summary>The payload of the first box of a type among the boxes of <paramref name="data"/>.</summary>
    private static bool TryBox(ReadOnlySpan<byte> data, uint wanted, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        int offset = 0;
        while (data.Length - offset >= 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]);
            int headerSize = 8;
            if (size == 1)
            {
                if (data.Length - offset < 16)
                {
                    return false;
                }

                size = unchecked((long)BinaryPrimitives.ReadUInt64BigEndian(data[(offset + 8)..]));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = data.Length - offset;
            }

            if (size < headerSize || size > data.Length - offset)
            {
                return false;
            }

            if (type == wanted)
            {
                payload = data.Slice(offset + headerSize, (int)size - headerSize);
                return true;
            }

            offset += (int)size;
        }

        return false;
    }
}
