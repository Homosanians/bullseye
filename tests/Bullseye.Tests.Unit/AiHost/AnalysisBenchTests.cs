using Bullseye.Ai.Host.Bench;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// The analysis bench (1f Task 21) on fakes: the fake plate family with an invented text, the executor's fake recording and decoders,
/// readings that step by fixed amounts. Never a real clip or a real plate.
/// </summary>
public sealed class AnalysisBenchTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    /// <summary>An invented text that fits the shipped ru-car format: the read must count under its format and never print.</summary>
    private const string Invented = "X000XX00";

    private readonly string _folder = Directory.CreateTempSubdirectory("bench-").FullName;
    private long _cpuTicks;
    private long _resident = 100L << 20;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task The_bench_runs_the_fake_plate_family_and_prints_every_figure_without_a_read()
    {
        var family = new FakePlateFamily { Reads = [(Invented, 0.95)] };
        using var output = new StringWriter();

        BenchFigures figures = await AnalysisBench.MeasureAsync(Rig(family, new Tier2ExecutorTests.FakeRecording(T0), T0, T0.AddSeconds(9)), Options(jobs: 3), default);
        AnalysisBench.Print(figures, family.ModuleId, output);

        string printed = output.ToString();
        Assert.Equal(3, figures.Jobs.Count);
        Assert.All(figures.Jobs, job => Assert.Equal(Tier2States.Done, job.State));
        Assert.All(figures.Jobs, job => Assert.True(job.CpuSeconds > 0));
        foreach (string row in new[]
        {
            "resident memory before the load", "resident memory loaded", "the pool's own reading of the load", "resident memory after the unload",
            "first job, the models' load included", "job wall", "process CPU per job", "inside the models per job", "the executor's own share per job",
            "GPU seconds per job", "jobs: done / no footage / failed / refused | 3 / 0 / 0 / 0",
            // The vote, kept as the raw record, and apart from it the consensus.
            "reads by format (no text) | ru-car 3", "consensus reads by format (no text) | ru-car 3",
        })
        {
            Assert.Contains(row, printed, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Invented, printed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_models_are_loaded_by_the_first_job_and_unloaded_at_the_end()
    {
        var family = new FakePlateFamily { Reads = [(Invented, 0.95)] };

        BenchFigures figures = await AnalysisBench.MeasureAsync(Rig(family, new Tier2ExecutorTests.FakeRecording(T0), T0, T0.AddSeconds(9)), Options(jobs: 4), default);

        Assert.Equal((1, 1), (family.Loads, family.Unloads));
        Assert.True(figures.ResidentLoaded > figures.ResidentBefore);
    }

    [Fact]
    public void Each_job_reads_its_moments_inside_the_clip_and_the_search_area_given()
    {
        var family = new FakePlateFamily();
        var recording = new Tier2ExecutorTests.FakeRecording(T0);
        AnalysisBenchRig rig = Rig(family, recording, T0, T0.AddSeconds(9));

        Bullseye.Contracts.Ai.Tier2Job job = AnalysisBench.Job(rig, Options(jobs: 1) with { Moments = 3, Area = [0.25f, 0.25f, 0.75f, 0.75f], MinHeight = 30 }, 0);

        Assert.Equal(3, job.MomentsUnixMs.Count);
        Assert.All(job.MomentsUnixMs, moment => Assert.InRange(moment, T0.ToUnixTimeMilliseconds(), T0.AddSeconds(9).ToUnixTimeMilliseconds()));
        Assert.False(job.BoxPath.IsEmpty);
        Assert.Equal("30", job.Settings[Bullseye.Ai.Domain.Plates.PlateModule.MinHeightSetting]);
    }

    [Fact]
    public async Task A_clip_file_is_read_whole_and_the_bench_writes_nothing_beside_it()
    {
        string clip = WriteClip(Path.Combine(_folder, "clip.mp4"));
        string models = Directory.CreateDirectory(Path.Combine(_folder, "models")).FullName;
        string[] before = Listing();

        AnalysisBenchOptions options = Assert.IsType<AnalysisBenchOptions>(AnalysisBench.Parse(["--clip", clip, "--models", models, "--jobs", "2"], TextWriter.Null));
        ClipRecording recording = ClipRecording.Read(options.Clip);
        BenchFigures figures = await AnalysisBench.MeasureAsync(Rig(new FakePlateFamily(), recording, ClipRecording.Origin, recording.End), options, default);

        Assert.Equal(("h264", 640, 360), (recording.Format.Codec, recording.Format.Width, recording.Format.Height));
        Assert.Equal(50, recording.Units.Count);
        Assert.Equal(ClipRecording.Origin.AddSeconds(4.9), recording.End);
        Assert.All(figures.Jobs, job => Assert.Equal(Tier2States.Done, job.State));
        Assert.Equal(before, Listing());
    }

    [Fact]
    public async Task A_window_is_read_from_the_keyframe_before_it_as_the_media_core_reads()
    {
        ClipRecording recording = ClipRecording.Read(WriteClip(Path.Combine(_folder, "clip.mp4")));

        var parts = new List<RecordedPart>();
        await foreach (RecordedPart part in recording.ReadAsync(new RecordedWindow("bench", ClipRecording.Origin.AddSeconds(1.5), ClipRecording.Origin.AddSeconds(2.5), TimeSpan.Zero, null), default))
        {
            parts.Add(part);
        }

        RecordedPart only = Assert.Single(parts);
        Assert.True(only.End);
        Assert.True(only.Units[0].Keyframe);
        Assert.Equal(ClipRecording.Origin.AddSeconds(1), only.Units[0].At);
        Assert.True(only.Units[^1].At < ClipRecording.Origin.AddSeconds(2.5));
        Assert.NotNull(only.Format);
    }

    [Theory]
    [InlineData("--clip", "missing.mp4")]
    [InlineData("--frames", "10")]
    [InlineData("--jobs", "0")]
    [InlineData("--decode", "gpu")]
    [InlineData("--area", "0.5,0.5,0.4,0.9")]
    public void Arguments_the_bench_cannot_use_are_refused(string name, string value)
    {
        string clip = WriteClip(Path.Combine(_folder, "clip.mp4"));
        var args = new List<string> { "--clip", clip, "--models", _folder };
        int at = args.IndexOf(name);
        if (at >= 0)
        {
            args[at + 1] = value;
        }
        else
        {
            args.AddRange([name, value]);
        }

        using var error = new StringWriter();
        Assert.Null(AnalysisBench.Parse(args, error));
        Assert.NotEmpty(error.ToString());
    }

    private AnalysisBenchRig Rig(FakePlateFamily family, IRecordedReader reader, DateTimeOffset from, DateTimeOffset to) => new(
        family,
        reader,
        new Bullseye.Ai.Domain.Decode.StreamFormat(Bullseye.Ai.Domain.Decode.StreamFormat.H264, 1920, 1080, ReadOnlyMemory<byte>.Empty, []),
        from,
        to,
        _ => new FakeDecoder(),
        new Tier2ExecutorTests.FakeJpeg(),
        () => TimeSpan.FromTicks(_cpuTicks += TimeSpan.TicksPerMillisecond * 7),
        () => _resident += 1L << 20,
        new ManualTimeProvider(T0.AddHours(1)));

    private AnalysisBenchOptions Options(int jobs) => new("unused.mp4", _folder, Jobs: jobs);

    private string[] Listing() => [.. Directory.EnumerateFileSystemEntries(_folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

    [Fact]
    public void An_h265_clip_is_read_as_h265()
    {
        ClipRecording recording = ClipRecording.Read(WriteClip(Path.Combine(_folder, "clip.mp4"), VideoCodec.H265));

        Assert.Equal("h265", recording.Format.Codec);
        Assert.Equal(50, recording.Units.Count);
    }

    [Fact]
    public void A_clip_over_the_limit_is_refused_with_a_reason_and_not_read()
    {
        string clip = WriteClip(Path.Combine(_folder, "clip.mp4"));

        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => ClipRecording.Read(clip, maxBytes: 100));

        Assert.Contains("cut a shorter one", refused.Message, StringComparison.Ordinal);
    }

    private static byte[] Key(VideoCodec codec) => codec == VideoCodec.H264 ? TestStreams.Keyframe264() : TestStreams.Keyframe265();

    /// <summary>A fragmented MP4 as the recorder writes it: 5 s at 10 fps, a keyframe every second, one fragment per second.</summary>
    private static string WriteClip(string path, VideoCodec codec = VideoCodec.H264)
    {
        const long Frame = MediaTime.ClockRate / 10;
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(codec, Key(codec)));
        using FileStream file = File.Create(path);
        file.Write(writer.CreateInitSegment().Span);
        for (int second = 0; second < 5; second++)
        {
            var units = new List<AccessUnit>();
            for (int i = 0; i < 10; i++)
            {
                long at = ((second * 10) + i) * Frame;
                units.Add(new AccessUnit(new MediaTime(at), i == 0, i == 0 ? Key(codec) : (codec == VideoCodec.H264 ? TestStreams.Delta264() : TestStreams.Delta265())));
            }

            file.Write(writer.WriteFragment(units, new MediaTime((second + 1) * 10 * Frame)).Span);
        }

        return path;
    }
}
