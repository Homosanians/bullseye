using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Ai;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// The <see cref="IDecoder"/> contract, run against each implementation: FFmpeg in software, FFmpeg on VA-API where a render node
/// opens, and the fake. The units are the media core's own (the capture of CameraSim's two sub streams through the real
/// ingest, <c>tests/fixtures/hub-units</c>), never a demuxed file. Their parameter sets come the way the feed sends them:
/// <see cref="CodecConfiguration.AnnexBParameterSets"/> of the first keyframe.
/// </summary>
internal static class DecoderContract
{
    public const int AnalysisWidth = 320;

    public static void The_first_frame_comes_from_the_first_keyframe(IDecoder decoder, string file)
    {
        HubUnits units = HubUnits.Read(file);
        decoder.Open(units.Format, AnalysisWidth);
        int first = units.Units.FindIndex(unit => unit.Keyframe);

        DecodedFrame? frame = null;
        int at = 0;
        for (; at < units.Units.Count && frame is null; at++)
        {
            frame = decoder.Decode(units.Units[at]);
        }

        Assert.NotNull(frame);
        Assert.Equal(first, at - 1);
        Assert.Equal(units.Units[first].At, frame.At);
    }

    public static void Units_before_the_first_keyframe_give_no_frame(IDecoder decoder, string file)
    {
        HubUnits units = HubUnits.Read(file);
        decoder.Open(units.Format, AnalysisWidth);

        // Start the stream in the middle of a group of pictures, as a feed joined late would.
        int second = units.Units.FindIndex(units.Units.FindIndex(unit => unit.Keyframe) + 1, unit => unit.Keyframe);
        List<EncodedUnit> late = units.Units[(second - 10)..(second + 5)];

        DecodedFrame?[] frames = [.. late.Select(unit => decoder.Decode(unit) is { } frame ? frame : null)];

        Assert.All(frames[..10], Assert.Null);
        Assert.All(frames[10..], frame => Assert.NotNull(frame));
    }

    public static void Every_unit_after_the_keyframe_gives_one_frame_with_its_time(IDecoder decoder, string file)
    {
        HubUnits units = HubUnits.Read(file);
        decoder.Open(units.Format, AnalysisWidth);
        int first = units.Units.FindIndex(unit => unit.Keyframe);

        var times = new List<DateTimeOffset>();
        foreach (EncodedUnit unit in units.Units[first..])
        {
            DecodedFrame? frame = decoder.Decode(unit);
            Assert.True(frame is not null, $"unit {unit.Sequence} gave no frame");
            times.Add(frame.At);
        }

        Assert.Equal(units.Units[first..].Select(unit => unit.At), times);
    }

    public static void Frames_are_the_analysis_width_with_the_stream_aspect(IDecoder decoder, string file)
    {
        HubUnits units = HubUnits.Read(file);
        decoder.Open(units.Format, AnalysisWidth);
        DecodedFrame frame = units.Units.Select(unit => decoder.Decode(unit)).First(frame => frame is not null)!;

        // 640 x 360 at 320 wide: 320 x 180, and the grey plane 160 x 90.
        Assert.Equal((AnalysisWidth, AnalysisWidth * units.Format.Height / units.Format.Width), (frame.Width, frame.Height));
        Assert.Equal(frame.Width * frame.Height * 3, frame.Bgr.Length);
        Assert.Equal((160, 160 * units.Format.Height / units.Format.Width), (frame.Grey.Width, frame.Grey.Height));
        Assert.Equal(frame.Grey.Width * frame.Grey.Height, frame.Grey.Pixels.Length);
    }

    public static void Frames_take_the_cameras_picture_shape_when_the_stream_squeezes_it(IDecoder decoder, string file)
    {
        // A 640 x 360 stream squeezing an 8:3 picture, as a 704 x 576 sub stream squeezes a 16:9 one: the frame takes the
        // picture's shape, 320 x 120 and the grey plane 160 x 60, not the pixels' 320 x 180.
        HubUnits units = HubUnits.Read(file);
        decoder.Open(units.Format with { Picture = new PictureShape(8, 3) }, AnalysisWidth);
        DecodedFrame frame = units.Units.Select(unit => decoder.Decode(unit)).First(frame => frame is not null)!;

        Assert.Equal((AnalysisWidth, 120), (frame.Width, frame.Height));
        Assert.Equal(frame.Width * frame.Height * 3, frame.Bgr.Length);
        Assert.Equal((160, 60), (frame.Grey.Width, frame.Grey.Height));
        Assert.Equal(frame.Grey.Width * frame.Grey.Height, frame.Grey.Pixels.Length);
    }

    public static void Flush_then_a_keyframe_decodes_again(IDecoder decoder, string file)
    {
        HubUnits units = HubUnits.Read(file);
        decoder.Open(units.Format, AnalysisWidth);
        int first = units.Units.FindIndex(unit => unit.Keyframe);
        int second = units.Units.FindIndex(first + 1, unit => unit.Keyframe);
        int third = units.Units.FindIndex(second + 1, unit => unit.Keyframe);
        foreach (EncodedUnit unit in units.Units[first..(second + 3)])
        {
            _ = decoder.Decode(unit);
        }

        decoder.Flush();

        // After the flush, the rest of the group has no reference: nothing until the next keyframe, which decodes.
        Assert.All(units.Units[(second + 3)..third], unit => Assert.Null(decoder.Decode(unit)));
        DecodedFrame? again = decoder.Decode(units.Units[third]);
        Assert.NotNull(again);
        Assert.Equal(units.Units[third].At, again.At);
        Assert.NotNull(decoder.Decode(units.Units[third + 1]));
    }

    public static void H265_and_h264_sub_streams_decode(Func<IDecoder> decoders)
    {
        foreach ((string file, string codec) in (ReadOnlySpan<(string, string)>)[(HubUnits.H264, StreamFormat.H264), (HubUnits.H265, StreamFormat.H265)])
        {
            HubUnits units = HubUnits.Read(file);
            Assert.Equal(codec, units.Format.Codec);
            using IDecoder decoder = decoders();
            decoder.Open(units.Format, AnalysisWidth);
            int frames = units.Units.Count(unit => decoder.Decode(unit) is not null);
            Assert.Equal(units.Units.Count - units.Units.FindIndex(unit => unit.Keyframe), frames);
        }
    }

    public static void The_hub_own_units_decode_with_the_annex_b_parameter_sets(Func<IDecoder> decoders, ITestOutputHelper output)
    {
        foreach (string file in (string[])[HubUnits.H264, HubUnits.H265])
        {
            HubUnits units = HubUnits.Read(file);

            // The sets as the feed sends them, VPS (H.265), SPS and PPS behind their start codes, and the units unchanged.
            Assert.Equal(units.Format.Codec == StreamFormat.H265 ? 3 : 2, units.Format.AnnexBParameterSets.Count);
            Assert.All(units.Format.AnnexBParameterSets, set => Assert.True(set.Span.StartsWith((ReadOnlySpan<byte>)[0, 0, 0, 1])));
            using IDecoder decoder = decoders();
            decoder.Open(units.Format, AnalysisWidth);
            var frames = units.Units.Select(unit => decoder.Decode(unit)).Where(frame => frame is not null).Select(frame => (frame!.Bgr.ToArray(), frame.Grey.Pixels.ToArray())).Take(50).ToList();

            // A real picture: not one flat colour (testsrc2 draws bars and a moving pattern), and the grey plane follows it.
            (byte[] bgr, byte[] grey) = frames[^1];
            output.WriteLine($"{Path.GetFileName(file)}: {frames.Count} frames; BGR {bgr.Min()}..{bgr.Max()}, grey {grey.Min()}..{grey.Max()} ({decoder.Path})");
            Assert.Equal(50, frames.Count);
            if (decoder.Path != "fake")
            {
                Assert.True(bgr.Max() - bgr.Min() > 100, "the picture is flat");
                Assert.True(grey.Max() - grey.Min() > 100, "the grey plane is flat");
            }
        }
    }
}

/// <summary>A unit capture of <c>tests/fixtures/hub-units</c>, read as the feed would hand it over.</summary>
internal sealed record HubUnits(StreamFormat Format, List<EncodedUnit> Units)
{
    public static string H264 => Fixture("cam1-sub.bhu");

    public static string H265 => Fixture("cam2-sub.bhu");

    private static string Fixture(string name)
    {
        for (DirectoryInfo? at = new(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            string candidate = Path.Combine(at.FullName, "tests", "fixtures", "hub-units", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("The hub-unit fixture is not in tests/fixtures/hub-units.", name);
    }

    /// <summary>The layout of the README there: <c>BHU1</c>, codec, width, height, record, then per unit ticks, flags, length and bytes.</summary>
    public static HubUnits Read(string path)
    {
        using FileStream file = File.OpenRead(path);
        using var reader = new BinaryReader(file);
        Assert.Equal("BHU1"u8.ToArray(), reader.ReadBytes(4));
        var codec = (VideoCodec)reader.ReadByte();
        int width = reader.ReadInt32();
        int height = reader.ReadInt32();
        byte[] record = reader.ReadBytes(reader.ReadInt32());
        int count = reader.ReadInt32();
        var units = new List<EncodedUnit>(count);
        for (int i = 0; i < count; i++)
        {
            var time = new MediaTime(reader.ReadInt64());
            byte flags = reader.ReadByte();
            byte[] data = reader.ReadBytes(reader.ReadInt32());
            units.Add(new EncodedUnit((ulong)i + 1, time.ToUtc(), (flags & 1) != 0, (flags & 2) != 0, data));
        }

        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(codec, units.First(unit => unit.Keyframe).AnnexB);
        var format = new StreamFormat(codec == VideoCodec.H265 ? StreamFormat.H265 : StreamFormat.H264, width, height, record, configuration.AnnexBParameterSets);
        return new HubUnits(format, units);
    }
}

/// <summary>A test that needs FFmpeg's libraries: <c>BULLSEYE_FFMPEG_LIB</c> names them (CI downloads the pinned build). Skipped without it.</summary>
internal sealed class FfmpegFactAttribute : FactAttribute
{
    public FfmpegFactAttribute()
    {
        Skip = FfmpegSkip.Reason;
    }
}

/// <summary>A test that needs FFmpeg's libraries and a VA-API device that opens; skipped otherwise.</summary>
internal sealed class VaapiFactAttribute : FactAttribute
{
    public VaapiFactAttribute()
    {
        Skip = FfmpegSkip.Reason ?? (FfmpegDecoder.VaapiOpens() ? null : "No VA-API device opens here (no /dev/dri/renderD128, or no driver for it); the image is CPU only.");
    }
}

/// <summary>A test that needs the Linux kernel's peer check, the simulator and FFmpeg's libraries; skipped with the first reason that applies.</summary>
internal sealed class LinuxSimulatorFfmpegFactAttribute : FactAttribute
{
    public LinuxSimulatorFfmpegFactAttribute()
    {
        Skip = (!OperatingSystem.IsLinux() ? "SO_PEERCRED exists on Linux only; the media core refuses every peer of the feed's socket where the kernel cannot be asked." : CameraSim.SkipReason) ?? FfmpegSkip.Reason;
    }
}

internal static class FfmpegSkip
{
    private static readonly Lazy<string?> Lazy = new(() =>
    {
        if (Environment.GetEnvironmentVariable(FfmpegLibraries.Variable) is not { Length: > 0 })
        {
            return $"{FfmpegLibraries.Variable} is not set: FFmpeg's libraries (BtbN's pinned lgpl-shared build) are not here.";
        }

        FfmpegAvailability libraries = FfmpegLibraries.Load();
        return libraries.Available ? null : libraries.Problem;
    });

    public static string? Reason => Lazy.Value;
}

public sealed class SoftwareDecoderContractTests(ITestOutputHelper output)
{
    private static FfmpegDecoder Make() => new(HardwareDecode.Software);

    [FfmpegFact]
    public void The_first_frame_comes_from_the_first_keyframe()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.The_first_frame_comes_from_the_first_keyframe(decoder, HubUnits.H264);
        Assert.Equal("software", decoder.Path);
    }

    [FfmpegFact]
    public void Units_before_the_first_keyframe_give_no_frame()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Units_before_the_first_keyframe_give_no_frame(decoder, HubUnits.H265);
    }

    [FfmpegFact]
    public void Every_unit_after_the_keyframe_gives_one_frame_with_its_time()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Every_unit_after_the_keyframe_gives_one_frame_with_its_time(decoder, HubUnits.H264);
    }

    [FfmpegFact]
    public void Frames_are_the_analysis_width_with_the_stream_aspect()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Frames_are_the_analysis_width_with_the_stream_aspect(decoder, HubUnits.H265);
    }

    [FfmpegFact]
    public void Frames_take_the_cameras_picture_shape_when_the_stream_squeezes_it()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Frames_take_the_cameras_picture_shape_when_the_stream_squeezes_it(decoder, HubUnits.H265);
    }

    [FfmpegFact]
    public void Flush_then_a_keyframe_decodes_again()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Flush_then_a_keyframe_decodes_again(decoder, HubUnits.H264);
    }

    [FfmpegFact]
    public void H265_and_h264_sub_streams_decode() => DecoderContract.H265_and_h264_sub_streams_decode(Make);

    [FfmpegFact]
    public void A_gop_decoded_for_its_references_gives_its_last_frame_as_a_full_decode_does()
    {
        foreach (string file in (string[])[HubUnits.H264, HubUnits.H265])
        {
            HubUnits units = HubUnits.Read(file);
            int key = units.Units.FindIndex(unit => unit.Keyframe);
            int next = units.Units.FindIndex(key + 1, unit => unit.Keyframe);
            int last = (next < 0 ? units.Units.Count : next) - 1;
            Assert.True(last - key >= 5, $"{Path.GetFileName(file)}: the fixture's first GOP is too short to test");

            using FfmpegDecoder whole = Make();
            whole.Open(units.Format, units.Format.Width);
            DecodedFrame? expected = null;
            for (int i = key; i <= last; i++)
            {
                expected = whole.Decode(units.Units[i]) ?? expected;
            }

            Assert.True(expected is not null, $"{Path.GetFileName(file)}: a full decode of the GOP gave no frame");
            byte[] wanted = expected.Bgr.ToArray();
            byte[] wantedGrey = expected.Grey.Pixels.ToArray();

            using FfmpegDecoder references = Make();
            references.Open(units.Format, units.Format.Width);
            for (int i = key; i < last; i++)
            {
                references.DecodeReference(units.Units[i]);
            }

            DecodedFrame? got = references.Decode(units.Units[last]);

            Assert.NotNull(got);
            Assert.Equal(expected.At, got.At);
            Assert.True(wanted.AsSpan().SequenceEqual(got.Bgr.Span), $"{Path.GetFileName(file)}: the frame differs from a full decode's");
            Assert.True(wantedGrey.AsSpan().SequenceEqual(got.Grey.Pixels.Span), $"{Path.GetFileName(file)}: the grey plane differs from a full decode's");
            Assert.Equal(0, references.Failures);
        }
    }

    [FfmpegFact]
    public void The_hub_own_units_decode_with_the_annex_b_parameter_sets() => DecoderContract.The_hub_own_units_decode_with_the_annex_b_parameter_sets(Make, output);

    [FfmpegFact]
    public void The_probe_samples_decode_in_software()
    {
        // The VA-API probe decodes these same samples; here they prove they are whole pictures.
        Assert.Equal("software", HardwareCodecProbe.DecodeSampleInSoftware("h264"));
        Assert.Equal("software", HardwareCodecProbe.DecodeSampleInSoftware("h265"));
    }

    [FfmpegFact]
    public void A_steady_stream_allocates_only_the_frame_object_per_frame()
    {
        HubUnits units = HubUnits.Read(HubUnits.H264);
        using FfmpegDecoder decoder = Make();
        decoder.Open(units.Format, DecoderContract.AnalysisWidth);
        DecodedFrame? last = null;
        foreach (EncodedUnit unit in units.Units[..100])
        {
            last = decoder.Decode(unit) ?? last;
        }

        // What the frame object itself costs: built here the way the decoder builds it, on this thread, so the bound follows the
        // type rather than a constant that goes stale with it.
        DecodedFrame shape = last!;
        long objectBytes = long.MaxValue;
        for (int pass = 0; pass < 3; pass++)
        {
            long made = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                Sink = new DecodedFrame(shape.At, shape.Width, shape.Height, shape.Bgr, shape.Grey);
            }

            objectBytes = Math.Min(objectBytes, (GC.GetAllocatedBytesForCurrentThread() - made) / 1000);
        }

        // The runtime's own work on this thread (tiering up the loops, stubs) can land in a measured run on a busy machine, and
        // CI measured 154 bytes a frame against 80 for the object. That work happens once; an allocation per frame happens in
        // every round. So the stream is measured in rounds and the smallest round counts: noise must hit all of them to pass.
        const int Rounds = 6;
        const int UnitsPerRound = 50;
        long best = long.MaxValue;
        int next = 100;
        for (int round = 0; round < Rounds; round++)
        {
            int frames = 0;

            // Cut out before the count starts: a range of a list is a copy, 49 bytes a frame of the test's own.
            List<EncodedUnit> measured = units.Units[next..(next + UnitsPerRound)];
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach (EncodedUnit unit in measured)
            {
                frames += decoder.Decode(unit) is null ? 0 : 1;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            next += UnitsPerRound;
            Assert.True(frames > 0, "a round decoded no frame");
            best = Math.Min(best, allocated / frames);
        }

        output.WriteLine($"{best} bytes allocated per frame in the best of {Rounds} rounds; the frame object is {objectBytes}");

        // The DecodedFrame object (the shared type is immutable); the pixel buffers are reused. The smallest object is 24 bytes, so
        // any second allocation per frame fails this.
        Assert.InRange(best, 0, objectBytes + 16);
    }

    private static DecodedFrame? Sink { get; set; }

    [FfmpegFact]
    public void A_decoded_frame_encodes_as_a_jpeg()
    {
        HubUnits units = HubUnits.Read(HubUnits.H265);
        using FfmpegDecoder decoder = Make();
        decoder.Open(units.Format, DecoderContract.AnalysisWidth);
        DecodedFrame frame = units.Units.Select(unit => decoder.Decode(unit)).First(frame => frame is not null)!;
        using var encoder = new FfmpegJpegEncoder();

        byte[] good = encoder.Encode(frame, 90);
        byte[] small = encoder.Encode(frame, 20);

        output.WriteLine($"JPEG at 90: {good.Length} bytes; at 20: {small.Length} bytes");
        Assert.Equal((ReadOnlySpan<byte>)[0xFF, 0xD8], good.AsSpan(0, 2));
        Assert.Equal((ReadOnlySpan<byte>)[0xFF, 0xD9], good.AsSpan(good.Length - 2));
        Assert.True(small.Length < good.Length, "a lower quality is not smaller");
        Assert.InRange(good.Length, 1_000, 40_000);
    }

    [Fact]
    public void Without_the_libraries_decoding_is_unavailable_with_the_reason()
    {
        // Load answers once per process; a directory that is not there is the same answer as libraries that do not load.
        FfmpegAvailability libraries = FfmpegLibraries.Load();
        if (Environment.GetEnvironmentVariable(FfmpegLibraries.Variable) is not { Length: > 0 } && !Directory.Exists(FfmpegLibraries.DefaultDirectory))
        {
            Assert.False(libraries.Available);
            Assert.Contains(FfmpegLibraries.DefaultDirectory, libraries.Problem, StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => new FfmpegDecoder());
        }
        else
        {
            Assert.True(libraries.Available, libraries.Problem);
            Assert.Equal(FfmpegLibraries.ExpectedAvcodecMajor.ToString(System.Globalization.CultureInfo.InvariantCulture), libraries.Version?.Split('.')[0]);

            // libav's own log is silenced: it would write to stderr per damaged packet.
            Assert.Equal(FFmpeg.AutoGen.ffmpeg.AV_LOG_QUIET, FFmpeg.AutoGen.ffmpeg.av_log_get_level());
        }
    }
}

public sealed class VaapiDecoderContractTests(ITestOutputHelper output)
{
    private static FfmpegDecoder Make() => new(HardwareDecode.Vaapi);

    [VaapiFact]
    public void The_first_frame_comes_from_the_first_keyframe()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.The_first_frame_comes_from_the_first_keyframe(decoder, HubUnits.H264);
        Assert.Equal("vaapi", decoder.Path);
    }

    [VaapiFact]
    public void Units_before_the_first_keyframe_give_no_frame()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Units_before_the_first_keyframe_give_no_frame(decoder, HubUnits.H265);
    }

    [VaapiFact]
    public void Every_unit_after_the_keyframe_gives_one_frame_with_its_time()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Every_unit_after_the_keyframe_gives_one_frame_with_its_time(decoder, HubUnits.H264);
    }

    [VaapiFact]
    public void Frames_are_the_analysis_width_with_the_stream_aspect()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Frames_are_the_analysis_width_with_the_stream_aspect(decoder, HubUnits.H265);
    }

    [VaapiFact]
    public void Frames_take_the_cameras_picture_shape_when_the_stream_squeezes_it()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Frames_take_the_cameras_picture_shape_when_the_stream_squeezes_it(decoder, HubUnits.H265);
    }

    [VaapiFact]
    public void Flush_then_a_keyframe_decodes_again()
    {
        using FfmpegDecoder decoder = Make();
        DecoderContract.Flush_then_a_keyframe_decodes_again(decoder, HubUnits.H264);
    }

    [VaapiFact]
    public void H265_and_h264_sub_streams_decode() => DecoderContract.H265_and_h264_sub_streams_decode(Make);

    [VaapiFact]
    public void The_hub_own_units_decode_with_the_annex_b_parameter_sets() => DecoderContract.The_hub_own_units_decode_with_the_annex_b_parameter_sets(Make, output);

    [VaapiFact]
    public void The_codec_probe_reports_what_the_driver_decodes()
    {
        IReadOnlyList<CodecDecode> found = HardwareCodecProbe.Probe() ?? throw new InvalidOperationException("FFmpeg did not load.");

        // Every VA-API driver decodes H.264; the rest depend on the GPU.
        output.WriteLine(string.Join(", ", found.Select(codec => $"{codec.Codec} {(codec.Hardware ? "hardware" : "software")}")));
        Assert.Equal(HardwareCodecProbe.Codecs, found.Select(codec => codec.Codec));
        Assert.Contains(new CodecDecode("h264", true), found);
    }
}

public sealed class FakeDecoderContractTests(ITestOutputHelper output)
{
    [Fact]
    public void The_first_frame_comes_from_the_first_keyframe() => DecoderContract.The_first_frame_comes_from_the_first_keyframe(new FakeDecoder(), HubUnits.H264);

    [Fact]
    public void Units_before_the_first_keyframe_give_no_frame() => DecoderContract.Units_before_the_first_keyframe_give_no_frame(new FakeDecoder(), HubUnits.H265);

    [Fact]
    public void Every_unit_after_the_keyframe_gives_one_frame_with_its_time() => DecoderContract.Every_unit_after_the_keyframe_gives_one_frame_with_its_time(new FakeDecoder(), HubUnits.H264);

    [Fact]
    public void Frames_are_the_analysis_width_with_the_stream_aspect() => DecoderContract.Frames_are_the_analysis_width_with_the_stream_aspect(new FakeDecoder(), HubUnits.H265);

    [Fact]
    public void Frames_take_the_cameras_picture_shape_when_the_stream_squeezes_it() => DecoderContract.Frames_take_the_cameras_picture_shape_when_the_stream_squeezes_it(new FakeDecoder(), HubUnits.H265);

    [Fact]
    public void Flush_then_a_keyframe_decodes_again() => DecoderContract.Flush_then_a_keyframe_decodes_again(new FakeDecoder(), HubUnits.H264);

    [Fact]
    public void H265_and_h264_sub_streams_decode() => DecoderContract.H265_and_h264_sub_streams_decode(() => new FakeDecoder());

    [Fact]
    public void The_hub_own_units_decode_with_the_annex_b_parameter_sets() => DecoderContract.The_hub_own_units_decode_with_the_annex_b_parameter_sets(() => new FakeDecoder(), output);
}
