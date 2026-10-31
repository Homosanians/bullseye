using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>One line a recorder logged.</summary>
internal sealed record LoggedLine(LogLevel Level, string Message, IReadOnlyDictionary<string, object?> Properties, Exception? Error);

/// <summary>A logger that keeps what it is given.</summary>
internal sealed class RecordedLog : ILogger
{
    private readonly Lock _gate = new();
    private readonly List<LoggedLine> _lines = [];

    public IReadOnlyList<LoggedLine> Lines
    {
        get
        {
            lock (_gate)
            {
                return [.. _lines];
            }
        }
    }

    public IReadOnlyList<LoggedLine> At(LogLevel level) => [.. Lines.Where(line => line.Level == level)];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            foreach (KeyValuePair<string, object?> pair in pairs)
            {
                properties[pair.Key] = pair.Value;
            }
        }

        lock (_gate)
        {
            _lines.Add(new LoggedLine(logLevel, formatter(state, exception), properties, exception));
        }
    }
}

/// <summary>A segment as it was stored: when it starts, counted from the harness's start, and what a reader finds in it.</summary>
internal sealed record RecordedSegment(TimeSpan Start, IReadOnlyList<Fragment> Fragments, bool Completed, bool Closed, byte[] Bytes)
{
    /// <summary>The length of everything in the segment, in 90 kHz ticks.</summary>
    public long Ticks => Fragments.Sum(fragment => fragment.Duration);
}

/// <summary>
/// A recorder for camera "gate", main stream, over a store that can be made to fail, with
/// frames made at tick offsets from 08:00:00 UTC on 2026-10-12.
/// </summary>
internal sealed class RecorderHarness
{
    /// <summary>One frame at 25 fps, in 90 kHz ticks.</summary>
    public const long F = 3_600;

    /// <summary>One second in 90 kHz ticks.</summary>
    public const long S = 90_000;

    public static readonly DateTimeOffset StartUtc = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private static readonly long Origin = MediaTime.FromUtc(StartUtc).Ticks;

    public RecorderHarness(StreamRecorderOptions? options = null, VideoCodec? session = VideoCodec.H264, SegmentEvents? events = null)
    {
        Recorder = new StreamRecorder("gate", StreamRole.Main, Store, options ?? new StreamRecorderOptions(), Log, events);
        if (session is { } codec)
        {
            Recorder.BeginSession(codec);
        }
    }

    public FaultInjectingSegmentStore Store { get; } = new();

    public RecordedLog Log { get; } = new();

    public StreamRecorder Recorder { get; }

    public RecorderCounters Counters => Recorder.Counters;

    /// <summary>Every segment the store was given, in the order they were begun.</summary>
    public IReadOnlyList<RecordedSegment> Segments =>
    [
        .. Store.Inner.Segments.Select(segment =>
        {
            using MemoryStream stream = segment.Open();
            FragmentScan scan = FragmentReader.Read(stream);
            Assert.False(scan.Truncated);
            Assert.Equal(90_000u, scan.Timescales[1]);
            return new RecordedSegment(segment.Id.StartUtc - StartUtc, scan.Fragments, segment.Completed, segment.Disposed, segment.Bytes);
        }),
    ];

    /// <summary>The start of every segment in seconds from the harness's start.</summary>
    public double[] Starts => [.. Segments.Select(segment => segment.Start.TotalSeconds)];

    public static MediaTime At(long ticks) => new(Origin + ticks);

    public static AccessUnit Key(long ticks, VideoCodec codec = VideoCodec.H264) =>
        new(At(ticks), true, codec == VideoCodec.H264 ? TestStreams.Keyframe264() : TestStreams.Keyframe265());

    public static AccessUnit Delta(long ticks, VideoCodec codec = VideoCodec.H264) =>
        new(At(ticks), false, codec == VideoCodec.H264 ? TestStreams.Delta264() : TestStreams.Delta265());

    /// <summary>A keyframe with other parameter sets: another resolution and profile.</summary>
    public static AccessUnit OtherKey(long ticks) =>
        new(At(ticks), true, TestStreams.AnnexB(TestStreams.OtherSps264, TestStreams.OtherPps264, TestStreams.Slice264(idr: true)));

    /// <summary>A keyframe that carries no parameter sets.</summary>
    public static AccessUnit BareKey(long ticks) => new(At(ticks), true, TestStreams.AnnexB(TestStreams.Slice264(idr: true)));

    public static Fragment Fragment(long baseTime, long duration, int samples) => new(1, baseTime, duration, samples);

    public RecorderHarness Feed(params AccessUnit[] units)
    {
        foreach (AccessUnit unit in units)
        {
            Recorder.Append(unit);
        }

        return this;
    }

    /// <summary>
    /// Frames every <paramref name="step"/> ticks from <paramref name="from"/> up to and including
    /// <paramref name="to"/>. A frame is a keyframe when it is the first, or the first at or after a
    /// multiple of <paramref name="gop"/> ticks, as an encoder with that keyframe interval makes them.
    /// With <paramref name="continuing"/> the first frame goes on from an earlier call instead of being a keyframe.
    /// </summary>
    public RecorderHarness FeedStream(long from, long to, long step = F, long gop = S, bool continuing = false)
    {
        for (long ticks = from; ticks <= to; ticks += step)
        {
            bool key = (ticks == from && !continuing) || ticks / gop > (ticks - step) / gop;
            Recorder.Append(key ? Key(ticks) : Delta(ticks));
        }

        return this;
    }
}
