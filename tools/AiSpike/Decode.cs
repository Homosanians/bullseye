using System.Diagnostics;
using System.Runtime.InteropServices;
using Bullseye.Media.Domain;
using FFmpeg.AutoGen;

namespace Bullseye.Tools.AiSpike;

/// <summary>FFmpeg's libraries behind a decode call, frame by frame. No demuxer is involved: it takes the hub's Annex-B access units.</summary>
internal sealed unsafe class FfDecoder : IDisposable
{
    private static readonly object InitLock = new();
    private static bool _initialised;

    private AVCodecContext* _ctx;
    private AVFrame* _frame;
    private AVFrame* _cpuFrame;
    private AVPacket* _pkt;
    private SwsContext* _sws;
    private AVBufferRef* _hw;
    private int _swsFormat = -1;
    private byte[]? _bgr;
    private readonly bool _vaapi;

    public FfDecoder(VideoCodec codec, byte[]? extradata, int threads, bool vaapi)
    {
        Initialise();
        _vaapi = vaapi;
        AVCodec* c = ffmpeg.avcodec_find_decoder(codec == VideoCodec.H264 ? AVCodecID.AV_CODEC_ID_H264 : AVCodecID.AV_CODEC_ID_HEVC);
        if (c == null)
        {
            throw new InvalidOperationException("The decoder is not in this FFmpeg build.");
        }

        _ctx = ffmpeg.avcodec_alloc_context3(c);
        _ctx->thread_count = threads;
        _ctx->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        if (extradata is { Length: > 0 })
        {
            _ctx->extradata = (byte*)ffmpeg.av_mallocz((ulong)extradata.Length + 64);
            Marshal.Copy(extradata, 0, (IntPtr)_ctx->extradata, extradata.Length);
            _ctx->extradata_size = extradata.Length;
        }

        if (vaapi)
        {
            AVBufferRef* hw = null;
            int r = ffmpeg.av_hwdevice_ctx_create(&hw, AVHWDeviceType.AV_HWDEVICE_TYPE_VAAPI, "/dev/dri/renderD128", null, 0);
            if (r < 0)
            {
                throw new InvalidOperationException($"av_hwdevice_ctx_create(VAAPI) failed: {Err(r)}");
            }

            _hw = hw;
            _ctx->hw_device_ctx = ffmpeg.av_buffer_ref(hw);
            _ctx->get_format = new AVCodecContext_get_format_func { Pointer = (nint)(delegate* unmanaged[Cdecl]<AVCodecContext*, AVPixelFormat*, AVPixelFormat>)&PickVaapi };
        }

        int open = ffmpeg.avcodec_open2(_ctx, c, null);
        if (open < 0)
        {
            throw new InvalidOperationException($"avcodec_open2 failed: {Err(open)}");
        }

        _frame = ffmpeg.av_frame_alloc();
        _cpuFrame = ffmpeg.av_frame_alloc();
        _pkt = ffmpeg.av_packet_alloc();
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static AVPixelFormat PickVaapi(AVCodecContext* ctx, AVPixelFormat* formats)
    {
        for (AVPixelFormat* p = formats; *p != AVPixelFormat.AV_PIX_FMT_NONE; p++)
        {
            if (*p == AVPixelFormat.AV_PIX_FMT_VAAPI)
            {
                return *p;
            }
        }

        return AVPixelFormat.AV_PIX_FMT_NONE;
    }

    public int FramesOut { get; private set; }

    public int Errors { get; private set; }

    public int Width => _ctx->width;

    public int Height => _ctx->height;

    public static void Initialise()
    {
        lock (InitLock)
        {
            if (!_initialised)
            {
                ffmpeg.RootPath = Environment.GetEnvironmentVariable("FFMPEG_LIB") ?? "/app/ffmpeg/lib";
                _ = ffmpeg.avcodec_version();
                _initialised = true;
            }
        }
    }

    public static string Err(int code)
    {
        const int size = 256;
        byte* buf = stackalloc byte[size];
        ffmpeg.av_strerror(code, buf, size);
        return Marshal.PtrToStringAnsi((IntPtr)buf) ?? code.ToString();
    }

    /// <summary>Sends one access unit and takes every frame it yields; with <paramref name="convert"/> the frame goes to BGR24 as the pipeline needs it.</summary>
    public int Decode(ReadOnlySpan<byte> data, bool convert)
    {
        int r = ffmpeg.av_new_packet(_pkt, data.Length);
        if (r < 0)
        {
            return 0;
        }

        data.CopyTo(new Span<byte>(_pkt->data, data.Length));
        r = ffmpeg.avcodec_send_packet(_ctx, _pkt);
        ffmpeg.av_packet_unref(_pkt);
        if (r < 0 && r != ffmpeg.AVERROR(ffmpeg.EAGAIN))
        {
            Errors++;
            return 0;
        }

        int got = 0;
        while (ffmpeg.avcodec_receive_frame(_ctx, _frame) >= 0)
        {
            got++;
            FramesOut++;
            AVFrame* use = _frame;
            if (_vaapi && _frame->format == (int)AVPixelFormat.AV_PIX_FMT_VAAPI)
            {
                ffmpeg.av_frame_unref(_cpuFrame);
                if (ffmpeg.av_hwframe_transfer_data(_cpuFrame, _frame, 0) < 0)
                {
                    Errors++;
                    continue;
                }

                use = _cpuFrame;
            }

            if (convert)
            {
                Convert(use);
            }

            ffmpeg.av_frame_unref(_frame);
        }

        return got;
    }

    public void Flush() => ffmpeg.avcodec_flush_buffers(_ctx);

    private void Convert(AVFrame* f)
    {
        if (_sws == null || _swsFormat != f->format)
        {
            if (_sws != null)
            {
                ffmpeg.sws_freeContext(_sws);
            }

            _sws = ffmpeg.sws_getContext(f->width, f->height, (AVPixelFormat)f->format, f->width, f->height, AVPixelFormat.AV_PIX_FMT_BGR24, 2, null, null, null);
            _swsFormat = f->format;
            _bgr = new byte[f->width * f->height * 3];
        }

        fixed (byte* dst = _bgr)
        {
            var dstData = new byte*[] { dst, null, null, null };
            var dstLines = new int[] { f->width * 3, 0, 0, 0 };
            var srcData = new byte*[] { f->data[0], f->data[1], f->data[2], f->data[3] };
            var srcLines = new int[] { f->linesize[0], f->linesize[1], f->linesize[2], f->linesize[3] };
            ffmpeg.sws_scale(_sws, srcData, srcLines, 0, f->height, dstData, dstLines);
        }
    }

    /// <summary>The last converted frame, for the fixtures.</summary>
    public byte[]? LastBgr => _bgr;

    public void Dispose()
    {
        if (_sws != null)
        {
            ffmpeg.sws_freeContext(_sws);
            _sws = null;
        }

        fixed (AVFrame** f = &_frame)
        {
            ffmpeg.av_frame_free(f);
        }

        fixed (AVFrame** f = &_cpuFrame)
        {
            ffmpeg.av_frame_free(f);
        }

        fixed (AVPacket** p = &_pkt)
        {
            ffmpeg.av_packet_free(p);
        }

        fixed (AVCodecContext** c = &_ctx)
        {
            ffmpeg.avcodec_free_context(c);
        }

        if (_hw != null)
        {
            fixed (AVBufferRef** h = &_hw)
            {
                ffmpeg.av_buffer_unref(h);
            }
        }
    }
}

/// <summary>Step 2.4: what the decoder needs from the CodecConfiguration (V7), decode cost (V3, V10) and the parallel figures.</summary>
internal static class DecodeBench
{
    public static int Run(string[] args)
    {
        string dir = ModelBench.Arg(args, "--units") ?? "/app/fixtures/units";
        int seconds = int.Parse(ModelBench.Arg(args, "--seconds") ?? "10");
        FfDecoder.Initialise();
        Console.WriteLine($"## decode (libavcodec {ffmpeg.avcodec_version() >> 16}.{(ffmpeg.avcodec_version() >> 8) & 0xFF}; {ffmpeg.avcodec_configuration()})");
        string[] files = [.. Directory.GetFiles(dir, "*.bhu").OrderBy(f => f, StringComparer.Ordinal)];
        foreach (string f in files.Where(f => Path.GetFileName(f).StartsWith("cam", StringComparison.Ordinal)))
        {
            ExtradataModes(f);
        }

        bool vaapi = File.Exists("/dev/dri/renderD128");
        foreach (string f in files)
        {
            UnitFile u = UnitFile.Read(f);
            string name = Path.GetFileNameWithoutExtension(f);
            double fps = Fps(u);
            Console.WriteLine($"[{name}] {u.Codec} {u.Width}x{u.Height}, {u.Units.Count} units, {fps:0.0} fps, {u.Units.Sum(x => (long)x.Data.Length) * 8 / Math.Max(1, u.Units.Count) * fps / 1000:0} kbit/s");
            foreach (int n in new[] { 1, 4, 8 })
            {
                Parallel(name, u, n, seconds, vaapi: false, convert: true);
            }

            Parallel(name + " (decode only)", u, 1, seconds, vaapi: false, convert: false);
            if (vaapi)
            {
                Parallel(name + " VA-API", u, 1, seconds, vaapi: true, convert: true);
            }
            else
            {
                Console.WriteLine($"[{name}] VA-API: pending: needs an Intel iGPU box (no /dev/dri/renderD128 in this container)");
            }
        }

        return 0;
    }

    private static double Fps(UnitFile u)
    {
        if (u.Units.Count < 2)
        {
            return 0;
        }

        double span = u.Units[^1].Time.Since(u.Units[0].Time).TotalSeconds;
        return (u.Units.Count - 1) / span;
    }

    /// <summary>N software decoders on N threads, each looping the capture, for the time given; CPU ms per frame is process CPU over frames out.</summary>
    private static void Parallel(string label, UnitFile u, int n, int seconds, bool vaapi, bool convert)
    {
        double rss0 = Sys.RssMb();
        var decoders = new List<FfDecoder>();
        byte[]? extra = ExtraAnnexB(u);
        try
        {
            for (int i = 0; i < n; i++)
            {
                decoders.Add(new FfDecoder(u.Codec, null, 1, vaapi));
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"[{label}] x{n}: cannot start: {e.Message}");
            foreach (FfDecoder d in decoders)
            {
                d.Dispose();
            }

            return;
        }

        _ = extra;
        long frames = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        // A first pass so that the RSS figure includes the decoders' buffers.
        foreach (FfDecoder d in decoders)
        {
            foreach (AccessUnit au in u.Units.Take(60))
            {
                d.Decode(au.Data.Span, convert);
            }

            d.Flush();
        }

        double rss1 = Sys.RssMb();
        TimeSpan cpu0 = Sys.CpuTime();
        var wall = Stopwatch.StartNew();
        var threads = new List<Thread>();
        foreach (FfDecoder d in decoders)
        {
            var t = new Thread(() =>
            {
                while (!cts.IsCancellationRequested)
                {
                    foreach (AccessUnit au in u.Units)
                    {
                        if (cts.IsCancellationRequested)
                        {
                            break;
                        }

                        int got = d.Decode(au.Data.Span, convert);
                        Interlocked.Add(ref frames, got);
                    }

                    d.Flush();
                }
            });
            threads.Add(t);
            t.Start();
        }

        foreach (Thread t in threads)
        {
            t.Join();
        }

        double secs = wall.Elapsed.TotalSeconds;
        double cpu = (Sys.CpuTime() - cpu0).TotalSeconds;
        double msPerFrame = cpu * 1000 / Math.Max(1, frames);
        Console.WriteLine(
            $"[{label}] x{n} decoder(s), 1 thread each{(convert ? ", with BGR24 conversion" : string.Empty)}: {frames / secs:0} frames/s total ({frames / secs / n:0} per decoder), {msPerFrame:0.00} CPU ms per frame, CPU {cpu / secs:0.00} cores; at {Fps(u):0} fps one camera needs {Fps(u) * msPerFrame / 1000:0.000} cores; RSS growth {(rss1 - rss0) / n:0.0} MB per decoder");
        foreach (FfDecoder d in decoders)
        {
            d.Dispose();
        }
    }

    /// <summary>The parameter sets of the first keyframe, each behind a 4-byte start code (what the plan's annexb_parameter_sets holds).</summary>
    public static byte[] ExtraAnnexB(UnitFile u)
    {
        AccessUnit key = u.Units.First(x => x.IsKeyframe);
        var bytes = new List<byte>();
        foreach (ReadOnlyMemory<byte> nal in NalUnits.Split(key.Data))
        {
            if (NalUnits.IsParameterSet(u.Codec, NalUnits.TypeOf(u.Codec, nal.Span)))
            {
                bytes.AddRange([0, 0, 0, 1]);
                bytes.AddRange(nal.ToArray());
            }
        }

        return [.. bytes];
    }

    /// <summary>The access unit without its parameter sets.</summary>
    public static byte[] Strip(VideoCodec codec, ReadOnlyMemory<byte> au)
    {
        var bytes = new List<byte>();
        foreach (ReadOnlyMemory<byte> nal in NalUnits.Split(au))
        {
            if (!NalUnits.IsParameterSet(codec, NalUnits.TypeOf(codec, nal.Span)))
            {
                bytes.AddRange([0, 0, 0, 1]);
                bytes.AddRange(nal.ToArray());
            }
        }

        return [.. bytes];
    }

    /// <summary>V7: which form of the parameter sets the decoder takes.</summary>
    private static void ExtradataModes(string file)
    {
        UnitFile u = UnitFile.Read(file);
        string name = Path.GetFileNameWithoutExtension(file);
        byte[] sets = ExtraAnnexB(u);
        Console.WriteLine($"## V7 extradata forms for {name} ({u.Codec}); the hub's keyframes carry their parameter sets in-band; Annex-B sets {sets.Length} bytes, ConfigurationRecord {u.ConfigurationRecord.Length} bytes (first byte {u.ConfigurationRecord[0]})");
        int limit = Math.Min(u.Units.Count, 100);
        int Count(byte[]? extra, Func<AccessUnit, byte[]> packet, out int errors)
        {
            using var d = new FfDecoder(u.Codec, extra, 1, vaapi: false);
            int frames = 0;
            foreach (AccessUnit au in u.Units.Take(limit))
            {
                frames += d.Decode(packet(au), convert: false);
            }

            errors = d.Errors;
            return frames;
        }

        byte[] Inband(AccessUnit au) => au.Data.ToArray();
        byte[] Stripped(AccessUnit au) => Strip(u.Codec, au.Data);
        byte[] Prepended(AccessUnit au) => au.IsKeyframe ? [.. sets, .. Strip(u.Codec, au.Data)] : Stripped(au);
        (string, byte[]?, Func<AccessUnit, byte[]>)[] cases =
        [
            ("(b0) hub unit as is: sets in-band, no extradata", null, Inband),
            ("(a) Annex-B sets as extradata, packets as the hub gives them (sets also in-band)", sets, Inband),
            ("(a2) Annex-B sets as extradata, sets stripped from every packet", sets, Stripped),
            ("(b) no extradata, sets stripped, then prepended in-band to every keyframe", null, Prepended),
            ("(c) ConfigurationRecord (avcC/hvcC) as extradata, packets as the hub gives them", u.ConfigurationRecord, Inband),
            ("(c2) ConfigurationRecord as extradata, sets stripped from the packets", u.ConfigurationRecord, Stripped),
            ("(d) control: no extradata, sets stripped from every packet", null, Stripped),
        ];
        foreach ((string label, byte[]? extra, Func<AccessUnit, byte[]> packet) in cases)
        {
            try
            {
                int frames = Count(extra, packet, out int errors);
                Console.WriteLine($"   {label}: {frames} frames out of {limit} units, {errors} send errors");
            }
            catch (Exception e)
            {
                Console.WriteLine($"   {label}: failed: {e.Message}");
            }
        }
    }
}
