using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Recording;

/// <summary>One audio fragment made for a segment: its bytes (one moof and its mdat) and the span it covers, in 90 kHz ticks.</summary>
public readonly record struct MuxedAudioFragment(ReadOnlyMemory<byte> Bytes, long StartTicks, long DurationTicks, int Frames);

/// <summary>
/// The audio track of one segment (D3, D9): it holds the camera's audio frames until the video reaches past them, and makes
/// them into fragments of track 2, each about a second long, with every hole longer than the fill rule's filled by silent frames
/// (<see cref="AudioSilenceFill"/>). Its decode times count from the segment's first video frame, as the video's do.
/// <para>
/// <see cref="Take"/> is asked for the audio before a moment, just before the video fragment that starts there is written, so an
/// audio fragment always comes before the video fragment that follows it in time and a frame that arrives up to a group of
/// pictures late still finds its place. A frame before what was already written (late past that, or before the segment) is
/// dropped, never written out of order. Pure: no clock and no I/O.
/// </para>
/// </summary>
public sealed class SegmentAudioMux
{
    /// <summary>The longest audio fragment: about one second of audio (D3).</summary>
    public static readonly TimeSpan FragmentLength = TimeSpan.FromSeconds(1);

    /// <summary>The most frames held for a segment before the oldest go: far more than a group of pictures of any codec.</summary>
    public const int MaxPending = 4_096;

    private readonly AudioFragmentWriter _writer;
    private readonly AudioSilenceFill _fill;
    private readonly long _origin;
    private readonly long _fragmentSamples;
    private readonly List<AudioUnit> _pending = [];
    private readonly List<(long Start, long Duration)> _filled = [];
    private uint _sequence;
    private long _cursor;

    // Where the fragments last handed out end, and the silent frames counted by then: a Take that throws leaves both past what was written.
    private long _committed;
    private long _committedFilled;

    // The track so far ends in silence that stopped short of a moment (the end of a Take): the hole goes on, so the rest of
    // it is filled up to the camera's next frame however short it is.
    private bool _inHole;

    /// <param name="format">The camera's audio, as the session described it.</param>
    /// <param name="origin">The time of the segment's first video frame, where the video track's decode time counts from.</param>
    /// <exception cref="ArgumentException">The format cannot be written (<see cref="AudioTrackConfiguration"/>).</exception>
    /// <exception cref="NotSupportedException">The codec has no silent frame.</exception>
    public SegmentAudioMux(AudioFormat format, MediaTime origin)
    {
        ArgumentNullException.ThrowIfNull(format);
        Configuration = new AudioTrackConfiguration(format);
        _fill = new AudioSilenceFill(format);
        _writer = new AudioFragmentWriter(Configuration, MuxedInitSegment.AudioTrackId, () => ++_sequence, origin);
        _origin = origin.Ticks;
        _cursor = origin.Ticks;
        _committed = origin.Ticks;
        _fragmentSamples = Math.Max(1, (long)(FragmentLength.TotalSeconds * format.SampleRate));
        Format = format;
    }

    public AudioFormat Format { get; }

    public AudioTrackConfiguration Configuration { get; }

    /// <summary>Where the audio written so far ends, in 90 kHz ticks.</summary>
    public long WrittenTo => _cursor;

    /// <summary>The spans filled with silence so far, from the segment's start, in 90 kHz ticks; joined where they touch.</summary>
    public IReadOnlyList<(long Start, long Duration)> Filled => _filled;

    /// <summary>Silent frames made for this segment so far.</summary>
    public long FramesFilled { get; private set; }

    /// <summary>Frames held and not written yet.</summary>
    public int PendingCount => _pending.Count;

    /// <summary>
    /// True once <see cref="FillOnly"/> was called: the rest of the segment is silence. The camera's frames are still held,
    /// so those past the segment's end go to the next one, but each that falls within this segment is dropped.
    /// </summary>
    public bool SilenceOnly { get; private set; }

    /// <summary>Holds a frame of the camera's until the video passes it. Returns how many frames were dropped to make room (0 or 1).</summary>
    public int Add(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        int dropped = 0;
        if (_pending.Count >= MaxPending)
        {
            _pending.RemoveAt(0);
            dropped++;
        }

        _pending.Add(unit);
        return dropped;
    }

    /// <summary>The frames held, for the next segment when this one ends; they are no longer this one's.</summary>
    public List<AudioUnit> Release()
    {
        List<AudioUnit> left = [.. _pending];
        _pending.Clear();
        return left;
    }

    /// <summary>
    /// After a fault of the audio code: the frames held go, the camera's frames within the segment from here are dropped, and every later
    /// <see cref="Take"/> writes silence up to its moment, so the track has no hole where the video goes on (D9). What the
    /// failed take had counted past the fragments handed out is forgotten. Returns how many frames were held.
    /// </summary>
    public int FillOnly()
    {
        int held = _pending.Count;
        _pending.Clear();
        SilenceOnly = true;
        _cursor = _committed;
        FramesFilled = _committedFilled;
        _inHole = true;
        long written = _committed - _origin;
        for (int i = _filled.Count - 1; i >= 0; i--)
        {
            (long start, long duration) = _filled[i];
            if (start >= written)
            {
                _filled.RemoveAt(i);
            }
            else if (start + duration > written)
            {
                _filled[i] = (start, written - start);
            }
        }

        return held;
    }

    /// <summary>
    /// The fragments of every frame held that starts before <paramref name="until"/>, with the holes up to there filled.
    /// </summary>
    /// <param name="until">The start of the video fragment about to be written, or the end of the segment.</param>
    /// <param name="dropped">Frames of the camera's that were not written: before what was written already, or refused by the writer.</param>
    public IReadOnlyList<MuxedAudioFragment> Take(MediaTime until, out int dropped)
    {
        dropped = 0;
        long end = until.Ticks;
        var units = new List<AudioUnit>();
        var camera = new List<bool>();
        int taken = 0;
        foreach (AudioUnit unit in _pending)
        {
            if (unit.Time.Ticks >= end)
            {
                break;
            }

            taken++;
            if (SilenceOnly)
            {
                dropped++;
                continue;
            }

            long half = _fill.TicksOf(1) / 2;
            if (unit.Time.Ticks < _cursor - half || unit.Samples <= 0)
            {
                dropped++;
                continue;
            }

            if (unit.Time.Ticks - _cursor > _fill.HoleTicks || (_inHole && unit.Time.Ticks - _cursor > half))
            {
                AddSilence(units, camera, _cursor, unit.Time.Ticks, nearest: true);
            }

            units.Add(unit);
            camera.Add(true);
            _fill.Saw(unit);
            _cursor = unit.Time.Ticks + (unit.Samples * MediaTime.ClockRate / Format.SampleRate);
            _inHole = false;
        }

        _pending.RemoveRange(0, taken);
        // Silence only: every hole is filled, however short, so the track reaches the video at each fragment.
        if (end - _cursor > _fill.HoleTicks || (SilenceOnly && end - _cursor >= _fill.TicksOf(1)))
        {
            long count = AddSilence(units, camera, _cursor, end, nearest: false);
            _cursor += _fill.TicksOf(count);
            _inHole = true;
        }

        var fragments = new List<MuxedAudioFragment>();
        int first = 0;
        while (first < units.Count)
        {
            int count = 0;
            long samples = 0;
            while (first + count < units.Count && (count == 0 || samples + units[first + count].Samples <= _fragmentSamples))
            {
                samples += units[first + count].Samples;
                count++;
            }

            List<AudioUnit> chunk = units.GetRange(first, count);
            int cameraFrames = camera.GetRange(first, count).Count(each => each);
            try
            {
                fragments.AddRange(Split(_writer.WriteFragment(chunk), chunk.Count));
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException)
            {
                // The writer refused a frame of this chunk: the camera's frames of it are lost, and its span is written as
                // silence instead, so the track has no hole where the video goes on.
                dropped += cameraFrames;
                long from = chunk[0].Time.Ticks;
                long to = chunk[^1].Time.Ticks + (chunk[^1].Samples * MediaTime.ClockRate / Format.SampleRate);
                IReadOnlyList<AudioUnit> silence = _fill.Frames(from, to, nearest: true);
                if (silence.Count > 0)
                {
                    try
                    {
                        fragments.AddRange(Split(_writer.WriteFragment(silence), silence.Count));
                        FramesFilled += silence.Count;
                        Filling(from - _origin, _fill.TicksOf(silence.Count));
                    }
                    catch (Exception again) when (again is ArgumentException or InvalidDataException)
                    {
                        // Nothing more to do: the span stays a hole.
                    }
                }
            }

            first += count;
        }

        _committed = _cursor;
        _committedFilled = FramesFilled;
        return fragments;
    }

    private long AddSilence(List<AudioUnit> units, List<bool> camera, long from, long to, bool nearest)
    {
        IReadOnlyList<AudioUnit> frames = _fill.Frames(from, to, nearest);
        if (frames.Count == 0)
        {
            return 0;
        }

        units.AddRange(frames);
        camera.AddRange(Enumerable.Repeat(false, frames.Count));
        FramesFilled += frames.Count;
        Filling(from - _origin, _fill.TicksOf(frames.Count));

        return frames.Count;
    }

    /// <summary>Adds a filled span, kept in order and joined with one it touches (within half a frame).</summary>
    private void Filling(long start, long duration)
    {
        long slack = _fill.TicksOf(1) / 2;
        _filled.Add((start, duration));
        _filled.Sort();
        for (int i = _filled.Count - 1; i > 0; i--)
        {
            (long Start, long Duration) before = _filled[i - 1];
            (long Start, long Duration) after = _filled[i];
            if (before.Start + before.Duration >= after.Start - slack)
            {
                _filled[i - 1] = (before.Start, Math.Max(before.Start + before.Duration, after.Start + after.Duration) - before.Start);
                _filled.RemoveAt(i);
            }
        }
    }

    /// <summary>The writer returns one moof and mdat, or several when the frames jump in time: each is a fragment of its own.</summary>
    private List<MuxedAudioFragment> Split(ReadOnlyMemory<byte> bytes, int frames)
    {
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        List<TopLevelBox> boxes = [.. TopLevelBoxes.Walk(stream)];
        stream.Position = 0;
        IReadOnlyList<Fragment> timing = FragmentReader.Read(stream).Fragments;
        var result = new List<MuxedAudioFragment>(boxes.Count);
        for (int i = 0; i < boxes.Count && i < timing.Count; i++)
        {
            long start = timing[i].BaseDecodeTime * MediaTime.ClockRate / Format.SampleRate;
            long duration = timing[i].Duration * MediaTime.ClockRate / Format.SampleRate;
            result.Add(new MuxedAudioFragment(bytes.Slice((int)boxes[i].Offset, (int)boxes[i].Size), start, duration, timing[i].SampleCount));
        }

        return result;
    }
}
