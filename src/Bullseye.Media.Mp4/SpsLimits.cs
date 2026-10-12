namespace Bullseye.Media.Mp4;

/// <summary>Range checks for values read from an SPS, which comes from an untrusted camera.</summary>
internal static class SpsLimits
{
    /// <summary>The largest width or height accepted, in pixels. H.264 and H.265 level 6.2 top out near 8192.</summary>
    public const int MaxDimension = 16384;

    public const int MaxBitDepth = 14;

    /// <summary>The longest parameter set an avcC or hvcC record can hold (16-bit length).</summary>
    public const int MaxParameterSetBytes = 65535;

    /// <exception cref="InvalidDataException">A value is outside what a decodable stream can have.</exception>
    public static void Validate(long width, long height, long chromaFormat, long bitDepthLuma, long bitDepthChroma)
    {
        if (width is <= 0 or > MaxDimension || height is <= 0 or > MaxDimension)
        {
            throw new InvalidDataException($"The SPS gives a picture size of {width}x{height}; the limit is 1 to {MaxDimension} in each direction.");
        }

        if (chromaFormat is < 0 or > 3)
        {
            throw new InvalidDataException($"The SPS gives chroma_format_idc {chromaFormat}; it must be 0 to 3.");
        }

        if (bitDepthLuma is < 8 or > MaxBitDepth || bitDepthChroma is < 8 or > MaxBitDepth)
        {
            throw new InvalidDataException($"The SPS gives bit depths {bitDepthLuma}/{bitDepthChroma}; they must be 8 to {MaxBitDepth}.");
        }
    }
}
