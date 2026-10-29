using Bullseye.Tests.Unit.Contracts;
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
