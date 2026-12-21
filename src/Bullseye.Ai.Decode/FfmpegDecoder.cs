using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using FFmpeg.AutoGen;

namespace Bullseye.Ai.Decode;

/// <summary><c>analysis.hw_decode</c>.</summary>
public enum HardwareDecode
{
    /// <summary>VA-API when the device opens, else software.</summary>
    Auto,

    Software,

    /// <summary>VA-API, with the frames copied to the CPU. If the device does not open, the decoder falls back to software and says so in <see cref="IDecoder.Path"/>.</summary>
    Vaapi,
}

/// <summary>
/// <see cref="IDecoder"/> on FFmpeg's libraries: libavcodec decodes the hub's Annex-B units, and libswscale converts each frame
/// to BGR24 at the analysis size and to a grey plane 160 px wide. The Annex-B parameter sets are the extradata, and the units
/// go in unchanged (as measured in the decoder comparison). Software decode uses one thread. VA-API sits behind the same calls. No demuxer, no process.
/// </summary>
/// <remarks>
/// The pixel buffers are made when the decoder opens and reused for every frame. The <see cref="DecodedFrame"/> object itself
/// is new per frame, because the shared type is immutable; that is the one managed allocation per frame.
/// </remarks>
public sealed unsafe class FfmpegDecoder : IDecoder
{
    /// <summary>The width of the grey plane for server motion.</summary>
    public const int GreyWidth = 160;

    private const string VaapiDevice = "/dev/dri/renderD128";

    private readonly HardwareDecode _hardware;
    private readonly string _device;

    // Reused for every call to sws_scale, so that the call allocates nothing.
    private readonly byte*[] _srcData = new byte*[4];
    private readonly int[] _srcStride = new int[4];
    private readonly byte*[] _dstData = new byte*[4];
    private readonly int[] _dstStride = new int[4];

    private AVCodecContext* _context;
    private AVBufferRef* _hardwareDevice;
    private AVFrame* _frame;
    private AVFrame* _cpuFrame;
    private AVPacket* _packet;
    private SwsContext* _toBgr;
    private SwsContext* _toGrey;
    private byte[] _bgr = [];
    private byte[] _grey = [];
    private int _width;
    private int _height;
    private int _greyHeight;
    private bool _vaapi;
    private bool _waitingForKeyframe = true;

    /// <param name="hardware">Whether to try VA-API.</param>
    /// <param name="device">The DRM render node for VA-API.</param>
    /// <exception cref="InvalidOperationException">FFmpeg's libraries are not available (<see cref="FfmpegLibraries.Load"/> says why).</exception>
    public FfmpegDecoder(HardwareDecode hardware = HardwareDecode.Software, string device = VaapiDevice)
    {
        FfmpegAvailability libraries = FfmpegLibraries.Load();
        if (!libraries.Available)
        {
            throw new InvalidOperationException(libraries.Problem);
        }

        _hardware = hardware;
        _device = device;
    }

    /// <summary>"vaapi" while VA-API decodes; "software" otherwise, a fallback included.</summary>
    public string Path => _vaapi ? "vaapi" : "software";

    public long Failures { get; private set; }

    /// <summary>Why the last failed unit failed, in FFmpeg's words; kept for the camera's status.</summary>
    public string? LastError { get; private set; }

    /// <summary>The size of the frames, once opened.</summary>
    public (int Width, int Height) FrameSize => (_width, _height);

    public void Open(StreamFormat format, int analysisWidth)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentOutOfRangeException.ThrowIfLessThan(analysisWidth, 16);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(format.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(format.Height);
        AVCodecID id = format.Codec switch
        {
            StreamFormat.H264 => AVCodecID.AV_CODEC_ID_H264,
            StreamFormat.H265 => AVCodecID.AV_CODEC_ID_HEVC,
            _ => throw new NotSupportedException($"The codec {format.Codec} is not one the decoder knows."),
        };

        Close();
        AVCodec* codec = ffmpeg.avcodec_find_decoder(id);
        if (codec == null)
        {
            throw new InvalidOperationException($"This FFmpeg build has no {format.Codec} decoder.");
        }

        _context = ffmpeg.avcodec_alloc_context3(codec);
        if (_context == null)
        {
            throw new InvalidOperationException("The decoder's context could not be allocated.");
        }

        _context->thread_count = 1;
        _context->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        _context->pkt_timebase = new AVRational { num = 1, den = 10_000_000 };
        SetExtradata(format.AnnexBParameterSets);
        _vaapi = _hardware != HardwareDecode.Software && TryVaapi();

        int opened = ffmpeg.avcodec_open2(_context, codec, null);
        if (opened < 0)
        {
            string error = Describe(opened);
            Close();
            throw new InvalidOperationException($"The {format.Codec} decoder did not open: {error}");
        }

        _frame = ffmpeg.av_frame_alloc();
        _cpuFrame = ffmpeg.av_frame_alloc();
        _packet = ffmpeg.av_packet_alloc();
        if (_frame == null || _cpuFrame == null || _packet == null)
        {
            Close();
            throw new InvalidOperationException("The decoder's frames could not be allocated.");
        }

        // The analysis size keeps the picture's aspect (the camera's shape, not a squeezed sub stream's pixels); both sides even, as
        // the converters prefer.
        _width = Even(analysisWidth);
        _height = Math.Max(2, Even((int)Math.Round(_width * format.Aspect)));
        _greyHeight = Math.Max(2, Even((int)Math.Round(GreyWidth * format.Aspect)));
        _bgr = GC.AllocateArray<byte>(_width * _height * 3, pinned: true);
        _grey = GC.AllocateArray<byte>(GreyWidth * _greyHeight, pinned: true);
        _waitingForKeyframe = true;
    }

    public DecodedFrame? Decode(in EncodedUnit unit) => Run(unit, convert: true);

    /// <summary>Decodes the unit for its references only: the picture is neither copied from VA-API nor converted.</summary>
    public void DecodeReference(in EncodedUnit unit) => Run(unit, convert: false);

    private DecodedFrame? Run(in EncodedUnit unit, bool convert)
    {
        if (_context == null)
        {
            throw new InvalidOperationException("The decoder is not open.");
        }

        if (unit.TimelineBroke && !_waitingForKeyframe)
        {
            // Its references are gone, or belong to another timeline.
            Flush();
        }

        if (_waitingForKeyframe && !unit.Keyframe)
        {
            return null;
        }

        _waitingForKeyframe = false;
        ReadOnlySpan<byte> bytes = unit.AnnexB.Span;
        int sent;
        fixed (byte* data = bytes)
        {
            // A packet without a buffer of its own: libavcodec copies it, with the padding it needs, before it returns.
            _packet->data = data;
            _packet->size = bytes.Length;
            _packet->pts = Ticks(unit.At);
            _packet->dts = _packet->pts;
            _packet->flags = unit.Keyframe ? ffmpeg.AV_PKT_FLAG_KEY : 0;
            sent = ffmpeg.avcodec_send_packet(_context, _packet);
            _packet->data = null;
            _packet->size = 0;
        }

        if (sent < 0)
        {
            // A unit that does not decode, or one refused as EAGAIN (which one thread and a drain after every send should never
            // see): it is lost, so its group has a hole. Start again at the next keyframe, and count it.
            Failures++;
            LastError = "send: " + Describe(sent);
            Flush();
            return null;
        }

        long? pts = null;
        bool converted = false;
        while (true)
        {
            int received = ffmpeg.avcodec_receive_frame(_context, _frame);
            if (received < 0)
            {
                break;
            }

            AVFrame* picture = _frame;
            if (!convert)
            {
                // Kept by libavcodec as a reference; nothing of it is wanted here.
                ffmpeg.av_frame_unref(_frame);
                continue;
            }

            if (_frame->format == (int)AVPixelFormat.AV_PIX_FMT_VAAPI)
            {
                ffmpeg.av_frame_unref(_cpuFrame);
                if (ffmpeg.av_hwframe_transfer_data(_cpuFrame, _frame, 0) < 0)
                {
                    Failures++;
                    LastError = "the VA-API frame could not be copied to the CPU";
                    ffmpeg.av_frame_unref(_frame);
                    continue;
                }

                picture = _cpuFrame;
            }
            else if (_vaapi)
            {
                // The hardware path fell back to software inside libavcodec: say what is decoding.
                _vaapi = false;
            }

            converted = Convert(picture);
            pts = picture->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? picture->best_effort_timestamp : _frame->pts;
            ffmpeg.av_frame_unref(_frame);
            ffmpeg.av_frame_unref(_cpuFrame);
        }

        if (pts is not { } at)
        {
            return null;
        }

        if (!converted)
        {
            // No scaler for this picture: the buffers hold an older frame, which must not go out with this time.
            Failures++;
            LastError = "no scaler for the decoded picture";
            return null;
        }

        return new DecodedFrame(FromTicks(at, unit.At), _width, _height, _bgr, new GreyPlane(GreyWidth, _greyHeight, _grey));
    }

    public void Flush()
    {
        if (_context != null)
        {
            ffmpeg.avcodec_flush_buffers(_context);
        }

        _waitingForKeyframe = true;
    }

    public void Dispose() => Close();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static AVPixelFormat PickVaapi(AVCodecContext* context, AVPixelFormat* formats)
    {
        for (AVPixelFormat* format = formats; *format != AVPixelFormat.AV_PIX_FMT_NONE; format++)
        {
            if (*format == AVPixelFormat.AV_PIX_FMT_VAAPI)
            {
                return *format;
            }
        }

        // No VA-API for this stream (or its set-up failed): libavcodec lists the hardware formats first and the software one
        // last, so the last is the one to take.
        AVPixelFormat last = AVPixelFormat.AV_PIX_FMT_NONE;
        for (AVPixelFormat* format = formats; *format != AVPixelFormat.AV_PIX_FMT_NONE; format++)
        {
            last = *format;
        }

        return last;
    }

    /// <summary>Whether a VA-API device opens at <paramref name="device"/>: the render node is there and the driver loads.</summary>
    public static bool VaapiOpens(string device = VaapiDevice)
    {
        if (!FfmpegLibraries.Load().Available || !File.Exists(device))
        {
            return false;
        }

        AVBufferRef* context = null;
        if (ffmpeg.av_hwdevice_ctx_create(&context, AVHWDeviceType.AV_HWDEVICE_TYPE_VAAPI, device, null, 0) < 0)
        {
            return false;
        }

        ffmpeg.av_buffer_unref(&context);
        return true;
    }

    // Times go through the decoder as 100 ns ticks since the epoch (the packet time base is 1/10,000,000), so they come back exact.
    private static long Ticks(DateTimeOffset at) => (at - DateTimeOffset.UnixEpoch).Ticks;

    private static DateTimeOffset FromTicks(long ticks, DateTimeOffset fallback) =>
        ticks >= 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks ? DateTimeOffset.UnixEpoch.AddTicks(ticks) : fallback;

    private static int Even(int value) => value & ~1;

    internal static string Describe(int error)
    {
        const int size = 256;
        byte* text = stackalloc byte[size];
        return ffmpeg.av_strerror(error, text, size) == 0 ? Marshal.PtrToStringAnsi((IntPtr)text) ?? error.ToString(System.Globalization.CultureInfo.InvariantCulture) : error.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void SetExtradata(IReadOnlyList<ReadOnlyMemory<byte>> sets)
    {
        int length = 0;
        foreach (ReadOnlyMemory<byte> set in sets)
        {
            length += set.Length;
        }

        if (length == 0)
        {
            // The hub's keyframes carry their sets in-band too (seen in the decoder comparison).
            return;
        }

        byte* extradata = (byte*)ffmpeg.av_mallocz((ulong)(length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE));
        if (extradata == null)
        {
            Close();
            throw new InvalidOperationException("The decoder's parameter sets could not be allocated.");
        }

        var target = new Span<byte>(extradata, length);
        foreach (ReadOnlyMemory<byte> set in sets)
        {
            set.Span.CopyTo(target);
            target = target[set.Length..];
        }

        _context->extradata = extradata;
        _context->extradata_size = length;
    }

    private bool TryVaapi()
    {
        if (!File.Exists(_device))
        {
            return false;
        }

        AVBufferRef* device = null;
        if (ffmpeg.av_hwdevice_ctx_create(&device, AVHWDeviceType.AV_HWDEVICE_TYPE_VAAPI, _device, null, 0) < 0)
        {
            return false;
        }

        _hardwareDevice = device;
        _context->hw_device_ctx = ffmpeg.av_buffer_ref(device);
        _context->get_format = new AVCodecContext_get_format_func { Pointer = (nint)(delegate* unmanaged[Cdecl]<AVCodecContext*, AVPixelFormat*, AVPixelFormat>)&PickVaapi };
        return true;
    }

    private bool Convert(AVFrame* picture)
    {
        var format = (AVPixelFormat)picture->format;
        _toBgr = ffmpeg.sws_getCachedContext(_toBgr, picture->width, picture->height, format, _width, _height, AVPixelFormat.AV_PIX_FMT_BGR24, (int)SwsFlags.SWS_BILINEAR, null, null, null);
        _toGrey = ffmpeg.sws_getCachedContext(_toGrey, picture->width, picture->height, format, GreyWidth, _greyHeight, AVPixelFormat.AV_PIX_FMT_GRAY8, (int)SwsFlags.SWS_AREA, null, null, null);
        if (_toBgr == null || _toGrey == null)
        {
            return false;
        }

        for (uint i = 0; i < 4; i++)
        {
            _srcData[i] = picture->data[i];
            _srcStride[i] = picture->linesize[i];
        }

        fixed (byte* bgr = _bgr)
        fixed (byte* grey = _grey)
        {
            _dstData[0] = bgr;
            _dstStride[0] = _width * 3;
            int bgrRows = ffmpeg.sws_scale(_toBgr, _srcData, _srcStride, 0, picture->height, _dstData, _dstStride);
            _dstData[0] = grey;
            _dstStride[0] = GreyWidth;
            int greyRows = ffmpeg.sws_scale(_toGrey, _srcData, _srcStride, 0, picture->height, _dstData, _dstStride);
            return bgrRows > 0 && greyRows > 0;
        }
    }

    private void Close()
    {
        if (_toBgr != null)
        {
            ffmpeg.sws_freeContext(_toBgr);
            _toBgr = null;
        }

        if (_toGrey != null)
        {
            ffmpeg.sws_freeContext(_toGrey);
            _toGrey = null;
        }

        if (_frame != null)
        {
            AVFrame* frame = _frame;
            ffmpeg.av_frame_free(&frame);
            _frame = null;
        }

        if (_cpuFrame != null)
        {
            AVFrame* frame = _cpuFrame;
            ffmpeg.av_frame_free(&frame);
            _cpuFrame = null;
        }

        if (_packet != null)
        {
            AVPacket* packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _packet = null;
        }

        if (_context != null)
        {
            // Frees the extradata and the context's own reference to the device.
            AVCodecContext* context = _context;
            ffmpeg.avcodec_free_context(&context);
            _context = null;
        }

        if (_hardwareDevice != null)
        {
            AVBufferRef* device = _hardwareDevice;
            ffmpeg.av_buffer_unref(&device);
            _hardwareDevice = null;
        }

        _vaapi = false;
    }
}
