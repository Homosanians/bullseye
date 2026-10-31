using Bullseye.Media.Audio;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>A recorder fed video and a camera's audio in time order, as the write queue hands them over.</summary>
internal sealed class AudioRun
{
    /// <summary>AAC-LC, 16 kHz mono: the simulator's cam2.</summary>
    public static readonly AudioFormat Aac = new("AAC", 16000, 1, new byte[] { 0x14, 0x08 });

    /// <summary>G.711 A-law, 8 kHz mono: the simulator's cam1.</summary>
    public static readonly AudioFormat Pcma = new("PCMA", 8000, 1, ReadOnlyMemory<byte>.Empty);

    private readonly Lock _gate = new();
    private readonly List<(SegmentId Id, SegmentGrowth Growth)> _growths = [];

    public AudioRun(bool recordAudio = true, AudioFormat? format = null, StreamRecorderOptions? options = null)
    {
        Format = format ?? Aac;
        Harness = new RecorderHarness(options, events: new SegmentEvents
        {
            Grown = (id, growth) =>
            {
                lock (_gate)
                {
                    _growths.Add((id, growth));
                }
            },
        });
        Recorder.RecordAudio = recordAudio;
        Recorder.BeginAudio(Format);
    }

    public AudioFormat Format { get; }

    public RecorderHarness Harness { get; }

    public StreamRecorder Recorder => Harness.Recorder;

    /// <summary>The camera's frame: 1,024 samples of AAC, or 20 ms of G.711.</summary>
    public int FrameSamples => Format.Codec == "AAC" ? 1024 : Format.SampleRate / 50;

    public long FrameTicks => FrameSamples * MediaTime.ClockRate / Format.SampleRate;

    public IReadOnlyList<(SegmentId Id, SegmentGrowth Growth)> Growths
    {
        get
        {
            Recorder.ReportsDelivered().Wait(TimeSpan.FromSeconds(10));
            lock (_gate)
            {
                return [.. _growths];
            }
        }
    }

    /// <summary>
    /// Video at 25 fps with a keyframe each second from <paramref name="from"/> to <paramref name="to"/> (ticks), and the
    /// camera's audio frames over the same time except where <paramref name="silentAt"/> says the camera sent none. In time
    /// order, the audio a little behind the picture.
    /// </summary>
    public AudioRun Feed(long from, long to, Func<long, bool>? silentAt = null, Func<long, AudioUnit>? audio = null)
    {
        long nextAudio = from;
        for (long ticks = from; ticks <= to; ticks += RecorderHarness.F)
        {
            while (nextAudio <= ticks)
            {
                if (silentAt?.Invoke(nextAudio) != true)
                {
                    Recorder.AppendAudio(audio?.Invoke(nextAudio) ?? Unit(nextAudio));
                }

                nextAudio += FrameTicks;
            }

            bool key = ticks == from || ticks / RecorderHarness.S > (ticks - RecorderHarness.F) / RecorderHarness.S;
            Recorder.Append(key ? RecorderHarness.Key(ticks) : RecorderHarness.Delta(ticks));
        }

        return this;
    }

    /// <summary>One frame of the camera's at <paramref name="ticks"/>: bytes that say where it came from.</summary>
    public AudioUnit Unit(long ticks)
    {
        byte[] data = Format.Codec == "AAC" ? [0x21, 0x10, (byte)(ticks / FrameTicks), 0x07] : new byte[FrameSamples];
        if (Format.Codec != "AAC")
        {
            Array.Fill(data, (byte)0x2A);
        }

        return new AudioUnit(RecorderHarness.At(ticks), FrameSamples, data);
    }
}

public class SegmentAudioMuxTests
{
    private const long S = RecorderHarness.S;

    /// <summary>The segment the fixture holds: 10 s at 25 fps with a keyframe each second, in one segment, then completed.</summary>
    internal static RecorderHarness RecordFixtureStream(RecorderHarness harness)
    {
        harness.FeedStream(0, 10 * RecorderHarness.S);
        harness.Recorder.Complete();
        return harness;
    }

    internal static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Recording", "Fixtures", "audio-off-segment.mp4");

    /// <summary>The bytes of the top-level boxes of a file: (type, track of a fragment, bytes).</summary>
    internal static List<(uint Type, uint? Track, byte[] Bytes)> Boxes(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return [.. TopLevelBoxes.Walk(stream).Select(box => (box.Type, box.TrackId, file.AsSpan((int)box.Offset, (int)box.Size).ToArray()))];
    }

    [Fact]
    public void With_recording_audio_off_a_segment_is_byte_for_byte_as_before()
    {
        // The fixture was recorded by the recorder as it was before audio could be recorded (Phase 1e, Task 6), and committed apart.
        RecorderHarness harness = RecordFixtureStream(new RecorderHarness());

        RecordedSegment segment = Assert.Single(harness.Segments);
        Assert.Equal(File.ReadAllBytes(FixturePath), segment.Bytes);
    }

    [Fact]
    public void With_recording_audio_off_no_audio_track_is_written()
    {
        // The session has audio and the frames reach the recorder; the flag is off.
        var run = new AudioRun(recordAudio: false);
        run.Feed(0, 10 * S);
        run.Recorder.Complete();

        RecordedSegment segment = Assert.Single(run.Harness.Segments);
        Assert.Equal(File.ReadAllBytes(FixturePath), segment.Bytes);
        Assert.False(run.Recorder.WantsAudio);
        Assert.Equal(new AudioRecorderCounters(0, 0, 0), run.Recorder.AudioCounters);
    }

    [Fact]
    public void The_video_fragments_of_a_muxed_segment_are_the_same_bytes_as_without_audio()
    {
        var run = new AudioRun();
        run.Feed(0, 10 * S);
        run.Recorder.Complete();

        byte[] muxed = Assert.Single(run.Harness.Segments).Bytes;
        List<(uint Type, uint? Track, byte[] Bytes)> without = Boxes(File.ReadAllBytes(FixturePath));
        List<(uint Type, uint? Track, byte[] Bytes)> with = Boxes(muxed);

        // Every video fragment, mfhd included: the video keeps its own sequence numbers (V13 left it ours to choose).
        Assert.Equal(
            without.Where(box => box.Type == TopLevelBoxes.Moof).Select(box => box.Bytes),
            with.Where(box => box.Type == TopLevelBoxes.Moof && box.Track == 1).Select(box => box.Bytes));
        Assert.Contains(with, box => box.Track == MuxedInitSegment.AudioTrackId);

        // The init is the muxed one, with the same video track.
        Assert.Equal(MuxedInitSegment.WithoutAudio(with[0].Bytes.Concat(with[1].Bytes).ToArray()), without[0].Bytes.Concat(without[1].Bytes).ToArray());
    }

    [Fact]
    public void Audio_fragments_lie_between_the_video_fragments_before_the_one_that_follows_them_in_time()
    {
        var run = new AudioRun();
        run.Feed(0, 10 * S);
        run.Recorder.Complete();

        byte[] file = Assert.Single(run.Harness.Segments).Bytes;
        using var stream = new MemoryStream(file);
        FragmentScan scan = FragmentReader.Read(stream);
        Assert.Equal(16000u, scan.Timescales[2]);
        long videoAt = -1;
        foreach (Fragment fragment in scan.Fragments)
        {
            if (fragment.TrackId == 1)
            {
                videoAt = fragment.BaseDecodeTime * 1000 / 90_000;
            }
            else
            {
                // Each audio fragment ends no later than the start of the video fragment after it; about a second long.
                long startMs = fragment.BaseDecodeTime * 1000 / 16000;
                long endMs = startMs + (fragment.Duration * 1000 / 16000);
                Assert.True(endMs <= videoAt + 1000 + 64, $"Audio {startMs}-{endMs} ms after video at {videoAt} ms.");
                Assert.InRange(fragment.Duration, 1, 16000);
            }
        }

        // Audio covers the whole segment: from its first video frame to the end of its last.
        List<Fragment> audio = [.. scan.Fragments.Where(fragment => fragment.TrackId == 2)];
        Assert.Equal(0, audio[0].BaseDecodeTime);
        long audioEnd = audio[^1].BaseDecodeTime + audio[^1].Duration;
        long videoEnd = scan.Fragments.Where(fragment => fragment.TrackId == 1).Sum(fragment => fragment.Duration);
        Assert.InRange((videoEnd * 16000 / 90_000) - audioEnd, -1024, 1024);
        Assert.Equal(0, run.Recorder.AudioCounters.FramesDropped);
    }

    [Fact]
    public void A_hole_in_the_camera_audio_is_written_as_silent_frames_and_its_span_is_indexed()
    {
        var run = new AudioRun();
        run.Feed(0, 10 * S, silentAt: ticks => ticks >= 3 * S && ticks < 5 * S);
        run.Recorder.Complete();

        byte[] file = Assert.Single(run.Harness.Segments).Bytes;
        using var stream = new MemoryStream(file);
        List<AudioUnit> units = [.. AudioFragmentReader.Read(stream, RecorderHarness.At(0)).Units];

        // No hole: frame after frame across the whole of the segment.
        for (int i = 1; i < units.Count; i++)
        {
            Assert.Equal(run.FrameTicks, units[i].Time.Ticks - units[i - 1].Time.Ticks, tolerance: 1);
        }

        // The frames in the hole are the silent AAC frame.
        byte[] silent = SilentFrames.AacLc(1).ToArray();
        Assert.All(units.Where(unit => unit.Time.Ticks - RecorderHarness.At(0).Ticks is > (3 * S) + 5760 and < (5 * S) - 5760), unit => Assert.Equal(silent, unit.Data.ToArray()));

        SegmentAudioInfo audio = run.Growths[^1].Growth.Audio!;
        (int start, int duration) = Assert.Single(audio.Filled);
        Assert.InRange(start, 3000, 3000 + 64);
        Assert.InRange(start + duration, 5000 - 64, 5000 + 64);
        Assert.True(run.Recorder.AudioCounters.FramesFilled > 25);
    }

    [Fact]
    public void The_start_of_a_segment_before_the_first_audio_frame_is_filled_with_silence()
    {
        var run = new AudioRun();
        run.Feed(0, 10 * S, silentAt: ticks => ticks < S / 2);
        run.Recorder.Complete();

        SegmentAudioInfo audio = run.Growths[^1].Growth.Audio!;
        Assert.Equal((0, 512), Assert.Single(audio.Filled)); // the camera's first frame is its ninth of 64 ms
        Assert.Equal(0, audio.Fragments[0].StartMs);
    }

    [Fact]
    public void Each_audio_fragment_is_indexed_with_its_offset_and_size()
    {
        // The last group of pictures is written when the stream completes: its audio comes after it, as the segment's last.
        var run = new AudioRun();
        run.Feed(0, (10 * S) - RecorderHarness.F);
        run.Recorder.Complete();

        byte[] file = Assert.Single(run.Harness.Segments).Bytes;
        List<TopLevelBox> boxes;
        using (var stream = new MemoryStream(file))
        {
            boxes = [.. TopLevelBoxes.Walk(stream).Where(box => box.TrackId == MuxedInitSegment.AudioTrackId)];
        }

        IReadOnlyList<(SegmentId Id, SegmentGrowth Growth)> growths = run.Growths;
        SegmentAudioInfo audio = growths[^1].Growth.Audio!;
        Assert.Equal(boxes.Select(box => (box.Offset, (int)box.Size)), audio.Fragments.Select(place => (place.Offset, place.Size)));
        Assert.Equal(AudioRun.Aac, audio.Format);
        Assert.Empty(audio.Filled);

        // The last growth is the segment's last audio: it carries the file's size and adds no keyframe.
        Assert.True(growths[^1].Growth.AudioOnly);
        Assert.Equal(file.Length, growths[^1].Growth.SizeBytes);
        Assert.Equal(growths[^2].Growth.FragmentOrdinal, growths[^1].Growth.FragmentOrdinal);

        // The keyframe offsets are real offsets in the muxed file: each points at a video moof.
        using var walk = new MemoryStream(file);
        HashSet<long> videoMoofs = [.. TopLevelBoxes.Walk(walk).Where(box => box.TrackId == 1).Select(box => box.Offset)];
        Assert.All(growths.Where(growth => !growth.Growth.AudioOnly), growth => Assert.Contains(growth.Growth.FragmentOffset, videoMoofs));
    }

    [Fact]
    public void An_audio_writer_that_throws_leaves_the_video_recording_untouched()
    {
        var run = new AudioRun();

        // Frames with samples and no bytes: the audio writer refuses each fragment that holds one.
        run.Feed(0, 10 * S, audio: ticks => ticks is > (2 * S) and < (4 * S) ? new AudioUnit(RecorderHarness.At(ticks), 1024, ReadOnlyMemory<byte>.Empty) : run.Unit(ticks));
        run.Recorder.Complete();

        byte[] file = Assert.Single(run.Harness.Segments).Bytes;
        List<(uint Type, uint? Track, byte[] Bytes)> without = Boxes(File.ReadAllBytes(FixturePath));
        Assert.Equal(
            without.Where(box => box.Type == TopLevelBoxes.Moof).Select(box => box.Bytes),
            Boxes(file).Where(box => box.Type == TopLevelBoxes.Moof && box.Track == 1).Select(box => box.Bytes));
        Assert.True(run.Recorder.AudioCounters.FramesDropped > 0);
        Assert.Equal(0, run.Recorder.Counters.FramesDropped);
        Assert.True(run.Harness.Segments[0].Completed);
    }

    [Fact]
    public void An_audio_writer_that_throws_something_unforeseen_leaves_the_video_recording_untouched()
    {
        var run = new AudioRun(options: new StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(5) });

        // A frame whose bytes cannot be read: the audio writer throws an InvalidOperationException, no ArgumentException.
        run.Feed(0, (10 * S) - RecorderHarness.F, audio: ticks => ticks is >= (2 * S) and < (2 * S) + 5760 ? new AudioUnit(RecorderHarness.At(ticks), 1024, new Unreadable(4).Memory) : run.Unit(ticks));
        run.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = run.Harness.Segments;
        Assert.Equal([0.0, 5.0], run.Harness.Starts);
        Assert.All(segments, segment => Assert.True(segment.Completed));
        Assert.Equal(0, run.Recorder.Counters.FramesDropped);
        Assert.Equal(250, segments.Sum(segment => segment.Fragments.Where(fragment => fragment.TrackId == 1).Sum(fragment => fragment.SampleCount)));
        Assert.True(run.Recorder.AudioCounters.FramesDropped > 0);

        // The segment it happened in keeps the audio written before it, and silence after; the next one records audio again.
        // Within two frames: the camera's frames do not fall on the segment's start, and holes under the fill rule's are left.
        Assert.Equal(5 * 16000, segments[0].Fragments.Where(fragment => fragment.TrackId == 2).Sum(fragment => fragment.Duration), tolerance: 2048);
        Assert.Equal(5 * 16000, segments[1].Fragments.Where(fragment => fragment.TrackId == 2).Sum(fragment => fragment.Duration), tolerance: 2048);
        LoggedLine said = Assert.Single(run.Harness.Log.Lines, line => line.Message.Contains("audio track with silence to its end", StringComparison.Ordinal));
        Assert.Equal("gate", said.Properties["Camera"]);
    }

    [Fact]
    public void After_giving_up_on_audio_the_rest_of_the_segment_is_filled_with_silence()
    {
        var run = new AudioRun();

        // A frame at 2 s that throws something unforeseen: the camera's audio is given up for the rest of the segment.
        run.Feed(0, (10 * S) - RecorderHarness.F, audio: ticks => ticks is >= (2 * S) and < (2 * S) + 5760 ? new AudioUnit(RecorderHarness.At(ticks), 1024, new Unreadable(4).Memory) : run.Unit(ticks));
        run.Recorder.Complete();

        byte[] file = Assert.Single(run.Harness.Segments).Bytes;
        using var stream = new MemoryStream(file);
        List<AudioUnit> units = [.. AudioFragmentReader.Read(stream, RecorderHarness.At(0)).Units];

        // No hole: frame after frame to the end of the video, the frames after the fault the silent AAC frame.
        for (int i = 1; i < units.Count; i++)
        {
            Assert.Equal(run.FrameTicks, units[i].Time.Ticks - units[i - 1].Time.Ticks, tolerance: 1);
        }

        long videoEnd = 10 * S;
        long audioEnd = units[^1].Time.Ticks - RecorderHarness.At(0).Ticks + run.FrameTicks;
        Assert.InRange(videoEnd - audioEnd, 0, 2 * run.FrameTicks);
        byte[] silent = SilentFrames.AacLc(1).ToArray();
        Assert.All(units.Where(unit => unit.Time.Ticks - RecorderHarness.At(0).Ticks >= 3 * S), unit => Assert.Equal(silent, unit.Data.ToArray()));

        // The silence is indexed as filled, from about where the last fragment written before the fault ended, to the end.
        SegmentAudioInfo audio = run.Growths[^1].Growth.Audio!;
        (int start, int duration) = audio.Filled[^1];
        Assert.InRange(start, 1000, 2100);
        Assert.InRange(start + duration, 10000 - 150, 10000);
        Assert.Equal(0, run.Recorder.Counters.FramesDropped);
        Assert.True(run.Recorder.AudioCounters.FramesFilled > 100);
    }

    /// <summary>Bytes that throw when read, as a bug in the audio path would.</summary>
    private sealed class Unreadable(int length) : System.Buffers.MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => throw new InvalidOperationException("unreadable");

        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => throw new InvalidOperationException("unreadable");

        public override void Unpin()
        {
        }

        public override Memory<byte> Memory => CreateMemory(length);

        protected override void Dispose(bool disposing)
        {
        }
    }

    [Fact]
    public void Switching_recording_audio_on_takes_effect_at_the_next_segment_without_restarting_the_stream()
    {
        var run = new AudioRun(recordAudio: false, options: new StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(4) });
        run.Feed(0, (6 * S) - RecorderHarness.F);
        run.Recorder.RecordAudio = true;
        run.Feed(6 * S, 13 * S);
        run.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = run.Harness.Segments;
        Assert.Equal([0.0, 4.0, 8.0, 12.0], run.Harness.Starts);

        // The segment open when it was switched keeps what it opened with; the next ones have audio, from their start.
        Assert.DoesNotContain(segments[1].Fragments, fragment => fragment.TrackId == 2);
        Assert.Contains(segments[2].Fragments, fragment => fragment.TrackId == 2);
        // The camera's first frame of it is 48 ms in: less than the fill rule's hole, so it is not filled.
        Assert.Equal(768, segments[2].Fragments.First(fragment => fragment.TrackId == 2).BaseDecodeTime);

        run.Recorder.RecordAudio = false;
        Assert.Equal(0, run.Recorder.Counters.FramesDropped);
    }

    [Fact]
    public void Switching_recording_audio_off_takes_effect_at_the_next_segment()
    {
        var run = new AudioRun(options: new StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(4) });
        run.Feed(0, (6 * S) - RecorderHarness.F);
        run.Recorder.RecordAudio = false;
        Assert.True(run.Recorder.WantsAudio); // the open segment still has its audio track
        run.Feed(6 * S, 9 * S);
        run.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = run.Harness.Segments;
        Assert.Contains(segments[1].Fragments, fragment => fragment.TrackId == 2);
        Assert.DoesNotContain(segments[2].Fragments, fragment => fragment.TrackId == 2);
        Assert.False(run.Recorder.WantsAudio);
    }

    [Fact]
    public void A_g711_camera_records_alaw_as_the_camera_sends_it()
    {
        var run = new AudioRun(format: AudioRun.Pcma);
        run.Feed(0, 10 * S);
        run.Recorder.Complete();

        byte[] file = Assert.Single(run.Harness.Segments).Bytes;
        using var stream = new MemoryStream(file);
        (AudioFormat format, IEnumerable<AudioUnit> read) = AudioFragmentReader.Read(stream, RecorderHarness.At(0));
        List<AudioUnit> units = [.. read];
        Assert.Equal(("PCMA", 8000, 1), (format.Codec, format.SampleRate, format.Channels));

        // The camera's bytes, untouched, frame for frame.
        Assert.Equal(500, units.Count, tolerance: 1);
        Assert.All(units, unit => Assert.All(unit.Data.ToArray(), value => Assert.Equal(0x2A, value)));
        Assert.Equal("alaw", new AudioTrackConfiguration(format).CodecString);
    }

    [Fact]
    public void A_frame_that_arrives_after_its_segment_ended_is_counted_as_dropped()
    {
        var run = new AudioRun(options: new StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(4) });
        run.Feed(0, (5 * S) - RecorderHarness.F, silentAt: ticks => ticks >= (3 * S) + (S / 2));
        Assert.Equal(0, run.Recorder.AudioCounters.FramesDropped);

        // The segment of 0-4 s has ended (its silence filled); the camera's frame of 3.6 s comes now.
        run.Recorder.AppendAudio(run.Unit(3 * S + (S * 6 / 10)));

        Assert.Equal(1, run.Recorder.AudioCounters.FramesDropped);
    }

    [Fact]
    public void Audio_frames_from_before_the_segment_are_not_written_into_it()
    {
        // Audio that started before the video's first keyframe (and frames lost before it).
        var run = new AudioRun();
        for (long ticks = -2 * S; ticks < 0; ticks += run.FrameTicks)
        {
            run.Recorder.AppendAudio(run.Unit(ticks));
        }

        run.Feed(0, 4 * S);
        run.Recorder.Complete();

        using var stream = new MemoryStream(Assert.Single(run.Harness.Segments).Bytes);
        List<AudioUnit> units = [.. AudioFragmentReader.Read(stream, RecorderHarness.At(0)).Units];
        Assert.Equal(RecorderHarness.At(0), units[0].Time);
    }
}
