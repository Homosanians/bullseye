using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;
using Bullseye.Contracts.Ai;
using Google.Protobuf;

namespace Bullseye.Ai.Host.Replay;

/// <summary>
/// An analysis replay's <see cref="IPipelineTrace"/>: each verdict as a wire <see cref="TraceRecord"/>, its reason a code
/// (<see cref="TraceCodes"/>), kept by the second of footage it falls in, counted from the span's start. Nothing before the span
/// (the pre-roll) is kept. A second is handed on only once no seek back can reach into it (<see cref="TakeFinal"/>): a camera woken
/// by a camera event decodes again from a keyframe before the wake, and the units it had skipped there become decoded. Called on
/// the replay's one thread; the spans and memory it is handed are copied.
/// </summary>
public sealed class ReplayTraceRecorder : IPipelineTrace
{
    /// <summary>The most records in one batch: a second that holds more goes in several batches.</summary>
    public const int MaxRecordsPerBatch = 512;

    /// <summary>The footage one batch holds.</summary>
    public static readonly TimeSpan BatchSpan = TimeSpan.FromSeconds(1);

    private readonly DateTimeOffset _from;
    private readonly DateTimeOffset _to;
    private readonly float _leastScore;
    private readonly SortedDictionary<long, List<TraceRecord>> _seconds = [];
    private long _handedThrough = -1;

    /// <param name="from">The span's start: records before it are the pre-roll's, never sent.</param>
    /// <param name="to">The span's end.</param>
    /// <param name="leastScore">The camera's least score, the line a detector record carries.</param>
    public ReplayTraceRecorder(DateTimeOffset from, DateTimeOffset to, float leastScore)
    {
        _from = from;
        _to = to;
        _leastScore = leastScore;
    }

    /// <summary>Records kept and not yet handed on.</summary>
    public int Pending => _seconds.Values.Sum(records => records.Count);

    public void Decode(DateTimeOffset at, bool decoded) => Add(at, TraceCodes.Stage.Decode, TraceCodes.Decode(decoded));

    /// <summary>
    /// A unit the gate had skipped was decoded after all, by a seek back to its keyframe: its <c>skipped</c> record says
    /// <c>decoded</c> now. A unit with no record yet gets one.
    /// </summary>
    public void Redecoded(DateTimeOffset at)
    {
        if (Second(at) is not { } second || !_seconds.TryGetValue(second, out List<TraceRecord>? records))
        {
            Decode(at, decoded: true);
            return;
        }

        long ms = at.ToUnixTimeMilliseconds();
        string skipped = TraceCodes.Decode(decoded: false);
        foreach (TraceRecord record in records)
        {
            if (record.AtUnixMs == ms && record.Stage == TraceCodes.Stage.Decode)
            {
                if (record.Code == skipped)
                {
                    record.Code = TraceCodes.Decode(decoded: true);
                }

                return;
            }
        }

        Decode(at, decoded: true);
    }

    public void Motion(DateTimeOffset at, in MotionSample sample)
    {
        if (Kept(at) is not { } record)
        {
            return;
        }

        record.Stage = TraceCodes.Stage.Motion;
        record.Code = TraceCodes.Motion(sample);
        record.Value = sample.ChangedShare;
        record.Line = sample.WakeShare;
        if (!sample.Cells.IsEmpty)
        {
            record.Cells = ByteString.CopyFrom(sample.Cells.Span);
        }
    }

    /// <summary>
    /// A frame's gate verdict. A lookback frame (<see cref="GateCause.MotionLookback"/>) was said asleep or too soon at its own
    /// time: that record says it was sent at the wake now, as <see cref="Redecoded"/> rewrites a skipped unit.
    /// </summary>
    public void Gate(DateTimeOffset at, GateCause cause, bool due)
    {
        if (cause == GateCause.MotionLookback && Second(at) is { } second && _seconds.TryGetValue(second, out List<TraceRecord>? records))
        {
            long ms = at.ToUnixTimeMilliseconds();
            foreach (TraceRecord earlier in records)
            {
                if (earlier.AtUnixMs == ms && earlier.Stage == TraceCodes.Stage.Gate)
                {
                    earlier.Code = TraceCodes.Of(cause);
                    earlier.Value = due ? 1 : 0;
                    return;
                }
            }
        }

        if (Kept(at) is { } record)
        {
            record.Stage = TraceCodes.Stage.Gate;
            record.Code = TraceCodes.Of(cause);
            record.Value = due ? 1 : 0;
        }
    }

    public void Detected(DateTimeOffset at, ReadOnlySpan<Detection> raw)
    {
        if (Kept(at) is not { } record)
        {
            return;
        }

        record.Stage = TraceCodes.Stage.Detector;
        record.Code = TraceCodes.Detected;
        record.Line = _leastScore;
        float best = 0;
        foreach (Detection detection in raw)
        {
            best = Math.Max(best, detection.Score);
            record.Boxes.Add(Box(detection, string.Empty, 0));
        }

        record.Value = best;
    }

    public void Dropped(DateTimeOffset at, in Detection detection, DropReason reason)
    {
        if (Kept(at) is { } record)
        {
            record.Stage = TraceCodes.Stage.Filter;
            record.Code = TraceCodes.Of(reason);
            record.Boxes.Add(Box(detection, record.Code, 0));
        }
    }

    public void Associated(DateTimeOffset at, in Detection detection, Association outcome, long track, bool weak)
    {
        if (Kept(at) is { } record)
        {
            record.Stage = weak ? TraceCodes.Stage.WeakTracker : TraceCodes.Stage.Tracker;
            record.Code = TraceCodes.Of(outcome);
            record.Track = track;
            record.Weak = weak;
            record.Boxes.Add(Box(detection, record.Code, track));
        }
    }

    public void Track(DateTimeOffset at, long track, TrackEvent change, TrackHold hold, bool weak)
    {
        if (Kept(at) is { } record)
        {
            record.Stage = TraceCodes.Stage.Track;
            record.Code = TraceCodes.Of(change);
            record.Track = track;
            record.Weak = weak;
            record.Hold = hold == TrackHold.None ? string.Empty : TraceCodes.Of(hold);
        }
    }

    public void Zone(DateTimeOffset at, long track, string zoneId, bool entered)
    {
        if (Kept(at) is { } record)
        {
            record.Stage = TraceCodes.Stage.Zone;
            record.Code = TraceCodes.Zone(entered);
            record.Track = track;
            record.ZoneId = zoneId;
        }
    }

    /// <summary>No footage from <paramref name="from"/> to <paramref name="until"/>; the part before the span is not said.</summary>
    public void Gap(DateTimeOffset from, DateTimeOffset until)
    {
        DateTimeOffset start = from < _from ? _from : from;
        DateTimeOffset end = until > _to ? _to : until;
        if (end <= start || Kept(start) is not { } record)
        {
            return;
        }

        record.Stage = TraceCodes.Stage.Gap;
        record.Code = TraceCodes.NoFootage;
        record.Value = (float)(end - start).TotalSeconds;
    }

    /// <summary>
    /// The batches of every second that ends at or before <paramref name="before"/>, in order: a seek back cannot reach them any
    /// more. Each holds the records of one second, in time order, at most <see cref="MaxRecordsPerBatch"/>; a second with none
    /// still gives one batch, so the strip fills in.
    /// </summary>
    public IEnumerable<ReplayBatch> TakeFinal(DateTimeOffset before) => Take(Math.Min((long)Math.Floor((before - _from) / BatchSpan) - 1, LastSecond()));

    /// <summary>The batches of every second not handed on yet, to the span's end: the replay is over.</summary>
    public IEnumerable<ReplayBatch> TakeAll() => Take(LastSecond());

    private IEnumerable<ReplayBatch> Take(long last)
    {
        for (long second = _handedThrough + 1; second <= last; second++)
        {
            _handedThrough = second;
            long reached = Math.Min(_from.Add(BatchSpan * (second + 1)).ToUnixTimeMilliseconds(), _to.ToUnixTimeMilliseconds());
            if (!_seconds.Remove(second, out List<TraceRecord>? records) || records.Count == 0)
            {
                yield return new ReplayBatch { ReachedUnixMs = reached };
                continue;
            }

            // Stable: a frame's own records keep the order they were decided in.
            List<TraceRecord> ordered = [.. records.OrderBy(record => record.AtUnixMs)];
            for (int i = 0; i < ordered.Count; i += MaxRecordsPerBatch)
            {
                var batch = new ReplayBatch { ReachedUnixMs = reached };
                batch.Records.AddRange(ordered.Skip(i).Take(MaxRecordsPerBatch));
                yield return batch;
            }
        }
    }

    private long LastSecond() => _to <= _from ? -1 : (long)Math.Ceiling((_to - _from) / BatchSpan) - 1;

    private long? Second(DateTimeOffset at) => at < _from || at > _to ? null : Math.Min((long)Math.Floor((at - _from) / BatchSpan), Math.Max(LastSecond(), 0));

    private TraceRecord? Kept(DateTimeOffset at)
    {
        if (Second(at) is not { } second || second <= _handedThrough)
        {
            return null;
        }

        if (!_seconds.TryGetValue(second, out List<TraceRecord>? records))
        {
            records = [];
            _seconds[second] = records;
        }

        var record = new TraceRecord { AtUnixMs = at.ToUnixTimeMilliseconds() };
        records.Add(record);
        return record;
    }

    private void Add(DateTimeOffset at, string stage, string code)
    {
        if (Kept(at) is { } record)
        {
            record.Stage = stage;
            record.Code = code;
        }
    }

    private static TraceBox Box(in Detection detection, string code, long track) => new()
    {
        X1 = detection.Box.X1,
        Y1 = detection.Box.Y1,
        X2 = detection.Box.X2,
        Y2 = detection.Box.Y2,
        Score = detection.Score,
        Label = detection.Label,
        Code = code,
        Track = track,
    };
}
