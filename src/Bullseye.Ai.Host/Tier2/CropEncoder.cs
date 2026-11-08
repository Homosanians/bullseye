using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>A JPEG of part of a frame, for an enrichment's pictures. The control host owns the files (VMS-1).</summary>
public interface ICropEncoder
{
    /// <summary>The JPEG of <paramref name="area"/>, or empty when it could not be made.</summary>
    byte[] Encode(DecodedFrame frame, PixelRect area);
}

/// <summary>Crops on FFmpeg's MJPEG encoder, from the frame's own pixels. One job at a time per module; it locks for the rest.</summary>
public sealed class FfmpegCropEncoder : ICropEncoder, IDisposable
{
    /// <summary>The quality of an enrichment's pictures (FFmpeg's 1-100 scale): a plate must stay legible.</summary>
    public const int Quality = 85;

    private readonly FfmpegJpegEncoder _jpeg;
    private readonly Lock _gate = new();

    private FfmpegCropEncoder(FfmpegJpegEncoder jpeg) => _jpeg = jpeg;

    /// <summary>One on FFmpeg; null when its libraries are not loaded.</summary>
    public static FfmpegCropEncoder? Create()
    {
        try
        {
            return new FfmpegCropEncoder(new FfmpegJpegEncoder());
        }
        catch (Exception error) when (error is InvalidOperationException or DllNotFoundException or NotSupportedException)
        {
            return null;
        }
    }

    public byte[] Encode(DecodedFrame frame, PixelRect area)
    {
        ArgumentNullException.ThrowIfNull(frame);
        DecodedFrame? cut = Cut(frame, area);
        if (cut is null)
        {
            return [];
        }

        try
        {
            lock (_gate)
            {
                return _jpeg.Encode(cut, Quality);
            }
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    public void Dispose() => _jpeg.Dispose();

    /// <summary>The area's pixels as a frame of their own, both sides even (the encoder's 4:2:0); null when nothing is left.</summary>
    internal static DecodedFrame? Cut(DecodedFrame frame, PixelRect area)
    {
        int x = Math.Clamp(area.X, 0, frame.Width);
        int y = Math.Clamp(area.Y, 0, frame.Height);
        int width = (Math.Min(area.Right, frame.Width) - x) & ~1;
        int height = (Math.Min(area.Bottom, frame.Height) - y) & ~1;
        if (width < 2 || height < 2)
        {
            return null;
        }

        byte[] bgr = new byte[width * height * 3];
        ReadOnlySpan<byte> source = frame.Bgr.Span;
        for (int row = 0; row < height; row++)
        {
            source.Slice((((y + row) * frame.Width) + x) * 3, width * 3).CopyTo(bgr.AsSpan(row * width * 3));
        }

        return new DecodedFrame(frame.At, width, height, bgr, new GreyPlane(1, 1, new byte[1]));
    }
}
