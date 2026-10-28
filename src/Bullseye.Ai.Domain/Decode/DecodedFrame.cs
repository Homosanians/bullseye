using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Ai.Domain.Decode;

/// <summary>
/// A decoded frame at the analysis size: BGR24 for the detector, a grey plane for motion. Valid until the next decode.
/// The shape is Task 8's (the decoder); Task 9 adds it first because the detector reads it.
/// </summary>
public sealed class DecodedFrame
{
    /// <exception cref="ArgumentOutOfRangeException">A size is not positive, or the BGR buffer is shorter than width × height × 3.</exception>
    public DecodedFrame(DateTimeOffset at, int width, int height, ReadOnlyMemory<byte> bgr, GreyPlane grey)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfLessThan(bgr.Length, width * height * 3, nameof(bgr));
        At = at;
        Width = width;
        Height = height;
        Bgr = bgr;
        Grey = grey;
    }

    public DateTimeOffset At { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Packed BGR24, row by row, <see cref="Width"/> × 3 bytes per row.</summary>
    public ReadOnlyMemory<byte> Bgr { get; }

    /// <summary>The grey plane for motion, 160 px wide.</summary>
    public GreyPlane Grey { get; }
}
