using Bullseye.Ai.Domain.Decode;
using FFmpeg.AutoGen;

namespace Bullseye.Ai.Decode;

/// <summary>
/// Encodes a decoded frame as a JPEG with libavcodec's MJPEG encoder, for a track's best frame (D15, Task 10a). It keeps its
/// encoder open while frames keep one size and quality. One per camera's worker; it is not thread-safe.
/// </summary>
public sealed unsafe class FfmpegJpegEncoder : IDisposable
{
    private readonly byte*[] _srcData = new byte*[4];
    private readonly int[] _srcStride = new int[4];
    private readonly byte*[] _dstData = new byte*[4];
    private readonly int[] _dstStride = new int[4];

    private AVCodecContext* _context;
    private AVFrame* _picture;
    private AVPacket* _packet;
    private SwsContext* _toYuv;
    private int _width;
    private int _height;
    private int _quality;

    /// <exception cref="InvalidOperationException">FFmpeg's libraries are not available.</exception>
    public FfmpegJpegEncoder()
    {
        FfmpegAvailability libraries = FfmpegLibraries.Load();
        if (!libraries.Available)
        {
            throw new InvalidOperationException(libraries.Problem);
        }
    }

    /// <summary>The JPEG bytes of <paramref name="frame"/>'s BGR picture.</summary>
    /// <param name="frame">The frame at the analysis size.</param>
    /// <param name="quality">1 (smallest) to 100 (best).</param>
    /// <exception cref="InvalidOperationException">The encoder could not open or encode.</exception>
    public byte[] Encode(DecodedFrame frame, int quality)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        if (_context == null || frame.Width != _width || frame.Height != _height || quality != _quality)
        {
            Open(frame.Width, frame.Height, quality);
        }

        if (ffmpeg.av_frame_make_writable(_picture) < 0)
        {
            throw new InvalidOperationException("The JPEG encoder's picture could not be written.");
        }

        fixed (byte* bgr = frame.Bgr.Span)
        {
            _srcData[0] = bgr;
            _srcStride[0] = frame.Width * 3;
            for (uint i = 0; i < 4; i++)
            {
                _dstData[i] = _picture->data[i];
                _dstStride[i] = _picture->linesize[i];
            }

            _ = ffmpeg.sws_scale(_toYuv, _srcData, _srcStride, 0, frame.Height, _dstData, _dstStride);
        }

        _picture->quality = _context->global_quality;
        _picture->pts = 0;
        int sent = ffmpeg.avcodec_send_frame(_context, _picture);
        if (sent < 0)
        {
            throw new InvalidOperationException("The JPEG encoder refused the picture.");
        }

        int received = ffmpeg.avcodec_receive_packet(_context, _packet);
        if (received < 0)
        {
            throw new InvalidOperationException("The JPEG encoder gave no picture.");
        }

        byte[] jpeg = new ReadOnlySpan<byte>(_packet->data, _packet->size).ToArray();
        ffmpeg.av_packet_unref(_packet);
        return jpeg;
    }

    public void Dispose() => Close();

    private void Open(int width, int height, int quality)
    {
        Close();
        AVCodec* codec = ffmpeg.avcodec_find_encoder(AVCodecID.AV_CODEC_ID_MJPEG);
        if (codec == null)
        {
            throw new InvalidOperationException("This FFmpeg build has no MJPEG encoder.");
        }

        _context = ffmpeg.avcodec_alloc_context3(codec);
        _picture = ffmpeg.av_frame_alloc();
        _packet = ffmpeg.av_packet_alloc();
        if (_context == null || _picture == null || _packet == null)
        {
            Close();
            throw new InvalidOperationException("The JPEG encoder could not be allocated.");
        }

        _context->width = width;
        _context->height = height;
        _context->time_base = new AVRational { num = 1, den = 25 };
        _context->pix_fmt = AVPixelFormat.AV_PIX_FMT_YUV420P;
        _context->color_range = AVColorRange.AVCOL_RANGE_JPEG;
        _context->thread_count = 1;

        // A fixed quantiser: 1 to 100 maps onto MJPEG's scale of 31 (worst) to 2 (best).
        int scale = 31 - (int)Math.Round((quality - 1) * 29 / 99.0);
        _context->flags |= ffmpeg.AV_CODEC_FLAG_QSCALE;
        _context->global_quality = scale * ffmpeg.FF_QP2LAMBDA;
        if (ffmpeg.avcodec_open2(_context, codec, null) < 0)
        {
            Close();
            throw new InvalidOperationException("The MJPEG encoder did not open.");
        }

        _picture->width = width;
        _picture->height = height;
        _picture->format = (int)AVPixelFormat.AV_PIX_FMT_YUV420P;
        _picture->color_range = AVColorRange.AVCOL_RANGE_JPEG;
        if (ffmpeg.av_frame_get_buffer(_picture, 0) < 0)
        {
            Close();
            throw new InvalidOperationException("The JPEG encoder's picture could not be made.");
        }

        _toYuv = ffmpeg.sws_getContext(width, height, AVPixelFormat.AV_PIX_FMT_BGR24, width, height, AVPixelFormat.AV_PIX_FMT_YUV420P, (int)SwsFlags.SWS_BILINEAR, null, null, null);
        if (_toYuv == null)
        {
            Close();
            throw new InvalidOperationException("The JPEG encoder's converter could not be made.");
        }

        // Full-range output, as a JPEG is read.
        int* inverse = null;
        int* table = null;
        int sourceRange;
        int targetRange;
        int brightness;
        int contrast;
        int saturation;
        if (ffmpeg.sws_getColorspaceDetails(_toYuv, &inverse, &sourceRange, &table, &targetRange, &brightness, &contrast, &saturation) >= 0 && inverse != null && table != null)
        {
            _ = ffmpeg.sws_setColorspaceDetails(_toYuv, *(int_array4*)inverse, sourceRange, *(int_array4*)table, 1, brightness, contrast, saturation);
        }

        _width = width;
        _height = height;
        _quality = quality;
    }

    private void Close()
    {
        if (_toYuv != null)
        {
            ffmpeg.sws_freeContext(_toYuv);
            _toYuv = null;
        }

        if (_picture != null)
        {
            AVFrame* picture = _picture;
            ffmpeg.av_frame_free(&picture);
            _picture = null;
        }

        if (_packet != null)
        {
            AVPacket* packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _packet = null;
        }

        if (_context != null)
        {
            AVCodecContext* context = _context;
            ffmpeg.avcodec_free_context(&context);
            _context = null;
        }

        _width = 0;
        _height = 0;
    }
}
