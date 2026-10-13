using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// Parameter sets and slices whose headers are written bit by bit, so that a test can say which
/// picture parameter set a slice names. Behind the numbers they are filler.
/// </summary>
internal static class SliceFixtures
{
    /// <summary>A video parameter set (H.265 only) with its number.</summary>
    public static byte[] Vps(int id) => [0x40, 0x01, (byte)((id << 4) | 0x0C), 0x01, (byte)(0xF0 + id)];

    /// <summary>A sequence parameter set with its number; for H.265 it names the video set <paramref name="parent"/>.</summary>
    public static byte[] Sps(VideoCodec codec, int id, int parent = 0) => codec == VideoCodec.H264
        ? [0x67, .. Rbsp(w =>
        {
            w.Put(0x64001F, 24);
            w.Ue(id);
            w.Put(0xA0 + id, 8);
        })]
        : [0x42, 0x01, (byte)((parent << 4) | 0x01), 0x01, 0x60, 0x00, 0x00, 0x03, 0x00, 0x90, 0x00, 0x00, 0x03, 0x00, 0x00, 0x03, 0x00, 0x5D, .. Rbsp(w =>
        {
            w.Ue(id);
            w.Put(0xA0 + id, 8);
        })];

    /// <summary>
    /// A picture parameter set with its number, naming the sequence set <paramref name="parent"/>.
    /// <paramref name="tail"/> is what stands behind the two numbers, for a set that is sent again with other content.
    /// </summary>
    public static byte[] Pps(VideoCodec codec, int id, int parent, int? tail = null)
    {
        byte[] body = Rbsp(w =>
        {
            w.Ue(id);
            w.Ue(parent);
            w.Put(tail ?? (0xC0 + id), 8);
        });
        return codec == VideoCodec.H264 ? [0x68, .. body] : [0x44, 0x01, .. body];
    }

    /// <summary>Every set under one number, each naming that number: sequence and picture set, for H.265 the video set before them.</summary>
    public static byte[][] Chain(VideoCodec codec, int id) => codec == VideoCodec.H264
        ? [Sps(codec, id), Pps(codec, id, id)]
        : [Vps(id), Sps(codec, id, id), Pps(codec, id, id)];

    /// <summary>
    /// A slice of a keyframe (H.264 IDR, H.265 IDR_W_RADL) that names the picture set <paramref name="pps"/>.
    /// With <paramref name="first"/> false it is a later slice of its picture.
    /// </summary>
    public static byte[] KeySlice(VideoCodec codec, int pps, bool first = true, int filler = 0x5A) =>
        Slice(codec, codec == VideoCodec.H264 ? 5 : 19, pps, first, filler);

    /// <summary>A slice of a frame that is no keyframe (type 1 for both codecs), naming the picture set <paramref name="pps"/>.</summary>
    public static byte[] DeltaSlice(VideoCodec codec, int pps, bool first = true, int filler = 0x5A) =>
        Slice(codec, 1, pps, first, filler);

    /// <summary>A slice of any type whose header ends with the number of its picture set.</summary>
    public static byte[] Slice(VideoCodec codec, int type, int pps, bool first = true, int filler = 0x5A) => codec == VideoCodec.H264
        ? [(byte)(0x60 | type), .. Rbsp(w =>
        {
            w.Ue(first ? 0 : 40); // first_mb_in_slice
            w.Ue(type == 5 ? 7 : 5); // slice_type
            w.Ue(pps);
            w.Put(filler, 8);
        })]
        : [(byte)(type << 1), 0x01, .. Rbsp(w =>
        {
            w.Put(first ? 1 : 0, 1); // first_slice_segment_in_pic_flag
            if (type is >= 16 and <= 23)
            {
                w.Put(0, 1); // no_output_of_prior_pics_flag
            }

            w.Ue(pps);
            w.Put(filler, 8);
        })];

    public static byte[] AnnexB(IEnumerable<byte[]> nals) => [.. nals.SelectMany(nal => (byte[])[0, 0, 0, 1, .. nal])];

    public static IReadOnlyList<ReadOnlyMemory<byte>> Units(IEnumerable<byte[]> nals) => [.. nals.Select(nal => (ReadOnlyMemory<byte>)nal)];

    private static byte[] Rbsp(Action<BitWriter> write)
    {
        var writer = new BitWriter();
        write(writer);
        return writer.ToRbsp();
    }
}
