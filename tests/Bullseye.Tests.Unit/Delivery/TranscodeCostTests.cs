using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Bullseye.Media.Audio;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Audio;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>
/// The audio spike's cost check again with the real code: the CPU of 1 and 16 live transcodes, each a stream's
/// <see cref="AudioTranscodes"/> transcode fed 20 ms A-law frames at 8 kHz in real time, with one listener taking the
/// Opus it makes. The floor is the same run with an encoder that encodes nothing (one constant packet a frame): A-law
/// decoding, pacing, the hubs and the listener. CPU is the process's processor time from 2 s in to the end, in % of one
/// core for all streams together; net is Opus less the floor.
/// <para>
/// A measurement, not a check: it runs only with <c>BULLSEYE_TRANSCODE_BENCH=1</c>
/// (<c>dotnet test tests/Bullseye.Tests.Unit -c Release --filter FullyQualifiedName~TranscodeCostTests</c>), for
/// <c>BULLSEYE_TRANSCODE_BENCH_SECONDS</c> a run (30 by default), and prints its table.
/// </para>
/// </summary>
public class TranscodeCostTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Warmup = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(20);

    [SkippableBenchFact]
    public async Task The_cost_of_live_transcodes_is_measured_at_1_and_16_streams()
    {
        TimeSpan length = TimeSpan.FromSeconds(int.Parse(Environment.GetEnvironmentVariable("BULLSEYE_TRANSCODE_BENCH_SECONDS") ?? "30", CultureInfo.InvariantCulture));
        var rows = new List<string>
        {
            $"{Environment.ProcessorCount} logical processors; {System.Runtime.InteropServices.RuntimeInformation.OSDescription}; .NET {Environment.Version}; {length.TotalSeconds:0} s a run",
            "| Encoder | Streams | CPU, gross | CPU, net of the floor | Frame p50 / p99 |",
            "| --- | --- | --- | --- | --- |",
        };
        foreach (int streams in new[] { 1, 16 })
        {
            (double floor, _, _) = await RunAsync(streams, length, (_, channels) => new FloorEncoder(channels));
            (double opus, double p50, double p99) = await RunAsync(streams, length, AudioTranscodes.NewOpusEncoder);
            rows.Add($"| none (the floor) | {streams} | {floor:F1} % | - | - |");
            rows.Add($"| Opus (Concentus, managed, 24 kbit/s, 20 ms) | {streams} | {opus:F1} % | {opus - floor:F1} % | {p50:F3} / {p99:F3} ms |");
        }

        foreach (string row in rows)
        {
            output.WriteLine(row);
        }

        if (Environment.GetEnvironmentVariable("BULLSEYE_TRANSCODE_BENCH_OUT") is { Length: > 0 } path)
        {
            await File.WriteAllLinesAsync(path, rows);
        }
    }

    /// <summary>One run: the CPU in % of one core from the warm-up on, and the transcode time of a frame (p50, p99, in ms).</summary>
    private static async Task<(double Cpu, double P50, double P99)> RunAsync(int streams, TimeSpan length, Func<int, int, IAudioEncoder> newEncoder)
    {
        using var meter = new Meter("Bullseye.Tests.TranscodeCost");
        var frameTimes = new List<double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == meter && instrument.Name == "bullseye.audio.transcode.seconds")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, value, _, _) =>
        {
            lock (frameTimes)
            {
                frameTimes.Add(value * 1000);
            }
        });
        listener.Start();

        using var transcodes = new AudioTranscodes(newEncoder, TimeProvider.System, NullLogger<AudioTranscodes>.Instance, meter);
        using var stop = new CancellationTokenSource();
        var tasks = new List<Task>();
        var leases = new List<IAudioPipeLease>();
        short[] tone = AudioRig.Tone(8000, 440, 8000, 8000);
        byte[] alaw = new byte[tone.Length];
        G711.Encode(AudioCodecs.Pcma, tone, alaw);
        DateTimeOffset start = DateTimeOffset.UtcNow;
        for (int s = 0; s < streams; s++)
        {
            var hub = new AudioHub(budget: null);
            hub.BeginSession(TranscodingPipeTests.Pcma);
            IAudioPipeLease lease = transcodes.Acquire($"cam{s}", StreamRole.Main, hub, TranscodingPipeTests.Pcma, AudioTranscodes.Opus)!;
            leases.Add(lease);
            AudioSubscription subscription = (await lease.SubscribeAsync(start))!;
            tasks.Add(Task.Run(() => FeedAsync(hub, alaw, start, stop.Token)));
            tasks.Add(Task.Run(() => TakeAsync(subscription, stop.Token)));
        }

        using Process self = Process.GetCurrentProcess();
        await Task.Delay(Warmup);
        self.Refresh();
        TimeSpan cpuFrom = self.TotalProcessorTime;
        long from = Stopwatch.GetTimestamp();
        await Task.Delay(length - Warmup);
        self.Refresh();
        double cpu = (self.TotalProcessorTime - cpuFrom).TotalSeconds / Stopwatch.GetElapsedTime(from).TotalSeconds * 100;
        await stop.CancelAsync();
        await Task.WhenAll(tasks);
        foreach (IAudioPipeLease lease in leases)
        {
            lease.Dispose();
        }

        listener.Dispose();
        double[] sorted;
        lock (frameTimes)
        {
            sorted = [.. frameTimes.Order()];
        }

        return (cpu, sorted.Length == 0 ? 0 : sorted[sorted.Length / 2], sorted.Length == 0 ? 0 : sorted[(int)(sorted.Length * 0.99)]);
    }

    /// <summary>20 ms frames in real time: as many as are due, then a short wait.</summary>
    private static async Task FeedAsync(AudioHub hub, byte[] alaw, DateTimeOffset start, CancellationToken stop)
    {
        long began = Stopwatch.GetTimestamp();
        long sent = 0;
        MediaTime origin = MediaTime.FromUtc(start);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                long due = (long)(Stopwatch.GetElapsedTime(began) / Frame);
                for (; sent < due; sent++)
                {
                    int at = (int)(sent * 160 % (alaw.Length - 160));
                    hub.Publish(new AudioUnit(new MediaTime(origin.Ticks + (sent * 1800)), 160, alaw.AsMemory(at, 160)));
                }

                await Task.Delay(5, stop);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task TakeAsync(AudioSubscription subscription, CancellationToken stop)
    {
        try
        {
            while (await subscription.Frames.WaitToReadAsync(stop))
            {
                while (subscription.Frames.TryRead(out AudioUnit? unit))
                {
                    subscription.Taken(unit);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            subscription.Dispose();
        }
    }

    /// <summary>Encodes nothing: one constant packet a 20 ms frame, so the hubs and the listener carry what Opus would.</summary>
    private sealed class FloorEncoder(int channels) : IAudioEncoder
    {
        private static readonly byte[] Packet = [0xF8, 0xFF, 0xFE];
        private int _held;

        public string Codec => "opus";

        public int SampleRate => 48000;

        public int Channels => channels;

        public int FrameSamples => 960;

        public ReadOnlyMemory<byte> SampleEntryConfiguration => ReadOnlyMemory<byte>.Empty;

        public IReadOnlyList<EncodedAudio> Encode(ReadOnlySpan<short> pcm)
        {
            _held += pcm.Length / channels;
            var frames = new List<EncodedAudio>();
            for (; _held >= 160; _held -= 160)
            {
                frames.Add(new EncodedAudio(Packet, 960));
            }

            return frames;
        }

        public IReadOnlyList<EncodedAudio> Flush() => [];

        public void Dispose()
        {
        }
    }
}

/// <summary>A measurement that runs only when <c>BULLSEYE_TRANSCODE_BENCH=1</c>.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SkippableBenchFactAttribute : FactAttribute
{
    public SkippableBenchFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BULLSEYE_TRANSCODE_BENCH") != "1")
        {
            Skip = "A measurement: set BULLSEYE_TRANSCODE_BENCH=1 to run it.";
        }
    }
}
