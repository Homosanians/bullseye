using System.Buffers.Binary;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>
/// Writes one audio track's fragments: each a moof with one traf (default-base-is-moof, a version-1 tfdt)
/// and its mdat, in the layout measured to play in Chromium, Firefox and ffmpeg. Nothing touches the disk.
/// <para>
/// Time: the timescale is the sample rate. A fragment's tfdt is the time of its first unit minus the origin,
/// converted to the sample rate and rounded to the nearest sample. A muxed segment passes the time of its first
/// video unit as the origin, since that is where the video track's tfdt counts from, so both tracks share one
/// clock. Each sample lasts <see cref="AudioUnit.Samples"/>, never a difference of times, so no duration is ever
/// negative or zero.
/// </para>
/// <para>
/// One call can return several fragments back to back: a unit whose time is not where the one before it ended
/// (more than half a frame off either way), or whose <see cref="AudioUnit.TimelineBroke"/> is set, starts a new
/// moof with its own tfdt, so a gap or a step back in the timeline shows as a jump in tfdt. Each moof takes the
/// next number of <c>nextSequence</c>. <see cref="TopLevelBoxes.Walk"/> splits the bytes into fragments for the index.
/// </para>
/// <para>
/// G.726 units come in RFC 3551 packing and are stored in big-endian packing, the one ffmpeg decodes under
/// <c>ms\0E</c>; <see cref="AudioFragmentReader"/> turns them back. The code words are the same.
/// </para>
/// </summary>
public sealed class AudioFragmentWriter
{
    // sample_depends_on = 2 (depends on no other sample): every audio frame is a sync sample.
    private const uint SyncSampleFlags = 0x02000000;

    // default-base-is-moof: data offsets count from the first byte of the moof.
    private const int DefaultBaseIsMoof = 0x020000;

    // data-offset, sample-duration, sample-size and sample-flags present.
    private const int TrunFlags = 0x701;

    // Far above a second of any audio; keeps every size and offset well inside 32 bits.
    private const long MaxPayload = 256L * 1024 * 1024;

    private readonly AudioTrackConfiguration _configuration;
    private readonly uint _trackId;
    private readonly Func<uint> _nextSequence;
    private readonly long _origin;

    /// <summary>trackId 2 inside a segment, 1 for the live audio socket. sequence: the fragment sequence rule.</summary>
    /// <param name="configuration">The track's format, as its init segment describes it.</param>
    /// <param name="trackId">2 inside a segment (<see cref="MuxedInitSegment.AudioTrackId"/>), 1 for the live audio socket.</param>
    /// <param name="nextSequence">
    /// Gives the mfhd sequence number of each fragment written: the audio track's own counter (no reader
    /// cares whether it is shared or per track, or has gaps).
    /// </param>
    /// <param name="origin">
    /// The time that tfdt 0 stands for, required so the audio track can never drift off the video's clock unseen.
    /// Inside a segment it is the time of the segment's first video unit, which is where
    /// <see cref="FragmentedMp4Writer"/> counts the video's tfdt from. For the live audio socket (track 1 alone) it is
    /// the session's own origin, the time the player's timeline starts at. Units before it are refused.
    /// </param>
    public AudioFragmentWriter(AudioTrackConfiguration configuration, uint trackId, Func<uint> nextSequence, MediaTime origin)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(nextSequence);
        ArgumentOutOfRangeException.ThrowIfZero(trackId);
        _configuration = configuration;
        _trackId = trackId;
        _nextSequence = nextSequence;
        _origin = origin.Ticks;
    }

    public AudioTrackConfiguration Configuration => _configuration;

    /// <summary>
    /// Where the last fragment written ends on the unified timeline: its tfdt plus its samples, back on the
    /// 90 kHz clock. Null until a fragment has been written.
    /// </summary>
    public MediaTime? End { get; private set; }

    /// <summary>One moof (one traf, default-base-is-moof, tfdt at the sample rate on the unified clock) + mdat.</summary>
    /// <param name="units">The frames in time order; a jump in their times starts another moof+mdat in the same bytes.</param>
    /// <exception cref="ArgumentException">
    /// No unit, a unit with no data or no samples, or a unit before the origin. Nothing is written and no sequence
    /// number is taken.
    /// </exception>
    public ReadOnlyMemory<byte> WriteFragment(IReadOnlyList<AudioUnit> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        if (units.Count == 0)
        {
            throw new ArgumentException("A fragment needs at least one audio unit.", nameof(units));
        }

        if (units.Sum(unit => (long)(unit?.Data.Length ?? 0)) > MaxPayload)
        {
            throw new ArgumentException("The audio units hold more than 256 MB; write them in smaller calls.", nameof(units));
        }

        var runs = new List<(long Start, int First, int Count)>();
        long expected = 0;
        for (int i = 0; i < units.Count; i++)
        {
            AudioUnit unit = units[i] ?? throw new ArgumentException($"Audio unit {i} is null.", nameof(units));
            if (unit.Samples <= 0 || unit.Data.IsEmpty)
            {
                throw new ArgumentException($"Audio unit {i} has no samples or no data.", nameof(units));
            }

            long position = ToSamples(unit.Time.Ticks - _origin);
            if (position < 0)
            {
                throw new ArgumentException($"Audio unit {i} is before the writer's origin; start a new writer.", nameof(units));
            }

            if (runs.Count == 0 || unit.TimelineBroke || Math.Abs(position - expected) * 2 > unit.Samples)
            {
                runs.Add((position, i, 0));
                expected = position;
            }

            runs[^1] = (runs[^1].Start, runs[^1].First, runs[^1].Count + 1);
            expected += unit.Samples;
        }

        int bits = _configuration.G726Bits;
        ReadOnlyMemory<byte>[] payloads = [.. units.Select(unit => bits > 0 ? G726Packing.ToBigEndian(unit.Data.Span, bits) : unit.Data)];
        var output = new List<byte[]>(runs.Count);
        foreach ((long start, int first, int count) in runs)
        {
            output.Add(Fragment(_nextSequence(), (ulong)start, units, payloads, first, count));
        }

        End = new MediaTime(_origin + ToTicks(expected));
        return output.Count == 1 ? output[0] : output.SelectMany(fragment => fragment).ToArray();
    }

    /// <summary>A 90 kHz span as samples at the track's rate, to the nearest sample.</summary>
    internal long ToSamples(long ticks) => RoundedScale(ticks, _configuration.Timescale, MediaTime.ClockRate);

    /// <summary>A number of samples at the track's rate as 90 kHz ticks, to the nearest tick.</summary>
    internal long ToTicks(long samples) => RoundedScale(samples, MediaTime.ClockRate, _configuration.Timescale);

    internal static long RoundedScale(long value, long multiplier, long divisor)
    {
        Int128 product = (Int128)value * multiplier;
        Int128 half = divisor / 2;
        return (long)(product >= 0 ? (product + half) / divisor : -((-product + half) / divisor));
    }

    private byte[] Fragment(uint sequence, ulong baseDecodeTime, IReadOnlyList<AudioUnit> units, ReadOnlyMemory<byte>[] payloads, int first, int count)
    {
        var w = new BoxWriter();
        w.Begin("moof");
        w.BeginFull("mfhd", 0, 0);
        w.U32(sequence);
        w.End();
        w.Begin("traf");
        w.BeginFull("tfhd", 0, DefaultBaseIsMoof);
        w.U32(_trackId);
        w.End();
        w.BeginFull("tfdt", 1, 0);
        w.U64(baseDecodeTime);
        w.End();
        w.BeginFull("trun", 0, TrunFlags);
        w.U32((uint)count);
        int dataOffsetAt = w.Length;
        w.U32(0); // data offset, patched once the moof size is known
        long payload = 0;
        for (int i = first; i < first + count; i++)
        {
            w.U32((uint)units[i].Samples);
            w.U32((uint)payloads[i].Length);
            w.U32(SyncSampleFlags);
            payload += payloads[i].Length;
        }

        w.End();
        w.End();
        w.End();
        int moofSize = w.Length;
        w.PatchU32(dataOffsetAt, (uint)(moofSize + 8));
        byte[] moof = w.ToArray();
        byte[] result = new byte[moofSize + 8 + (int)payload];
        moof.CopyTo(result, 0);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(moofSize), (uint)(8 + payload));
        "mdat"u8.CopyTo(result.AsSpan(moofSize + 4));
        int at = moofSize + 8;
        for (int i = first; i < first + count; i++)
        {
            payloads[i].Span.CopyTo(result.AsSpan(at));
            at += payloads[i].Length;
        }

        return result;
    }
}
