using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// One depacketizer and everything it handed over, fed packet by packet with RTP sequence
/// numbers that count up. After every packet it reads the depacketizer's own state, so a
/// test can say what the most bytes ever held were.
/// </summary>
internal sealed class DepacketizerRun
{
    private readonly List<(uint Timestamp, byte[][] Units)> _delivered = [];
    private int _mostHeldBetweenPackets;

    public DepacketizerRun(VideoCodec codec, int cap = 4000, bool decodingOrderNumbers = false)
    {
        Codec = codec;
        Cap = cap;
        Depacketizer = VideoDepacketizer.Create(codec, decodingOrderNumbers, cap, Take);
    }

    public VideoCodec Codec { get; }

    public int Cap { get; }

    public VideoDepacketizer Depacketizer { get; }

    /// <summary>The sequence number the next packet gets.</summary>
    public ushort Sequence { get; set; }

    public IReadOnlyList<(uint Timestamp, byte[][] Units)> Delivered => _delivered;

    /// <summary>The most bytes the depacketizer says it ever held, also inside one packet.</summary>
    public int MostHeld => Math.Max(_mostHeldBetweenPackets, Depacketizer.MostHeldBytes);

    public int MostCapacity { get; private set; }

    /// <summary>The most entries the depacketizer's unit lists ever had room for, read after each packet.</summary>
    public int MostUnitListCapacity { get; private set; }

    /// <summary>The most units one handed-over access unit had.</summary>
    public int MostUnitsDelivered { get; private set; }

    /// <summary>The bytes of the largest access unit handed over.</summary>
    public long LargestDelivered { get; private set; }

    /// <summary>When set, access units are measured but not kept, for runs that deliver very many.</summary>
    public bool MeasureOnly { get; set; }

    public void Push(uint timestamp, bool marker, params byte[] payload)
    {
        Depacketizer.Push(Sequence++, timestamp, marker, payload);
        Look();
    }

    public void PushAs(ushort sequence, uint timestamp, bool marker, ReadOnlySpan<byte> payload)
    {
        Depacketizer.Push(sequence, timestamp, marker, payload);
        Look();
    }

    /// <summary>Packets the camera sent and the network lost.</summary>
    public void Lose(int packets = 1) => Sequence += (ushort)packets;

    private void Look()
    {
        _mostHeldBetweenPackets = Math.Max(_mostHeldBetweenPackets, Depacketizer.HeldBytes);
        MostCapacity = Math.Max(MostCapacity, Depacketizer.BufferCapacity);
        MostUnitListCapacity = Math.Max(MostUnitListCapacity, Depacketizer.UnitListCapacity);
    }

    private void Take(IReadOnlyList<ReadOnlyMemory<byte>> units, uint timestamp)
    {
        long bytes = 0;
        foreach (ReadOnlyMemory<byte> unit in units)
        {
            bytes += unit.Length;
        }

        LargestDelivered = Math.Max(LargestDelivered, bytes);
        MostUnitsDelivered = Math.Max(MostUnitsDelivered, units.Count);
        if (!MeasureOnly)
        {
            _delivered.Add((timestamp, [.. units.Select(unit => unit.ToArray())]));
        }
    }
}

/// <summary>RTP payloads for both codecs, so one test can run against each.</summary>
internal static class VideoPayloads
{
    public const byte StartBit = 0x80;
    public const byte EndBit = 0x40;

    /// <summary>A slice that is not a keyframe: H.264 type 1, H.265 type 1.</summary>
    public const int Slice = 1;

    public static TheoryData<VideoCodec> BothCodecs => [VideoCodec.H264, VideoCodec.H265];

    /// <summary>The type of a keyframe slice: H.264 IDR (5), H.265 IDR_W_RADL (19).</summary>
    public static int KeySlice(VideoCodec codec) => codec == VideoCodec.H264 ? 5 : 19;

    /// <summary>A whole NAL unit, which is also the payload of a single NAL unit packet.</summary>
    public static byte[] Nal(VideoCodec codec, int type, params byte[] data) =>
        codec == VideoCodec.H264
            ? [(byte)(0x60 | type), .. data]
            : [(byte)(type << 1), 0x01, .. data];

    /// <summary>One piece of a unit of the given type: FU-A for H.264, FU for H.265.</summary>
    public static byte[] Fragment(VideoCodec codec, byte bits, int type, params byte[] data) =>
        codec == VideoCodec.H264
            ? [0x7C, (byte)(bits | type), .. data]
            : [0x62, 0x01, (byte)(bits | type), .. data];

    /// <summary>Whole units in one packet, each behind its 16-bit size: STAP-A for H.264, AP for H.265.</summary>
    public static byte[] Aggregate(VideoCodec codec, params byte[][] units)
    {
        List<byte> payload = codec == VideoCodec.H264 ? [0x78] : [0x60, 0x01];
        foreach (byte[] unit in units)
        {
            payload.Add((byte)(unit.Length >> 8));
            payload.Add((byte)unit.Length);
            payload.AddRange(unit);
        }

        return [.. payload];
    }

    /// <summary>The shortest unit a packet can carry: a slice header and nothing behind it.</summary>
    public static byte[] SmallestSlice(VideoCodec codec) => Nal(codec, Slice);

    /// <summary>
    /// The data of a slice that says it is the first of its picture: H.264 first_mb_in_slice 0,
    /// H.265 first_slice_segment_in_pic_flag, both the top bit of the byte after the header.
    /// </summary>
    public static byte[] FirstSlice(int length, int seed = 0)
    {
        byte[] data = Pattern(length, seed);
        data[0] |= 0x80;
        return data;
    }

    /// <summary>
    /// Bytes that say nothing, for payloads that only have to be long. None is zero: a unit
    /// may not hold three zero bytes in a row, and one that does is thrown away for that.
    /// </summary>
    public static byte[] Filler(int length) => [.. Enumerable.Repeat((byte)0xA5, length)];

    /// <summary>Bytes that are told apart by position, so a missing or doubled piece shows.</summary>
    public static byte[] Pattern(int length, int seed = 0)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * 31) + (i >> 8) + seed + 1);
        }

        return data;
    }
}
