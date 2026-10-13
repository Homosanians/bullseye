using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using static Bullseye.Tests.Unit.Mp4.TestStreams;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// A stream may use several picture parameter sets on one sequence parameter set: one for I
/// slices and one for the others, for example. The configuration holds them all, ordered by
/// their numbers, and the avcC and hvcC records carry them all.
/// </summary>
public class CodecConfigurationPictureSetTests
{
    private static readonly byte[] Pps264Number1 = WithPictureSetId(VideoCodec.H264, Pps264, 1);
    private static readonly byte[] Pps264Number5 = WithPictureSetId(VideoCodec.H264, Pps264, 5);
    private static readonly byte[] Pps265Number1 = WithPictureSetId(VideoCodec.H265, Pps265, 1);

    private static byte[] Sets(VideoCodec codec, params byte[][] pictureSets) => codec == VideoCodec.H264
        ? AnnexB([Sps264, .. pictureSets, Slice264(idr: true)])
        : AnnexB([Vps265, Sps265, .. pictureSets, Slice265(irap: true)]);

    [Fact]
    public void The_test_picture_sets_differ_in_nothing_but_their_number()
    {
        // 68 EB: number 0 is the single bit 1. Number 1 is 010 and number 5 is 00110 in its place.
        Assert.Equal(Convert.FromHexString("68ebc3cb22c0"), Pps264);
        Assert.Equal(Convert.FromHexString("685af0f2c8b0"), Pps264Number1);
        Assert.Equal(Convert.FromHexString("6836bc3cb22c"), Pps264Number5);
    }

    [Fact]
    public void The_avcC_record_carries_every_picture_set_ordered_by_number()
    {
        // In the access unit: number 5, number 0, number 1.
        byte[] record = CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, Pps264Number5, Pps264, Pps264Number1)).ConfigurationRecord.ToArray();

        // ISO/IEC 14496-15, AVCDecoderConfigurationRecord: version, profile, compatibility, level,
        // 6 bits set and lengthSizeMinusOne, 3 bits set and numOfSequenceParameterSets (5 bits),
        // each set behind its 16-bit length, numOfPictureParameterSets (8 bits), each behind its
        // 16-bit length, and for the high profiles chroma format, bit depths and the count of
        // sequence parameter set extensions.
        byte[] expected =
        [
            1, 0x64, 0x00, 0x1F, 0xFF, 0xE1, 0, (byte)Sps264.Length, .. Sps264,
            3,
            0, (byte)Pps264.Length, .. Pps264,
            0, (byte)Pps264Number1.Length, .. Pps264Number1,
            0, (byte)Pps264Number5.Length, .. Pps264Number5,
            0xFD, 0xF8, 0xF8, 0,
        ];
        Assert.Equal(expected, record);
    }

    [Fact]
    public void The_hvcC_record_carries_every_picture_set_in_one_array_ordered_by_number()
    {
        byte[] record = CodecConfiguration.FromAnnexB(VideoCodec.H265, Sets(VideoCodec.H265, Pps265Number1, Pps265)).ConfigurationRecord.ToArray();

        // HEVCDecoderConfigurationRecord: numOfArrays, then per array one byte of array_completeness,
        // a reserved bit and the NAL unit type, numNalus (16 bits), and each unit behind its 16-bit length.
        byte[] arrays =
        [
            0xA0, 0, 1, 0, (byte)Vps265.Length, .. Vps265,
            0xA1, 0, 1, 0, (byte)Sps265.Length, .. Sps265,
            0xA2, 0, 2, 0, (byte)Pps265.Length, .. Pps265, 0, (byte)Pps265Number1.Length, .. Pps265Number1,
        ];
        Assert.Equal([3, .. arrays], record[22..]);
    }

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void Every_picture_set_of_the_configuration_is_recognised_and_no_other(VideoCodec codec)
    {
        byte[] number0 = codec == VideoCodec.H264 ? Pps264 : Pps265;
        byte[] number1 = WithPictureSetId(codec, number0, 1);
        byte[] number2 = WithPictureSetId(codec, number0, 2);
        int type = codec == VideoCodec.H264 ? 8 : 34;
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(codec, Sets(codec, number0, number1));

        Assert.True(configuration.HoldsParameterSet(type, number0));
        Assert.True(configuration.HoldsParameterSet(type, number1));
        Assert.False(configuration.HoldsParameterSet(type, number2));
        Assert.Equal([number0, number1], configuration.PictureSets.Select(set => set.ToArray()));
    }

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void Two_configurations_are_equal_when_they_hold_the_same_sets_in_whatever_order_they_came(VideoCodec codec)
    {
        byte[] number0 = codec == VideoCodec.H264 ? Pps264 : Pps265;
        byte[] number1 = WithPictureSetId(codec, number0, 1);
        CodecConfiguration one = CodecConfiguration.FromAnnexB(codec, Sets(codec, number0, number1));
        CodecConfiguration other = CodecConfiguration.FromAnnexB(codec, Sets(codec, number1, number0));

        Assert.Equal(one, other);
        Assert.Equal(one.GetHashCode(), other.GetHashCode());
        Assert.Equal(one.ConfigurationRecord.ToArray(), other.ConfigurationRecord.ToArray());
    }

    [Fact]
    public void Two_configurations_differ_when_anything_but_the_order_differs()
    {
        CodecConfiguration both = CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, Pps264, Pps264Number1));

        // One picture set fewer, one more, one of another number, one with another byte, another sequence set.
        byte[] changed = [.. Pps264Number1];
        changed[^1] ^= 0x10;
        Assert.NotEqual(both, CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, Pps264)));
        Assert.NotEqual(both, CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, Pps264, Pps264Number1, Pps264Number5)));
        Assert.NotEqual(both, CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, Pps264, Pps264Number5)));
        Assert.NotEqual(both, CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, Pps264, changed)));
        Assert.NotEqual(both, CodecConfiguration.FromAnnexB(VideoCodec.H264, AnnexB(OtherSps264, Pps264, Pps264Number1, Slice264(idr: true))));
        Assert.False(both.Equals(null));
    }

    [Fact]
    public void A_picture_set_that_comes_twice_unchanged_is_held_once()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, Pps264, Pps264Number1, Pps264));

        Assert.Equal(2, configuration.PictureSets.Count);
    }

    [Fact]
    public void Two_picture_sets_of_one_number_that_differ_are_refused()
    {
        byte[] changed = [.. Pps264];
        changed[^1] ^= 0x10;

        // Not an ArgumentException: that is how a keyframe without parameter sets is told apart.
        Assert.Throws<InvalidDataException>(() => CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, Pps264, changed)));
    }

    [Fact]
    public void A_picture_set_that_ends_before_its_number_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, [0x68])));
    }

    [Fact]
    public void The_avcC_record_has_room_for_255_picture_sets_and_no_more()
    {
        // H.264 has 256 numbers; numOfPictureParameterSets is one byte.
        byte[][] all = [.. Enumerable.Range(0, 256).Select(id => WithPictureSetId(VideoCodec.H264, Pps264, id))];

        byte[] record = CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, all[..255])).ConfigurationRecord.ToArray();

        Assert.Equal(255, record[8 + Sps264.Length]);
        Assert.Throws<InvalidDataException>(() => CodecConfiguration.FromAnnexB(VideoCodec.H264, Sets(VideoCodec.H264, all)));
    }

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void The_writer_takes_any_picture_set_of_its_configuration_in_a_frame_and_refuses_another(VideoCodec codec)
    {
        byte[] number0 = codec == VideoCodec.H264 ? Pps264 : Pps265;
        byte[] number1 = WithPictureSetId(codec, number0, 1);
        byte[] number2 = WithPictureSetId(codec, number0, 2);
        byte[] slice = codec == VideoCodec.H264 ? Slice264(idr: false) : Slice265(irap: false);
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(codec, Sets(codec, number0, number1)));
        var key = new AccessUnit(new MediaTime(0), true, Sets(codec, number1, number0));

        // The second frame repeats picture set 1 in front of its slice; it is left out of the sample.
        var repeat = new AccessUnit(new MediaTime(3600), false, AnnexB(number1, slice));
        var inspected = FragmentInspector.Read(writer.WriteFragment([key, repeat]));
        Assert.Equal((byte[])[0, 0, 0, (byte)slice.Length, .. slice], inspected.SampleBytes(1));

        var other = new AccessUnit(new MediaTime(7200), true, Sets(codec, number0, number1, number2));
        CodecConfigurationChangedException changed = Assert.Throws<CodecConfigurationChangedException>(() => writer.WriteFragment([other]));
        Assert.Equal(3, changed.NewConfiguration!.PictureSets.Count);
    }

    [FfmpegTheory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void Ffmpeg_reads_every_picture_set_back_from_a_written_file(VideoCodec codec)
    {
        // A reader that is not ours: ffmpeg's MP4 demuxer hands the record to its mp4toannexb
        // filter, which reads the counts and lengths and writes each set out behind a start code in
        // front of the keyframe. A count or a length that is wrong gives other bytes, or none.
        byte[] number0 = codec == VideoCodec.H264 ? Pps264 : Pps265;
        byte[] number1 = WithPictureSetId(codec, number0, 1);
        byte[] number5 = WithPictureSetId(codec, number0, 5);
        byte[] keyframe = Sets(codec, number5, number0, number1);
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(codec, keyframe));
        byte[] fragment = writer.WriteFragment([new AccessUnit(new MediaTime(0), true, keyframe)], new MediaTime(3600)).ToArray();
        string directory = Directory.CreateTempSubdirectory("bullseye-pps-").FullName;
        try
        {
            string file = Path.Combine(directory, "segment.mp4");
            string output = Path.Combine(directory, codec == VideoCodec.H264 ? "out.h264" : "out.h265");
            File.WriteAllBytes(file, [.. writer.CreateInitSegment().ToArray(), .. fragment]);

            string filter = codec == VideoCodec.H264 ? "h264_mp4toannexb" : "hevc_mp4toannexb";
            (int exitCode, string errors) = Ffmpeg.Run("-v", "error", "-i", file, "-c", "copy", "-bsf:v", filter, "-f", codec == VideoCodec.H264 ? "h264" : "hevc", "-y", output);

            Assert.True(exitCode == 0, errors);
            byte[] written = File.ReadAllBytes(output);
            byte[][] sets = [.. NalUnits.Split(written).Select(nal => nal.ToArray()).Where(nal => NalUnits.IsParameterSet(codec, NalUnits.TypeOf(codec, nal)))];
            byte[][] expected = codec == VideoCodec.H264
                ? [Sps264, number0, number1, number5]
                : [Vps265, Sps265, number0, number1, number5];
            Assert.Equal(expected, sets);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

/// <summary>ffmpeg, when it is installed: an independent reader for what the writer writes.</summary>
internal static class Ffmpeg
{
    public static string? SkipReason { get; } = Find() is null ? "ffmpeg is not on the PATH." : null;

    public static (int ExitCode, string Errors) Run(params string[] arguments)
    {
        var start = new ProcessStartInfo(Find()!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
        Task<string> errors = process.StandardError.ReadToEndAsync();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("ffmpeg did not finish within a minute.");
        }

        Task.WaitAll(errors, output);
        return (process.ExitCode, errors.Result);
    }

    private static string? Find()
    {
        string name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }
}

/// <summary>A theory that needs ffmpeg, and is skipped where it is not installed.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class FfmpegTheoryAttribute : TheoryAttribute
{
    public FfmpegTheoryAttribute()
    {
        Skip = Ffmpeg.SkipReason;
    }
}
