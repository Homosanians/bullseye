using System.Collections.Concurrent;
using System.Globalization;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// What ten seconds of each simulated camera look like once received: the checks the
/// recorder and the live view depend on. Each stream is received once and every test
/// looks at that one recording.
/// <para>
/// The ten seconds are the camera's, counted in frames: the stream is received until it has
/// delivered 251 of them, however long the runner takes over it, and what is asked of the
/// recording is asked of the frames' own times. The clock of the machine the tests run on is
/// asked only where the receiver itself is tied to it, and then through the middle of many
/// frames (<see cref="Timing"/>), never through the arrival of one.
/// </para>
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class ReceivedStreamTests(ITestOutputHelper results)
{
    private const string H264Path = "cam1/main";
    private const string H265Path = "cam2/main";
    private const string G726Path = "audio726/main";
    private const string OpusPath = "opus/main";
    private const string MutePath = "mute/main";

    /// <summary>An Opus packet of the simulator: 20 ms (encode.sh).</summary>
    private static readonly TimeSpan OpusFrame = TimeSpan.FromMilliseconds(20);
    private const double FramesPerSecond = 25;

    /// <summary>How many frames each stream is received for: 251 frames are 250 intervals, ten seconds of camera time at 25 a second.</summary>
    private const int Frames = 251;
    private static readonly TimeSpan Span = TimeSpan.FromSeconds((Frames - 1) / FramesPerSecond);
    private static readonly TimeSpan FrameStep = TimeSpan.FromMilliseconds(40);

    /// <summary>An AAC frame of the simulator: 1,024 samples at 16 kHz.</summary>
    private static readonly TimeSpan AacFrame = TimeSpan.FromMilliseconds(64);

    /// <summary>
    /// How far a time may lie from where the camera's timestamps alone put it, over a second or less
    /// of stream: the timeline follows the clock by at most 0.05 % of the stream time that passes
    /// (<see cref="StreamTimeline.MaxSlew"/>), in whole ticks. It does so when the simulator runs more
    /// than 200 ms behind the clock or ahead of it, which a busy runner brings about.
    /// </summary>
    private static readonly TimeSpan SlewAllowance = TimeSpan.FromMilliseconds(1);

    /// <summary>The same over the ten seconds of a recording: 0.05 % of them is 5 ms, and this is twice that.</summary>
    private static readonly TimeSpan PaceAllowance = TimeSpan.FromMilliseconds(10);

    private static readonly ConcurrentDictionary<string, Lazy<Task<Recording>>> Recordings = new(StringComparer.Ordinal);

    public static TheoryData<string, VideoCodec> Streams => new()
    {
        { H264Path, VideoCodec.H264 },
        { H265Path, VideoCodec.H265 },
    };

    public static TheoryData<string> Paths => [H264Path, H265Path];

    private static Task<Recording> RecordingOf(string path) =>
        Recordings.GetOrAdd(path, key => new Lazy<Task<Recording>>(() => RecordAsync(key))).Value;

    /// <summary>
    /// Receives until the stream has delivered <see cref="Frames"/> video frames and a sender
    /// report for each track, however long the runner takes over it. What the tests then look
    /// at is cut by the frames' own times, never by when they arrived.
    /// </summary>
    private static async Task<Recording> RecordAsync(string path)
    {
        await using StreamRun run = StreamRun.Start(CameraSim.Address(path));
        await run.UntilFramesAsync(Frames, path);
        await run.UntilAsync(
            r => r.Reports.Any(report => report.Track == RtspTrackKind.Video) && r.Reports.Any(report => report.Track == RtspTrackKind.Audio),
            StreamRun.Patient,
            $"a sender report for each track of {path}");
        await run.StopAsync();

        Arrival<AccessUnit>[] video = [.. run.Video.Take(Frames)];
        MediaTime from = video[0].Item.Time;
        MediaTime to = video[^1].Item.Time;
        return new Recording(
            run.Described[0].At,
            video,
            [.. run.Audio.Where(arrival => arrival.Item.Time >= from && arrival.Item.Time < to)], // audio starts before the first keyframe does
            run.Audio[0],
            run.Reports,
            run.Tracks,
            run.Ends,
            run.Log);
    }

    private static List<int> NalTypes(VideoCodec codec, AccessUnit unit) =>
        [.. NalUnits.Split(unit.Data).Select(nal => NalUnits.TypeOf(codec, nal.Span))];

    private static List<TimeSpan> Steps(IEnumerable<MediaTime> times)
    {
        MediaTime[] all = [.. times];
        return [.. all.Skip(1).Zip(all, (later, earlier) => later.Since(earlier))];
    }

    [SimulatorTheory]
    [MemberData(nameof(Streams))]
    public async Task Two_hundred_and_fifty_frame_intervals_span_ten_seconds_of_camera_time(string path, VideoCodec codec)
    {
        Recording recording = await RecordingOf(path);

        Assert.Equal(codec, Assert.Single(recording.Tracks).Video);

        // A session begins with a keyframe, whatever the camera sent first.
        Assert.True(recording.Video[0].Item.IsKeyframe);

        // The first 251 frames, measured in the camera's own time: a clock rate that is wrong by 2 %
        // moves this by 200 ms, a lost or doubled frame by 40 ms. How long the runner took is not asked.
        // The message says whether a packet failed to reach the receiver, which is not the product's doing.
        TimeSpan spanned = recording.Video[^1].Item.Time.Since(recording.Video[0].Item.Time);
        Assert.True(
            spanned.TotalMilliseconds >= Span.TotalMilliseconds * 0.99 && spanned.TotalMilliseconds <= Span.TotalMilliseconds * 1.01,
            $"{path}: {Frames - 1} frame intervals span {spanned.TotalMilliseconds:F1} ms, not {Span.TotalMilliseconds:F0} ms within 1 %. {ReceiverLog.Losses(recording.Log)}");
        Assert.Empty(recording.Ends);
    }

    [SimulatorTheory]
    [MemberData(nameof(Paths))]
    public async Task A_keyframe_arrives_about_every_second(string path)
    {
        Recording recording = await RecordingOf(path);

        List<TimeSpan> gaps = Steps(recording.Video.Where(arrival => arrival.Item.IsKeyframe).Select(arrival => arrival.Item.Time));
        string what = $"{path}: {gaps.Count} keyframe intervals of {string.Join(", ", gaps.Select(gap => gap.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)))} ms. {ReceiverLog.Losses(recording.Log)}";

        // 251 frames with a keyframe every 25: eleven keyframes, ten gaps, whatever the runner did meanwhile.
        Assert.True(gaps.Count == 10, what);
        Assert.True(gaps.TrueForAll(gap => gap.TotalSeconds is >= 0.9 and <= 1.1), what);
        Assert.Contains(recording.Video, arrival => !arrival.Item.IsKeyframe);
    }

    [SimulatorTheory]
    [MemberData(nameof(Paths))]
    public async Task Frame_times_rise_in_steps_of_about_40_ms(string path)
    {
        Recording recording = await RecordingOf(path);

        // A step of two frame lengths is a frame that is not there. Whether a packet of it never
        // reached the receiver, or the receiver had it and dropped the frame, is in the message.
        List<TimeSpan> steps = Steps(recording.Video.Select(arrival => arrival.Item.Time));
        string odd = string.Join(", ", steps.Select((step, index) => (step, index)).Where(at => Math.Abs(at.step.TotalMilliseconds - FrameStep.TotalMilliseconds) > 5).Select(at => $"{at.step.TotalMilliseconds:F1} ms after frame {at.index}"));
        string what = $"{path}: {steps.Count} steps, average {steps.Average(step => step.TotalMilliseconds):F2} ms; not 40 ms within 5: {(odd.Length == 0 ? "none" : odd)}. {ReceiverLog.Losses(recording.Log)}";
        Assert.True(steps.TrueForAll(step => step > TimeSpan.Zero), "Time went backward or stood still. " + what);
        Assert.True(odd.Length == 0, what);
        Assert.True(steps.Average(step => step.TotalMilliseconds) is >= 39.5 and <= 40.5, what);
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
    public async Task Frame_times_start_at_the_clock_and_keep_the_cameras_pace(string path)
    {
        Recording recording = await RecordingOf(path);

        // The session's first frame is anchored to the clock; after that a frame's time follows the
        // camera's timestamps, not its arrival. So the timeline is the anchor and the camera's pace, and
        // each is asked on its own. How far arrival and time lie apart is printed for whoever reads a
        // failure: it says how punctual the simulator and the runner were, and is not judged frame by frame.
        Arrival<AccessUnit> first = recording.Video[0];
        double[] behind = [.. recording.Video.Select(arrival => arrival.At.Since(arrival.Item.Time).TotalMilliseconds)];
        double[] offPace = [.. recording.Video.Select((arrival, index) => arrival.Item.Time.Since(first.Item.Time).TotalMilliseconds - (index * FrameStep.TotalMilliseconds))];
        double[] settled = behind[(behind.Length / 4)..];
        TimeSpan lead = ReceiverLog.DroppedBeforeKeyframe(recording.Log)[0] * FrameStep;
        MediaTime anchor = first.Item.Time.Add(-lead);
        string what =
            $"{path}: {behind.Length} frames arrived {behind.Min():F0} to {behind.Max():F0} ms after their time, median {Timing.Median(behind):F0} ms; " +
            $"after the first quarter the middle half within {Timing.Percentile(settled, 25):F0} to {Timing.Percentile(settled, 75):F0} ms. " +
            $"The anchor is {anchor.Since(recording.Described).TotalMilliseconds:F1} ms after the stream was described and {first.At.Since(anchor).TotalMilliseconds:F1} ms before the first frame arrived, " +
            $"with {lead.TotalMilliseconds:F0} ms of frames dropped before that one. Frame times lie {offPace.Min():F2} to {offPace.Max():F2} ms from 25 a second";

        results.WriteLine(what);

        // 1. The anchor is the clock. The timeline takes the clock's reading for the first frame of the
        // session it maps: one of the frames dropped while waiting for a keyframe when there are any,
        // and then the first frame delivered lies that many frame steps after the anchor. So the anchor
        // is a reading of the clock taken after the receiver handed over the stream's description,
        // which it does before it asks the camera to play and so before any frame exists, and before
        // the first frame reached the test. Readings of the same clock taken in that order, which no
        // runner can turn around: a busy one only moves them apart. And they are close: from the
        // description to the first frame is one request and its answer, a few tens of milliseconds on
        // an idle machine, so an anchor that is stale by more than that, or taken from anything but
        // the clock (the camera's own, the RTP timestamp, an old session), lies outside them. The
        // millisecond is for the timeline's own correction: it follows the clock by at most 0.05 % of
        // the stream time that passed, and less than a second passes before the first keyframe.
        Assert.True(anchor >= recording.Described.Add(-SlewAllowance), what);
        Assert.True(anchor <= first.At.Add(SlewAllowance), what);

        // How far the frames then arrive from their times is not judged, not even by its middle value:
        // with the anchor at the clock and the pace the camera's, it says how far the simulator ran
        // behind the clock or ahead of it. On a machine with four busy processors the middle of 251
        // frames of cam1 has been 1,069 ms late, with every frame's time exactly where its number puts it.

        // 2. Time neither drifts nor jumps. The simulator stamps its frames 40 ms apart, so frame number
        // n of the session lies n steps after the first, from the first frame to the last. This is asked
        // of the frames' own times, so it holds however late or bunched they arrived: a clock rate wrong
        // by 2 % puts the last frame 200 ms off, a lost frame puts every frame after it 40 ms off, and a
        // timeline that re-anchors or follows arrival puts them off by as much as it moved. The 10 ms
        // are twice what the timeline may follow the clock by over these ten seconds (0.05 %), which it
        // does when the simulator runs behind the clock or ahead of it.
        Assert.True(offPace.All(milliseconds => Math.Abs(milliseconds) <= PaceAllowance.TotalMilliseconds), $"{what}. {ReceiverLog.Losses(recording.Log)}");
        Assert.DoesNotContain("timeline jumped", recording.Log, StringComparison.Ordinal);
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

        // A-law is one byte per sample at 8 kHz, so the bytes of every packet but the last are exactly
        // the samples between the first packet's time and the last one's. A lost, doubled or merged
        // packet breaks this by a packet's worth; how many packets a stretch of the clock held is not asked.
        Arrival<AudioFrame>[] audio = [.. recording.Audio];
        Assert.True(audio.Length >= 2, $"Only {audio.Length} audio packets beside {Frames} video frames.");
        double seconds = audio[^1].Item.Time.Since(audio[0].Item.Time).TotalSeconds;
        double bytes = audio[..^1].Sum(arrival => (double)arrival.Item.Data.Length);
        results.WriteLine($"{audio.Length} audio packets, {bytes:F0} bytes before the last one, over {seconds:F4} s");

        // Audio and video are anchored to the clock each on its own, so the audio beside ten seconds of
        // video need not be ten seconds to the packet; but it is most of them, or the check below says little.
        Assert.True(seconds >= Span.TotalSeconds / 2, $"Only {seconds:F1} s of audio beside {Span.TotalSeconds:F0} s of video.");

        // Exact but for the timeline following the clock: 0.1 % of the bytes, twice what it may move
        // by, which is about 80 bytes of ten seconds and far less than the packet a loss would cost.
        Assert.InRange(bytes, 8000 * seconds * 0.999, 8000 * seconds * 1.001);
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

        // An AAC frame is 1,024 samples: 64 ms at 16 kHz. The camera packs several into one packet,
        // and each must come out as a frame of its own, 64 ms after the one before. Asked of the frames'
        // own times, step by step: frames delivered merged, or the frames of a packet all given the
        // packet's time, show as a step of some other whole number of frame lengths. How many frames a
        // stretch of the clock held is not asked.
        Arrival<AudioFrame>[] audio = [.. recording.Audio];
        Assert.True(audio.Length >= 2, $"Only {audio.Length} audio frames beside {Frames} video frames.");
        List<TimeSpan> steps = Steps(audio.Select(arrival => arrival.Item.Time));
        TimeSpan spanned = audio[^1].Item.Time.Since(audio[0].Item.Time);
        string what = $"{audio.Length} audio frames over {spanned.TotalSeconds:F3} s; steps: " +
            string.Join(", ", steps.GroupBy(step => step.TotalMilliseconds).OrderBy(group => group.Key).Select(group => $"{group.Count()} of {group.Key:F2} ms"));
        results.WriteLine(what);
        Assert.True(spanned.TotalSeconds >= Span.TotalSeconds / 2, $"Only {spanned.TotalSeconds:F1} s of audio beside {Span.TotalSeconds:F0} s of video.");
        Assert.All(steps, step => Assert.True(step > TimeSpan.Zero, "Audio time went backward or stood still."));

        // One step may be another: the simulator loops a clip of 20 s whose audio starts 0.1 s after
        // its video and ends 0.2 s before it (encode.sh), so where the clip starts over the camera
        // itself sends no audio for a while, and ten seconds of video hold at most one such place.
        // That hole is the camera's and is longer than a frame, and it is not a whole number of
        // frames, which is how it is told from frames that the receiver put together. "Exactly" is to
        // a tenth of a millisecond, and "a whole number" to a millisecond: the timeline may be
        // following the clock, by less than that over one step.
        TimeSpan[] odd = [.. steps.Where(step => (step - AacFrame).Duration() > TimeSpan.FromMilliseconds(0.1))];
        Assert.True(odd.Length <= 1, what);
        Assert.All(odd, step => Assert.True(step > AacFrame && OffWholeFrames(step) > SlewAllowance, what));
        AssertAudioIsAnchoredToTheClock(recording);
    }

    [SimulatorFact]
    public async Task G726_audio_arrives_beside_h264_video()
    {
        Recording recording = await RecordingOf(G726Path);

        RtspAudioTrack? track = Assert.Single(recording.Tracks).Audio;
        Assert.NotNull(track);
        Assert.Equal(("G726-32", 8000, 1), (track.Codec, track.ClockRate, track.Channels));
        Assert.True(track.Configuration.IsEmpty);
        Assert.All(recording.Audio, arrival => Assert.Equal(("G726-32", 8000), (arrival.Item.Codec, arrival.Item.ClockRate)));

        // G.726 at 32 kbit/s is four bits a sample, 4,000 bytes a second: each packet's time is the one before plus the
        // samples that one held, which a lost, doubled or merged packet breaks.
        Arrival<AudioFrame>[] audio = [.. recording.Audio];
        Assert.True(audio.Length >= 2, $"Only {audio.Length} audio packets beside {Frames} video frames.");
        double seconds = audio[^1].Item.Time.Since(audio[0].Item.Time).TotalSeconds;
        results.WriteLine($"{audio.Length} audio packets of {string.Join(", ", audio.Select(a => a.Item.Data.Length).Distinct())} bytes over {seconds:F4} s");
        Assert.True(seconds >= Span.TotalSeconds / 2, $"Only {seconds:F1} s of audio beside {Span.TotalSeconds:F0} s of video.");
        AssertAudioFollowsItsOwnClock(recording, bytesPerSecond: 4000);
    }

    [SimulatorFact]
    public async Task Opus_audio_arrives_beside_h265_video()
    {
        Recording recording = await RecordingOf(OpusPath);

        RtspAudioTrack? track = Assert.Single(recording.Tracks).Audio;
        Assert.NotNull(track);
        Assert.Equal(("OPUS", 48000, 1), (track.Codec, track.ClockRate, track.Channels));
        Assert.Equal(OpusDepacketizer.Head(1), track.Configuration.ToArray());
        Assert.All(recording.Audio, arrival => Assert.Equal(("OPUS", 48000), (arrival.Item.Codec, arrival.Item.ClockRate)));

        // One Opus packet a frame, each as long as its first byte says (20 ms here), and the next one that much later.
        // One step may be longer: the clip's audio starts after its video and ends before it (encode.sh), so where the
        // clip starts over the camera itself sends no audio for a while, as with the AAC of cam2/main.
        Arrival<AudioFrame>[] audio = [.. recording.Audio];
        Assert.True(audio.Length >= 2, $"Only {audio.Length} audio frames beside {Frames} video frames.");
        Assert.All(audio, arrival => Assert.Equal(960, OpusDepacketizer.SamplesIn(arrival.Item.Data.Span)));
        List<TimeSpan> steps = Steps(audio.Select(arrival => arrival.Item.Time));
        TimeSpan spanned = audio[^1].Item.Time.Since(audio[0].Item.Time);
        string what = $"{audio.Length} audio frames over {spanned.TotalSeconds:F3} s; steps: " +
            string.Join(", ", steps.GroupBy(step => step.TotalMilliseconds).OrderBy(group => group.Key).Select(group => $"{group.Count()} of {group.Key:F2} ms"));
        results.WriteLine(what);
        Assert.True(spanned.TotalSeconds >= Span.TotalSeconds / 2, $"Only {spanned.TotalSeconds:F1} s of audio beside {Span.TotalSeconds:F0} s of video.");
        TimeSpan[] odd = [.. steps.Where(step => (step - OpusFrame).Duration() > TimeSpan.FromMilliseconds(0.1))];
        Assert.True(odd.Length <= 1, what);
        Assert.All(odd, step => Assert.True(step > OpusFrame, what));
        AssertAudioIsAnchoredToTheClock(recording);
    }

    [SimulatorFact]
    public async Task A_stream_with_no_audio_reports_none_in_its_status()
    {
        var mute = new SimulatedStream("mute", StreamRole.Main, MutePath, "hevc", 640, 360);
        await using RecordingRun run = RecordingRun.Start([mute], TimeSpan.FromSeconds(10));
        await run.UntilAsync(r => r.Core.Streams.All(RecordingRun.HasFrames), TimeSpan.FromSeconds(30), "the first frame");
        await run.UntilMoreFramesAsync(50, "two seconds of video");

        StreamPipeline pipeline = Assert.Single(run.Core.Streams);
        StreamStatus status = Assert.Single(run.Core.Status());
        Assert.Equal((string.Empty, 0, 0), (status.AudioCodec, status.AudioSampleRate, status.AudioChannels));
        Assert.Equal(0, pipeline.AudioFramesReceived);
        Assert.True(status.FramesReceived > 0);
    }

    /// <summary>How far a step is from the nearest whole number of AAC frames.</summary>
    private static TimeSpan OffWholeFrames(TimeSpan step)
    {
        long rest = step.Ticks % AacFrame.Ticks;
        return TimeSpan.FromTicks(Math.Min(rest, AacFrame.Ticks - rest));
    }

    /// <summary>
    /// Audio is anchored to the clock on its own, like video: its first frame takes the clock's reading
    /// when it is mapped, which is after the receiver handed over the stream's description (it does
    /// that before it asks the camera to play) and before that frame reached the test. Readings of one
    /// clock in an order no runner can turn around; how late the packets then arrived is not asked,
    /// because it says how punctual the simulator was.
    /// </summary>
    private static void AssertAudioIsAnchoredToTheClock(Recording recording)
    {
        Arrival<AudioFrame> first = recording.FirstAudio;
        string what = $"The first audio frame's time is {first.Item.Time.Since(recording.Described).TotalMilliseconds:F1} ms after the stream was described and {first.At.Since(first.Item.Time).TotalMilliseconds:F1} ms before it arrived.";
        Assert.True(first.Item.Time >= recording.Described, what);
        Assert.True(first.Item.Time <= first.At, what);
        Assert.DoesNotContain("The Audio timeline jumped", recording.Log, StringComparison.Ordinal);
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

        AssertAudioIsAnchoredToTheClock(recording);
    }

    private sealed record Recording(
        MediaTime Described,
        IReadOnlyList<Arrival<AccessUnit>> Video,
        IReadOnlyList<Arrival<AudioFrame>> Audio,
        Arrival<AudioFrame> FirstAudio,
        IReadOnlyList<RtcpSenderReport> Reports,
        IReadOnlyList<RtspStreamTracks> Tracks,
        IReadOnlyList<Arrival<RtspSessionEnd>> Ends,
        string Log);
}
