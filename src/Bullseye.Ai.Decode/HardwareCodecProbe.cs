using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Bullseye.Ai.Decode;

/// <summary>A codec (<c>h264</c>, <c>h265</c> or <c>av1</c>) and whether the box decodes it on VA-API.</summary>
public readonly record struct CodecDecode(string Codec, bool Hardware);

/// <summary>
/// Which codecs the box's driver decodes on VA-API, found once at start: a one-frame sample of each (a 256×144 keyframe in the
/// assembly) goes through libavcodec's own decoder with the VA-API device, and the codec counts as hardware when the frame comes
/// out as a VA-API surface. Opening a decoder is not enough: libavcodec asks the driver for the stream's profile only when it meets
/// the first parameter sets, and quietly takes software when the driver has none. No process, and nothing per frame.
/// </summary>
/// <remarks>
/// The samples were made with a 2026 FFmpeg build (libavcodec 62) and kept as they came out:
/// <c>ffmpeg -f lavfi -i testsrc2=s=256x144:r=1 -frames:v 1</c> with
/// <c>-c:v libx264 -profile:v high -pix_fmt yuv420p -bsf:v filter_units=remove_types=6 -f h264</c>,
/// <c>-c:v libx265 -profile:v main -pix_fmt yuv420p -bsf:v "filter_units=remove_types=39|40" -f hevc</c> and
/// <c>-c:v libaom-av1 -cpu-used 8 -pix_fmt yuv420p -f obu</c>: Annex-B with the parameter sets in the one packet, and a temporal
/// unit of low-overhead OBUs with its sequence header.
/// </remarks>
public static unsafe class HardwareCodecProbe
{
    /// <summary>The codecs probed, in the order they are reported.</summary>
    public static readonly IReadOnlyList<string> Codecs = ["h264", "h265", "av1"];

    private const string VaapiDevice = "/dev/dri/renderD128";

    /// <summary>
    /// Every codec with whether a sample of it decoded on VA-API: null (not measured) when FFmpeg's libraries are not available;
    /// without the render node, or with no driver for it, every codec is software.
    /// </summary>
    /// <param name="notHardware">Told, for a codec whose sample did not come out as a VA-API surface, which codec and why.</param>
    public static IReadOnlyList<CodecDecode>? Probe(string device = VaapiDevice, Action<string, string>? notHardware = null) =>
        Probe(device, static () => FfmpegLibraries.Load().Available, notHardware);

    /// <summary><see cref="Probe(string, Action{string, string}?)"/> with the libraries' check given, for tests.</summary>
    internal static IReadOnlyList<CodecDecode>? Probe(string device, Func<bool> librariesAvailable, Action<string, string>? notHardware)
    {
        if (!librariesAvailable())
        {
            return null;
        }

        if (!File.Exists(device))
        {
            return Software();
        }

        AVBufferRef* hardware = null;
        if (ffmpeg.av_hwdevice_ctx_create(&hardware, AVHWDeviceType.AV_HWDEVICE_TYPE_VAAPI, device, null, 0) < 0)
        {
            return Software();
        }

        try
        {
            var found = new List<CodecDecode>(Codecs.Count);
            foreach (string codec in Codecs)
            {
                string? path = DecodeSample(codec, hardware, out string? why);
                if (path != "vaapi")
                {
                    notHardware?.Invoke(codec, why ?? "the driver handed the sample to software");
                }

                found.Add(new CodecDecode(codec, path == "vaapi"));
            }

            return found;
        }
        finally
        {
            ffmpeg.av_buffer_unref(&hardware);
        }
    }

    /// <summary>
    /// Decodes the codec's sample: "vaapi" when the frame came out as a VA-API surface, "software" when as a picture in memory, null
    /// when no frame came out (<paramref name="why"/> says why). Without <paramref name="hardware"/> it decodes in software with the
    /// build's first decoder of the codec, which checks the sample itself.
    /// </summary>
    internal static string? DecodeSample(string codec, AVBufferRef* hardware, out string? why)
    {
        why = null;
        byte[] sample = Sample(codec);
        AVCodec* decoder = hardware != null ? HardwareDecoder(codec) : ffmpeg.avcodec_find_decoder(Id(codec));
        if (decoder == null)
        {
            why = hardware != null ? "this FFmpeg build has no VA-API decoder for it" : "this FFmpeg build has no decoder for it";
            return null;
        }

        AVCodecContext* context = ffmpeg.avcodec_alloc_context3(decoder);
        AVPacket* packet = ffmpeg.av_packet_alloc();
        AVFrame* frame = ffmpeg.av_frame_alloc();
        try
        {
            if (context == null || packet == null || frame == null)
            {
                why = "the decoder could not be allocated";
                return null;
            }

            context->thread_count = 1;
            if (hardware != null)
            {
                context->hw_device_ctx = ffmpeg.av_buffer_ref(hardware);
                context->get_format = new AVCodecContext_get_format_func { Pointer = (nint)(delegate* unmanaged[Cdecl]<AVCodecContext*, AVPixelFormat*, AVPixelFormat>)&FfmpegDecoder.PickVaapi };
            }

            int opened = ffmpeg.avcodec_open2(context, decoder, null);
            if (opened < 0)
            {
                why = "the decoder did not open: " + FfmpegDecoder.Describe(opened);
                return null;
            }

            if (ffmpeg.av_new_packet(packet, sample.Length) < 0)
            {
                why = "the packet could not be allocated";
                return null;
            }

            Marshal.Copy(sample, 0, (nint)packet->data, sample.Length);
            packet->flags = ffmpeg.AV_PKT_FLAG_KEY;
            int sent = ffmpeg.avcodec_send_packet(context, packet);
            if (sent < 0)
            {
                why = "the sample was refused: " + FfmpegDecoder.Describe(sent);
                return null;
            }

            // The end of the stream: the one frame comes out now rather than after more units.
            _ = ffmpeg.avcodec_send_packet(context, null);
            string? path = null;
            while (ffmpeg.avcodec_receive_frame(context, frame) >= 0)
            {
                path ??= frame->format == (int)AVPixelFormat.AV_PIX_FMT_VAAPI ? "vaapi" : "software";
                ffmpeg.av_frame_unref(frame);
            }

            if (path is null)
            {
                why = "no frame came out";
            }

            return path;
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avcodec_free_context(&context);
        }
    }

    /// <summary>The codec's sample decoded in software; see <see cref="DecodeSample"/>.</summary>
    internal static string? DecodeSampleInSoftware(string codec) => DecodeSample(codec, null, out _);

    /// <summary>The name each codec's sample has in the assembly's manifest.</summary>
    internal static string SampleName(string codec) => $"probe.{codec}.bin";

    private static List<CodecDecode> Software() => [.. Codecs.Select(codec => new CodecDecode(codec, false))];

    /// <summary>
    /// libavcodec's own decoder of the codec, when it can decode on a VA-API device; null otherwise. For AV1 it is the one named
    /// <c>av1</c>: the build's first AV1 decoder can be libdav1d, which has no hardware path.
    /// </summary>
    private static AVCodec* HardwareDecoder(string codec)
    {
        AVCodec* decoder = ffmpeg.avcodec_find_decoder_by_name(codec == "h265" ? "hevc" : codec);
        if (decoder == null)
        {
            return null;
        }

        for (int i = 0; ; i++)
        {
            AVCodecHWConfig* config = ffmpeg.avcodec_get_hw_config(decoder, i);
            if (config == null)
            {
                return null;
            }

            if ((config->methods & (int)AvCodecHwConfigMethod.AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX) != 0 && config->device_type == AVHWDeviceType.AV_HWDEVICE_TYPE_VAAPI)
            {
                return decoder;
            }
        }
    }

    private static AVCodecID Id(string codec) => codec switch
    {
        "h264" => AVCodecID.AV_CODEC_ID_H264,
        "h265" => AVCodecID.AV_CODEC_ID_HEVC,
        "av1" => AVCodecID.AV_CODEC_ID_AV1,
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, "Not a codec the probe knows."),
    };

    private static byte[] Sample(string codec)
    {
        _ = Id(codec);
        using Stream stream = typeof(HardwareCodecProbe).Assembly.GetManifestResourceStream(SampleName(codec))
            ?? throw new InvalidOperationException($"The {codec} sample is missing from the assembly.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
