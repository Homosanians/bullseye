using System.Collections.Concurrent;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// What ten seconds of each simulated camera look like once received: the checks the
/// recorder and the live view depend on. Each stream is received once and every test
/// looks at that one recording.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class ReceivedStreamTests(ITestOutputHelper results)
{
    private const string H264Path = "cam1/main";
    private const string H265Path = "cam2/main";
    private const double FramesPerSecond = 25;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FrameStep = TimeSpan.FromMilliseconds(40);

    /// <summary>How far a frame's time may lie from the clock at its arrival: where the receiver starts to warn.</summary>
    private static readonly TimeSpan MostFromClock = TimeSpan.FromSeconds(1);

    /// <summary>How much that distance may vary for the middle half of the frames once the stream has settled: six frame intervals of jitter and bursts.</summary>
    private static readonly TimeSpan MostSpread = TimeSpan.FromMilliseconds(240);

    /// <summary>How far the middle of that distance may move from early in the window to its end.</summary>
    private static readonly TimeSpan MostDrift = TimeSpan.FromMilliseconds(80);

    private static readonly ConcurrentDictionary<string, Lazy<Task<Recording>>> Recordings = new(StringComparer.Ordinal);

    public static TheoryData<string, VideoCodec> Streams => new()
    {
        { H264Path, VideoCodec.H264 },
        { H265Path, VideoCodec.H265 },
    };

    public static TheoryData<string> Paths => [H264Path, H265Path];

    private static Task<Recording> RecordingOf(string path) =>
        Recordings.GetOrAdd(path, key => new Lazy<Task<Recording>>(() => RecordAsync(key))).Value;

    /// <summary>Receives for the window, counted on the wall clock from the first frame's arrival, plus a little.</summary>
    private static async Task<Recording> RecordAsync(string path)
    {
        await using StreamRun run = StreamRun.Start(CameraSim.Address(path));
        await run.UntilAsync(r => r.VideoCount > 0, TimeSpan.FromSeconds(30), $"the first frame of {path}");
        MediaTime start = run.Video[0].At;
        await run.UntilAsync(r => r.Clock.Now.Since(start) >= Window + TimeSpan.FromSeconds(1), Window + TimeSpan.FromSeconds(5), "the window to pass");
        await run.StopAsync();

        MediaTime end = start.Add(Window);
        return new Recording(
            [.. run.Video.Where(arrival => arrival.At < end)],
            [.. run.Audio.Where(arrival => arrival.At >= start && arrival.At < end)], // audio starts before the first keyframe does
            run.Reports,
            run.Tracks,
            run.Ends,
            run.Log);
    }

    private static List<int> NalTypes(VideoCodec codec, AccessUnit unit) =>
        [.. NalUnits.Split(unit.Data).Select(nal => NalUnits.TypeOf(codec, nal.Span))];

    private static double Median(double[] values) => Percentile(values, 50);

    /// <summary>The value below which the given share of the values lie.</summary>
    private static double Percentile(double[] values, int percent)
    {
        double[] sorted = [.. values.Order()];
        return sorted[Math.Min(sorted.Length - 1, sorted.Length * percent / 100)];
    }

    private static List<TimeSpan> Steps(IEnumerable<MediaTime> times)
    {
        MediaTime[] all = [.. times];
        return [.. all.Skip(1).Zip(all, (later, earlier) => later.Since(earlier))];
    }

    [SimulatorTheory]
    [MemberData(nameof(Streams))]
    public async Task Ten_seconds_hold_250_frames_give_or_take_a_tenth(string path, VideoCodec codec)
    {
        Recording recording = await RecordingOf(path);

        Assert.Equal(codec, Assert.Single(recording.Tracks).Video);

        // A session begins with a keyframe, whatever the camera sent first.
        Assert.True(recording.Video[0].Item.IsKeyframe);
        Assert.InRange(recording.Video.Count, Window.TotalSeconds * FramesPerSecond * 0.9, Window.TotalSeconds * FramesPerSecond * 1.1);
        Assert.Empty(recording.Ends);
    }

    [SimulatorTheory]
    [MemberData(nameof(Paths))]
    public async Task A_keyframe_arrives_about_every_second(string path)
    {
        Recording recording = await RecordingOf(path);

        List<TimeSpan> gaps = Steps(recording.Video.Where(arrival => arrival.Item.IsKeyframe).Select(arrival => arrival.Item.Time));
        Assert.InRange(gaps.Count, 8, 10);
        Assert.All(gaps, gap => Assert.InRange(gap.TotalSeconds, 0.9, 1.1));
        Assert.Contains(recording.Video, arrival => !arrival.Item.IsKeyframe);
    }

    [SimulatorTheory]
    [MemberData(nameof(Paths))]
    public async Task Frame_times_rise_in_steps_of_about_40_ms(string path)
    {
        Recording recording = await RecordingOf(path);

        List<TimeSpan> steps = Steps(recording.Video.Select(arrival => arrival.Item.Time));
        Assert.All(steps, step => Assert.True(step > TimeSpan.Zero, "Time went backward or stood still."));
        Assert.All(steps, step => Assert.InRange(step.TotalMilliseconds, FrameStep.TotalMilliseconds - 5, FrameStep.TotalMilliseconds + 5));
        Assert.InRange(steps.Average(step => step.TotalMilliseconds), 39.5, 40.5);
        Assert.DoesNotContain("timeline jumped", recording.Log, StringComparison.Ordinal);
    }

    [SimulatorTheory]
    [MemberData(nameof(Streams))]
    public async Task Every_keyframe_carries_its_parameter_sets_and_no_other_frame_is_marked(string path, VideoCodec codec)
    {
        Recording recording = await RecordingOf(path);
        int[] parameterSets = codec == VideoCodec.H264 ? [7, 8] : [32, 33, 34];

        foreach (AccessUnit unit in recording.Video.Select(arrival => arrival.Item))
        {
            List<int> types = NalTypes(codec, unit);
            Assert.NotEmpty(types);
            Assert.Equal(types.Exists(type => NalUnits.IsKeyframeNal(codec, type)), unit.IsKeyframe);
            if (unit.IsKeyframe)
            {
                Assert.All(parameterSets, type => Assert.Contains(type, types));
                Assert.True(
                    types.FindIndex(type => NalUnits.IsParameterSet(codec, type)) < types.FindIndex(type => NalUnits.IsKeyframeNal(codec, type)),
                    "A parameter set must come before the picture it describes.");
            }
        }

        Assert.DoesNotContain("without parameter sets", recording.Log, StringComparison.Ordinal);
    }

    [SimulatorTheory]
    [MemberData(nameof(Paths))]
    public async Task Frame_times_stay_close_to_the_clock(string path)
    {
        Recording recording = await RecordingOf(path);

        // The first frame is anchored to the clock; after that a frame's time follows the camera's
        // timestamps, not its arrival. How far arrival and time lie apart afterwards says two things.
        Assert.Equal(recording.Video[0].At.Ticks, recording.Video[0].Item.Time.Ticks, tolerance: MediaTime.ClockRate / 100);
        double[] behind = [.. recording.Video.Select(arrival => arrival.At.Since(arrival.Item.Time).TotalMilliseconds)];
        double[] settled = behind[(behind.Length / 4)..];
        double[] early = settled[..(settled.Length / 3)];
        double[] late = settled[^(settled.Length / 3)..];
        string what =
            $"{path}: {behind.Length} frames arrived {behind.Min():F0} to {behind.Max():F0} ms after their time; " +
            $"after the first quarter {settled.Min():F0} to {settled.Max():F0} ms, the middle half within {Percentile(settled, 25):F0} to {Percentile(settled, 75):F0} ms, " +
            $"median {Median(early):F0} ms early on and {Median(late):F0} ms at the end";

        results.WriteLine(what);

        // 1. Time stays near the clock. One second is the product's own line: past it the receiver warns
        // that video time has moved from the clock, and it is the slack the recorder's tests give a
        // frame time. A constant part of it is not an error: the one frame the timeline is anchored on
        // may have come sooner or later than the stream then settles to, by as much as the sender
        // stalls and bursts. A simulator on two busy processors settles half a second behind.
        Assert.True(behind.All(milliseconds => Math.Abs(milliseconds) <= MostFromClock.TotalMilliseconds), what);
        Assert.DoesNotContain("Video time has moved", recording.Log, StringComparison.Ordinal);
        Assert.DoesNotContain("timeline jumped", recording.Log, StringComparison.Ordinal);

        // 2. Time neither drifts nor jumps. This is what a wrong clock rate or a timeline that re-anchors
        // would break, and it does not depend on how punctual the sender is: once the stream has settled
        // (the first quarter is left out), the middle half of the frames keep their distance within a few frame
        // intervals, and its middle value does not move between the early part and the end. A clock rate
        // wrong by 2 % would move it by 100 ms over these seconds. Single frames that the network or
        // the scheduler held up are left to the bound above: a late frame is no fault of the timeline, and
        // a sender that bursts on a busy machine holds up one frame in ten by more than this.
        Assert.True(Percentile(settled, 75) - Percentile(settled, 25) <= MostSpread.TotalMilliseconds, what);
        Assert.True(Math.Abs(Median(late) - Median(early)) <= MostDrift.TotalMilliseconds, what);
    }

    [SimulatorTheory]
    [MemberData(nameof(Paths))]
    public async Task Sender_reports_are_passed_on_for_each_track(string path)
    {
        Recording recording = await RecordingOf(path);

        // MediaMTX sends one about a second in and then every ten seconds.
        RtcpSenderReport? video = recording.Reports.FirstOrDefault(report => report.Track == RtspTrackKind.Video);
        Assert.NotNull(video);
        Assert.Contains(recording.Reports, report => report.Track == RtspTrackKind.Audio);
        Assert.InRange((DateTimeOffset.UtcNow - video.NtpTime).TotalMinutes, -10, 10);
        Assert.Contains("Sender report for Video", recording.Log, StringComparison.Ordinal);
    }

    [SimulatorTheory]
    [MemberData(nameof(Paths))]
    public async Task Lines_logged_from_the_reader_thread_carry_the_camera_and_the_stream(string path)
    {
        Recording recording = await RecordingOf(path);

        // These three are written while handling the camera's answers and packets, on the library's
        // reader thread, not on the thread that opened the scope.
        string[] lines = recording.Log.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        foreach (string message in (string[])["Playing ", "First keyframe after", "Sender report for Video"])
        {
            string line = lines.First(line => line.Contains(message, StringComparison.Ordinal));
            Assert.EndsWith("{Camera=sim, Stream=main}", line, StringComparison.Ordinal);
        }

        Assert.All(lines, line => Assert.EndsWith("{Camera=sim, Stream=main}", line, StringComparison.Ordinal));
    }

    [SimulatorFact]
    public async Task G711_audio_arrives_untouched_beside_h264_video()
    {
        Recording recording = await RecordingOf(H264Path);

        RtspAudioTrack? track = Assert.Single(recording.Tracks).Audio;
        Assert.NotNull(track);
        Assert.Equal(("PCMA", 8000), (track.Codec, track.ClockRate));
        Assert.True(track.Configuration.IsEmpty);
        Assert.All(recording.Audio, arrival => Assert.Equal(("PCMA", 8000), (arrival.Item.Codec, arrival.Item.ClockRate)));

        // A-law is one byte per sample at 8 kHz.
        Assert.InRange(recording.Audio.Sum(arrival => arrival.Item.Data.Length), 8000 * Window.TotalSeconds * 0.9, 8000 * Window.TotalSeconds * 1.1);
        AssertAudioFollowsItsOwnClock(recording, bytesPerSecond: 8000);
    }

    [SimulatorFact]
    public async Task Aac_audio_arrives_frame_by_frame_beside_h265_video()
    {
        Recording recording = await RecordingOf(H265Path);

        RtspAudioTrack? track = Assert.Single(recording.Tracks).Audio;
        Assert.NotNull(track);
        Assert.Equal(("AAC", 16000), (track.Codec, track.ClockRate));

        // AudioSpecificConfig: AAC-LC, 16 kHz, one channel.
        Assert.Equal([0x14, 0x08], track.Configuration.ToArray());
        Assert.All(recording.Audio, arrival => Assert.Equal(("AAC", 16000), (arrival.Item.Codec, arrival.Item.ClockRate)));

        // An AAC frame is 1,024 samples: 15.6 frames a second at 16 kHz. The camera packs several into
        // one packet, and each must come out as a frame of its own, 64 ms after the one before.
        double expected = 16000.0 / 1024 * Window.TotalSeconds;
        // The count is taken over a stretch of the clock, and a simulator on a busy machine starts late
        // or sends in bursts: the lower bound leaves room for that. The steps below are the real check.
        Assert.InRange(recording.Audio.Count, expected * 0.8, expected * 1.1);
        List<TimeSpan> steps = Steps(recording.Audio.Select(arrival => arrival.Item.Time));
        Assert.All(steps, step => Assert.True(step > TimeSpan.Zero, "Audio time went backward or stood still."));
        Assert.InRange(steps.Count(step => step == TimeSpan.FromMilliseconds(64)), steps.Count * 0.9, steps.Count);
    }

    private static void AssertAudioFollowsItsOwnClock(Recording recording, int bytesPerSecond)
    {
        Arrival<AudioFrame>[] audio = [.. recording.Audio];
        for (int i = 1; i < audio.Length; i++)
        {
            // Each packet's time is the one before plus the samples that one held.
            TimeSpan expected = TimeSpan.FromSeconds((double)audio[i - 1].Item.Data.Length / bytesPerSecond);
            Assert.Equal(expected.TotalMilliseconds, audio[i].Item.Time.Since(audio[i - 1].Item.Time).TotalMilliseconds, tolerance: 0.1);
        }

        // Audio is anchored to the clock on its own, like video. Its first frame may come up to a
        // keyframe interval before the first video frame, which waits for a keyframe. The exact
        // step check above is what guards the audio timeline; this one only says that audio
        // tracks the clock, so it uses the same one-second bound as the video test: on a busy CI
        // runner a single packet has arrived more than half a second late.
        Assert.All(audio, arrival => Assert.InRange(arrival.At.Since(arrival.Item.Time).TotalMilliseconds, -1000, 1000));
    }

    private sealed record Recording(
        IReadOnlyList<Arrival<AccessUnit>> Video,
        IReadOnlyList<Arrival<AudioFrame>> Audio,
        IReadOnlyList<RtcpSenderReport> Reports,
        IReadOnlyList<RtspStreamTracks> Tracks,
        IReadOnlyList<Arrival<RtspSessionEnd>> Ends,
        string Log);
}
