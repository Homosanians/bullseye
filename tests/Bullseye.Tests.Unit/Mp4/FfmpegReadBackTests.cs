using System.Diagnostics;
using System.Globalization;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// A real stream through the writer and back out through readers that are not ours. ffmpeg encodes
/// two seconds of a test picture the way a camera does (no B-frames, a keyframe every second with
/// its parameter sets in front); the writer makes a file of it, once the way the recorder does (a
/// fragment per group of pictures) and once the way live view does (a fragment per frame);
/// ffprobe reads the timing and the sync flags back from the boxes, and ffmpeg decodes every
/// picture. Skipped where ffmpeg, ffprobe or the two encoders are not installed.
/// </summary>
public class FfmpegReadBackTests
{
    internal const int Frames = 50;
    internal const int Frame = 3_600;
    internal const int Width = 320;
    internal const int Height = 240;

    // Encoded once per codec and used by both shapes of file.
    internal static readonly Lazy<Source> H264Source = new(() => Encode(VideoCodec.H264));
    internal static readonly Lazy<Source> H265Source = new(() => Encode(VideoCodec.H265));

    [MediaToolsTheory]
    [InlineData(VideoCodec.H264, false)]
    [InlineData(VideoCodec.H264, true)]
    [InlineData(VideoCodec.H265, false)]
    [InlineData(VideoCodec.H265, true)]
    public void Ffmpeg_decodes_every_frame_of_a_written_stream_and_ffprobe_reads_its_timing_back(VideoCodec codec, bool oneFragmentPerFrame)
    {
        string directory = Directory.CreateTempSubdirectory("bullseye-readback-").FullName;
        try
        {
            Source source = (codec == VideoCodec.H264 ? H264Source : H265Source).Value;
            long start = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero)).Ticks;
            List<AccessUnit> units = AccessUnits(codec, source.AnnexB, start);
            Assert.Equal(Frames, units.Count);
            int[] keyframes = [.. Enumerable.Range(0, Frames).Where(i => units[i].IsKeyframe)];
            Assert.Equal([0, 25], keyframes);

            string file = Path.Combine(directory, "written.mp4");
            var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(codec, units[0].Data));
            using (FileStream output = File.Create(file))
            {
                output.Write(writer.CreateInitSegment().Span);
                foreach ((List<AccessUnit> fragment, MediaTime? next) in oneFragmentPerFrame ? PerFrame(units) : PerGroup(units, keyframes))
                {
                    output.Write(writer.WriteFragment(fragment, next, allowDeltaStart: oneFragmentPerFrame).Span);
                }
            }

            Assert.Equal(new MediaTime(start + ((long)Frames * Frame)), writer.End);

            // Decoding reports nothing: no missing reference, no broken sample, no bad box.
            (int exitCode, _, string errors) = MediaTools.Run("ffmpeg", "-v", "error", "-i", file, "-f", "null", "-");
            Assert.True(exitCode == 0 && errors.Length == 0, errors);

            (exitCode, string counted, errors) = MediaTools.Run(
                "ffprobe", "-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames,time_base,codec_tag_string", "-of", "default=nw=1", file);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            Assert.Contains($"nb_read_frames={Frames}", counted, StringComparison.Ordinal);
            Assert.Contains("time_base=1/90000", counted, StringComparison.Ordinal);
            Assert.Contains($"codec_tag_string={(codec == VideoCodec.H264 ? "avc1" : "hvc1")}", counted, StringComparison.Ordinal);

            // Decode time and duration of every sample, and which ones are sync samples, as the
            // demuxer takes them from tfdt and trun.
            (exitCode, string packets, errors) = MediaTools.Run(
                "ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts,dts,duration,flags", "-of", "csv=p=0", file);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            string[][] rows = [.. packets.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(row => row.Split(','))];
            Assert.Equal(Frames, rows.Length);
            Assert.Equal(Enumerable.Range(0, Frames).Select(i => (long)i * Frame), rows.Select(row => long.Parse(row[0], CultureInfo.InvariantCulture)));
            Assert.Equal(rows.Select(row => row[0]), rows.Select(row => row[1]));
            Assert.All(rows, row => Assert.Equal("3600", row[2]));
            Assert.Equal(keyframes, Enumerable.Range(0, Frames).Where(i => rows[i][3].StartsWith('K')));

            // The pictures that come out of the file are the pictures that went in.
            Assert.Equal(Frames * Width * Height, source.Pictures.Length);
            Assert.True(source.Pictures.AsSpan().SequenceEqual(Pictures(directory, file)), "The decoded pictures differ from the source's.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Two seconds of the test picture as a camera would send them, and the pictures a decoder makes of them.</summary>
    private static Source Encode(VideoCodec codec)
    {
        string directory = Directory.CreateTempSubdirectory("bullseye-readback-").FullName;
        try
        {
            string path = Path.Combine(directory, codec == VideoCodec.H264 ? "source.h264" : "source.h265");
            string[] encoder = codec == VideoCodec.H264
                ? ["-c:v", "libx264", "-preset", "veryfast", "-bf", "0", "-g", "25", "-keyint_min", "25", "-sc_threshold", "0", "-f", "h264"]
                : ["-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "bframes=0:keyint=25:min-keyint=25:scenecut=0:open-gop=0:repeat-headers=1:log-level=error", "-f", "hevc"];
            (int exitCode, _, string errors) = MediaTools.Run(
                "ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", $"testsrc=size={Width}x{Height}:rate=25", "-frames:v", $"{Frames}", "-pix_fmt", "yuv420p", .. encoder, "-y", path]);
            Assert.True(exitCode == 0, errors);
            return new Source(File.ReadAllBytes(path), Pictures(directory, path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Every picture of a file as 8-bit luma, one after the other.</summary>
    internal static byte[] Pictures(string directory, string input)
    {
        string output = Path.Combine(directory, "pictures.gray");
        (int exitCode, _, string errors) = MediaTools.Run("ffmpeg", "-v", "error", "-i", input, "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "gray", "-y", output);
        Assert.True(exitCode == 0 && errors.Length == 0, errors);
        return File.ReadAllBytes(output);
    }

    /// <summary>
    /// Cuts an Annex B stream into frames at 25 per second. A frame is one slice here, which is
    /// what both encoders write at this size: the NAL units in front of a slice (parameter sets,
    /// SEI) belong to its frame.
    /// </summary>
    internal static List<AccessUnit> AccessUnits(VideoCodec codec, byte[] annexB, long start)
    {
        var units = new List<AccessUnit>();
        var pending = new List<byte[]>();
        foreach (byte[] nal in NalUnits.Split(annexB).Select(nal => nal.ToArray()))
        {
            pending.Add(nal);
            int type = NalUnits.TypeOf(codec, nal);
            bool slice = codec == VideoCodec.H264 ? type is 1 or 5 : type < 32;
            if (slice)
            {
                // first_mb_in_slice is 0, or first_slice_segment_in_pic_flag is set: the frame is one slice.
                Assert.True((nal[codec == VideoCodec.H264 ? 1 : 2] & 0x80) != 0, "A frame of more than one slice.");
                bool keyframe = NalUnits.IsKeyframeNal(codec, type);
                units.Add(new AccessUnit(new MediaTime(start + ((long)units.Count * Frame)), keyframe, TestStreams.AnnexB([.. pending])));
                pending.Clear();
            }
        }

        Assert.Empty(pending);
        return units;
    }

    /// <summary>The recorder's fragments: one per group of pictures, each ending where the next starts.</summary>
    private static IEnumerable<(List<AccessUnit> Fragment, MediaTime? Next)> PerGroup(List<AccessUnit> units, int[] keyframes)
    {
        for (int i = 0; i < keyframes.Length; i++)
        {
            int end = i + 1 < keyframes.Length ? keyframes[i + 1] : units.Count;
            yield return (units[keyframes[i]..end], end < units.Count ? units[end].Time : null);
        }
    }

    internal sealed record Source(byte[] AnnexB, byte[] Pictures);

    /// <summary>Live view's fragments: one per frame, each ending where the next frame starts.</summary>
    private static IEnumerable<(List<AccessUnit> Fragment, MediaTime? Next)> PerFrame(List<AccessUnit> units)
    {
        for (int i = 0; i < units.Count; i++)
        {
            yield return ([units[i]], i + 1 < units.Count ? units[i + 1].Time : null);
        }
    }
}

/// <summary>ffmpeg and ffprobe, when they are installed with the encoders the read-back test needs.</summary>
internal static class MediaTools
{
    public static string? SkipReason { get; } = WhyNot();

    public static (int ExitCode, string Output, string Errors) Run(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(Find(tool)!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"{tool} did not start.");
        Task<string> errors = process.StandardError.ReadToEndAsync();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{tool} did not finish within a minute.");
        }

        Task.WaitAll(errors, output);
        return (process.ExitCode, output.Result, errors.Result);
    }

    private static string? WhyNot()
    {
        if (Find("ffmpeg") is null || Find("ffprobe") is null)
        {
            return "ffmpeg and ffprobe are not both on the PATH.";
        }

        string encoders = Run("ffmpeg", "-hide_banner", "-encoders").Output;
        return encoders.Contains("libx264", StringComparison.Ordinal) && encoders.Contains("libx265", StringComparison.Ordinal)
            ? null
            : "ffmpeg has no libx264 or no libx265 encoder.";
    }

    private static string? Find(string tool)
    {
        string name = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }
}

/// <summary>A theory that needs ffmpeg, ffprobe and their H.264 and H.265 encoders, and is skipped without them.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class MediaToolsTheoryAttribute : TheoryAttribute
{
    public MediaToolsTheoryAttribute()
    {
        Skip = MediaTools.SkipReason;
    }
}

/// <summary>A fact that needs ffmpeg, ffprobe and their H.264 and H.265 encoders, and is skipped without them.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class MediaToolsFactAttribute : FactAttribute
{
    public MediaToolsFactAttribute()
    {
        Skip = MediaTools.SkipReason;
    }
}
