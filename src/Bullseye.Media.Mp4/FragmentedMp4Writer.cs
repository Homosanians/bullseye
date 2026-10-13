using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>Thrown when an access unit carries a parameter set that is none of the ones in the init segment.</summary>
public sealed class CodecConfigurationChangedException(string message, CodecConfiguration? newConfiguration)
    : InvalidOperationException(message)
{
    /// <summary>The configuration found in the offending access unit, or null when it did not carry a complete set.</summary>
    public CodecConfiguration? NewConfiguration { get; } = newConfiguration;
}

/// <summary>
/// Writes one H.264 or H.265 video track as fragmented MP4: an init segment (ftyp + moov), then one
/// moof+mdat fragment per call. Nothing touches the disk; every call returns a fresh buffer, so the
/// same bytes can go to a file and to any number of network clients.
/// <para>
/// Time: the timescale is 90,000 (<see cref="MediaTime.ClockRate"/>). A fragment's <c>tfdt</c> is
/// the time of its first sample minus the time of the first sample this writer ever wrote, taken
/// from the access unit times and never accumulated, so a gap in the timeline appears as a jump
/// in <c>tfdt</c> and a backward step as a <c>tfdt</c> below the end of the previous fragment.
/// A step to before the first sample cannot be written: the call throws ArgumentException, and the
/// caller handles it by starting a new file with a new writer.
/// Sample durations are the differences between consecutive access units; the last
/// sample of a fragment ends where the next fragment starts when the caller says so, and otherwise
/// repeats the duration before it. A sample longer than the maximum sample duration (30 s by default)
/// is rejected: it is almost always a break in the timeline, and the caller must end the
/// fragment there so that the break appears as a jump in <c>tfdt</c>.
/// </para>
/// <para>
/// Each sample's sync flag comes from its NAL units (an IDR/IRAP slice), not from <see cref="AccessUnit.IsKeyframe"/>.
/// </para>
/// <para>
/// Not supported: B-frames (every composition offset is 0, so decode order must equal display
/// order), more than one SPS or VPS per stream, and any track other than the one video track.
/// Several PPS are: a parameter set in an access unit that is equal to any one of the configuration
/// is left out of the sample, and only one that differs from all of them is a change of configuration.
/// A fragment that starts with a delta frame (allowDeltaStart) is for live delivery only and must never be written to a file.
/// </para>
/// </summary>
public sealed class FragmentedMp4Writer
{
    private static readonly TimeSpan DefaultMaxSampleDuration = TimeSpan.FromSeconds(30);

    private readonly long _maxSampleTicks;
    private long? _originTicks;
    private long? _lastDuration;
    private uint _sequence;

    /// <param name="configuration">The parameter sets and codec of the init segment.</param>
    /// <param name="maxSampleDuration">
    /// The longest a single sample may last (default 30 s; real cameras go as slow as one frame every 16 s).
    /// A longer one is almost always a break in the timeline the caller failed to cut at.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxSampleDuration"/> is zero or negative.</exception>
    public FragmentedMp4Writer(CodecConfiguration configuration, TimeSpan? maxSampleDuration = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        TimeSpan limit = maxSampleDuration ?? DefaultMaxSampleDuration;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero, nameof(maxSampleDuration));
        Configuration = configuration;
        _maxSampleTicks = (long)Math.Min(uint.MaxValue, limit.TotalSeconds * MediaTime.ClockRate);
    }

    public CodecConfiguration Configuration { get; }

    /// <summary>
    /// Where the last fragment written ends on the timeline: the time of its first sample plus the
    /// durations of all its samples. Null until a fragment has been written. The index takes a
    /// segment's length from here, so it agrees with the file to the tick.
    /// </summary>
    public MediaTime? End { get; private set; }

    /// <summary>ftyp + moov for the configured codec.</summary>
    public ReadOnlyMemory<byte> CreateInitSegment() => InitSegment.Create(Configuration);

    /// <summary>
    /// Writes one moof+mdat fragment. The writer is unchanged when this throws.
    /// </summary>
    /// <param name="units">
    /// The access units in Annex B form, in time order; the first must be a keyframe unless
    /// <paramref name="allowDeltaStart"/> lets it be another frame.
    /// </param>
    /// <param name="nextFragmentStart">
    /// The time of the first access unit of the next fragment, when it is known. It sets the duration
    /// of this fragment's last sample.
    /// </param>
    /// <param name="allowDeltaStart">
    /// Lets a fragment start with a frame that is not a keyframe. Live delivery sends one fragment
    /// per frame; a file never does, so a file's fragments each decode from the init segment
    /// alone. The first fragment of a writer starts with a keyframe whatever this says.
    /// </param>
    /// <exception cref="ArgumentException">The fragment is empty, does not start with a keyframe (and
    /// <paramref name="allowDeltaStart"/> is not set, or it is the writer's first fragment), has times
    /// that do not increase, starts before the first sample written, or an access unit holds no NAL unit.</exception>
    /// <exception cref="CodecConfigurationChangedException">A parameter set differs from the init segment's.</exception>
    public ReadOnlyMemory<byte> WriteFragment(IReadOnlyList<AccessUnit> units, MediaTime? nextFragmentStart = null, bool allowDeltaStart = false)
    {
        ArgumentNullException.ThrowIfNull(units);
        if (units.Count == 0)
        {
            throw new ArgumentException("A fragment needs at least one access unit.", nameof(units));
        }

        bool mustStartWithKeyframe = !allowDeltaStart || _originTicks is null;
        if (mustStartWithKeyframe && !units[0].IsKeyframe)
        {
            throw new ArgumentException("A fragment must start with a keyframe so it decodes from the init segment alone.", nameof(units));
        }

        List<ReadOnlyMemory<byte>>[] samples = [.. units.Select(PrepareSample)];
        if (units[0].IsKeyframe
            && !samples[0].Any(nal => NalUnits.IsKeyframeNal(Configuration.Codec, NalUnits.TypeOf(Configuration.Codec, nal.Span))))
        {
            throw new ArgumentException("The first access unit is flagged as a keyframe but holds no keyframe slice.", nameof(units));
        }

        long origin = _originTicks ?? units[0].Time.Ticks;
        long baseDecodeTime = units[0].Time.Ticks - origin;
        if (baseDecodeTime < 0)
        {
            throw new ArgumentException("The fragment starts before the first sample this writer wrote; start a new writer.", nameof(units));
        }

        long[] durations = Durations(units, nextFragmentStart);
        uint[] sizes = [.. samples.Select(nals => (uint)nals.Sum(nal => 4 + nal.Length))];

        bool[] sync = [.. samples.Select(nals => nals.Any(nal => NalUnits.IsKeyframeNal(Configuration.Codec, NalUnits.TypeOf(Configuration.Codec, nal.Span))))];
        byte[] fragment = FragmentBox.Create(_sequence + 1, (ulong)baseDecodeTime, sync, samples, durations, sizes);

        _originTicks = origin;
        _lastDuration = durations[^1];
        _sequence++;
        End = new MediaTime(units[0].Time.Ticks + durations.Sum());
        return fragment;
    }

    /// <summary>The NAL units of one access unit that go into the sample, without parameter sets.</summary>
    private List<ReadOnlyMemory<byte>> PrepareSample(AccessUnit unit)
    {
        VideoCodec codec = Configuration.Codec;
        var kept = new List<ReadOnlyMemory<byte>>();
        foreach (ReadOnlyMemory<byte> nal in NalUnits.Split(unit.Data))
        {
            int type = NalUnits.TypeOf(codec, nal.Span);
            if (!NalUnits.IsParameterSet(codec, type))
            {
                kept.Add(nal);
            }
            else if (!Configuration.HoldsParameterSet(type, nal.Span))
            {
                throw new CodecConfigurationChangedException(
                    $"A {codec} parameter set (NAL type {type}) is none of the ones in the init segment; a new init segment is needed.",
                    TryConfigurationOf(unit));
            }
        }

        return kept.Count > 0
            ? kept
            : throw new ArgumentException("An access unit holds no NAL unit besides parameter sets; is the data Annex B?", nameof(unit));
    }

    private CodecConfiguration? TryConfigurationOf(AccessUnit unit)
    {
        try
        {
            return CodecConfiguration.FromAnnexB(Configuration.Codec, unit.Data);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException)
        {
            return null;
        }
    }

    private long[] Durations(IReadOnlyList<AccessUnit> units, MediaTime? nextFragmentStart)
    {
        long[] durations = new long[units.Count];
        for (int i = 0; i + 1 < units.Count; i++)
        {
            durations[i] = units[i + 1].Time.Ticks - units[i].Time.Ticks;
            if (durations[i] <= 0)
            {
                throw new ArgumentException($"Access unit times must increase inside a fragment (unit {i + 1}).", nameof(units));
            }

            if (durations[i] > _maxSampleTicks)
            {
                throw new ArgumentException(
                    $"The step from {units[i].Time.Ticks} to {units[i + 1].Time.Ticks} ticks is longer than the {_maxSampleTicks}-tick sample limit; end the fragment at the break.",
                    nameof(units));
            }
        }

        long last = units.Count - 1;
        if (nextFragmentStart is { } next)
        {
            durations[last] = next.Ticks - units[^1].Time.Ticks;
            if (durations[last] <= 0)
            {
                throw new ArgumentException("The next fragment must start after the last sample of this one.", nameof(nextFragmentStart));
            }
        }
        else
        {
            durations[last] = units.Count > 1
                ? durations[last - 1]
                : _lastDuration ?? throw new ArgumentException("A single-sample first fragment needs nextFragmentStart: there is no duration to repeat.", nameof(units));
        }

        if (durations[last] > _maxSampleTicks)
        {
            throw new ArgumentException(
                $"The step from {units[^1].Time.Ticks} to {units[^1].Time.Ticks + durations[last]} ticks (the next fragment's start) is longer than the {_maxSampleTicks}-tick sample limit.",
                nameof(nextFragmentStart));
        }

        return durations;
    }
}
