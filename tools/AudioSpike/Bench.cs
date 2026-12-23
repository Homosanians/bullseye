using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Bullseye.Tools.AudioSpike;

public enum BenchEncoder
{
    /// <summary>No encoder: the A-law decode and the pacing alone, the floor under the in-process rows.</summary>
    None,
    Opus,
    Flac,
    Aac,
}

public sealed class BenchOptions
{
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>CPU is counted from the end of the warm-up (JIT, ffmpeg's start) to the end of the run.</summary>
    public TimeSpan Warmup { get; init; } = TimeSpan.FromSeconds(2);

    public IReadOnlyList<int> Streams { get; init; } = [1, 16];

    public IReadOnlyList<BenchEncoder> Encoders { get; init; } = [BenchEncoder.None, BenchEncoder.Opus, BenchEncoder.Flac, BenchEncoder.Aac];

    public string Ffmpeg { get; init; } = "ffmpeg";

    /// <summary>The AAC command of the brief, with -loglevel error and -flush_packets 1 (without it the pipe holds 32 KiB, seconds of AAC).</summary>
    public static readonly string[] AacArguments =
        ["-hide_banner", "-loglevel", "error", "-f", "alaw", "-ar", "8000", "-i", "-", "-c:a", "aac", "-b:a", "32k", "-flush_packets", "1", "-f", "adts", "-"];

    public static BenchEncoder ParseEncoder(string name) => Enum.Parse<BenchEncoder>(name, ignoreCase: true);
}

/// <summary>One row of V4: an encoder at a number of streams.</summary>
public sealed record BenchRow(
    BenchEncoder Encoder,
    int Streams,
    double CpuPercentOfOneCore,
    double RssMiB,
    double LatencyP50Ms,
    double LatencyP99Ms,
    double AlgorithmicDelayMs,
    string Note)
{
    public double CpuPercentPerStream => CpuPercentOfOneCore / Streams;

    public string ToMarkdown() => string.Create(CultureInfo.InvariantCulture,
        $"| {Encoder} | {Streams} | {CpuPercentOfOneCore:0.00} % | {CpuPercentPerStream:0.000} % | {RssMiB:0.0} MiB | {LatencyP50Ms:0.00} / {LatencyP99Ms:0.00} ms | {AlgorithmicDelayMs:0.0} ms | {Note} |");
}

/// <summary>
/// V4: 8 kHz mono G.711 A-law in, 20 ms frames paced in real time, one task (or one ffmpeg) per stream, as a camera's
/// audio would arrive. CPU is the process's (Opus, FLAC) or the children's (AAC) processor time over the measured span.
/// </summary>
public static class Bench
{
    public const string Header = "| Encoder | Streams | CPU, % of one core (all streams) | CPU per stream | RSS | Added latency p50 / p99 | Algorithmic delay | Notes |";
    public const string Rule = "| --- | --- | --- | --- | --- | --- | --- | --- |";

    private const int FrameSamples = 160;
    private static readonly TimeSpan FramePeriod = TimeSpan.FromMilliseconds(20);

    public static string Environment()
    {
        string cpu = "unknown CPU";
        if (File.Exists("/proc/cpuinfo"))
        {
            cpu = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[1].Trim() ?? cpu;
        }
        else if (System.Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") is { } id)
        {
            cpu = id;
        }

        return $"CPU: {cpu}; {System.Environment.ProcessorCount} logical processors visible; {RuntimeInformation.OSDescription}; .NET {System.Environment.Version}; Concentus {typeof(Concentus.OpusCodecFactory).Assembly.GetName().Version}";
    }

    public static async Task<IReadOnlyList<BenchRow>> RunAsync(BenchOptions options, TimeProvider time, CancellationToken cancellation)
    {
        var rows = new List<BenchRow>();
        foreach (BenchEncoder encoder in options.Encoders)
        {
            foreach (int streams in options.Streams)
            {
                rows.Add(encoder == BenchEncoder.Aac
                    ? await RunFfmpegAsync(options, streams, time, cancellation)
                    : await RunInProcessAsync(options, encoder, streams, time, cancellation));
            }
        }

        return rows;
    }

    private static byte[] Feed(int stream) => G711.ALaw(Synth.ToneWithClicks(8000, 10, hz: 300 + 40 * stream, seed: stream + 1));

    private static async Task<BenchRow> RunInProcessAsync(BenchOptions options, BenchEncoder encoder, int streams, TimeProvider time, CancellationToken cancellation)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        using var self = Process.GetCurrentProcess();
        self.Refresh();
        long rssBefore = self.WorkingSet64;
        var latencies = new List<double>[streams];
        double algorithmic = 0;
        var measure = new CpuWindow(time, options.Warmup, () => { self.Refresh(); return self.TotalProcessorTime; });
        long peak = rssBefore;

        var tasks = new Task[streams];
        for (int s = 0; s < streams; s++)
        {
            int stream = s;
            latencies[stream] = [];
            byte[] feed = Feed(stream);
            Func<short[], int> encode;
            switch (encoder)
            {
                case BenchEncoder.Opus:
                    var opus = new OpusFrames(8000, 24000);
                    algorithmic = opus.Lookahead * 1000.0 / 8000;
                    encode = pcm => opus.Encode(pcm).Length;
                    break;
                case BenchEncoder.Flac:
                    var flac = new FlacEncoder(8000, FrameSamples);
                    encode = pcm => flac.EncodeFrame(pcm).Length;
                    break;
                default:
                    encode = pcm => pcm.Length;
                    break;
            }

            tasks[stream] = Task.Run(async () =>
            {
                var pcm = new short[FrameSamples];
                await Paced(options.Duration, time, frame =>
                {
                    long arrived = time.GetTimestamp();
                    int offset = frame * FrameSamples % (feed.Length - FrameSamples);
                    for (int i = 0; i < FrameSamples; i++)
                    {
                        pcm[i] = G711.ALawDecode(feed[offset + i]);
                    }

                    encode(pcm);
                    latencies[stream].Add(time.GetElapsedTime(arrived).TotalMilliseconds);
                }, cancellation);
            }, cancellation);
        }

        Task all = Task.WhenAll(tasks);
        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(TimeSpan.FromMilliseconds(250), time, cancellation));
            measure.Poll();
            self.Refresh();
            peak = Math.Max(peak, self.WorkingSet64);
        }

        await all;
        double cpu = measure.PercentOfOneCore();
        (double p50, double p99) = Percentiles(latencies.SelectMany(l => l));
        string note = encoder switch
        {
            BenchEncoder.Opus => "Concentus (managed), 24 kbit/s, 20 ms frames, complexity default; the process's CPU and its RSS",
            BenchEncoder.Flac => "the spike's FLAC writer, 160-sample blocks, fixed predictors; the process's CPU and its RSS",
            _ => "A-law decode and pacing only: the floor under the Opus and FLAC rows",
        };
        return new BenchRow(encoder, streams, cpu, peak / 1048576.0, p50, p99, algorithmic, $"{note} (RSS before the run {rssBefore / 1048576.0:0.0} MiB){WarmupNote(measure)}");
    }

    private static async Task<BenchRow> RunFfmpegAsync(BenchOptions options, int streams, TimeProvider time, CancellationToken cancellation)
    {
        var processes = new List<Process>();
        var latencies = new List<double>[streams];
        var tasks = new List<Task>();
        try
        {
            for (int s = 0; s < streams; s++)
            {
                var start = new ProcessStartInfo(options.Ffmpeg)
                {
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                foreach (string argument in BenchOptions.AacArguments)
                {
                    start.ArgumentList.Add(argument);
                }

                Process process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start");
                processes.Add(process);
                _ = process.StandardError.ReadToEndAsync(cancellation);
                latencies[s] = [];
                tasks.Add(DriveFfmpegAsync(process, Feed(s), latencies[s], options.Duration, time, cancellation));
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            foreach (Process process in processes)
            {
                process.Kill();
                process.Dispose();
            }

            return new BenchRow(BenchEncoder.Aac, streams, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, $"ffmpeg not found at '{options.Ffmpeg}'");
        }

        // A process that has exited can no longer be read: its last reading stands, so the sum never goes back.
        var lastCpu = new TimeSpan[processes.Count];
        TimeSpan Children()
        {
            for (int i = 0; i < processes.Count; i++)
            {
                try
                {
                    processes[i].Refresh();
                    lastCpu[i] = TimeSpan.FromTicks(Math.Max(lastCpu[i].Ticks, processes[i].TotalProcessorTime.Ticks));
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                }
            }

            return lastCpu.Aggregate(TimeSpan.Zero, (sum, cpu) => sum + cpu);
        }

        var measure = new CpuWindow(time, options.Warmup, Children);
        Task all = Task.WhenAll(tasks);
        long peakRss = 0;
        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(TimeSpan.FromMilliseconds(250), time, cancellation));
            measure.Poll();
            peakRss = Math.Max(peakRss, processes.Sum(PeakRss));
        }

        await all;
        foreach (Process process in processes)
        {
            await process.WaitForExitAsync(cancellation);
            process.Dispose();
        }

        (double p50, double p99) = Percentiles(latencies.SelectMany(l => l));
        return new BenchRow(BenchEncoder.Aac, streams, measure.PercentOfOneCore(), peakRss / 1048576.0, p50, p99, 1024 * 1000.0 / 8000,
            $"one ffmpeg per stream: {string.Join(' ', BenchOptions.AacArguments)}; CPU and RSS (VmHWM, summed) of the ffmpeg processes; latency from a frame's last input sample written to the ADTS frame read{WarmupNote(measure)}");
    }

    private static long PeakRss(Process process)
    {
        try
        {
            string status = $"/proc/{process.Id}/status";
            if (File.Exists(status))
            {
                string? line = File.ReadLines(status).FirstOrDefault(l => l.StartsWith("VmHWM:", StringComparison.Ordinal));
                if (line is not null)
                {
                    return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture) * 1024;
                }
            }

            process.Refresh();
            return process.PeakWorkingSet64;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            return 0;
        }
    }

    private static async Task DriveFfmpegAsync(Process process, byte[] feed, List<double> latencies, TimeSpan duration, TimeProvider time, CancellationToken cancellation)
    {
        var written = new List<long>();
        Stream input = process.StandardInput.BaseStream;
        Stream output = process.StandardOutput.BaseStream;
        Task reader = Task.Run(async () =>
        {
            var buffer = new List<byte>();
            var chunk = new byte[4096];
            int frame = 0;
            while (true)
            {
                int read = await output.ReadAsync(chunk, cancellation);
                if (read == 0)
                {
                    return;
                }

                long now = time.GetTimestamp();
                buffer.AddRange(chunk.AsSpan(0, read));
                while (buffer.Count >= 7)
                {
                    int length = ((buffer[3] & 3) << 11) | (buffer[4] << 3) | (buffer[5] >> 5);
                    if (buffer.Count < length)
                    {
                        break;
                    }

                    buffer.RemoveRange(0, length);
                    // Frame k (k >= 1) holds input samples [(k-1)*1024, k*1024): it is due once the frame with sample k*1024-1 is in.
                    if (frame >= 1)
                    {
                        int due = (frame * 1024 - 1) / FrameSamples;
                        lock (written)
                        {
                            if (due < written.Count)
                            {
                                latencies.Add(time.GetElapsedTime(written[due], now).TotalMilliseconds);
                            }
                        }
                    }

                    frame++;
                }
            }
        }, cancellation);

        await Paced(duration, time, frame =>
        {
            int offset = frame * FrameSamples % (feed.Length - FrameSamples);
            input.Write(feed, offset, FrameSamples);
            input.Flush();
            lock (written)
            {
                written.Add(time.GetTimestamp());
            }
        }, cancellation);
        input.Close();
        await reader;
    }

    /// <summary>Calls <paramref name="tick"/> with frame 0, 1, 2 ... every 20 ms of the clock, for <paramref name="duration"/>.</summary>
    private static async Task Paced(TimeSpan duration, TimeProvider time, Action<int> tick, CancellationToken cancellation)
    {
        long start = time.GetTimestamp();
        int frames = (int)(duration / FramePeriod);
        for (int frame = 0; frame < frames; frame++)
        {
            TimeSpan due = FramePeriod * frame - time.GetElapsedTime(start);
            if (due > TimeSpan.Zero)
            {
                await Task.Delay(due, time, cancellation);
            }

            tick(frame);
        }
    }

    private static string WarmupNote(CpuWindow measure) => measure.IncludesWarmup ? "; CPU over the whole run, warm-up included" : "";

    private static (double P50, double P99) Percentiles(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return sorted.Length == 0
            ? (double.NaN, double.NaN)
            : (sorted[(int)(sorted.Length * 0.5)], sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.99))]);
    }
}

/// <summary>
/// Processor time over the span from the end of the warm-up to the last poll, as a percentage of one core. On a starved machine the run can
/// end at its first poll after the warm-up; the span is then the whole run, warm-up included, rather than no figure at all.
/// </summary>
internal sealed class CpuWindow(TimeProvider time, TimeSpan warmup, Func<TimeSpan> read)
{
    private readonly long _started = time.GetTimestamp();
    private readonly TimeSpan _cpuStarted = read();
    private long _from;
    private TimeSpan _cpuFrom;
    private long _to;
    private TimeSpan _cpuTo;

    /// <summary>Whether the figure counts the warm-up too, because no span after it was measured.</summary>
    public bool IncludesWarmup => _from == 0 || _to <= _from;

    public void Poll()
    {
        long now = time.GetTimestamp();
        TimeSpan cpu = read();
        if (_from == 0 && time.GetElapsedTime(_started, now) >= warmup)
        {
            _from = now;
            _cpuFrom = cpu;
        }

        _to = now;
        _cpuTo = cpu;
    }

    public double PercentOfOneCore()
    {
        (long from, TimeSpan cpuFrom) = IncludesWarmup ? (_started, _cpuStarted) : (_from, _cpuFrom);
        if (_to <= from)
        {
            return double.NaN;
        }

        return (_cpuTo - cpuFrom).TotalMilliseconds / time.GetElapsedTime(from, _to).TotalMilliseconds * 100;
    }
}
