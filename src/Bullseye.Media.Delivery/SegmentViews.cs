using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Bullseye.Media.Audio;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Delivery;

/// <summary>
/// D19's playback views of a recorded segment, whose audio, when it has any, is track 2 (D3).
/// <list type="bullet">
/// <item><see cref="VideoOnly"/>: the init without track 2 and the file without its audio fragments and free boxes. Chromium,
/// Safari and ffmpeg refuse a muxed fragment under a video-only init (Task 1, V12), so both go. A segment without audio is
/// the file itself.</item>
/// <item><see cref="BothTracks"/>: the video as it is and the audio in one format, so that a run of segments plays in one
/// SourceBuffer: passed through when the segment's audio is already in that format, or a silent track in that format for a
/// segment without audio or with expired audio. Each response holds whole top-level fragments, counted so that a growing
/// file is followed by asking for those after the last one received.</item>
/// </list>
/// The views read a stream bounded to what the index counts as whole (the segment may still be written past that).
/// </summary>
public static class SegmentViews
{
    /// <summary>
    /// The boxes before the first moof (ftyp and moov): the init segment. Null when they are not all there (the file ends
    /// in the middle of a box before any moof), or a box states a size this project never writes before the first fragment
    /// (0, 1, or less than its header): the file is not a segment the views know, and is served as it is.
    /// </summary>
    public static byte[]? ReadInit(Stream segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        Span<byte> header = stackalloc byte[8];
        long at = 0;
        long length = segment.Length;
        while (length - at >= 8)
        {
            segment.Position = at;
            segment.ReadExactly(header);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == TopLevelBoxes.Moof)
            {
                break;
            }

            if (size < 8)
            {
                // Size 1 (64-bit) and 0 (to the end) are never written before the first fragment: not an init this knows.
                return null;
            }

            if (size > length - at)
            {
                return null;
            }

            at += size;
        }

        if (at == 0)
        {
            return null;
        }

        byte[] init = new byte[at];
        segment.Position = 0;
        segment.ReadExactly(init);
        return init;
    }

    /// <summary>
    /// D19's video-only view: for a segment with audio, the init without track 2 followed by every other top-level box but
    /// the audio fragments and the free boxes, as a read-only seekable stream whose positions are the view's own (a byte
    /// range is in view coordinates). For a segment without audio, <paramref name="segment"/> itself, positioned at 0:
    /// the file exactly as it was served before audio existed.
    /// </summary>
    /// <param name="segment">A seekable stream over the segment, bounded to its whole fragments. The view reads it and does not own it.</param>
    /// <exception cref="InvalidDataException">The segment's boxes cannot be walked.</exception>
    public static Stream VideoOnly(Stream segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        byte[]? init = ReadInit(segment);
        if (init is null || !MuxedInitSegment.HasAudio(init))
        {
            segment.Position = 0;
            return segment;
        }

        var pieces = new List<(long Offset, long Length)>();
        foreach (TopLevelBox box in TopLevelBoxes.Walk(segment))
        {
            if (box.Offset < init.Length || (box.Type == TopLevelBoxes.Moof && box.TrackId == MuxedInitSegment.AudioTrackId))
            {
                continue;
            }

            pieces.Add((box.Offset, box.Size));
        }

        return new SplicedStream(segment, MuxedInitSegment.WithoutAudio(init), pieces);
    }

    /// <summary>
    /// D19's both-tracks view in one audio format. What is served is decided here, before any byte, so a format this view
    /// cannot produce is known before an answer starts.
    /// <list type="bullet">
    /// <item>A segment whose audio is there: its audio fragments as they are, when <paramref name="pipeFor"/> gives a pipe
    /// that passes the segment's format through; or each audio fragment transcoded in its place, under its number, when the pipe changes the format (Task 8).</item>
    /// <item>A segment without audio, or whose audio has expired: after each video fragment, a fragment of silence over the
    /// same span, in <paramref name="wanted"/> (an AAC format without a configuration is given AAC-LC's). The silent frames
    /// lie on a grid of whole frames from the segment's start, so the track is the same whichever fragment a response starts
    /// at. <paramref name="pipeFor"/> is asked for a pipe from <paramref name="wanted"/> to itself, whose silent frame it uses.</item>
    /// </list>
    /// Both tracks keep the segment's own origin (tfdt 0 is its first video frame), so the audio lines up with the video
    /// across a run of segments exactly as the video does.
    /// </summary>
    /// <param name="segment">A seekable stream over the segment, bounded to its whole fragments. The view reads it and does not own it.</param>
    /// <param name="wanted">The one audio format of the run.</param>
    /// <param name="pipeFor">A pipe from the given format to <paramref name="wanted"/>, or null when none can be made.</param>
    /// <param name="after">
    /// Null: the init, then every fragment. A number n: only the top-level fragments after the n-th (video and audio
    /// fragments of the file count alike; free boxes do not), and no init.
    /// </param>
    /// <param name="audioExpired">The index says the segment's audio was expired in place (D18): it is treated as absent.</param>
    /// <exception cref="NotSupportedException">No silent track can be made in <paramref name="wanted"/>.</exception>
    /// <exception cref="InvalidDataException">The segment's boxes cannot be walked, or it has no init yet.</exception>
    public static BothTracksView BothTracks(Stream segment, AudioFormat wanted, Func<AudioFormat, IAudioPipe?> pipeFor, int? after, bool audioExpired)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(pipeFor);
        ArgumentOutOfRangeException.ThrowIfNegative(after ?? 0, nameof(after));
        byte[] init = ReadInit(segment) ?? throw new InvalidDataException("The segment has no whole init segment.");
        List<TopLevelBox> fragments = [.. TopLevelBoxes.Walk(segment).Where(box => box.Type == TopLevelBoxes.Moof)];
        int start = Math.Min(after ?? 0, fragments.Count);
        int total = Math.Max(after ?? 0, fragments.Count);

        segment.Position = 0;
        if (MuxedInitSegment.HasAudio(init) && !audioExpired && pipeFor(AudioFragmentReader.Read(segment, default).Format) is { } pipe)
        {
            segment.Position = 0;
            AudioFormat source = AudioFragmentReader.Read(segment, default).Format;
            if (SameFormat(pipe.Output, source))
            {
                return new BothTracksView(segment, after is null ? init : null, fragments.GetRange(start, fragments.Count - start), silence: null, total);
            }

            AudioTrackConfiguration transcoded;
            try
            {
                transcoded = new AudioTrackConfiguration(pipe.Output);
            }
            catch (ArgumentException error)
            {
                throw new NotSupportedException($"No audio track can be written as {pipe.Output.Codec}.", error);
            }

            // Each audio fragment of the file is replaced by one of the transcoded audio, in its place and under its number.
            segment.Position = 0;
            Dictionary<long, IReadOnlyList<AudioUnit>> units = AudioFragmentReader.ReadByFragment(segment, new MediaTime(0)).Fragments
                .ToDictionary(fragment => fragment.Offset, fragment => fragment.Units);
            var ordinals = new Dictionary<long, int>(fragments.Count);
            for (int i = 0; i < fragments.Count; i++)
            {
                ordinals[fragments[i].Offset] = i + 1;
            }

            var transcodePlan = new TranscodePlan(transcoded, pipe, units, ordinals);
            byte[]? withTranscode = after is null ? MuxedInitSegment.WithAudio(init, transcoded) : null;
            return new BothTracksView(segment, withTranscode, fragments.GetRange(start, fragments.Count - start), silence: null, total, transcodePlan);
        }

        // No audio, expired audio, or audio that cannot be brought to the run's format (an older G.711 segment in an AAC run):
        // a silent track in the run's format, so the picture plays on (the picture is never lost over sound).

        AudioFormat silent = wanted.Codec == AudioCodecs.Aac && wanted.Configuration.IsEmpty
            ? wanted with { Configuration = AudioTrackConfiguration.AacLowComplexity(wanted.SampleRate, wanted.Channels) }
            : wanted;
        IAudioPipe silence = pipeFor(silent) ?? throw new NotSupportedException($"No silence can be made as {wanted.Codec}.");
        AudioTrackConfiguration configuration;
        try
        {
            configuration = new AudioTrackConfiguration(silence.Output);
        }
        catch (ArgumentException error)
        {
            throw new NotSupportedException($"No audio track can be written as {silence.Output.Codec}.", error);
        }

        int frame = FrameSamples(silence.Output);
        ReadOnlyMemory<byte> data = frame > 0 ? OneSilentFrame(silence, frame) : ReadOnlyMemory<byte>.Empty;
        if (data.IsEmpty)
        {
            throw new NotSupportedException($"No silent frame is known for {silence.Output.Codec}.");
        }

        // Each video fragment's span, in file order beside its moof. Audio fragments (a segment with expired audio has none
        // left) are not served: silence takes their place.
        segment.Position = 0;
        FragmentScan scan = FragmentReader.Read(segment);
        uint videoTrack = scan.Timescales.Keys.FirstOrDefault(track => track != MuxedInitSegment.AudioTrackId, 1u);
        long videoScale = scan.Timescales.TryGetValue(videoTrack, out uint scale) && scale > 0 ? scale : MediaTime.ClockRate;
        List<Fragment> spans = [.. scan.Fragments.Where(fragment => fragment.TrackId == videoTrack)];
        var plan = new SilencePlan(configuration, frame, data, new Dictionary<long, (long From, long To, int Ordinal)>());
        int video = 0;
        foreach (TopLevelBox box in fragments)
        {
            if (box.TrackId == MuxedInitSegment.AudioTrackId)
            {
                continue;
            }

            if (video < spans.Count)
            {
                Fragment span = spans[video];
                plan.Spans[box.Offset] = (span.BaseDecodeTime * MediaTime.ClockRate / videoScale, (span.BaseDecodeTime + span.Duration) * MediaTime.ClockRate / videoScale, video + 1);
            }

            video++;
        }

        byte[]? head = after is null ? MuxedInitSegment.WithAudio(init, configuration) : null;
        return new BothTracksView(segment, head, fragments.GetRange(start, fragments.Count - start), plan, total) { Silent = true };
    }

    /// <summary>The same codec (without regard to case), rate and channel count.</summary>
    public static bool SameFormat(AudioFormat one, AudioFormat other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        return string.Equals(one.Codec, other.Codec, StringComparison.OrdinalIgnoreCase) && one.SampleRate == other.SampleRate && one.Channels == other.Channels;
    }

    /// <summary>The samples of one silent frame of the codec: AAC's 1,024, Opus's 20 ms at 48 kHz, G.711's 20 ms; 0 for any other.</summary>
    private static int FrameSamples(AudioFormat format) => format.Codec switch
    {
        AudioCodecs.Aac => 1024,
        AudioCodecs.Opus => SilentFrames.OpusSamples,
        AudioCodecs.Pcma or AudioCodecs.Pcmu => format.SampleRate / 50,
        _ => 0,
    };

    private static ReadOnlyMemory<byte> OneSilentFrame(IAudioPipe pipe, int frame)
    {
        int rate = pipe.Output.SampleRate;
        long ticks = ((long)frame * MediaTime.ClockRate / rate) + 2;
        IReadOnlyList<AudioUnit> units = pipe.Silence(new MediaTime(0), new MediaTime(ticks));
        return units.Count > 0 && units[0].Samples == frame ? units[0].Data : ReadOnlyMemory<byte>.Empty;
    }

    /// <summary>
    /// The transcoded track of a both-tracks view (Task 8): its format, the pipe the segment's audio goes through, the
    /// units of each audio fragment and the place of each fragment in the file (1 for the first), by the moof's offset.
    /// </summary>
    internal sealed record TranscodePlan(AudioTrackConfiguration Configuration, IAudioPipe Pipe, Dictionary<long, IReadOnlyList<AudioUnit>> Units, Dictionary<long, int> Ordinals);

    /// <summary>The silent track of a both-tracks view: its format, one silent frame, and each video fragment's span (90 kHz) by the moof's offset.</summary>
    internal sealed record SilencePlan(AudioTrackConfiguration Configuration, int FrameSamples, ReadOnlyMemory<byte> Frame, Dictionary<long, (long From, long To, int Ordinal)> Spans)
    {
        /// <summary>The silent frames whose start falls in [from, to): a grid of whole frames from tfdt 0.</summary>
        internal List<AudioUnit> Over(long from, long to)
        {
            int rate = Configuration.Format.SampleRate;
            long first = CeilingFrame(from, rate);
            long last = CeilingFrame(to, rate);
            var units = new List<AudioUnit>((int)Math.Max(0, last - first));
            for (long frame = first; frame < last; frame++)
            {
                long sample = frame * FrameSamples;

                // Rounded to the nearest tick, so the writer, which rounds back to the nearest sample, lands on the grid.
                long ticks = ((sample * MediaTime.ClockRate) + (rate / 2)) / rate;
                units.Add(new AudioUnit(new MediaTime(ticks), FrameSamples, Frame));
            }

            return units;
        }

        private long CeilingFrame(long ticks, int rate)
        {
            long frameTicksTimesRate = (long)FrameSamples * MediaTime.ClockRate;
            return ((ticks * rate) + frameTicksTimesRate - 1) / frameTicksTimesRate;
        }
    }
}

/// <summary>
/// A both-tracks view of one segment, decided and ready to be sent: <see cref="Fragments"/> for the
/// <c>Bullseye-Fragments</c> header, then the bytes of <see cref="ReadAsync"/>.
/// </summary>
public sealed class BothTracksView
{
    private const int CopyBufferBytes = 64 * 1024;

    private readonly Stream _segment;
    private readonly byte[]? _init;
    private readonly IReadOnlyList<TopLevelBox> _fragments;
    private readonly SegmentViews.SilencePlan? _silence;
    private readonly SegmentViews.TranscodePlan? _transcode;

    internal BothTracksView(Stream segment, byte[]? init, IReadOnlyList<TopLevelBox> fragments, SegmentViews.SilencePlan? silence, int total, SegmentViews.TranscodePlan? transcode = null)
    {
        _transcode = transcode;
        _segment = segment;
        _init = init;
        _fragments = fragments;
        _silence = silence;
        Fragments = total;
    }

    /// <summary>The running count of the file's top-level fragments the client has once it has this response: the <c>after</c> of its next request.</summary>
    public int Fragments { get; }

    /// <summary>The audio of this view is silence: the segment has none, it expired, or it cannot be brought to the asked format.</summary>
    public bool Silent { get; init; }

    /// <summary>How many of the file's fragments this response holds.</summary>
    public int Served => _fragments.Count;

    /// <summary>
    /// The view's bytes in pieces: the init (unless <c>after</c> was given), then each fragment, and its silence when there
    /// is one; a transcoded view has each audio fragment in its place transcoded, and the samples its encoder still holds at
    /// the end padded out into the last one.
    /// </summary>
    public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_init is not null)
        {
            yield return _init;
        }

        if (_transcode is not null)
        {
            await foreach (ReadOnlyMemory<byte> piece in ReadTranscodedAsync(_transcode, cancellationToken).ConfigureAwait(false))
            {
                yield return piece;
            }

            yield break;
        }

        // A silent fragment is numbered after the video fragment it follows, so a response that starts later numbers it the same.
        uint sequence = 0;
        AudioFragmentWriter? writer = _silence is null ? null : new AudioFragmentWriter(_silence.Configuration, MuxedInitSegment.AudioTrackId, () => sequence, new MediaTime(0));
        byte[] buffer = new byte[CopyBufferBytes];
        foreach (TopLevelBox fragment in _fragments)
        {
            if (_silence is not null && fragment.TrackId == MuxedInitSegment.AudioTrackId)
            {
                continue;
            }

            _segment.Position = fragment.Offset;
            long left = fragment.Size;
            while (left > 0)
            {
                int read = await _segment.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new EndOfStreamException("The segment is shorter than its fragments.");
                }

                // Handed on before the next read overwrites the buffer: the caller writes each piece before asking for the next.
                yield return buffer.AsMemory(0, read);
                left -= read;
            }

            if (writer is not null && _silence!.Spans.TryGetValue(fragment.Offset, out (long From, long To, int Ordinal) span))
            {
                List<AudioUnit> units = _silence.Over(span.From, span.To);
                if (units.Count > 0)
                {
                    sequence = (uint)span.Ordinal;
                    yield return writer.WriteFragment(units);
                }
            }
        }
    }

    private async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadTranscodedAsync(SegmentViews.TranscodePlan plan, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Each transcoded fragment takes the number of the fragment it replaces, so a response that starts later numbers it the same.
        uint sequence = 0;
        var writer = new AudioFragmentWriter(plan.Configuration, MuxedInitSegment.AudioTrackId, () => sequence, new MediaTime(0));
        long lastAudio = _fragments.LastOrDefault(fragment => fragment.TrackId == MuxedInitSegment.AudioTrackId).Offset;
        byte[] buffer = new byte[CopyBufferBytes];
        try
        {
            foreach (TopLevelBox fragment in _fragments)
            {
                if (fragment.TrackId == MuxedInitSegment.AudioTrackId)
                {
                    var units = new List<AudioUnit>();
                    if (plan.Units.TryGetValue(fragment.Offset, out IReadOnlyList<AudioUnit>? camera))
                    {
                        foreach (AudioUnit unit in camera)
                        {
                            units.AddRange(plan.Pipe.Push(unit));
                        }
                    }

                    if (fragment.Offset == lastAudio && plan.Pipe is TranscodingPipe transcoding)
                    {
                        units.AddRange(transcoding.Flush());
                    }

                    if (units.Count > 0)
                    {
                        sequence = (uint)plan.Ordinals[fragment.Offset];
                        yield return writer.WriteFragment(units);
                    }

                    continue;
                }

                _segment.Position = fragment.Offset;
                long left = fragment.Size;
                while (left > 0)
                {
                    int read = await _segment.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        throw new EndOfStreamException("The segment is shorter than its fragments.");
                    }

                    yield return buffer.AsMemory(0, read);
                    left -= read;
                }
            }
        }
        finally
        {
            (plan.Pipe as IDisposable)?.Dispose();
        }
    }
}
