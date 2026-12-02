using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Ai.Host;

/// <summary>
/// The best frame's JPEG: the whole sub-stream frame at the analysis size, at most about <see cref="MaxBytes"/>. It starts at
/// <see cref="Qualities"/>' first value and steps down until the picture fits, keeping the smallest when none does. It writes no
/// file (VMS-1): the bytes travel in the next <c>TrackChange</c>. The pipeline decides when (at most once per 2 s per track, on a
/// 10 % better score). One per camera, on its thread; not thread-safe.
/// </summary>
public sealed class BestFrameEncoder : IDisposable
{
    /// <summary>A best frame is at most about 40 KB.</summary>
    public const int MaxBytes = 40 * 1024;

    /// <summary>The qualities tried in turn (FFmpeg's MJPEG 1-100 scale).</summary>
    public static readonly IReadOnlyList<int> Qualities = [75, 60, 45, 30];

    private readonly Func<DecodedFrame, int, byte[]> _encode;
    private readonly IDisposable? _owned;
    private int _start;

    /// <param name="encode">Encodes a frame at a quality; throws <see cref="InvalidOperationException"/> when it cannot.</param>
    /// <param name="owned">Disposed with this encoder.</param>
    public BestFrameEncoder(Func<DecodedFrame, int, byte[]> encode, IDisposable? owned = null)
    {
        ArgumentNullException.ThrowIfNull(encode);
        _encode = encode;
        _owned = owned;
    }

    /// <summary>Frames that could not be encoded; their track changes go without a picture.</summary>
    public long Failures { get; private set; }

    /// <summary>One on FFmpeg's MJPEG encoder; null when FFmpeg's libraries are not loaded.</summary>
    public static BestFrameEncoder? Ffmpeg()
    {
        try
        {
            var jpeg = new FfmpegJpegEncoder();
            return new BestFrameEncoder(jpeg.Encode, jpeg);
        }
        catch (Exception error) when (error is InvalidOperationException or DllNotFoundException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The JPEG of <paramref name="frame"/>, or empty when it could not be encoded.</summary>
    public byte[] Encode(DecodedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        try
        {
            // A camera's frames are much alike: start where the last one fitted, and try one quality up from there.
            int first = Math.Max(0, _start - 1);
            byte[] smallest = [];
            for (int i = first; i < Qualities.Count; i++)
            {
                byte[] jpeg = _encode(frame, Qualities[i]);
                if (jpeg.Length <= MaxBytes)
                {
                    _start = i;
                    return jpeg;
                }

                smallest = jpeg;
            }

            _start = Qualities.Count - 1;
            return smallest;
        }
        catch (InvalidOperationException)
        {
            Failures++;
            return [];
        }
    }

    public void Dispose() => _owned?.Dispose();
}
