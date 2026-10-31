using System.Buffers.Binary;
using Concentus;
using Concentus.Enums;

namespace Bullseye.Tools.AudioSpike;

/// <summary>Synthetic sound only: tones, clicks and seeded noise. Never a camera's sound.</summary>
public static class Synth
{
    /// <summary>A tone at <paramref name="hz"/> with a loud 5 ms click at every <paramref name="clickEvery"/> seconds from <paramref name="clickAt"/>.</summary>
    public static short[] ToneWithClicks(int sampleRate, double seconds, double hz = 440, double clickAt = 1.0, double clickEvery = 2.0, int seed = 1)
    {
        var random = new Random(seed);
        int count = (int)(sampleRate * seconds);
        var pcm = new short[count];
        int clickLength = sampleRate / 200;
        for (int i = 0; i < count; i++)
        {
            double t = (double)i / sampleRate;
            double value = 0.2 * Math.Sin(2 * Math.PI * hz * t) + 0.01 * (random.NextDouble() - 0.5);
            double sinceClick = t - clickAt;
            if (sinceClick >= 0 && clickEvery > 0)
            {
                double phase = sinceClick % clickEvery;
                if (phase * sampleRate < clickLength)
                {
                    value = (i & 1) == 0 ? 0.9 : -0.9;
                }
            }

            pcm[i] = (short)Math.Clamp(value * 32767, short.MinValue, short.MaxValue);
        }

        return pcm;
    }

    public static byte[] Wav(short[] pcm, int sampleRate)
    {
        var bytes = new byte[44 + pcm.Length * 2];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 36 + pcm.Length * 2);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), pcm.Length * 2);
        for (int i = 0; i < pcm.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + i * 2), pcm[i]);
        }

        return bytes;
    }
}

/// <summary>G.711 A-law and µ-law, both ways (ITU-T G.711, the usual segment tables).</summary>
public static class G711
{
    private static readonly int[] ALawEnds = [0x1F, 0x3F, 0x7F, 0xFF, 0x1FF, 0x3FF, 0x7FF, 0xFFF];
    private static readonly int[] MuLawEnds = [0x3F, 0x7F, 0xFF, 0x1FF, 0x3FF, 0x7FF, 0xFFF, 0x1FFF];

    // The Sun reference (g711.c), from which every G.711 table is made.
    public static byte ALawEncode(short sample)
    {
        int pcm = sample >> 3;
        int mask;
        if (pcm >= 0)
        {
            mask = 0xD5;
        }
        else
        {
            mask = 0x55;
            pcm = -pcm - 1;
        }

        int segment = Segment(pcm, ALawEnds);
        if (segment >= 8)
        {
            return (byte)(0x7F ^ mask);
        }

        int value = segment << 4;
        value |= segment < 2 ? (pcm >> 1) & 0x0F : (pcm >> segment) & 0x0F;
        return (byte)(value ^ mask);
    }

    private static int Segment(int value, int[] ends)
    {
        for (int i = 0; i < ends.Length; i++)
        {
            if (value <= ends[i])
            {
                return i;
            }
        }

        return ends.Length;
    }

    public static short ALawDecode(byte code)
    {
        int a = code ^ 0x55;
        int t = (a & 0x0F) << 4;
        int segment = (a & 0x70) >> 4;
        t = segment switch
        {
            0 => t + 8,
            1 => t + 0x108,
            _ => (t + 0x108) << (segment - 1),
        };
        return (short)((a & 0x80) != 0 ? t : -t);
    }

    public static byte MuLawEncode(short sample)
    {
        int pcm = sample >> 2;
        int mask;
        if (pcm < 0)
        {
            pcm = -pcm;
            mask = 0x7F;
        }
        else
        {
            mask = 0xFF;
        }

        pcm = Math.Min(pcm, 8159) + (0x84 >> 2);
        int segment = Segment(pcm, MuLawEnds);
        if (segment >= 8)
        {
            return (byte)(0x7F ^ mask);
        }

        return (byte)(((segment << 4) | ((pcm >> (segment + 1)) & 0x0F)) ^ mask);
    }

    public static byte[] ALaw(short[] pcm) => pcm.Select(ALawEncode).ToArray();

    public static byte[] MuLaw(short[] pcm) => pcm.Select(MuLawEncode).ToArray();
}

/// <summary>
/// The spike's own FLAC encoder: 16-bit mono, one frame per block, fixed predictors of order 0 to 4 with one Rice
/// partition. Enough to measure its cost against Opus and AAC, not a good encoder.
/// </summary>
public sealed class FlacEncoder(int sampleRate, int blockSize)
{
    private ulong _frame;

    public int SampleRate { get; } = sampleRate;

    public int BlockSize { get; } = blockSize;

    /// <summary>The dfLa box's content after its FullBox header: one STREAMINFO block, the last.</summary>
    public byte[] StreamInfoBlock()
    {
        var bits = new BitWriter();
        bits.Write(0x80, 8);
        bits.Write(34, 24);
        bits.Write(BlockSize, 16);
        bits.Write(BlockSize, 16);
        bits.Write(0, 24);
        bits.Write(0, 24);
        bits.Write(SampleRate, 20);
        bits.Write(0, 3);
        bits.Write(15, 5);
        bits.Write(0, 36);
        for (int i = 0; i < 16; i++)
        {
            bits.Write(0, 8);
        }

        return bits.ToArray();
    }

    public byte[] EncodeFrame(ReadOnlySpan<short> block)
    {
        var bits = new BitWriter();
        bits.Write(0xFFF8, 16);
        bits.Write(BlockSizeCode(block.Length, out int extra), 4);
        bits.Write(SampleRateCode(), 4);
        bits.Write(0, 4);
        bits.Write(0b100, 3);
        bits.Write(0, 1);
        WriteUtf8(bits, _frame++);
        if (extra == 8)
        {
            bits.Write(block.Length - 1, 8);
        }
        else if (extra == 16)
        {
            bits.Write(block.Length - 1, 16);
        }

        bits.Write(Crc8(bits.ToArray()), 8);
        WriteSubframe(bits, block);
        bits.AlignToByte();
        byte[] head = bits.ToArray();
        bits.Write(Crc16(head), 16);
        return bits.ToArray();
    }

    private static void WriteSubframe(BitWriter bits, ReadOnlySpan<short> block)
    {
        int bestOrder = 0;
        long bestCost = long.MaxValue;
        int maxOrder = Math.Min(4, block.Length - 1);
        for (int order = 0; order <= maxOrder; order++)
        {
            long cost = 0;
            for (int i = order; i < block.Length; i++)
            {
                cost += Math.Abs(Residual(block, i, order));
            }

            if (cost < bestCost)
            {
                bestCost = cost;
                bestOrder = order;
            }
        }

        bits.Write(0, 1);
        bits.Write(0b001000 | bestOrder, 6);
        bits.Write(0, 1);
        for (int i = 0; i < bestOrder; i++)
        {
            bits.Write(block[i] & 0xFFFF, 16);
        }

        int count = block.Length - bestOrder;
        double mean = count == 0 ? 0 : (double)bestCost / count;
        int k = mean < 1 ? 0 : Math.Min(14, (int)Math.Ceiling(Math.Log2(mean)));
        bits.Write(0, 2);
        bits.Write(0, 4);
        bits.Write(k, 4);
        for (int i = bestOrder; i < block.Length; i++)
        {
            int r = Residual(block, i, bestOrder);
            uint folded = (uint)((r << 1) ^ (r >> 31));
            uint q = folded >> k;
            for (uint z = 0; z < q; z++)
            {
                bits.Write(0, 1);
            }

            bits.Write(1, 1);
            if (k > 0)
            {
                bits.Write((int)(folded & ((1u << k) - 1)), k);
            }
        }
    }

    private static int Residual(ReadOnlySpan<short> s, int i, int order) => order switch
    {
        0 => s[i],
        1 => s[i] - s[i - 1],
        2 => s[i] - 2 * s[i - 1] + s[i - 2],
        3 => s[i] - 3 * s[i - 1] + 3 * s[i - 2] - s[i - 3],
        _ => s[i] - 4 * s[i - 1] + 6 * s[i - 2] - 4 * s[i - 3] + s[i - 4],
    };

    private static int BlockSizeCode(int size, out int extra)
    {
        extra = size <= 256 ? 8 : 16;
        return size <= 256 ? 0b0110 : 0b0111;
    }

    private int SampleRateCode() => SampleRate switch
    {
        8000 => 0b0100,
        16000 => 0b0101,
        48000 => 0b1010,
        _ => throw new NotSupportedException("sample rate"),
    };

    private static void WriteUtf8(BitWriter bits, ulong value)
    {
        if (value < 0x80)
        {
            bits.Write((int)value, 8);
            return;
        }

        int count = value < 0x800 ? 2 : value < 0x10000 ? 3 : value < 0x200000 ? 4 : value < 0x4000000 ? 5 : 6;
        int firstBits = 7 - count;
        int lead = (0xFF << (8 - count)) & 0xFF;
        bits.Write(lead | (int)(value >> (6 * (count - 1))) & ((1 << firstBits) - 1), 8);
        for (int i = count - 2; i >= 0; i--)
        {
            bits.Write(0x80 | (int)((value >> (6 * i)) & 0x3F), 8);
        }
    }

    private static int Crc8(byte[] data)
    {
        int crc = 0;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 0x80) != 0 ? ((crc << 1) ^ 0x07) & 0xFF : (crc << 1) & 0xFF;
            }
        }

        return crc;
    }

    private static int Crc16(byte[] data)
    {
        int crc = 0;
        foreach (byte b in data)
        {
            crc ^= b << 8;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x8005) & 0xFFFF : (crc << 1) & 0xFFFF;
            }
        }

        return crc;
    }
}

public sealed class BitWriter
{
    private readonly List<byte> _bytes = [];
    private int _current;
    private int _used;

    public void Write(int value, int count) => Write((ulong)(uint)value, count);

    public void Write(ulong value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            _current = (_current << 1) | (int)((value >> i) & 1);
            if (++_used == 8)
            {
                _bytes.Add((byte)_current);
                _current = 0;
                _used = 0;
            }
        }
    }

    public void AlignToByte()
    {
        while (_used != 0)
        {
            Write(0, 1);
        }
    }

    public byte[] ToArray() => [.. _bytes];
}

/// <summary>Opus through Concentus (managed), 20 ms frames.</summary>
public sealed class OpusFrames
{
    private readonly IOpusEncoder _encoder;
    private readonly byte[] _out = new byte[1275];

    public OpusFrames(int sampleRate, int bitrate)
    {
        // The managed encoder, never a native libopus Concentus might find: the figure is Concentus's.
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        _encoder = OpusCodecFactory.CreateEncoder(sampleRate, 1, OpusApplication.OPUS_APPLICATION_AUDIO);
        _encoder.Bitrate = bitrate;
        SampleRate = sampleRate;
    }

    public int SampleRate { get; }

    public int Lookahead => _encoder.Lookahead;

    public byte[] Encode(ReadOnlySpan<short> frame)
    {
        int length = _encoder.Encode(frame, frame.Length, _out, _out.Length);
        return _out.AsSpan(0, length).ToArray();
    }

    /// <summary>The dOps box's content: version 0, one channel, pre-skip at 48 kHz, the input rate, gain 0, mapping family 0.</summary>
    public byte[] DOps()
    {
        var w = new BoxWriter();
        int preSkip = Lookahead * 48000 / SampleRate;
        // InputSampleRate 48000, not the 8000 that went in: Chromium refuses a dOps whose rate differs from the sample entry's
        // 48000 ("Opus AudioSampleEntry sample rate mismatches OpusSpecificBox"), measured on Playwright's Chromium 156.
        w.U8(0).U8(1).U16(preSkip).U32(48000).U16(0).U8(0);
        return w.ToArray();
    }
}

/// <summary>Reads what ffmpeg wrote: ADTS AAC, Annex B H.264 with access unit delimiters, IVF VP9.</summary>
public static class Elementary
{
    public sealed record Adts(byte[] AudioSpecificConfig, int SampleRate, int Channels, List<byte[]> Frames);

    private static readonly int[] AacRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

    public static Adts ReadAdts(byte[] data)
    {
        var frames = new List<byte[]>();
        int i = 0, profile = 0, rateIndex = 0, channels = 0;
        while (i + 7 <= data.Length)
        {
            if (data[i] != 0xFF || (data[i + 1] & 0xF0) != 0xF0)
            {
                throw new InvalidDataException("ADTS sync lost");
            }

            bool noCrc = (data[i + 1] & 1) == 1;
            profile = (data[i + 2] >> 6) + 1;
            rateIndex = (data[i + 2] >> 2) & 0x0F;
            channels = ((data[i + 2] & 1) << 2) | (data[i + 3] >> 6);
            int length = ((data[i + 3] & 3) << 11) | (data[i + 4] << 3) | (data[i + 5] >> 5);
            int header = noCrc ? 7 : 9;
            frames.Add(data.AsSpan(i + header, length - header).ToArray());
            i += length;
        }

        byte[] asc = [(byte)((profile << 3) | (rateIndex >> 1)), (byte)(((rateIndex & 1) << 7) | (channels << 3))];
        return new Adts(asc, AacRates[rateIndex], channels, frames);
    }

    /// <summary>
    /// HE-AAC signalled explicitly (object type 5, the core's rate, the SBR rate, then object type 2) around an AAC-LC core:
    /// the stream carries no SBR data, so a decoder that takes the signalling plays the core upsampled. Tests whether MSE
    /// accepts mp4a.40.5, not the quality of HE-AAC.
    /// </summary>
    public static byte[] HeAacConfig(int coreRateIndex, int channels)
    {
        var bits = new BitWriter();
        bits.Write(5, 5);
        bits.Write(coreRateIndex, 4);
        bits.Write(channels, 4);
        bits.Write(coreRateIndex - 3, 4);
        bits.Write(2, 5);
        bits.Write(0, 3);
        bits.AlignToByte();
        return bits.ToArray();
    }

    public static int AacRateIndex(int rate) => Array.IndexOf(AacRates, rate);

    public sealed record AnnexB(byte[] Sps, byte[] Pps, List<(byte[] Avcc, bool Key)> Frames)
    {
        public string Codec => $"avc1.{Sps[1]:X2}{Sps[2]:X2}{Sps[3]:X2}";
    }

    /// <summary>Splits an Annex B stream into access units at each delimiter (NAL type 9), length-prefixed, without SPS, PPS or AUD.</summary>
    public static AnnexB ReadAnnexB(byte[] data)
    {
        byte[]? sps = null, pps = null;
        var frames = new List<(byte[], bool)>();
        var current = new MemoryStream();
        bool key = false, any = false;
        var length = new byte[4];
        foreach (ReadOnlyMemory<byte> nal in Nals(data))
        {
            int type = nal.Span[0] & 0x1F;
            if (type == 9)
            {
                if (any)
                {
                    frames.Add((current.ToArray(), key));
                }

                current = new MemoryStream();
                key = false;
                any = false;
                continue;
            }

            if (type == 7)
            {
                sps ??= nal.ToArray();
                continue;
            }

            if (type == 8)
            {
                pps ??= nal.ToArray();
                continue;
            }

            if (type == 5)
            {
                key = true;
            }

            BinaryPrimitives.WriteInt32BigEndian(length, nal.Length);
            current.Write(length);
            current.Write(nal.Span);
            any = any || type is 1 or 5;
        }

        if (any)
        {
            frames.Add((current.ToArray(), key));
        }

        return new AnnexB(sps ?? throw new InvalidDataException("no SPS"), pps ?? throw new InvalidDataException("no PPS"), frames);
    }

    public static void AvcEntry(BoxWriter w, AnnexB video, int width, int height)
    {
        w.Begin("avc1").Zeros(6).U16(1).Zeros(16).U16(width).U16(height).U32(0x00480000).U32(0x00480000).U32(0).U16(1).Zeros(32)
            .U16(0x18).U16(0xFFFF);
        w.Begin("avcC").U8(1).U8(video.Sps[1]).U8(video.Sps[2]).U8(video.Sps[3]).U8(0xFF).U8(0xE1).U16(video.Sps.Length).Bytes(video.Sps)
            .U8(1).U16(video.Pps.Length).Bytes(video.Pps).End();
        w.End();
    }

    private static IEnumerable<ReadOnlyMemory<byte>> Nals(byte[] data)
    {
        int start = -1;
        for (int i = 0; i + 3 <= data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (start >= 0)
                {
                    int end = i;
                    while (end > start && data[end - 1] == 0)
                    {
                        end--;
                    }

                    yield return data.AsMemory(start, end - start);
                }

                start = i + 3;
                i += 2;
            }
        }

        if (start >= 0 && start < data.Length)
        {
            yield return data.AsMemory(start);
        }
    }

    public sealed record Ivf(int Width, int Height, List<(byte[] Data, bool Key)> Frames);

    public static Ivf ReadIvf(byte[] data)
    {
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12));
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14));
        int headerSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6));
        var frames = new List<(byte[], bool)>();
        for (int i = headerSize; i + 12 <= data.Length;)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i));
            byte[] frame = data.AsSpan(i + 12, size).ToArray();
            frames.Add((frame, ((frame[0] >> 2) & 1) == 0 && ((frame[0] >> 3) & 1) == 0));
            i += 12 + size;
        }

        return new Ivf(width, height, frames);
    }

    public static void Vp9Entry(BoxWriter w, int width, int height)
    {
        w.Begin("vp09").Zeros(6).U16(1).Zeros(16).U16(width).U16(height).U32(0x00480000).U32(0x00480000).U32(0).U16(1).Zeros(32)
            .U16(0x18).U16(0xFFFF);
        w.BeginFull("vpcC", 1, 0).U8(0).U8(30).U8((8 << 4) | (1 << 1)).U8(1).U8(1).U8(1).U16(0).End();
        w.End();
    }
}
