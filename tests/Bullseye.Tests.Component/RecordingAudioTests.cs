using System.ComponentModel;
using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Tools.GapCheck;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// Phase 1e, Task 6: a recorded stream with <c>recording.audio</c> on writes the simulator's audio into its segments as
/// track 2: cam2/main carries AAC (16 kHz mono), cam1/main G.711 A-law. The flag is set on the recorder once the stream
/// runs, so it takes effect from the next segment (D3); the first segment is left out of what is checked.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class RecordingAudioTests(ITestOutputHelper output)
{
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(4);

    /// <summary>Records the stream with audio on until it has completed <paramref name="segments"/> segments after the first.</summary>
    private static async Task<(RecordingRun Run, List<string> Files)> RecordAsync(SimulatedStream stream, int segments)
    {
        RecordingRun run = RecordingRun.Start([stream], SegmentLength, withIndex: true);
        StreamPipeline pipeline = Assert.Single(run.Core.Streams);
        pipeline.Recorder.RecordAudio = true;
        await run.UntilAsync(_ => pipeline.Recorder.Counters.SegmentsCompleted >= segments + 1 && pipeline.Recorder.AudioCounters.FramesWritten > 50, TimeSpan.FromSeconds(60), "segments with audio");
        Assert.True(await run.Core.StopAsync(), run.Log);
        List<string> files = RecordingRun.SegmentFiles(run.Root, stream);
        return (run, files);
    }

    [SimulatorFact]
    public async Task Cam2_records_aac_in_its_segments_and_ffmpeg_copies_both_tracks()
    {
        (RecordingRun run, List<string> files) = await RecordAsync(SimulatedStream.Cam2Main, segments: 3);
        await using (run)
        {
            List<string> muxed = [.. Whole(files).Where(file => Streams(file).Contains("aac,audio", StringComparison.Ordinal))];
            Assert.True(muxed.Count >= 2, $"{muxed.Count} of {files.Count} segments have AAC\n{run.Log}");

            foreach (string file in muxed)
            {
                string probed = await Tool("ffprobe", "-v", "error", "-show_entries", "stream=codec_type,codec_name,sample_rate,channels", "-of", "csv=p=0", file);
                Assert.Contains("hevc,video", probed, StringComparison.Ordinal);
                Assert.Contains("aac,audio,16000,1", probed, StringComparison.Ordinal);

                // Both tracks copy into an MP4 of their own, and decode without an error.
                string copy = file + ".copy.mp4";
                await Tool("ffmpeg", "-v", "error", "-y", "-i", file, "-map", "0", "-c", "copy", copy);
                Assert.Contains("aac,audio", Streams(copy), StringComparison.Ordinal);
                Assert.Equal(string.Empty, (await Tool("ffmpeg", "-v", "error", "-i", file, "-map", "0:a", "-f", "null", "-")).Trim());
            }

            // The index has each muxed segment's audio. How much of it is silence filled in, at the segment's edges or
            // inside, is measured here and not hidden: the simulator sends audio without holes.
            using SegmentIndex index = run.ReopenIndex();
            foreach (IndexedSegment segment in index.AllClosed().Skip(1).SkipLast(1))
            {
                SegmentAudioInfo? audio = index.AudioOf(segment.Id);
                Assert.NotNull(audio);
                Assert.Equal("AAC", audio.Format.Codec);
                Assert.NotEmpty(audio.Fragments);
                int filledMs = audio.Filled.Sum(span => span.DurationMs);
                output.WriteLine($"{segment.Id.StartUtc:O}: {audio.Fragments.Count} audio fragments, {audio.Filled.Count} filled span(s), {filledMs} ms filled of {segment.DurationTicks / 90} ms");
                Assert.True(filledMs < 500, $"{filledMs} ms of silence filled in a segment of {segment.DurationTicks / 90} ms");
            }
        }
    }

    [SimulatorFact]
    public async Task Cam1_records_pcma_in_its_segments()
    {
        (RecordingRun run, List<string> files) = await RecordAsync(SimulatedStream.Cam1Main, segments: 2);
        await using (run)
        {
            List<string> muxed = [.. Whole(files).Where(file => Streams(file).Contains("pcm_alaw,audio", StringComparison.Ordinal))];
            Assert.True(muxed.Count >= 1, $"{muxed.Count} of {files.Count} segments have A-law\n{run.Log}");
            foreach (string file in muxed)
            {
                Assert.Contains("h264,video", Streams(file), StringComparison.Ordinal);

                // The mp4 muxer has no tag for G.711 (V6): a copy goes to .mov, as the spike found.
                string copy = file + ".copy.mov";
                await Tool("ffmpeg", "-v", "error", "-y", "-i", file, "-map", "0", "-c", "copy", copy);
                Assert.Contains("pcm_alaw,audio", Streams(copy), StringComparison.Ordinal);
            }
        }
    }

    [SimulatorFact]
    public async Task Gapcheck_reads_cam2s_video_as_before()
    {
        (RecordingRun run, List<string> files) = await RecordAsync(SimulatedStream.Cam2Main, segments: 3);
        await using (run)
        {
            Assert.Contains(files, file => Streams(file).Contains("aac,audio", StringComparison.Ordinal));

            GapReport report = GapScanner.Scan(run.Root, TimeSpan.FromMilliseconds(250));

            Assert.True(report.IsClean, RecordingRun.Describe(report) + "\n" + run.Log);
            Assert.Equal(files.Count, report.Segments);
            Coverage covered = Assert.Single(report.Coverage);
            Assert.True(covered.To - covered.From > TimeSpan.FromSeconds(12), RecordingRun.Describe(report));
        }
    }

    /// <summary>
    /// The segments recorded whole: not the first (the flag was set while it ran) and not the last, which the stop cut short. A
    /// last segment can be a lone keyframe, shorter than any hole the fill rule fills, with an audio track of no frames, and
    /// ffmpeg leaves a track of no packets out of a copy.
    /// </summary>
    private static IEnumerable<string> Whole(List<string> files) => files.Skip(1).SkipLast(1);

    /// <summary>"codec,type" of each stream of a file, one per line (ffprobe keeps its own order of the fields).</summary>
    private static string Streams(string file) =>
        Tool("ffprobe", "-v", "error", "-show_entries", "stream=codec_type,codec_name", "-of", "csv=p=0", file).GetAwaiter().GetResult();

    private static async Task<string> Tool(string name, params string[] arguments)
    {
        var start = new ProcessStartInfo(name) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException($"{name} did not start.");
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException($"{name} is not installed: these tests read the recorded files with ffmpeg and ffprobe.", error);
        }

        using (process)
        {
            Task<string> errors = process.StandardError.ReadToEndAsync();
            string text = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(process.ExitCode == 0, $"{name} failed: {await errors}");
            return text + await errors;
        }
    }
}
