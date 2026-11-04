using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tools.Tier2Spike;

/// <summary>
/// V1: the real <see cref="StreamRecorder"/> and <see cref="FileSegmentStore"/> fed at a camera's pace with synthetic
/// H.264 units (real parameter sets, filler slices of a camera's sizes), and a reader that polls the store's files the
/// way tier 2 would (open shared, <see cref="FragmentReader"/> over the whole file) and notes when each frame becomes
/// readable. Latency = readable minus handed to the recorder; the ingest's own delay (the unit is complete when the next
/// one starts, plus the network) comes on top.
/// </summary>
internal static class OpenSegment
{
    // A real 1080p-class SPS and PPS (the unit tests' TestStreams); the slices are filler, nothing is decoded.
    private static readonly byte[] Sps = Convert.FromHexString("6764001facb201405ff2e022000003000200000300641e306490");
    private static readonly byte[] Pps = Convert.FromHexString("68ebc3cb22c0");

    public static int Run(string root, double[] gops, int fps, int seconds, int kbps, int segmentSeconds, int pollMs)
    {
        Console.WriteLine($"V1 open segment: root {root}, {fps} fps, {kbps} kbit/s, {seconds} s per case, segments {segmentSeconds} s, poll {pollMs} ms");
        foreach (double gop in gops)
        {
            Case(Path.Combine(root, $"gop{gop:0.##}-{DateTime.UtcNow:HHmmss}"), gop, fps, seconds, kbps, segmentSeconds, pollMs);
        }

        return 0;
    }

    private static void Case(string dir, double gopSeconds, int fps, int seconds, int kbps, int segmentSeconds, int pollMs)
    {
        Directory.CreateDirectory(dir);
        var store = new FileSegmentStore(dir);
        var recorder = new StreamRecorder("spike", StreamRole.Main, store,
            new StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(segmentSeconds) }, NullLogger.Instance);
        recorder.BeginSession(VideoCodec.H264);

        int frames = seconds * fps;
        int gopFrames = Math.Max(1, (int)Math.Round(gopSeconds * fps));
        int bytesPerFrame = kbps * 1000 / 8 / fps;
        var handed = new long[frames];
        var readable = new long[frames];
        Array.Fill(readable, -1);
        var clock = Stopwatch.StartNew();
        var scanTimes = new List<double>();
        int truncated = 0, scans = 0;
        bool done = false;

        var reader = new Thread(() =>
        {
            int seen = 0;
            while (!Volatile.Read(ref done) || seen < frames)
            {
                long t0 = clock.ElapsedTicks;
                int count = 0;
                foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {
                    try
                    {
                        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
                        FragmentScan scan = FragmentReader.Read(stream);
                        truncated += scan.Truncated ? 1 : 0;
                        count += scan.Fragments.Where(f => f.TrackId == 1).Sum(f => f.SampleCount);
                    }
                    catch (IOException)
                    {
                        // Renamed or not yet there: the next poll sees it.
                    }
                    catch (InvalidDataException)
                    {
                        truncated++;
                    }
                }

                long now = clock.ElapsedTicks;
                scans++;
                scanTimes.Add((now - t0) * 1000.0 / Stopwatch.Frequency);
                for (; seen < Math.Min(count, frames); seen++)
                {
                    readable[seen] = now;
                }

                if (Volatile.Read(ref done) && count >= frames)
                {
                    break;
                }

                Thread.Sleep(pollMs);
                if (Volatile.Read(ref done) && clock.Elapsed.TotalSeconds > seconds + 5)
                {
                    break;
                }
            }
        })
        { IsBackground = true };
        reader.Start();

        var random = new Random(1);
        long origin = MediaTime.FromUtc(DateTimeOffset.UtcNow).Ticks;
        for (int i = 0; i < frames; i++)
        {
            long due = (long)(i * (Stopwatch.Frequency / (double)fps));
            while (clock.ElapsedTicks < due)
            {
                Thread.Sleep(1);
            }

            bool key = i % gopFrames == 0;
            int size = key ? bytesPerFrame * 5 : (int)(bytesPerFrame * (0.7 + (random.NextDouble() * 0.4)));
            byte[] slice = new byte[size];
            random.NextBytes(slice);
            slice[0] = (byte)(key ? 0x65 : 0x41);
            for (int j = 1; j < slice.Length; j++)
            {
                if (slice[j] == 0)
                {
                    slice[j] = 1; // no start code inside the slice
                }
            }

            byte[] data = key ? [0, 0, 0, 1, .. Sps, 0, 0, 0, 1, .. Pps, 0, 0, 0, 1, .. slice] : [0, 0, 0, 1, .. slice];
            handed[i] = clock.ElapsedTicks;
            recorder.Append(new AccessUnit(new MediaTime(origin + (i * (MediaTime.ClockRate / fps))), key, data));
        }

        // Keep the stream going one more group so the last fragment closes, as a live camera would.
        Volatile.Write(ref done, true);
        reader.Join(TimeSpan.FromSeconds(gopSeconds + 10));
        recorder.Complete();

        var latencies = new List<double>();
        for (int i = 0; i < frames; i++)
        {
            if (readable[i] >= 0)
            {
                latencies.Add((readable[i] - handed[i]) * 1000.0 / Stopwatch.Frequency);
            }
        }

        latencies.Sort();
        scanTimes.Sort();
        int files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count();
        Console.WriteLine(
            $"GOP {gopSeconds:0.##} s: frames {frames}, readable before stop {latencies.Count}; latency ms p50 {P(latencies, 0.5):0} p95 {P(latencies, 0.95):0} max {P(latencies, 1):0}; " +
            $"scan of all files ms p50 {P(scanTimes, 0.5):0.00} p95 {P(scanTimes, 0.95):0.00} max {P(scanTimes, 1):0.00} over {scans} polls; " +
            $"scans that met a half-written box {truncated}; files {files}");
    }

    private static double P(List<double> sorted, double q) =>
        sorted.Count == 0 ? double.NaN : sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Count) - 1, 0, sorted.Count - 1)];
}
