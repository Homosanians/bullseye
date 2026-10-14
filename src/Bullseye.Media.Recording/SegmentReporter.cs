using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Recording;

/// <summary>
/// Delivers a recorder's reports to a <see cref="SegmentEvents"/> without ever making the recorder wait
/// for it. The recording thread only enqueues; delivery runs on a pool thread, one report at a time,
/// in order, and only while there is something to deliver. Nothing here throws to the recording thread.
/// <para>
/// Invariant: the reports that reach the receiver are a subsequence, in their original order, of the
/// reports made. Nothing is ever delivered ahead of something made before it. A growth report that does
/// not fit is held apart; the held one is always the newest growth, and everything made after it either
/// replaces it (a newer growth: the older one is left out and counted) or pushes it into the queue first
/// (any other report, or a newer growth once there is room). Reports are left out only for these two
/// reasons: a growth replaced by a newer one while the queue is full of growth, and, when the queue holds
/// more than the total cap, the oldest report that is not a growth (the receiver is dead, in effect).
/// The second sets <see cref="ReportsLost"/>. Every report left out is counted in
/// <c>bullseye.recorder.reports_dropped</c>, tagged with its kind.
/// </para>
/// </summary>
internal sealed class SegmentReporter : IThreadPoolWorkItem
{
    /// <summary>At most this many growth reports wait at once; see <see cref="SegmentEvents"/>.</summary>
    internal const int MaxQueuedGrowth = 1024;

    /// <summary>At most this many reports of any kind wait at once: a segment is a handful, so this is days of a dead receiver.</summary>
    internal const int MaxQueuedReports = 4096;

    private static readonly Meter Measures = new("Bullseye.Media");

    private static readonly Counter<long> LeftOut = Measures.CreateCounter<long>(
        "bullseye.recorder.reports_dropped",
        unit: "{report}",
        description: "Reports left out because the receiver of a recorder's reports was too far behind, by kind.");

    private static readonly Counter<long> Failures = Measures.CreateCounter<long>(
        "bullseye.recorder.report_failures",
        unit: "{failure}",
        description: "Reports of a recorder that the receiver threw on.");

    private readonly SegmentEvents _sink;
    private readonly ILogger _logger;
    private readonly string _camera;
    private readonly string _stream;
    private readonly int _maxGrowth;
    private readonly int _maxReports;
    private readonly KeyValuePair<string, object?>[] _tags;
    private readonly KeyValuePair<string, object?>[][] _leftOutTags;
    private readonly Lock _gate = new();
    private readonly LinkedList<Report> _queue = new();
    private int _queuedGrowth;
    private Report? _held;
    private bool _delivering;
    private TaskCompletionSource? _idle;
    private long _failures;
    private int _lost;

    public SegmentReporter(SegmentEvents sink, ILogger logger, string camera, StreamRole role, int maxGrowth = MaxQueuedGrowth, int maxReports = MaxQueuedReports)
    {
        _sink = sink;
        _logger = logger;
        _camera = camera;
        _stream = role == StreamRole.Main ? "main" : "sub";
        _maxGrowth = maxGrowth;
        _maxReports = maxReports;
        _tags = [new("camera", camera), new("stream", _stream)];
        _leftOutTags =
        [
            .. Enum.GetNames<Kind>().Select(kind => (KeyValuePair<string, object?>[])[new("camera", camera), new("stream", _stream), new("kind", kind.ToLowerInvariant())]),
        ];
    }

    /// <summary>True once a report other than a growth was left out: the receiver's picture of the segments cannot be trusted until it reconciles with the files.</summary>
    public bool ReportsLost => Volatile.Read(ref _lost) == 1;

    /// <summary>Says whether <see cref="ReportsLost"/> was set, and clears it.</summary>
    public bool TakeReportsLost() => Interlocked.Exchange(ref _lost, 0) == 1;

    public void Opened(SegmentId id, long headerBytes) => Enqueue(new Report(Kind.Opened, id, headerBytes, default, false, default));

    public void Grown(SegmentId id, SegmentGrowth growth) => Enqueue(new Report(Kind.Grown, id, 0, growth, false, default));

    public void Closed(SegmentId id, bool completed) => Enqueue(new Report(Kind.Closed, id, 0, default, completed, default));

    public void Dropped(DropRange drop) => Enqueue(new Report(Kind.Dropped, default, 0, default, false, drop));

    /// <summary>
    /// A task that completes when everything reported so far has been delivered (or has thrown). For
    /// shutdown and for tests; the caller puts its own time limit on it, because this class has no clock.
    /// </summary>
    public Task Delivered()
    {
        lock (_gate)
        {
            if (!_delivering)
            {
                return Task.CompletedTask;
            }

            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _idle.Task;
        }
    }

    private void Enqueue(Report report)
    {
        bool start;
        Kind? leftOutGrowth = null;
        Kind? leftOutOther = null;
        lock (_gate)
        {
            if (report.Kind == Kind.Grown)
            {
                if (_held is { } held && _queuedGrowth < _maxGrowth)
                {
                    // Room again: the held one goes in first, then this one is judged on its own.
                    _held = null;
                    Push(held);
                }

                if (_held is not null)
                {
                    // Still full: the newest growth says it all, and the older one is left out.
                    _held = report;
                    leftOutGrowth = Kind.Grown;
                }
                else if (_queuedGrowth >= _maxGrowth)
                {
                    _held = report;
                }
                else
                {
                    Push(report);
                }
            }
            else
            {
                if (_held is { } held)
                {
                    _held = null;
                    Push(held);
                }

                Push(report);
                if (_queue.Count > _maxReports)
                {
                    LinkedListNode<Report>? oldest = _queue.First;
                    while (oldest is not null && oldest.Value.Kind == Kind.Grown)
                    {
                        oldest = oldest.Next;
                    }

                    if (oldest is not null)
                    {
                        leftOutOther = oldest.Value.Kind;
                        _queue.Remove(oldest);
                        Volatile.Write(ref _lost, 1);
                    }
                }
            }

            start = !_delivering && _queue.Count + (_held is null ? 0 : 1) > 0;
            if (start)
            {
                _delivering = true;
            }
        }

        // Metric updates are made outside the lock.
        if (leftOutGrowth is { } growth)
        {
            LeftOut.Add(1, _leftOutTags[(int)growth]);
        }

        if (leftOutOther is { } other)
        {
            LeftOut.Add(1, _leftOutTags[(int)other]);
        }

        if (start)
        {
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }
    }

    private void Push(Report report)
    {
        _queue.AddLast(report);
        if (report.Kind == Kind.Grown)
        {
            _queuedGrowth++;
        }
    }

    void IThreadPoolWorkItem.Execute()
    {
        while (true)
        {
            Report report;
            lock (_gate)
            {
                if (_queue.First is { } first)
                {
                    report = first.Value;
                    _queue.RemoveFirst();
                    if (report.Kind == Kind.Grown)
                    {
                        _queuedGrowth--;
                    }
                }
                else if (_held is { } held)
                {
                    // The held growth is the newest report there is: last in line.
                    _held = null;
                    report = held;
                }
                else
                {
                    _delivering = false;
                    _idle?.TrySetResult();
                    _idle = null;
                    return;
                }
            }

#pragma warning disable CA1031 // The receiver is somebody else's code: whatever it throws costs that one report and nothing else.
            try
            {
                switch (report.Kind)
                {
                    case Kind.Opened:
                        _sink.Opened(report.Id, report.Bytes);
                        break;
                    case Kind.Grown:
                        _sink.Grown(report.Id, report.Growth);
                        break;
                    case Kind.Closed:
                        _sink.Closed(report.Id, report.Completed);
                        break;
                    default:
                        _sink.Dropped(report.Drop);
                        break;
                }
            }
            catch (Exception error)
            {
                Failed(error);
            }
#pragma warning restore CA1031
        }
    }

    private void Failed(Exception error)
    {
        Failures.Add(1, _tags);
        long count = Interlocked.Increment(ref _failures);
        if (count % 1000 == 1)
        {
            RecorderLog.ReportFailed(_logger, error, _camera, _stream, count);
        }
    }

    private enum Kind
    {
        Opened,
        Grown,
        Closed,
        Dropped,
    }

    private readonly record struct Report(Kind Kind, SegmentId Id, long Bytes, SegmentGrowth Growth, bool Completed, DropRange Drop);
}
