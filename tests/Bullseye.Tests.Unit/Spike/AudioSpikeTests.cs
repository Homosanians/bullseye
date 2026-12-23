using Bullseye.Tests.Unit.Contracts;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.AudioSpike;

namespace Bullseye.Tests.Unit.Spike;

public class AudioSpikeTests
{
    [Fact]
    public void The_check_page_lists_every_codec_of_v1()
    {
        string page = File.ReadAllText(SolutionFiles.File("tools", "AudioSpike", "wwwroot", "check.js"));

        Assert.Equal(["mp4a.40.2", "opus", "flac", "alaw", "ulaw", "mp4a.40.5"], CheckPage.V1Codecs);
        Assert.All(CheckPage.V1Codecs, codec => Assert.Contains($"codec: '{codec}'", page, StringComparison.Ordinal));
    }

    [Fact]
    public void A_run_that_ends_at_its_first_poll_after_the_warm_up_reports_its_cpu_over_the_whole_run()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        TimeSpan cpu = TimeSpan.Zero;
        var window = new CpuWindow(time, TimeSpan.FromSeconds(0.3), () => cpu);

        time.Advance(TimeSpan.FromSeconds(0.25));
        cpu = TimeSpan.FromMilliseconds(100);
        window.Poll();
        time.Advance(TimeSpan.FromSeconds(1.75));
        cpu = TimeSpan.FromMilliseconds(500);
        window.Poll();

        Assert.Equal(25, window.PercentOfOneCore(), 6);
        Assert.True(window.IncludesWarmup);
    }

    [Fact]
    public void A_window_with_two_polls_after_the_warm_up_leaves_the_warm_up_out()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        TimeSpan cpu = TimeSpan.Zero;
        var window = new CpuWindow(time, TimeSpan.FromSeconds(0.3), () => cpu);

        time.Advance(TimeSpan.FromSeconds(0.5));
        cpu = TimeSpan.FromMilliseconds(400);
        window.Poll();
        time.Advance(TimeSpan.FromSeconds(1));
        cpu = TimeSpan.FromMilliseconds(500);
        window.Poll();

        Assert.Equal(10, window.PercentOfOneCore(), 6);
        Assert.False(window.IncludesWarmup);
    }

    [Fact]
    public async Task The_bench_reports_cpu_rss_and_latency_per_encoder()
    {
        var options = new BenchOptions
        {
            Duration = TimeSpan.FromSeconds(1.5),
            Warmup = TimeSpan.FromSeconds(0.3),
            Streams = [1],
            Encoders = [BenchEncoder.Opus, BenchEncoder.Flac, BenchEncoder.Aac],
            Ffmpeg = Path.Combine(AppContext.BaseDirectory, "no-such-ffmpeg"),
        };

        IReadOnlyList<BenchRow> rows = await Bench.RunAsync(options, TimeProvider.System, CancellationToken.None);

        Assert.Equal([BenchEncoder.Opus, BenchEncoder.Flac, BenchEncoder.Aac], rows.Select(row => row.Encoder));
        Assert.All(rows.Take(2), row =>
        {
            Assert.True(double.IsFinite(row.CpuPercentOfOneCore) && row.CpuPercentOfOneCore >= 0, $"{row.Encoder} CPU {row.CpuPercentOfOneCore}");
            Assert.True(row.RssMiB > 0, $"{row.Encoder} RSS {row.RssMiB}");
            Assert.True(double.IsFinite(row.LatencyP50Ms) && row.LatencyP99Ms >= row.LatencyP50Ms, $"{row.Encoder} latency {row.LatencyP50Ms} {row.LatencyP99Ms}");
            Assert.Contains(" % | ", row.ToMarkdown(), StringComparison.Ordinal);
        });
        Assert.True(rows[0].AlgorithmicDelayMs > 0, "Opus has a lookahead");
        Assert.Contains("ffmpeg not found", rows[2].Note, StringComparison.Ordinal);
        Assert.Contains("CPU", Bench.Header, StringComparison.Ordinal);
        Assert.Contains("RSS", Bench.Header, StringComparison.Ordinal);
        Assert.Contains("latency", Bench.Header, StringComparison.Ordinal);
    }
}
