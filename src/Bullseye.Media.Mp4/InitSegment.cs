using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>Builds the init segment: ftyp and a moov with one video track and an mvex that marks the file as fragmented.</summary>
internal static class InitSegment
{
    private const uint MovieTimescale = 1000;
    private const uint TrackId = 1;

    public static byte[] Create(CodecConfiguration configuration)
    {
        bool h265 = configuration.Codec == VideoCodec.H265;
        var w = new BoxWriter();

        w.Begin("ftyp");
        w.Ascii("isom");
        w.U32(512);
        w.Ascii("isom");
        w.Ascii("iso6");
        w.Ascii(h265 ? "hvc1" : "avc1");
        w.Ascii("mp41");
        w.End();

        w.Begin("moov");
        w.BeginFull("mvhd", 0, 0);
        w.U32(0); // creation time
        w.U32(0); // modification time
        w.U32(MovieTimescale);
        w.U32(0); // duration: unknown, fragments carry it
        w.U32(0x10000); // rate 1.0
        w.U16(0x100); // volume 1.0
        w.Zeros(10);
        w.UnityMatrix();
        w.Zeros(24);
        w.U32(TrackId + 1); // next track id
        w.End();

        w.Begin("trak");
        w.BeginFull("tkhd", 0, 3); // enabled, in movie
        w.U32(0);
        w.U32(0);
        w.U32(TrackId);
        w.U32(0);
        w.U32(0); // duration
        w.Zeros(8);
        w.U16(0); // layer
        w.U16(0); // alternate group
        w.U16(0); // volume
        w.U16(0);
        w.UnityMatrix();
        w.U32((uint)configuration.Width << 16);
        w.U32((uint)configuration.Height << 16);
        w.End();

        w.Begin("mdia");
        w.BeginFull("mdhd", 0, 0);
        w.U32(0);
        w.U32(0);
        w.U32(MediaTime.ClockRate);
        w.U32(0);
        w.U16(0x55C4); // language: und
        w.U16(0);
        w.End();
        w.BeginFull("hdlr", 0, 0);
        w.U32(0);
        w.Ascii("vide");
        w.Zeros(12);
        w.Ascii("Video");
        w.Zeros(1);
        w.End();

        w.Begin("minf");
        w.BeginFull("vmhd", 0, 1);
        w.Zeros(8);
        w.End();
        w.Begin("dinf");
        w.BeginFull("dref", 0, 0);
        w.U32(1);
        w.BeginFull("url ", 0, 1); // media data in the same file
        w.End();
        w.End();
        w.End();

        w.Begin("stbl");
        w.BeginFull("stsd", 0, 0);
        w.U32(1);
        w.Begin(h265 ? "hvc1" : "avc1");
        w.Zeros(6);
        w.U16(1); // data reference index
        w.Zeros(16);
        w.U16((ushort)configuration.Width);
        w.U16((ushort)configuration.Height);
        w.U32(0x480000); // 72 dpi
        w.U32(0x480000);
        w.U32(0);
        w.U16(1); // frame count
        w.Zeros(32); // compressor name
        w.U16(0x18); // depth
        w.U16(0xFFFF);
        w.Begin(h265 ? "hvcC" : "avcC");
        w.Bytes(configuration.ConfigurationRecord.Span);
        w.End();
        w.End();
        w.End();

        // Empty sample tables: all samples live in fragments.
        foreach (string table in new[] { "stts", "stsc", "stco" })
        {
            w.BeginFull(table, 0, 0);
            w.U32(0);
            w.End();
        }

        w.BeginFull("stsz", 0, 0);
        w.U32(0);
        w.U32(0);
        w.End();
        w.End(); // stbl
        w.End(); // minf
        w.End(); // mdia
        w.End(); // trak

        w.Begin("mvex");
        w.BeginFull("trex", 0, 0);
        w.U32(TrackId);
        w.U32(1); // default sample description index
        w.U32(0);
        w.U32(0);
        w.U32(0);
        w.End();
        w.End();

        w.End(); // moov
        return w.ToArray();
    }
}
