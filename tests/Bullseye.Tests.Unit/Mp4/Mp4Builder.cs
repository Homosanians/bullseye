using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// Builds just enough of a fragmented MP4 for timing tests: the boxes the reader looks
/// at, with correct sizes. The output is not playable.
/// </summary>
internal static class Mp4Builder
{
    public static byte[] U32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    public static byte[] U64(ulong value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    public static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    public static byte[] Box(string type, params byte[][] parts)
    {
        byte[] body = Concat(parts);
        return Concat(U32((uint)(8 + body.Length)), Encoding.ASCII.GetBytes(type), body);
    }

    public static byte[] FullBox(string type, byte version, uint flags, params byte[][] parts) =>
        Box(type, [U32(((uint)version << 24) | flags), .. parts]);

    /// <summary>A moov with one track; with a trex default sample duration when one is given.</summary>
    public static byte[] Moov(uint trackId, uint timescale, uint? trexDefaultDuration = null)
    {
        byte[] tkhd = FullBox("tkhd", 0, 0, U32(0), U32(0), U32(trackId));
        byte[] mdhd = FullBox("mdhd", 0, 0, U32(0), U32(0), U32(timescale), U32(0));
        byte[] trak = Box("trak", tkhd, Box("mdia", mdhd));
        if (trexDefaultDuration is not { } duration)
        {
            return Box("moov", trak);
        }

        byte[] trex = FullBox("trex", 0, 0, U32(trackId), U32(1), U32(duration), U32(0), U32(0));
        return Box("moov", trak, Box("mvex", trex));
    }

    /// <summary>A traf with a 64-bit tfdt and one trun that relies on a default sample duration.</summary>
    public static byte[] Traf(uint trackId, ulong baseTime, uint sampleCount, uint? defaultDuration)
    {
        byte[] tfhd = defaultDuration is { } duration
            ? FullBox("tfhd", 0, 0x8, U32(trackId), U32(duration))
            : FullBox("tfhd", 0, 0, U32(trackId));
        byte[] tfdt = FullBox("tfdt", 1, 0, U64(baseTime));
        byte[] trun = FullBox("trun", 0, 0, U32(sampleCount));
        return Box("traf", tfhd, tfdt, trun);
    }

    /// <summary>A traf whose trun lists every sample's duration (flag 0x100).</summary>
    public static byte[] TrafWithDurations(uint trackId, ulong baseTime, params uint[] durations)
    {
        byte[] trun = FullBox("trun", 0, 0x100, [U32((uint)durations.Length), .. durations.Select(U32)]);
        return Box("traf", FullBox("tfhd", 0, 0, U32(trackId)), FullBox("tfdt", 1, 0, U64(baseTime)), trun);
    }

    /// <summary>One complete fragment of track 1 with a duration per sample.</summary>
    public static byte[] FragmentWithDurations(ulong baseTime, params uint[] durations) =>
        Concat(Moof(TrafWithDurations(1, baseTime, durations)), Mdat());

    public static byte[] Moof(params byte[][] trafs) => Box("moof", trafs);

    public static byte[] Mdat(int payloadBytes = 16) => Box("mdat", new byte[payloadBytes]);

    /// <summary>One complete fragment of track 1: a moof and its mdat.</summary>
    public static byte[] Fragment(ulong baseTime, uint sampleCount, uint sampleDuration = 3_600) =>
        Concat(Moof(Traf(1, baseTime, sampleCount, sampleDuration)), Mdat());

    /// <summary>A whole segment file at 90 kHz and 25 fps: a moov, then one fragment per entry.</summary>
    public static byte[] Segment(params (ulong BaseTime, uint Samples)[] fragments) =>
        Concat([Moov(1, 90_000), .. fragments.Select(fragment => Fragment(fragment.BaseTime, fragment.Samples))]);

    /// <summary>
    /// A whole segment file as the recorder writes one: an ftyp and a moov (the init segment), then a fragment at each of these
    /// seconds, each a moof and an mdat of <paramref name="mdatBytes"/>. Returns the file, the length of the init segment and the
    /// start of every fragment followed by the end of the file (one more entry than there are fragments).
    /// </summary>
    public static (byte[] File, long Init, long[] Fragments) Segment(int[] fragmentsSeconds, int durationSeconds, int mdatBytes = 16)
    {
        ArgumentNullException.ThrowIfNull(fragmentsSeconds);
        byte[] init = Concat(Box("ftyp", Encoding.ASCII.GetBytes("isom"), U32(0), Encoding.ASCII.GetBytes("isom")), Moov(1, 90_000));
        List<byte[]> parts = [init];
        List<long> starts = [];
        long offset = init.Length;
        for (int i = 0; i < fragmentsSeconds.Length; i++)
        {
            int next = i + 1 < fragmentsSeconds.Length ? fragmentsSeconds[i + 1] : durationSeconds;
            byte[] fragment = Concat(Moof(Traf(1, (ulong)fragmentsSeconds[i] * 90_000, (uint)((next - fragmentsSeconds[i]) * 25), 3_600)), Mdat(mdatBytes));
            starts.Add(offset);
            offset += fragment.Length;
            parts.Add(fragment);
        }

        starts.Add(offset);
        return (Concat([.. parts]), init.Length, [.. starts]);
    }
}
