using System.ComponentModel;
using System.Diagnostics;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// Phase 1e, Task 6b (D18): a segment of cam2/main recorded with its AAC, whose audio is then expired in place, still plays
/// as video and still gives a still. The audio is expired by the store as the retention executor does it, and the row is
/// marked; ffmpeg reads the results.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class AudioRetentionTests(ITestOutputHelper output)
{
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(4);

    [SimulatorFact]
    public async Task An_expired_cam2_segment_plays_video_only_and_still_makes_a_still()
    {
        RecordingRun run = RecordingRun.Start([SimulatedStream.Cam2Main], SegmentLength, withIndex: true);
        await using (run)
        {
            StreamPipeline pipeline = Assert.Single(run.Core.Streams);
            pipeline.Recorder.RecordAudio = true;
            await run.UntilAsync(_ => pipeline.Recorder.Counters.SegmentsCompleted >= 3 && pipeline.Recorder.AudioCounters.FramesWritten > 50, TimeSpan.FromSeconds(60), "segments with audio");
            Assert.True(await run.Core.StopAsync(), run.Log);

            var store = new FileSegmentStore(run.Root);
            using SegmentIndex index = run.ReopenIndex();

            // A whole segment with audio: not the first (the flag was set while it ran) and not the last, which the stop cut short.
            IndexedSegment segment = index.AllClosed().Skip(1).SkipLast(1).First(row => index.AudioOf(row.Id)?.Fragments.Count > 0);
            SegmentAudioInfo audio = index.AudioOf(segment.Id)!;
            string file = Path.Combine(run.Root, SegmentPath.For(segment.Id));
            byte[] before = await File.ReadAllBytesAsync(file);
            StillPlace keyframe = index.KeyframeAt(segment.Id.CameraId, segment.Id.Stream, segment.Id.StartUtc.AddSeconds(1))!;

            AudioExpiryOutcome outcome = store.ExpireAudio(segment.Id, audio.Fragments);
            Assert.True(index.AudioExpired(segment.Id, DateTimeOffset.UtcNow));
            output.WriteLine($"{segment.Id.StartUtc:O}: {outcome.Fragments} audio fragments expired, space freed: {outcome.SpaceFreed}");

            byte[] after = await File.ReadAllBytesAsync(file);
            Assert.Equal(before.Length, after.Length);
            Assert.Equal(audio.Fragments.Count, outcome.Fragments);
            Assert.NotNull(index.AudioOf(segment.Id)!.ExpiredAt);
            Assert.Equal(keyframe, index.KeyframeAt(segment.Id.CameraId, segment.Id.Stream, segment.Id.StartUtc.AddSeconds(1)));

            // The raw file still declares its audio track, with no fragment left in it; its video decodes without an error.
            Assert.Contains("aac,audio", await Tool("ffprobe", "-v", "error", "-show_entries", "stream=codec_name,codec_type", "-of", "csv=p=0", file), StringComparison.Ordinal);
            Assert.Equal(string.Empty, (await Tool("ffmpeg", "-v", "error", "-i", file, "-map", "0:v", "-f", "null", "-")).Trim());

            // The video-only view, as playback serves an expired segment, is HEVC alone and decodes without an error.
            string view = Path.Combine(run.Root, "expired-view.mp4");
            await using (FileStream read = File.OpenRead(file))
            await using (FileStream written = File.Create(view))
            {
                await SegmentViews.VideoOnly(read).CopyToAsync(written);
            }

            string streams = await Tool("ffprobe", "-v", "error", "-show_entries", "stream=codec_name,codec_type", "-of", "csv=p=0", view);
            Assert.Contains("hevc,video", streams, StringComparison.Ordinal);
            Assert.DoesNotContain("audio", streams, StringComparison.Ordinal);
            Assert.Equal(string.Empty, (await Tool("ffmpeg", "-v", "error", "-i", view, "-f", "null", "-")).Trim());

            // A still: the init and the keyframe's fragment, cut from the expired file as the still endpoint cuts it.
            string slice = Path.Combine(run.Root, "expired-still.mp4");
            string picture = Path.Combine(run.Root, "expired-still.jpg");
            await using (FileStream read = File.OpenRead(file))
            await using (FileStream written = File.Create(slice))
            {
                await StillSlicer.CopyAsync(read, keyframe, written, CancellationToken.None);
            }

            await Tool("ffmpeg", "-v", "error", "-y", "-i", slice, "-map", "0:v", "-frames:v", "1", picture);
            Assert.True(new FileInfo(picture).Length > 1000, $"The still is {new FileInfo(picture).Length} bytes.");

            // Every video fragment is where it was, byte for byte.
            using var was = new MemoryStream(before);
            using var now = new MemoryStream(after);
            List<TopLevelBox> video = [.. TopLevelBoxes.Walk(was).Where(box => box.TrackId != MuxedInitSegment.AudioTrackId)];
            Assert.Equal(video, TopLevelBoxes.Walk(now).ToList());
            Assert.All(video, box => Assert.True(before.AsSpan((int)box.Offset, (int)box.Size).SequenceEqual(after.AsSpan((int)box.Offset, (int)box.Size))));
        }
    }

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
