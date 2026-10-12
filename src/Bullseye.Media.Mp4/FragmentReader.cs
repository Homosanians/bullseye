using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Media.Mp4;

/// <summary>
/// One movie fragment of one track: a <c>moof</c> box whose <c>mdat</c> is fully on disk.
/// Times are in the track's timescale.
/// </summary>
public sealed record Fragment(uint TrackId, long BaseDecodeTime, long Duration, int SampleCount);

/// <summary>
/// What a scan of a fragmented MP4 found. <paramref name="Truncated"/> is true when the
/// file stops in the middle of a box, as it does when the writer was killed; the fragments
/// before that point are still returned.
/// </summary>
public sealed record FragmentScan(
    IReadOnlyDictionary<uint, uint> Timescales,
    IReadOnlyList<Fragment> Fragments,
    bool Truncated)
{
    /// <summary>
    /// Per-sample timing of each fragment, one entry per element of <see cref="Fragments"/>
    /// and in the same order. Empty when the scan was not made by <see cref="FragmentReader"/>.
    /// </summary>
    public IReadOnlyList<FragmentSampleStats> SampleStats { get; init; } = [];
}

/// <summary>How many samples of one fragment last exactly <paramref name="Duration"/> timescale ticks.</summary>
public readonly record struct DurationCount(long Duration, long Count);

/// <summary>
/// The sample durations of one fragment. <paramref name="LongestStart"/> is the decode time at
/// which the longest sample (the first one, on a tie) begins. <paramref name="DurationCounts"/>
/// is a histogram of sample durations, in order of first appearance, that remembers at most
/// <see cref="FragmentReader.MaxDistinctDurations"/> distinct values; the longest sample is
/// always exact.
/// </summary>
public sealed record FragmentSampleStats(
    uint TrackId,
    long BaseDecodeTime,
    long LongestDuration,
    long LongestStart,
    IReadOnlyList<DurationCount> DurationCounts);

/// <summary>
/// Reads fragment timing from a fragmented MP4 without decoding anything. It reads only
/// the standard boxes any conforming muxer writes: mdhd, trex, tfhd, tfdt and trun.
/// </summary>
public static class FragmentReader
{
    /// <summary>The most distinct sample durations remembered per fragment.</summary>
    public const int MaxDistinctDurations = 64;

    private const int MaxMetadataBoxBytes = 64 * 1024 * 1024;

    private static readonly uint Moov = FourCc("moov");
    private static readonly uint Moof = FourCc("moof");
    private static readonly uint Mdat = FourCc("mdat");
    private static readonly uint Trak = FourCc("trak");
    private static readonly uint Tkhd = FourCc("tkhd");
    private static readonly uint Mdia = FourCc("mdia");
    private static readonly uint Mdhd = FourCc("mdhd");
    private static readonly uint Mvex = FourCc("mvex");
    private static readonly uint Trex = FourCc("trex");
    private static readonly uint Traf = FourCc("traf");
    private static readonly uint Tfhd = FourCc("tfhd");
    private static readonly uint Tfdt = FourCc("tfdt");
    private static readonly uint Trun = FourCc("trun");

    public static FragmentScan Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            throw new ArgumentException("The stream must be seekable.", nameof(stream));
        }

        var timescales = new Dictionary<uint, uint>();
        var defaultDurations = new Dictionary<uint, uint>();
        var fragments = new List<Fragment>();
        var pending = new List<Fragment>();
        var stats = new List<FragmentSampleStats>();
        var pendingStats = new List<FragmentSampleStats>();
        bool truncated = false;
        Span<byte> header = stackalloc byte[16];

        while (true)
        {
            long boxStart = stream.Position;
            int read = stream.ReadAtLeast(header[..8], 8, throwOnEndOfStream: false);
            if (read == 0)
            {
                break;
            }

            if (read < 8)
            {
                truncated = true;
                break;
            }

            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            int headerSize = 8;
            if (size == 1)
            {
                if (stream.ReadAtLeast(header.Slice(8, 8), 8, throwOnEndOfStream: false) < 8)
                {
                    truncated = true;
                    break;
                }

                size = unchecked((long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = stream.Length - boxStart;
            }

            long payload = size - headerSize;
            if (payload < 0 || size > stream.Length - boxStart)
            {
                truncated = true;
                break;
            }

            if (type == Moov || type == Moof)
            {
                if (payload > MaxMetadataBoxBytes)
                {
                    truncated = true;
                    break;
                }

                byte[] body = new byte[payload];
                stream.ReadExactly(body);
                if (type == Moov)
                {
                    ParseMoov(body, timescales, defaultDurations);
                }
                else
                {
                    pending.Clear();
                    pendingStats.Clear();
                    ParseMoof(body, defaultDurations, pending, pendingStats);
                }
            }
            else
            {
                stream.Seek(payload, SeekOrigin.Current);
                if (type == Mdat)
                {
                    // A fragment counts only once its media data is fully on disk.
                    fragments.AddRange(pending);
                    stats.AddRange(pendingStats);
                    pending.Clear();
                    pendingStats.Clear();
                }
            }
        }

        if (pending.Count > 0)
        {
            truncated = true;
        }

        return new FragmentScan(timescales, fragments, truncated) { SampleStats = stats };
    }

    private static uint FourCc(string name) => BinaryPrimitives.ReadUInt32BigEndian(Encoding.ASCII.GetBytes(name));

    private static bool TryNextBox(ReadOnlySpan<byte> data, ref int offset, out uint type, out ReadOnlySpan<byte> body)
    {
        type = 0;
        body = default;
        ReadOnlySpan<byte> rest = data[offset..];
        if (rest.Length < 8)
        {
            return false;
        }

        long size = BinaryPrimitives.ReadUInt32BigEndian(rest);
        type = BinaryPrimitives.ReadUInt32BigEndian(rest[4..]);
        int headerSize = 8;
        if (size == 1)
        {
            if (rest.Length < 16)
            {
                return false;
            }

            size = unchecked((long)BinaryPrimitives.ReadUInt64BigEndian(rest[8..]));
            headerSize = 16;
        }
        else if (size == 0)
        {
            size = rest.Length;
        }

        if (size < headerSize || size > rest.Length)
        {
            return false;
        }

        body = rest[headerSize..(int)size];
        offset += (int)size;
        return true;
    }

    private static void ParseMoov(
        ReadOnlySpan<byte> moov,
        Dictionary<uint, uint> timescales,
        Dictionary<uint, uint> defaultDurations)
    {
        int offset = 0;
        while (TryNextBox(moov, ref offset, out uint type, out ReadOnlySpan<byte> body))
        {
            if (type == Trak)
            {
                ParseTrak(body, timescales);
            }
            else if (type == Mvex)
            {
                ParseMvex(body, defaultDurations);
            }
        }
    }

    private static void ParseTrak(ReadOnlySpan<byte> trak, Dictionary<uint, uint> timescales)
    {
        uint trackId = 0;
        uint timescale = 0;
        int offset = 0;
        while (TryNextBox(trak, ref offset, out uint type, out ReadOnlySpan<byte> body))
        {
            if (type == Tkhd)
            {
                trackId = ReadAfterTimes(body);
            }
            else if (type == Mdia)
            {
                int inner = 0;
                while (TryNextBox(body, ref inner, out uint innerType, out ReadOnlySpan<byte> innerBody))
                {
                    if (innerType == Mdhd)
                    {
                        timescale = ReadAfterTimes(innerBody);
                    }
                }
            }
        }

        if (trackId != 0 && timescale != 0)
        {
            timescales[trackId] = timescale;
        }
    }

    /// <summary>
    /// tkhd and mdhd both start with version and flags, then creation and modification
    /// times (32-bit in version 0, 64-bit in version 1), then the 32-bit field wanted
    /// here: the track id in tkhd, the timescale in mdhd.
    /// </summary>
    private static uint ReadAfterTimes(ReadOnlySpan<byte> fullBox)
    {
        var reader = new SpanReader(fullBox);
        if (!reader.TryU32(out uint versionAndFlags))
        {
            return 0;
        }

        int timesSize = (versionAndFlags >> 24) == 1 ? 16 : 8;
        return reader.TrySkip(timesSize) && reader.TryU32(out uint value) ? value : 0;
    }

    private static void ParseMvex(ReadOnlySpan<byte> mvex, Dictionary<uint, uint> defaultDurations)
    {
        int offset = 0;
        while (TryNextBox(mvex, ref offset, out uint type, out ReadOnlySpan<byte> body))
        {
            if (type != Trex)
            {
                continue;
            }

            var reader = new SpanReader(body);
            if (reader.TrySkip(4)
                && reader.TryU32(out uint trackId)
                && reader.TrySkip(4)
                && reader.TryU32(out uint defaultDuration))
            {
                defaultDurations[trackId] = defaultDuration;
            }
        }
    }

    private static void ParseMoof(
        ReadOnlySpan<byte> moof,
        Dictionary<uint, uint> defaultDurations,
        List<Fragment> fragments,
        List<FragmentSampleStats> stats)
    {
        int offset = 0;
        while (TryNextBox(moof, ref offset, out uint type, out ReadOnlySpan<byte> body))
        {
            if (type == Traf)
            {
                ParseTraf(body, defaultDurations, fragments, stats);
            }
        }
    }

    private static void ParseTraf(
        ReadOnlySpan<byte> traf,
        Dictionary<uint, uint> defaultDurations,
        List<Fragment> fragments,
        List<FragmentSampleStats> stats)
    {
        var tally = new SampleTally();
        uint trackId = 0;
        uint defaultDuration = 0;
        long baseTime = 0;
        long duration = 0;
        long samples = 0;

        int offset = 0;
        while (TryNextBox(traf, ref offset, out uint type, out ReadOnlySpan<byte> body))
        {
            var reader = new SpanReader(body);
            if (!reader.TryU32(out uint versionAndFlags))
            {
                continue;
            }

            uint version = versionAndFlags >> 24;
            uint flags = versionAndFlags & 0x00FF_FFFF;

            if (type == Tfhd)
            {
                if (!reader.TryU32(out trackId))
                {
                    return;
                }

                defaultDurations.TryGetValue(trackId, out defaultDuration);
                bool skipped = ((flags & 0x1) == 0 || reader.TrySkip(8)) && ((flags & 0x2) == 0 || reader.TrySkip(4));
                if (skipped && (flags & 0x8) != 0 && reader.TryU32(out uint fragmentDefault))
                {
                    defaultDuration = fragmentDefault;
                }
            }
            else if (type == Tfdt)
            {
                if (version == 1 && reader.TryU64(out ulong wide))
                {
                    baseTime = unchecked((long)wide);
                }
                else if (version == 0 && reader.TryU32(out uint narrow))
                {
                    baseTime = narrow;
                }
            }
            else if (type == Trun)
            {
                if (!reader.TryU32(out uint sampleCount)
                    || ((flags & 0x1) != 0 && !reader.TrySkip(4))
                    || ((flags & 0x4) != 0 && !reader.TrySkip(4)))
                {
                    continue;
                }

                if ((flags & 0x100) == 0)
                {
                    tally.Add(defaultDuration, sampleCount, duration);
                    duration += (long)sampleCount * defaultDuration;
                    samples += sampleCount;
                    continue;
                }

                // Per-sample fields, each 32 bits, in this order: duration, size, flags, composition offset.
                int afterDuration = (((flags & 0x200) != 0) ? 4 : 0)
                    + (((flags & 0x400) != 0) ? 4 : 0)
                    + (((flags & 0x800) != 0) ? 4 : 0);
                for (uint i = 0; i < sampleCount; i++)
                {
                    if (!reader.TryU32(out uint sampleDuration) || !reader.TrySkip(afterDuration))
                    {
                        break;
                    }

                    tally.Add(sampleDuration, 1, duration);
                    duration += sampleDuration;
                    samples++;
                }
            }
        }

        if (trackId != 0)
        {
            fragments.Add(new Fragment(trackId, baseTime, duration, (int)Math.Min(samples, int.MaxValue)));
            stats.Add(tally.ToStats(trackId, baseTime));
        }
    }

    /// <summary>Collects the sample durations of one traf.</summary>
    private sealed class SampleTally
    {
        private readonly List<DurationCount> _counts = [];
        private long _longest = -1;
        private long _longestOffset;

        public void Add(long sampleDuration, long count, long offsetOfFirst)
        {
            if (count <= 0)
            {
                return;
            }

            if (sampleDuration > _longest)
            {
                _longest = sampleDuration;
                _longestOffset = offsetOfFirst;
            }

            for (int i = 0; i < _counts.Count; i++)
            {
                if (_counts[i].Duration == sampleDuration)
                {
                    _counts[i] = new DurationCount(sampleDuration, _counts[i].Count + count);
                    return;
                }
            }

            if (_counts.Count < MaxDistinctDurations)
            {
                _counts.Add(new DurationCount(sampleDuration, count));
            }
        }

        public FragmentSampleStats ToStats(uint trackId, long baseTime) =>
            new(trackId, baseTime, Math.Max(_longest, 0), baseTime + _longestOffset, _counts);
    }

    private ref struct SpanReader
    {
        private ReadOnlySpan<byte> _rest;

        public SpanReader(ReadOnlySpan<byte> data) => _rest = data;

        public bool TryU32(out uint value)
        {
            if (_rest.Length < 4)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadUInt32BigEndian(_rest);
            _rest = _rest[4..];
            return true;
        }

        public bool TryU64(out ulong value)
        {
            if (_rest.Length < 8)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadUInt64BigEndian(_rest);
            _rest = _rest[8..];
            return true;
        }

        public bool TrySkip(int count)
        {
            if (_rest.Length < count)
            {
                return false;
            }

            _rest = _rest[count..];
            return true;
        }
    }
}
