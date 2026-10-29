using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Tools.AudioSpike;

/// <summary>A big-endian box writer: just enough ISO BMFF for the spike's own segments. Thrown away with the spike.</summary>
public sealed class BoxWriter : IDisposable
{
    public void Dispose() => _stream.Dispose();

    private readonly MemoryStream _stream = new();
    private readonly Stack<long> _open = new();

    public long Position => _stream.Position;

    public BoxWriter Begin(string type)
    {
        _open.Push(_stream.Position);
        U32(0);
        Ascii(type);
        return this;
    }

    public BoxWriter BeginFull(string type, byte version, uint flags)
    {
        Begin(type);
        U32(((uint)version << 24) | (flags & 0xFFFFFF));
        return this;
    }

    public BoxWriter End()
    {
        long start = _open.Pop();
        long end = _stream.Position;
        _stream.Position = start;
        U32((uint)(end - start));
        _stream.Position = end;
        return this;
    }

    public BoxWriter U8(int value)
    {
        _stream.WriteByte((byte)value);
        return this;
    }

    public BoxWriter U16(int value)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)value);
        _stream.Write(b);
        return this;
    }

    public BoxWriter U24(int value) => U8(value >> 16).U8(value >> 8).U8(value);

    public BoxWriter U32(uint value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        _stream.Write(b);
        return this;
    }

    public BoxWriter U64(ulong value)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(b, value);
        _stream.Write(b);
        return this;
    }

    public BoxWriter Bytes(ReadOnlySpan<byte> bytes)
    {
        _stream.Write(bytes);
        return this;
    }

    public BoxWriter Zeros(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _stream.WriteByte(0);
        }

        return this;
    }

    public BoxWriter Ascii(string text)
    {
        _stream.Write(Encoding.ASCII.GetBytes(text));
        return this;
    }

    /// <summary>Overwrites a 32-bit value already written (a trun's data offset, once the moof's size is known).</summary>
    public void PatchU32(long at, uint value)
    {
        long here = _stream.Position;
        _stream.Position = at;
        U32(value);
        _stream.Position = here;
    }

    public byte[] ToArray() => _stream.ToArray();
}

/// <summary>One sample as it goes into a trun: its bytes, its duration in the track's timescale, and whether it is a sync sample.</summary>
public sealed record Sample(byte[] Data, uint Duration, bool Sync);

/// <summary>What the init segment says about a track, and how its codec is named in a MIME type.</summary>
public sealed record TrackInfo(uint Id, bool Video, uint Timescale, string Codec, Action<BoxWriter> SampleEntry, int Width = 0, int Height = 0);

/// <summary>The spike's fMP4 writer: an init segment for one or two tracks, and one moof+mdat per fragment.</summary>
public static class Fmp4
{
    public const uint DefaultBaseIsMoof = 0x020000;

    public static byte[] Init(IReadOnlyList<TrackInfo> tracks)
    {
        var w = new BoxWriter();
        w.Begin("ftyp").Ascii("isom").U32(0x200).Ascii("isom").Ascii("iso6").Ascii("mp41").End();
        w.Begin("moov");
        w.BeginFull("mvhd", 0, 0).U32(0).U32(0).U32(1000).U32(0).U32(0x00010000).U16(0x0100).Zeros(10);
        Matrix(w);
        w.Zeros(24).U32((uint)(tracks.Max(t => t.Id) + 1)).End();
        foreach (TrackInfo track in tracks)
        {
            w.Begin("trak");
            w.BeginFull("tkhd", 0, 7).U32(0).U32(0).U32(track.Id).U32(0).U32(0).Zeros(8).U16(0).U16(0)
                .U16(track.Video ? 0 : 0x0100).U16(0);
            Matrix(w);
            w.U32((uint)track.Width << 16).U32((uint)track.Height << 16).End();
            w.Begin("mdia");
            w.BeginFull("mdhd", 0, 0).U32(0).U32(0).U32(track.Timescale).U32(0).U16(0x55C4).U16(0).End();
            w.BeginFull("hdlr", 0, 0).U32(0).Ascii(track.Video ? "vide" : "soun").Zeros(12)
                .Ascii(track.Video ? "VideoHandler" : "SoundHandler").U8(0).End();
            w.Begin("minf");
            if (track.Video)
            {
                w.BeginFull("vmhd", 0, 1).Zeros(8).End();
            }
            else
            {
                w.BeginFull("smhd", 0, 0).Zeros(4).End();
            }

            w.Begin("dinf").BeginFull("dref", 0, 0).U32(1).BeginFull("url ", 0, 1).End().End().End();
            w.Begin("stbl");
            w.BeginFull("stsd", 0, 0).U32(1);
            track.SampleEntry(w);
            w.End();
            w.BeginFull("stts", 0, 0).U32(0).End();
            w.BeginFull("stsc", 0, 0).U32(0).End();
            w.BeginFull("stsz", 0, 0).U32(0).U32(0).End();
            w.BeginFull("stco", 0, 0).U32(0).End();
            w.End().End().End().End();
        }

        w.Begin("mvex");
        foreach (TrackInfo track in tracks)
        {
            w.BeginFull("trex", 0, 0).U32(track.Id).U32(1).U32(0).U32(0).U32(0).End();
        }

        w.End().End();
        return w.ToArray();
    }

    /// <summary>One fragment of one track: a moof with one traf (default-base-is-moof, a tfdt) and its mdat.</summary>
    public static byte[] Fragment(uint sequence, uint trackId, ulong baseMediaDecodeTime, IReadOnlyList<Sample> samples)
    {
        var w = new BoxWriter();
        w.Begin("moof");
        w.BeginFull("mfhd", 0, 0).U32(sequence).End();
        w.Begin("traf");
        w.BeginFull("tfhd", 0, DefaultBaseIsMoof).U32(trackId).End();
        w.BeginFull("tfdt", 1, 0).U64(baseMediaDecodeTime).End();
        w.BeginFull("trun", 0, 0x000001 | 0x000100 | 0x000200 | 0x000400).U32((uint)samples.Count);
        long offsetAt = w.Position;
        w.U32(0);
        foreach (Sample s in samples)
        {
            w.U32(s.Duration).U32((uint)s.Data.Length).U32(s.Sync ? 0x02000000u : 0x01010000u);
        }

        w.End().End().End();
        long moofSize = w.Position;
        w.PatchU32(offsetAt, (uint)(moofSize + 8));
        w.Begin("mdat");
        foreach (Sample s in samples)
        {
            w.Bytes(s.Data);
        }

        w.End();
        return w.ToArray();
    }

    /// <summary>D18: a fragment overwritten in place by a free box of the same size, an 8-byte header, free, then zeros.</summary>
    public static byte[] FreeOfSize(int size)
    {
        var bytes = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)size);
        Encoding.ASCII.GetBytes("free").CopyTo(bytes, 4);
        return bytes;
    }

    public static void AudioEntry(BoxWriter w, string type, int channels, int sampleRate, Action<BoxWriter>? child, int sampleSize = 16)
    {
        w.Begin(type).Zeros(6).U16(1).Zeros(8).U16(channels).U16(sampleSize).U16(0).U16(0).U32((uint)sampleRate << 16);
        child?.Invoke(w);
        w.End();
    }

    private static void Matrix(BoxWriter w) =>
        w.U32(0x00010000).U32(0).U32(0).U32(0).U32(0x00010000).U32(0).U32(0).U32(0).U32(0x40000000);
}
