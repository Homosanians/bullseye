namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// Annex B access units for writer tests. The parameter sets are real (ffmpeg, libx264 and libx265);
/// the slices are filler bytes behind a correct NAL header, which is all the writer looks at.
/// </summary>
internal static class TestStreams
{
    // 640x360 High, level 3.1: avc1.64001F.
    public static readonly byte[] Sps264 = Convert.FromHexString("6764001facb201405ff2e022000003000200000300641e306490");

    public static readonly byte[] Pps264 = Convert.FromHexString("68ebc3cb22c0");

    // 320x240 Constrained Baseline, level 3.0: a different resolution and profile.
    public static readonly byte[] OtherSps264 = Convert.FromHexString("6742c01ed90141fb011000000300100000030320f162e480");

    public static readonly byte[] OtherPps264 = Convert.FromHexString("68cb83cb20");

    // 650x362 Main, level 6.3: hvc1.1.6.L63.90.
    public static readonly byte[] Vps265 = Convert.FromHexString("40010c01ffff01600000030090000003000003003f928090");

    public static readonly byte[] Sps265 = Convert.FromHexString(
        "42010101600000030090000003000003003fa005220171c926592a4932bc05a02000000300200000030321");

    public static readonly byte[] Pps265 = Convert.FromHexString("4401c172b46240");

    public static byte[] AnnexB(params byte[][] nals) => [.. nals.SelectMany(nal => (byte[])[0, 0, 0, 1, .. nal])];

    public static byte[] Slice264(bool idr, int size = 40) => [(byte)(idr ? 0x65 : 0x41), .. Filler(size)];

    public static byte[] Slice265(bool irap, int size = 40) => irap ? [0x26, 0x01, .. Filler(size)] : [0x02, 0x01, .. Filler(size)];

    public static byte[] Keyframe264(int size = 40) => AnnexB(Sps264, Pps264, Slice264(idr: true, size));

    public static byte[] Delta264(int size = 40) => AnnexB(Slice264(idr: false, size));

    public static byte[] Keyframe265(int size = 40) => AnnexB(Vps265, Sps265, Pps265, Slice265(irap: true, size));

    public static byte[] Delta265(int size = 40) => AnnexB(Slice265(irap: false, size));

    private static byte[] Filler(int size) => [.. Enumerable.Repeat((byte)0xAB, size)];
}
