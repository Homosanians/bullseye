using System.Buffers.Binary;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>
/// The video track of a recorded segment as its init segment states it: the codec, the track's number, how many bytes
/// stand before each NAL unit in a sample, and the parameter sets of its avcC or hvcC record as Annex-B (VPS for H.265,
/// SPS, PPS, each behind a four-byte start code). The recorder keeps the parameter sets out of the samples, so a reader
/// that decodes the samples needs these.
/// </summary>
public sealed record RecordedVideoTrack(VideoCodec Codec, uint TrackId, int NalLengthSize, byte[] ParameterSets);

/// <summary>One access unit of a fragment: its decode time in the track's timescale (no composition offset is written,
/// so it is also the time it is shown), whether it is a sync sample, and its NAL units in Annex-B form.</summary>
public sealed record RecordedSample(long DecodeTime, bool Keyframe, byte[] AnnexB);

/// <summary>
/// Where the first sample of a fragment is, from its <c>moof</c> alone (the keyframe the recorder starts every fragment with):
/// <paramref name="Offset"/> bytes from the start of the <c>moof</c>, <paramref name="Size"/> bytes long. <paramref name="DecodeTime"/>
/// is its time and <paramref name="FragmentDuration"/> how long the whole fragment lasts, both in the track's timescale, so the
/// next keyframe is at their sum.
/// </summary>
public sealed record RecordedSampleRange(long Offset, int Size, long DecodeTime, long FragmentDuration, bool Keyframe);

/// <summary>
/// One fragment (a <c>moof</c> and its <c>mdat</c>) as <see cref="RecordedSamples.Read"/> found it. A fragment of another
/// track than the video (a segment's audio, Phase 1e D3) has its <see cref="TrackId"/> and no samples.
/// </summary>
public sealed record RecordedFragment(uint TrackId, long BaseDecodeTime, IReadOnlyList<RecordedSample> Samples);

/// <summary>
/// Reads the samples of a recorded segment's fragments back out as access units (Phase 1f D4): the demuxer the AI host
/// does not have. It reads the standard boxes only (moov's trak and stsd with avcC or hvcC; moof's tfhd, tfdt and trun),
/// copies, and decodes nothing. Every method answers null for bytes it cannot use, never throws on a short or damaged box
/// except where it says so.
/// </summary>
public static class RecordedSamples
{
    private const uint SampleIsNonSync = 0x00010000;

    private const uint TfhdBaseDataOffset = 0x000001;
    private const uint TfhdSampleDescriptionIndex = 0x000002;
    private const uint TfhdDefaultDuration = 0x000008;
    private const uint TfhdDefaultSize = 0x000010;
    private const uint TfhdDefaultFlags = 0x000020;

    private const uint TrunDataOffset = 0x000001;
    private const uint TrunFirstSampleFlags = 0x000004;
    private const uint TrunDuration = 0x000100;
    private const uint TrunSize = 0x000200;
    private const uint TrunFlags = 0x000400;
    private const uint TrunCompositionOffset = 0x000800;

    /// <summary>Bytes of a visual sample entry before its child boxes (ISO/IEC 14496-12, 12.1.3).</summary>
    private const int VisualSampleEntryBytes = 78;

    private static readonly byte[] StartCode = [0, 0, 0, 1];

    private static readonly uint Moov = TopLevelBoxes.FourCc("moov");
    private static readonly uint Trak = TopLevelBoxes.FourCc("trak");
    private static readonly uint Tkhd = TopLevelBoxes.FourCc("tkhd");
    private static readonly uint Mdia = TopLevelBoxes.FourCc("mdia");
    private static readonly uint Minf = TopLevelBoxes.FourCc("minf");
    private static readonly uint Stbl = TopLevelBoxes.FourCc("stbl");
    private static readonly uint Stsd = TopLevelBoxes.FourCc("stsd");
    private static readonly uint Avc1 = TopLevelBoxes.FourCc("avc1");
    private static readonly uint Avc3 = TopLevelBoxes.FourCc("avc3");
    private static readonly uint Hvc1 = TopLevelBoxes.FourCc("hvc1");
    private static readonly uint Hev1 = TopLevelBoxes.FourCc("hev1");
    private static readonly uint AvcC = TopLevelBoxes.FourCc("avcC");
    private static readonly uint HvcC = TopLevelBoxes.FourCc("hvcC");
    private static readonly uint Moof = TopLevelBoxes.FourCc("moof");
    private static readonly uint Traf = TopLevelBoxes.FourCc("traf");
    private static readonly uint Tfhd = TopLevelBoxes.FourCc("tfhd");
    private static readonly uint Tfdt = TopLevelBoxes.FourCc("tfdt");
    private static readonly uint Trun = TopLevelBoxes.FourCc("trun");

    /// <summary>The video track of an init segment (ftyp and moov, as the bytes before a segment's first fragment); null when it has none this reader knows.</summary>
    public static RecordedVideoTrack? VideoTrack(ReadOnlySpan<byte> init)
    {
        if (!TryBox(init, Moov, out ReadOnlySpan<byte> moov))
        {
            return null;
        }

        foreach (byte[] trakBytes in BoxesOf(moov, Trak))
        {
            ReadOnlySpan<byte> trak = trakBytes;
            if (!TryBox(trak, Tkhd, out ReadOnlySpan<byte> tkhd) || !TrackIdOf(tkhd, out uint trackId)
                || !TryBox(trak, Mdia, out ReadOnlySpan<byte> mdia) || !TryBox(mdia, Minf, out ReadOnlySpan<byte> minf)
                || !TryBox(minf, Stbl, out ReadOnlySpan<byte> stbl) || !TryBox(stbl, Stsd, out ReadOnlySpan<byte> stsd)
                || stsd.Length < 8)
            {
                continue;
            }

            // stsd: version and flags, the entry count, then the entries; the first one describes the samples.
            ReadOnlySpan<byte> entries = stsd[8..];
            if (!TryFirst(entries, out uint entryType, out ReadOnlySpan<byte> entry) || entry.Length < VisualSampleEntryBytes)
            {
                continue;
            }

            ReadOnlySpan<byte> children = entry[VisualSampleEntryBytes..];
            if ((entryType == Avc1 || entryType == Avc3) && TryBox(children, AvcC, out ReadOnlySpan<byte> avcC) && FromAvcC(avcC, trackId) is { } avc)
            {
                return avc;
            }

            if ((entryType == Hvc1 || entryType == Hev1) && TryBox(children, HvcC, out ReadOnlySpan<byte> hvcC) && FromHvcC(hvcC, trackId) is { } hevc)
            {
                return hevc;
            }
        }

        return null;
    }

    /// <summary>The track and the base decode time of a <c>moof</c> box (the whole box, header included), without its samples; null when it states neither.</summary>
    public static (uint TrackId, long BaseDecodeTime)? Head(ReadOnlySpan<byte> moof)
    {
        if (!TryBox(moof, Moof, out ReadOnlySpan<byte> body) || !TryBox(body, Traf, out ReadOnlySpan<byte> traf)
            || !TryBox(traf, Tfhd, out ReadOnlySpan<byte> tfhd) || tfhd.Length < 8
            || !TryBox(traf, Tfdt, out ReadOnlySpan<byte> tfdt) || !ReadTfdt(tfdt, out long decodeTime))
        {
            return null;
        }

        return (BinaryPrimitives.ReadUInt32BigEndian(tfhd[4..]), decodeTime);
    }

    /// <summary>
    /// The access units of one fragment: <paramref name="fragment"/> is its <c>moof</c> and the <c>mdat</c> behind it,
    /// whole, and <paramref name="fragmentOffset"/> where the moof starts in the file (for a <c>tfhd</c> that states an
    /// absolute base offset). Null when the bytes are not such a fragment or a sample lies outside them.
    /// </summary>
    /// <exception cref="InvalidDataException">A sample's NAL lengths run past the sample.</exception>
    public static RecordedFragment? Read(ReadOnlySpan<byte> fragment, long fragmentOffset, RecordedVideoTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (!TryBox(fragment, Moof, out ReadOnlySpan<byte> moof) || !TryBox(moof, Traf, out ReadOnlySpan<byte> traf)
            || !TryBox(traf, Tfhd, out ReadOnlySpan<byte> tfhd) || tfhd.Length < 8
            || !TryBox(traf, Tfdt, out ReadOnlySpan<byte> tfdt) || !ReadTfdt(tfdt, out long baseTime))
        {
            return null;
        }

        uint tfhdFlags = BinaryPrimitives.ReadUInt32BigEndian(tfhd) & 0xFFFFFF;
        uint trackId = BinaryPrimitives.ReadUInt32BigEndian(tfhd[4..]);
        if (trackId != track.TrackId)
        {
            return new RecordedFragment(trackId, baseTime, []);
        }

        int at = 8;
        long baseOffset = 0;
        if ((tfhdFlags & TfhdBaseDataOffset) != 0)
        {
            if (tfhd.Length < at + 8)
            {
                return null;
            }

            baseOffset = unchecked((long)BinaryPrimitives.ReadUInt64BigEndian(tfhd[at..])) - fragmentOffset;
            at += 8;
        }

        at += (tfhdFlags & TfhdSampleDescriptionIndex) != 0 ? 4 : 0;
        uint? defaultDuration = Optional(tfhd, ref at, (tfhdFlags & TfhdDefaultDuration) != 0);
        uint? defaultSize = Optional(tfhd, ref at, (tfhdFlags & TfhdDefaultSize) != 0);
        uint? defaultFlags = Optional(tfhd, ref at, (tfhdFlags & TfhdDefaultFlags) != 0);
        if (at > tfhd.Length || !TryBox(traf, Trun, out ReadOnlySpan<byte> trun) || trun.Length < 8)
        {
            return null;
        }

        uint trunFlags = BinaryPrimitives.ReadUInt32BigEndian(trun) & 0xFFFFFF;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(trun[4..]);
        int field = 8;
        long dataOffset = 0;
        if ((trunFlags & TrunDataOffset) != 0)
        {
            if (trun.Length < field + 4)
            {
                return null;
            }

            dataOffset = BinaryPrimitives.ReadInt32BigEndian(trun[field..]);
            field += 4;
        }

        uint? firstFlags = Optional(trun, ref field, (trunFlags & TrunFirstSampleFlags) != 0);
        int perSample = (((trunFlags & TrunDuration) != 0) ? 4 : 0) + (((trunFlags & TrunSize) != 0) ? 4 : 0)
            + (((trunFlags & TrunFlags) != 0) ? 4 : 0) + (((trunFlags & TrunCompositionOffset) != 0) ? 4 : 0);
        if (field > trun.Length || count > (uint)((trun.Length - field) / Math.Max(perSample, 1)) || (perSample == 0 && count > fragment.Length))
        {
            return null;
        }

        var samples = new List<RecordedSample>((int)count);
        long position = baseOffset + dataOffset;
        long time = baseTime;
        for (int i = 0; i < count; i++)
        {
            uint duration = (trunFlags & TrunDuration) != 0 ? Next(trun, ref field) : defaultDuration ?? 0;
            uint? size = (trunFlags & TrunSize) != 0 ? Next(trun, ref field) : defaultSize;
            uint? flags = (trunFlags & TrunFlags) != 0 ? Next(trun, ref field) : i == 0 && firstFlags is not null ? firstFlags : defaultFlags;
            field += (trunFlags & TrunCompositionOffset) != 0 ? 4 : 0;
            if (size is not { } bytes || position < 0 || position + bytes > fragment.Length)
            {
                return null;
            }

            // A sample without flags anywhere is taken for a sync sample only at the fragment's start, which the recorder always makes a keyframe.
            bool keyframe = flags is { } stated ? (stated & SampleIsNonSync) == 0 : i == 0;
            samples.Add(new RecordedSample(time, keyframe, ToAnnexB(fragment.Slice((int)position, (int)bytes), track.NalLengthSize)));
            position += bytes;
            time += duration;
        }

        return new RecordedFragment(trackId, baseTime, samples);
    }

    /// <summary>
    /// The first sample of a fragment of <paramref name="trackId"/>, read from the <c>moof</c> box alone (<paramref name="moof"/>, header
    /// included, which starts at <paramref name="moofOffset"/> in the file): the mdat need not be read to find it, so a reader can take
    /// the keyframe's bytes and nothing more. Null when the box is not such a fragment, is another track's, or states no size for it.
    /// </summary>
    public static RecordedSampleRange? FirstSample(ReadOnlySpan<byte> moof, long moofOffset, uint trackId)
    {
        if (!TryBox(moof, Moof, out ReadOnlySpan<byte> body) || !TryBox(body, Traf, out ReadOnlySpan<byte> traf)
            || !TryBox(traf, Tfhd, out ReadOnlySpan<byte> tfhd) || tfhd.Length < 8
            || !TryBox(traf, Tfdt, out ReadOnlySpan<byte> tfdt) || !ReadTfdt(tfdt, out long baseTime))
        {
            return null;
        }

        uint tfhdFlags = BinaryPrimitives.ReadUInt32BigEndian(tfhd) & 0xFFFFFF;
        if (BinaryPrimitives.ReadUInt32BigEndian(tfhd[4..]) != trackId)
        {
            return null;
        }

        int at = 8;
        long baseOffset = 0;
        if ((tfhdFlags & TfhdBaseDataOffset) != 0)
        {
            if (tfhd.Length < at + 8)
            {
                return null;
            }

            baseOffset = unchecked((long)BinaryPrimitives.ReadUInt64BigEndian(tfhd[at..])) - moofOffset;
            at += 8;
        }

        at += (tfhdFlags & TfhdSampleDescriptionIndex) != 0 ? 4 : 0;
        uint? defaultDuration = Optional(tfhd, ref at, (tfhdFlags & TfhdDefaultDuration) != 0);
        uint? defaultSize = Optional(tfhd, ref at, (tfhdFlags & TfhdDefaultSize) != 0);
        uint? defaultFlags = Optional(tfhd, ref at, (tfhdFlags & TfhdDefaultFlags) != 0);
        if (at > tfhd.Length || !TryBox(traf, Trun, out ReadOnlySpan<byte> trun) || trun.Length < 8)
        {
            return null;
        }

        uint trunFlags = BinaryPrimitives.ReadUInt32BigEndian(trun) & 0xFFFFFF;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(trun[4..]);
        int field = 8;
        long dataOffset = 0;
        if ((trunFlags & TrunDataOffset) != 0)
        {
            if (trun.Length < field + 4)
            {
                return null;
            }

            dataOffset = BinaryPrimitives.ReadInt32BigEndian(trun[field..]);
            field += 4;
        }

        uint? firstFlags = Optional(trun, ref field, (trunFlags & TrunFirstSampleFlags) != 0);
        int perSample = (((trunFlags & TrunDuration) != 0) ? 4 : 0) + (((trunFlags & TrunSize) != 0) ? 4 : 0)
            + (((trunFlags & TrunFlags) != 0) ? 4 : 0) + (((trunFlags & TrunCompositionOffset) != 0) ? 4 : 0);
        if (count == 0 || field > trun.Length || (perSample > 0 && count > (uint)((trun.Length - field) / perSample)))
        {
            return null;
        }

        uint? size = null;
        uint? flags = null;
        long duration = 0;
        for (int i = 0; i < count; i++)
        {
            uint each = (trunFlags & TrunDuration) != 0 ? Next(trun, ref field) : defaultDuration ?? 0;
            uint? sampleSize = (trunFlags & TrunSize) != 0 ? Next(trun, ref field) : defaultSize;
            uint? sampleFlags = (trunFlags & TrunFlags) != 0 ? Next(trun, ref field) : i == 0 && firstFlags is not null ? firstFlags : defaultFlags;
            field += (trunFlags & TrunCompositionOffset) != 0 ? 4 : 0;
            if (i == 0)
            {
                size = sampleSize;
                flags = sampleFlags;
            }

            duration += each;
            if (perSample == 0)
            {
                // Every sample is as the defaults say: the duration of all is the default times their count.
                duration = (long)(defaultDuration ?? 0) * count;
                break;
            }
        }

        long offset = baseOffset + dataOffset;
        if (size is not { } bytes || bytes == 0 || bytes > int.MaxValue || offset < moof.Length)
        {
            return null;
        }

        bool keyframe = flags is { } stated ? (stated & SampleIsNonSync) == 0 : true;
        return new RecordedSampleRange(offset, (int)bytes, baseTime, duration, keyframe);
    }

    /// <summary>
    /// A sample's NAL units with four-byte length prefixes, as an avcC or hvcC record that says four (the records
    /// <see cref="CodecConfiguration"/> writes) needs them: the sample itself when its prefixes are four bytes already.
    /// </summary>
    /// <exception cref="InvalidDataException">A length runs past the sample.</exception>
    public static byte[] ToLengthPrefixed(ReadOnlySpan<byte> sample, int nalLengthSize)
    {
        if (nalLengthSize == 4)
        {
            return sample.ToArray();
        }

        // Annex B with four-byte start codes has the same layout: each start code becomes its unit's length.
        byte[] output = ToAnnexB(sample, nalLengthSize);
        for (int at = 0, unit = 0; at < sample.Length; unit++)
        {
            int length = (int)LengthAt(sample, at, nalLengthSize);
            int written = at + (unit * (StartCode.Length - nalLengthSize));
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(written), (uint)length);
            at += nalLengthSize + length;
        }

        return output;
    }

    /// <summary>A sample's length-prefixed NAL units with each prefix replaced by a four-byte start code.</summary>
    /// <exception cref="InvalidDataException">A length runs past the sample.</exception>
    public static byte[] ToAnnexB(ReadOnlySpan<byte> sample, int nalLengthSize)
    {
        if (nalLengthSize is not (1 or 2 or 4))
        {
            throw new InvalidDataException($"A NAL length of {nalLengthSize} bytes is not one a sample can use.");
        }

        // Start codes are four bytes: the output grows by (4 - prefix) per unit, counted first so one array is made.
        int units = 0;
        long total = 0;
        for (int at = 0; at < sample.Length;)
        {
            long length = LengthAt(sample, at, nalLengthSize);
            if (sample.Length - at - nalLengthSize < length)
            {
                throw new InvalidDataException("A NAL unit's length runs past its sample.");
            }

            units++;
            total += StartCode.Length + length;
            at += nalLengthSize + (int)length;
        }

        byte[] output = new byte[total];
        int written = 0;
        for (int at = 0, unit = 0; unit < units; unit++)
        {
            int length = (int)LengthAt(sample, at, nalLengthSize);
            StartCode.CopyTo(output, written);
            sample.Slice(at + nalLengthSize, length).CopyTo(output.AsSpan(written + StartCode.Length));
            written += StartCode.Length + length;
            at += nalLengthSize + length;
        }

        return output;
    }

    private static long LengthAt(ReadOnlySpan<byte> sample, int at, int size) =>
        sample.Length - at < size ? long.MaxValue : size switch
        {
            1 => sample[at],
            2 => BinaryPrimitives.ReadUInt16BigEndian(sample[at..]),
            _ => BinaryPrimitives.ReadUInt32BigEndian(sample[at..]),
        };

    private static RecordedVideoTrack? FromAvcC(ReadOnlySpan<byte> record, uint trackId)
    {
        // ISO/IEC 14496-15 5.3.3.1: version, profile, compatibility, level, lengthSizeMinusOne, the SPS, the PPS.
        if (record.Length < 7 || record[0] != 1)
        {
            return null;
        }

        int lengthSize = (record[4] & 0x03) + 1;
        var sets = new List<byte>();
        int at = 5;
        int spsCount = record[at++] & 0x1F;
        if (!CopySets(record, ref at, spsCount, sets) || at >= record.Length)
        {
            return null;
        }

        int ppsCount = record[at++];
        return CopySets(record, ref at, ppsCount, sets) && lengthSize != 3
            ? new RecordedVideoTrack(VideoCodec.H264, trackId, lengthSize, [.. sets])
            : null;
    }

    private static RecordedVideoTrack? FromHvcC(ReadOnlySpan<byte> record, uint trackId)
    {
        // ISO/IEC 14496-15 8.3.3.1: 22 bytes of profile and format, lengthSizeMinusOne in the last two bits of byte 21, then the arrays.
        if (record.Length < 23 || record[0] != 1)
        {
            return null;
        }

        int lengthSize = (record[21] & 0x03) + 1;
        int arrays = record[22];
        int at = 23;
        var sets = new List<byte>();
        for (int i = 0; i < arrays; i++)
        {
            if (record.Length - at < 3)
            {
                return null;
            }

            int count = BinaryPrimitives.ReadUInt16BigEndian(record[(at + 1)..]);
            at += 3;
            if (!CopySets(record, ref at, count, sets))
            {
                return null;
            }
        }

        return lengthSize != 3 ? new RecordedVideoTrack(VideoCodec.H265, trackId, lengthSize, [.. sets]) : null;
    }

    private static bool CopySets(ReadOnlySpan<byte> record, ref int at, int count, List<byte> sets)
    {
        for (int i = 0; i < count; i++)
        {
            if (record.Length - at < 2)
            {
                return false;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(record[at..]);
            at += 2;
            if (record.Length - at < length)
            {
                return false;
            }

            sets.AddRange(StartCode);
            sets.AddRange(record.Slice(at, length));
            at += length;
        }

        return true;
    }

    private static bool TrackIdOf(ReadOnlySpan<byte> tkhd, out uint trackId)
    {
        // Version 0: creation and modification times of 32 bits before the id; version 1: of 64 bits.
        trackId = 0;
        int at = tkhd.Length > 0 && tkhd[0] == 1 ? 4 + 16 : 4 + 8;
        if (tkhd.Length < at + 4)
        {
            return false;
        }

        trackId = BinaryPrimitives.ReadUInt32BigEndian(tkhd[at..]);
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
            return decodeTime >= 0;
        }

        decodeTime = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
        return true;
    }

    private static uint? Optional(ReadOnlySpan<byte> box, ref int at, bool present)
    {
        if (!present)
        {
            return null;
        }

        if (box.Length < at + 4)
        {
            at = box.Length + 1;
            return null;
        }

        return Next(box, ref at);
    }

    private static uint Next(ReadOnlySpan<byte> box, ref int at)
    {
        uint value = BinaryPrimitives.ReadUInt32BigEndian(box[at..]);
        at += 4;
        return value;
    }

    /// <summary>The payload of the first box of a type among the boxes of <paramref name="data"/>.</summary>
    private static bool TryBox(ReadOnlySpan<byte> data, uint wanted, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        int offset = 0;
        while (Step(data, ref offset, out uint type, out ReadOnlySpan<byte> body))
        {
            if (type == wanted)
            {
                payload = body;
                return true;
            }
        }

        return false;
    }

    /// <summary>The type and payload of the first box of <paramref name="data"/>.</summary>
    private static bool TryFirst(ReadOnlySpan<byte> data, out uint type, out ReadOnlySpan<byte> payload)
    {
        int offset = 0;
        return Step(data, ref offset, out type, out payload);
    }

    /// <summary>The payloads of every box of a type among the boxes of <paramref name="data"/>.</summary>
    private static List<byte[]> BoxesOf(ReadOnlySpan<byte> data, uint wanted)
    {
        var found = new List<byte[]>();
        int offset = 0;
        while (Step(data, ref offset, out uint type, out ReadOnlySpan<byte> body))
        {
            if (type == wanted)
            {
                found.Add(body.ToArray());
            }
        }

        return found;
    }

    private static bool Step(ReadOnlySpan<byte> data, scoped ref int offset, out uint type, out ReadOnlySpan<byte> payload)
    {
        type = 0;
        payload = default;
        if (data.Length - offset < 8)
        {
            return false;
        }

        long size = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
        type = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]);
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

        payload = data.Slice(offset + headerSize, (int)size - headerSize);
        offset += (int)size;
        return true;
    }
}
