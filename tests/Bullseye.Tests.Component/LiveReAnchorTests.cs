using System.Text;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Tools.GapCheck;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// Task 73: a camera that delivers in bursts and whose timestamps jump (leap/main: 8 s forward every 140 frames) makes the
/// timeline re-anchor to the clock. A live viewer's time must not step with it, while the recording keeps the timeline's own times.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class LiveReAnchorTests(ITestOutputHelper results)
{
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(10);

    [SimulatorFact]
    public async Task A_live_viewers_time_is_continuous_across_a_jump_of_the_cameras_timestamps_and_the_recording_keeps_the_step()
    {
        await using RecordingRun run = RecordingRun.Start([SimulatedStream.LeapMain], SegmentLength);
        await run.UntilAsync(r => r.Core.Streams.All(RecordingRun.HasFrames), TimeSpan.FromSeconds(30), "the first frame");
        StreamPipeline pipeline = Assert.Single(run.Core.Streams);

        // A viewer, as the live session makes one: the backlog, then the frames as they come.
        LiveSubscription? subscription = null;
        await run.UntilAsync(_ => (subscription = pipeline.Hub.Subscribe()) is not null, TimeSpan.FromSeconds(30), "a keyframe to start a viewer from");
        using LiveSubscription viewer = subscription!;
        var fragmenter = new LiveFragmenter(viewer.Configuration, cameraOffset: null, backlog: null, KeyframeWait.None);
        var media = new MemoryStream();
        var texts = new List<string>();
        void Take(IEnumerable<LiveMessage> messages)
        {
            foreach (LiveMessage message in messages)
            {
                if (message.IsText)
                {
                    texts.Add(Encoding.UTF8.GetString(message.Payload.Span));
                }
                else
                {
                    media.Write(message.Payload.Span);
                }
            }
        }

        // The times the timeline gave the frames, which the recorder was given too.
        var inputs = new List<long>();
        foreach (AccessUnit unit in viewer.Backlog)
        {
            inputs.Add(unit.Time.Ticks);
            Take(fragmenter.Push(unit));
        }

        viewer.ReleaseBacklog();

        // The leap comes every 37 s of the stream; wait for one shift and then ten seconds more.
        double initialMs = System.Text.Json.JsonDocument.Parse(texts[0]).RootElement.GetProperty("startMs").GetDouble();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        DateTimeOffset? shiftedAt = null;
        await foreach (AccessUnit unit in viewer.Frames.ReadAllAsync(limit.Token))
        {
            inputs.Add(unit.Time.Ticks);
            Take(fragmenter.Push(unit));
            // Dealt with: a viewer that does not say so is ended as too slow.
            viewer.Taken(unit);
            // A step of seconds, not the odd tens of milliseconds a burst's timing can make.
            shiftedAt ??= texts.Any(text => text.Contains("\"shift\"", StringComparison.Ordinal) && System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("startMs").GetDouble() - initialMs > 1000) ? run.Now : null;
            if (shiftedAt is { } at && run.Now - at > TimeSpan.FromSeconds(10))
            {
                break;
            }
        }

        Assert.True(await run.Core.StopAsync(), run.Log);
        string said = $"viewer ended: {viewer.End}\n" + string.Join('\n', texts.Where(text => !text.Contains("alive", StringComparison.Ordinal)));
        Assert.True(texts.Any(text => text.Contains("\"shift\"", StringComparison.Ordinal)), $"No shift message.\n{said}\n{run.Log}");

        // Every fragment of the viewer begins where the one before ended, whatever the timeline did in between.
        media.Position = 0;
        FragmentScan scan = FragmentReader.Read(media);
        Assert.False(scan.Truncated);
        Assert.True(scan.Fragments.Count > 40, $"{scan.Fragments.Count} fragments");
        long next = scan.Fragments[0].BaseDecodeTime;
        foreach (Fragment fragment in scan.Fragments)
        {
            Assert.Equal(next, fragment.BaseDecodeTime);
            next += fragment.Duration;
        }

        // The step the live view took out is the timeline's own, and the one the shift message names (init to shift, in ms).
        var shiftTexts = texts.Where(text => text.Contains("\"shift\"", StringComparison.Ordinal)).ToList();
        double initial = System.Text.Json.JsonDocument.Parse(texts[0]).RootElement.GetProperty("startMs").GetDouble();
        // Each shift says where time zero is now, so the last one less the first is all that was taken out.
        double removedMs = System.Text.Json.JsonDocument.Parse(shiftTexts[^1]).RootElement.GetProperty("startMs").GetDouble() - initial;
        double inputMs = (inputs[^1] - inputs[0]) / (double)MediaTime.ClockRate * 1000;
        double shownMs = (next - scan.Fragments[0].BaseDecodeTime) / (double)MediaTime.ClockRate * 1000;
        results.WriteLine($"{shiftTexts.Count} shift(s), {removedMs:F0} ms taken out; the timeline spans {inputMs:F0} ms, the viewer's {shownMs:F0} ms");
        Assert.True(removedMs > 1000, $"{removedMs} ms\n{said}");
        Assert.InRange(inputMs - shownMs, removedMs - 100, removedMs + 100);

        // The recording is the timeline's own: every time the viewer was given is in the files, step included; no overlap, no cut-short file.
        GapReport report = GapScanner.Scan(run.Root, TimeSpan.FromMilliseconds(5));
        results.WriteLine(RecordingRun.Describe(report));
        Assert.Empty(report.Overlaps);
        Assert.Empty(report.TruncatedFiles);
        // The files span the timeline's time, the step in it included: they are as long as the viewer's picture and the step taken out of it.
        Coverage covered = Assert.Single(report.Coverage);
        double recordedMs = (covered.To - covered.From).TotalMilliseconds;
        Assert.True(recordedMs >= shownMs + removedMs - 1000, $"The recording spans {recordedMs:F0} ms, the viewer's picture {shownMs:F0} ms and the step {removedMs:F0} ms.\n{RecordingRun.Describe(report)}");
    }
}
