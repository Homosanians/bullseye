using System.Buffers.Binary;
using System.Diagnostics;
using Bullseye.Media.Audio;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Recording;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// D19's playback views of a recorded segment (Phase 1e, Task 7), over segments the recorder wrote: 10 s at 25 fps with a
/// keyframe each second, with the simulator's cam2 audio (AAC 16 kHz mono) as track 2, or without audio.
/// </summary>
public sealed class SegmentViewsTests(ITestOutputHelper output)
{
    private const long S = RecorderHarness.S;

    private static readonly AudioFormat Aac16 = new("AAC", 16000, 1, ReadOnlyMemory<byte>.Empty);

    /// <summary>A recorded segment and the sizes it was reported at as it grew.</summary>
    internal sealed record Recorded(byte[] Bytes, IReadOnlyList<long> Sizes);

    internal static Recorded Record(bool audio, AudioFormat? format = null, int seconds = 10)
    {
        var run = new AudioRun(recordAudio: audio, format: format);
        run.Feed(0, (seconds * S) - RecorderHarness.F);
        run.Recorder.Complete();
        RecordedSegment segment = Assert.Single(run.Harness.Segments);
        return new Recorded(segment.Bytes, [.. run.Growths.Select(growth => growth.Growth.SizeBytes).Distinct()]);
    }

    /// <summary>The segment with each audio fragment overwritten in place by a free box of its size (D18).</summary>
    internal static byte[] Expire(byte[] file)
    {
        byte[] expired = (byte[])file.Clone();
        using var stream = new MemoryStream(file);
        foreach (TopLevelBox box in TopLevelBoxes.Walk(stream).Where(box => box.TrackId == MuxedInitSegment.AudioTrackId))
        {
            Span<byte> at = expired.AsSpan((int)box.Offset, (int)box.Size);
            at.Clear();
            BinaryPrimitives.WriteUInt32BigEndian(at, (uint)box.Size);
            "free"u8.CopyTo(at[4..]);
        }

        return expired;
    }

    private static byte[] ReadAll(Stream view)
    {
        using var copy = new MemoryStream();
        view.Position = 0;
        view.CopyTo(copy);
        return copy.ToArray();
    }

    private static byte[] VideoOnly(byte[] file, long? bound = null)
    {
        using var bounded = new BoundedReadStream(new MemoryStream(file), bound ?? file.Length);
        return ReadAll(SegmentViews.VideoOnly(bounded));
    }

    internal static IAudioPipe? PassOnly(AudioFormat wanted, AudioFormat source) =>
        SegmentViews.SameFormat(source, wanted) && PassThroughAudioPipe.CanPass(source) ? new PassThroughAudioPipe(source) : null;

    internal static async Task<(byte[] Bytes, int Fragments)> BothAsync(byte[] file, AudioFormat wanted, int? after = null, bool expired = false, long? bound = null)
    {
        using var bounded = new BoundedReadStream(new MemoryStream(file), bound ?? file.Length);
        BothTracksView view = SegmentViews.BothTracks(bounded, wanted, source => PassOnly(wanted, source), after, expired);
        using var copy = new MemoryStream();
        await foreach (ReadOnlyMemory<byte> piece in view.ReadAsync(CancellationToken.None))
        {
            copy.Write(piece.Span);
        }

        return (copy.ToArray(), view.Fragments);
    }

    private static List<(uint Type, uint? Track, byte[] Bytes)> Boxes(byte[] file) => SegmentAudioMuxTests.Boxes(file);

    private static byte[] InitOf(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return SegmentViews.ReadInit(stream)!;
    }

    [Fact]
    public void A_segment_without_audio_is_served_byte_for_byte_as_before()
    {
        Recorded plain = Record(audio: false);
        using var bounded = new BoundedReadStream(new MemoryStream(plain.Bytes), plain.Bytes.Length);

        Stream view = SegmentViews.VideoOnly(bounded);

        Assert.Same(bounded, view);
        Assert.Equal(plain.Bytes, ReadAll(view));
    }

    [Fact]
    public void A_muxed_segment_without_parameters_is_served_video_only()
    {
        Recorded plain = Record(audio: false);
        Recorded muxed = Record(audio: true);
        Assert.Contains(Boxes(muxed.Bytes), box => box.Track == MuxedInitSegment.AudioTrackId);

        byte[] view = VideoOnly(muxed.Bytes);

        // Chromium, Safari and ffmpeg refuse a muxed fragment under a video-only init (V12): the view has neither track 2 in
        // its init nor a fragment of it, and no free box. What is left is the recording without audio, byte for byte.
        Assert.False(MuxedInitSegment.HasAudio(InitOf(view)));
        Assert.DoesNotContain(Boxes(view), box => box.Track == MuxedInitSegment.AudioTrackId || box.Type == TopLevelBoxes.Free);
        Assert.Equal(plain.Bytes, view);
    }

    [Fact]
    public void A_range_on_the_video_only_view_returns_the_same_bytes_as_the_whole_view_cut_there()
    {
        Recorded muxed = Record(audio: true);
        byte[] whole = VideoOnly(muxed.Bytes);
        using var bounded = new BoundedReadStream(new MemoryStream(muxed.Bytes), muxed.Bytes.Length);
        Stream view = SegmentViews.VideoOnly(bounded);
        Assert.Equal(whole.Length, view.Length);

        var random = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            int from = random.Next(whole.Length);
            int length = Math.Min(random.Next(1, 70_000), whole.Length - from);
            byte[] part = new byte[length];
            view.Position = from;
            view.ReadExactly(part);
            Assert.True(whole.AsSpan(from, length).SequenceEqual(part), $"bytes {from}-{from + length - 1} differ");
        }

        view.Position = whole.Length;
        Assert.Equal(0, view.Read(new byte[16]));
    }

    [Fact]
    public void The_video_only_view_of_a_growing_segment_grows_with_it()
    {
        Recorded muxed = Record(audio: true);
        Assert.True(muxed.Sizes.Count > 4, "the segment grew in too few steps to follow");

        byte[] previous = [];
        foreach (long size in muxed.Sizes)
        {
            byte[] view = VideoOnly(muxed.Bytes, size);

            // Each view starts with the one before it, and the last is the view of the whole file.
            Assert.True(view.AsSpan().StartsWith(previous), $"the view at {size} bytes does not continue the one before");
            Assert.True(view.Length >= previous.Length);
            previous = view;
        }

        Assert.Equal(VideoOnly(muxed.Bytes), previous);
    }

    [Fact]
    public async Task Tracks_all_with_audio_in_the_segments_own_format_is_the_file_as_it_is()
    {
        Recorded muxed = Record(audio: true);
        int fragments = Boxes(muxed.Bytes).Count(box => box.Type == TopLevelBoxes.Moof);

        (byte[] bytes, int count) = await BothAsync(muxed.Bytes, Aac16);

        Assert.Equal(muxed.Bytes, bytes);
        Assert.Equal(fragments, count);
    }

    [Fact]
    public void A_segment_whose_audio_has_expired_has_the_same_video_only_view()
    {
        Recorded muxed = Record(audio: true);
        byte[] expired = Expire(muxed.Bytes);
        Assert.Contains(Boxes(muxed.Bytes), box => box.Track == MuxedInitSegment.AudioTrackId);

        Assert.Equal(VideoOnly(muxed.Bytes), VideoOnly(expired));
    }

    [Fact]
    public async Task An_unmuted_run_crossing_a_segment_without_audio_gets_a_silent_track_in_the_same_format()
    {
        Recorded plain = Record(audio: false);
        Recorded muxed = Record(audio: true);

        (byte[] silent, int count) = await BothAsync(plain.Bytes, Aac16);

        // The init is the one a segment recorded with that audio has: the run plays on in one SourceBuffer.
        Assert.Equal(InitOf(muxed.Bytes), InitOf(silent));
        Assert.Equal(Boxes(plain.Bytes).Count(box => box.Type == TopLevelBoxes.Moof), count);

        // The video is the file's; after each video fragment comes silence over its span, on the segment's own clock.
        Assert.Equal(Boxes(plain.Bytes).Where(box => box.Type == TopLevelBoxes.Moof).Select(box => box.Bytes), Boxes(silent).Where(box => box.Track != MuxedInitSegment.AudioTrackId && box.Type == TopLevelBoxes.Moof).Select(box => box.Bytes));
        using var stream = new MemoryStream(silent);
        (AudioFormat format, IEnumerable<AudioUnit> units) = AudioFragmentReader.Read(stream, new MediaTime(0));
        List<AudioUnit> frames = [.. units];
        Assert.Equal(("AAC", 16000, 1), (format.Codec, format.SampleRate, format.Channels));
        Assert.All(frames, frame => Assert.Equal(SilentFrames.AacLc(1).ToArray(), frame.Data.ToArray()));
        Assert.Equal(0, frames[0].Time.Ticks);
        long frameTicks = 1024 * MediaTime.ClockRate / 16000;
        for (int i = 1; i < frames.Count; i++)
        {
            Assert.InRange(frames[i].Time.Ticks - frames[i - 1].Time.Ticks, frameTicks - 1, frameTicks + 1);
            Assert.False(frames[i].TimelineBroke);
        }

        // 10 s of video: the silence ends within one frame of it.
        long end = frames[^1].Time.Ticks + frameTicks;
        Assert.InRange(end, (10 * S) - frameTicks, (10 * S) + frameTicks);
    }

    [Fact]
    public async Task A_segment_whose_audio_has_expired_gets_silence_in_the_wanted_format()
    {
        Recorded muxed = Record(audio: true);
        byte[] expired = Expire(muxed.Bytes);

        (byte[] bytes, _) = await BothAsync(expired, Aac16, expired: true);
        using var stream = new MemoryStream(bytes);
        List<AudioUnit> frames = [.. AudioFragmentReader.Read(stream, new MediaTime(0)).Units];

        Assert.DoesNotContain(Boxes(bytes), box => box.Type == TopLevelBoxes.Free);
        Assert.NotEmpty(frames);
        Assert.All(frames, frame => Assert.Equal(SilentFrames.AacLc(1).ToArray(), frame.Data.ToArray()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_n_returns_only_the_fragments_written_since(bool audio)
    {
        Recorded segment = Record(audio);
        (byte[] whole, int total) = await BothAsync(segment.Bytes, Aac16);

        // A player that follows the growing file: the first answer, then each time only what came after what it has.
        using var followed = new MemoryStream();
        int? after = null;
        foreach (long size in segment.Sizes)
        {
            (byte[] bytes, int count) = await BothAsync(segment.Bytes, Aac16, after, bound: size);
            Assert.True(count >= (after ?? 0));
            followed.Write(bytes);
            after = count;
        }

        Assert.Equal(total, after);
        Assert.Equal(whole, followed.ToArray());

        // Nothing new: nothing but the count.
        (byte[] none, int same) = await BothAsync(segment.Bytes, Aac16, total);
        Assert.Empty(none);
        Assert.Equal(total, same);
    }

    [Fact]
    public async Task Audio_that_cannot_be_brought_to_the_format_is_silence_and_a_format_without_silence_is_refused()
    {
        Recorded pcma = Record(audio: true, format: AudioRun.Pcma);
        Recorded plain = Record(audio: false);
        using var muxed = new MemoryStream(pcma.Bytes);
        using var silent = new MemoryStream(plain.Bytes);
        var flac = new AudioFormat("FLAC", 16000, 1, ReadOnlyMemory<byte>.Empty);

        BothTracksView view = SegmentViews.BothTracks(muxed, Aac16, source => PassOnly(Aac16, source), null, audioExpired: false);
        Assert.True(view.Silent);
        Assert.Equal((await BothAsync(pcma.Bytes, Aac16, expired: true)).Bytes, (await BothAsync(pcma.Bytes, Aac16)).Bytes);
        Assert.Throws<NotSupportedException>(() => SegmentViews.BothTracks(silent, flac, source => PassOnly(flac, source), null, audioExpired: false));
    }

    private static readonly AudioFormat Opus = new("OPUS", 48000, 1, ReadOnlyMemory<byte>.Empty);

    private static async Task<(byte[] Bytes, int Fragments)> TranscodedAsync(byte[] file, int? after = null)
    {
        using var bounded = new BoundedReadStream(new MemoryStream(file), file.Length);
        BothTracksView view = SegmentViews.BothTracks(bounded, Opus, source => new TranscodingPipe(source, AudioTranscodes.NewOpusEncoder), after, audioExpired: false);
        using var copy = new MemoryStream();
        await foreach (ReadOnlyMemory<byte> piece in view.ReadAsync(CancellationToken.None))
        {
            copy.Write(piece.Span);
        }

        return (copy.ToArray(), view.Fragments);
    }

    [Fact]
    public async Task A_recorded_pcma_segment_is_transcoded_fragment_for_fragment_in_the_files_count()
    {
        byte[] file = Record(audio: true, format: AudioRun.Pcma).Bytes;
        (byte[] whole, int fragments) = await TranscodedAsync(file);

        using var read = new MemoryStream(whole);
        (AudioFormat format, IEnumerable<AudioUnit> units) = AudioFragmentReader.Read(read, new MediaTime(0));
        List<AudioUnit> audio = [.. units];
        Assert.Equal(("OPUS", 48000, 1), (format.Codec, format.SampleRate, format.Channels));
        using var original = new MemoryStream(file);
        List<TopLevelBox> boxes = [.. TopLevelBoxes.Walk(original).Where(box => box.Type == TopLevelBoxes.Moof)];
        Assert.Equal(boxes.Count, fragments);
        using var served = new MemoryStream(whole);
        Assert.Equal(boxes.Select(box => box.TrackId), TopLevelBoxes.Walk(served).Where(box => box.Type == TopLevelBoxes.Moof).Select(box => box.TrackId));

        // 20 ms frames back to back from the segment's first audio, over all of it (the last padded out).
        (_, IEnumerable<AudioUnit> camera) = AudioFragmentReader.Read(new MemoryStream(file), new MediaTime(0));
        List<AudioUnit> source = [.. camera];
        Assert.Equal(source[0].Time, audio[0].Time);
        for (int i = 1; i < audio.Count; i++)
        {
            Assert.Equal(1800, audio[i].Time.Ticks - audio[i - 1].Time.Ticks);
        }

        long sourceEnd = source[^1].Time.Ticks + ((long)source[^1].Samples * MediaTime.ClockRate / 8000);
        Assert.InRange(audio[^1].Time.Ticks + 1800 - sourceEnd, 0, 1799);
    }

    [Fact]
    public async Task A_transcoded_view_asked_after_n_carries_on_where_the_whole_view_has_its_n_th_fragment()
    {
        byte[] file = Record(audio: true, format: AudioRun.Pcma).Bytes;
        (byte[] whole, _) = await TranscodedAsync(file);
        (byte[] rest, _) = await TranscodedAsync(file, after: 6);
        byte[] init = InitOf(whole);

        List<AudioUnit> all = [.. AudioFragmentReader.Read(new MemoryStream(whole), new MediaTime(0)).Units];
        List<AudioUnit> later = [.. AudioFragmentReader.Read(new MemoryStream([.. init, .. rest]), new MediaTime(0)).Units];

        // The later response starts at a camera frame the whole one also covered: no gap, and an overlap of less than a frame.
        AudioUnit first = later[0];
        Assert.Contains(all, unit => unit.Time == first.Time);
        Assert.Equal(all[^1].Time, later[^1].Time);
    }

    [Fact]
    public async Task A_pcma_segment_has_a_silent_pcma_track_of_whole_20_ms_frames()
    {
        Recorded plain = Record(audio: false);
        var pcma = new AudioFormat("PCMA", 8000, 1, ReadOnlyMemory<byte>.Empty);

        (byte[] bytes, _) = await BothAsync(plain.Bytes, pcma);
        using var stream = new MemoryStream(bytes);
        (AudioFormat format, IEnumerable<AudioUnit> units) = AudioFragmentReader.Read(stream, new MediaTime(0));

        Assert.Equal("PCMA", format.Codec);
        Assert.All(units, unit =>
        {
            Assert.Equal(160, unit.Samples);
            Assert.All(unit.Data.ToArray(), code => Assert.Equal(0xD5, code));
        });
    }

    // Wall-clock time: CI's unit stage leaves Category=Measurement out, and it is run by hand.
    [Fact]
    [Trait("Category", "Measurement")]
    public void The_video_only_view_of_a_60_second_segment_is_made_in_a_couple_of_milliseconds()
    {
        Recorded muxed = Record(audio: true, seconds: 60);
        string path = Path.Combine(Path.GetTempPath(), $"bullseye-walk-{Guid.NewGuid():N}.mp4");
        File.WriteAllBytes(path, muxed.Bytes);
        try
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096);
            int boxes = TopLevelBoxes.Walk(file).Count();
            var times = new List<double>();
            for (int i = 0; i < 50; i++)
            {
                long started = Stopwatch.GetTimestamp();
                using var bounded = new BoundedReadStream(new NotOwned(file), file.Length);
                Stream view = SegmentViews.VideoOnly(bounded);
                times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                Assert.True(view.Length > 0);
            }

            times.Sort();
            double median = times[times.Count / 2];
            output.WriteLine($"60 s muxed segment: {muxed.Bytes.Length} bytes, {boxes} top-level boxes; video-only view built (init read, walk, init rewritten) in {median:F3} ms median, {times[^1]:F3} ms worst of {times.Count}");
            // The target is 2 ms (measured: about 0.5 ms); the bound leaves room for a loaded runner.
            Assert.True(median < 10, $"the walk took {median:F3} ms");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [MediaToolsFact]
    public async Task Ffmpeg_decodes_both_views_of_a_real_recording_without_an_error()
    {
        // A real H.264 recording, given a silent AAC track by the both-tracks view: a muxed segment as the recorder writes one.
        long start = 0;
        List<AccessUnit> units = FfmpegReadBackTests.AccessUnits(VideoCodec.H264, FfmpegReadBackTests.H264Source.Value.AnnexB, start);
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(VideoCodec.H264, units[0].Data));
        using var plain = new MemoryStream();
        plain.Write(writer.CreateInitSegment().Span);
        plain.Write(writer.WriteFragment(units[..25], units[25].Time, allowDeltaStart: false).Span);
        plain.Write(writer.WriteFragment(units[25..], null, allowDeltaStart: false).Span);
        (byte[] muxed, _) = await BothAsync(plain.ToArray(), Aac16);
        byte[] videoOnly = VideoOnly(muxed);
        Assert.Equal(plain.ToArray(), videoOnly);

        string directory = Directory.CreateTempSubdirectory("bullseye-views-").FullName;
        try
        {
            string both = Path.Combine(directory, "both.mp4");
            string video = Path.Combine(directory, "video.mp4");
            await File.WriteAllBytesAsync(both, muxed);
            await File.WriteAllBytesAsync(video, videoOnly);

            (int exitCode, _, string errors) = MediaTools.Run("ffmpeg", "-v", "error", "-i", both, "-map", "0", "-f", "null", "-");
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            (exitCode, string streams, errors) = MediaTools.Run("ffprobe", "-v", "error", "-show_entries", "stream=codec_type,codec_name,sample_rate,channels", "-of", "csv=p=0", both);
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
            Assert.Contains("aac,audio,16000,1", streams, StringComparison.Ordinal);
            (exitCode, _, errors) = MediaTools.Run("ffmpeg", "-v", "error", "-i", video, "-f", "null", "-");
            Assert.True(exitCode == 0 && errors.Length == 0, errors);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A stream that passes everything to another and leaves it open when disposed.</summary>
    private sealed class NotOwned(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => inner.Read(buffer);

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
