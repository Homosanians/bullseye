using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Recording;

/// <summary>
/// Delivers a recorder's reports to a <see cref="SegmentEvents"/> without ever making the recorder wait
/// for it. The recording thread only enqueues; delivery runs on a pool thread, one report at a time,
/// in order, and only while there is something to deliver. Nothing here throws to the recording thread.
/// </summary>
internal sealed class SegmentReporter
{
    /// <summary>At most this many growth reports wait at once; see <see cref="SegmentEvents"/>.</summary>
    internal const int MaxQueuedGrowth = 1024;

    private static readonly Meter Measures = new("Bullseye.Media");

    private static readonly Counter<long> LeftOut = Measures.CreateCounter<long>(
        "bullseye.recorder.reports_dropped",
        unit: "{report}",
        description: "Growth reports left out because the receiver of a recorder's reports was too far behind.");

    private static readonly Counter<long> Failures = Measures.CreateCounter<long>(
        "bullseye.recorder.report_failures",
        unit: "{failure}",
        description: "Reports of a recorder that the receiver threw on.");

    private readonly SegmentEvents _sink;
    private readonly ILogger _logger;
    private readonly string _camera;
    private readonly string _stream;
    private readonly KeyValuePair<string, object?>[] _tags;
    private readonly Lock _gate = new();
    private readonly Queue<Report> _queue = new();
    private int _queuedGrowth;
    private Report? _newestGrowth;
    private bool _delivering;
    private TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _failures;

    public SegmentReporter(SegmentEvents sink, ILogger logger, string camera, StreamRole role)
    {
        _sink = sink;
        _logger = logger;
        _camera = camera;
        _stream = role == StreamRole.Main ? "main" : "sub";
        _tags = [new("camera", camera), new("stream", _stream)];
    }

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
            return _delivering ? _idle.Task : Task.CompletedTask;
        }
    }

    private void Enqueue(Report report)
    {
        bool start;
        lock (_gate)
        {
            if (report.Kind == Kind.Grown)
            {
                if (_queuedGrowth >= MaxQueuedGrowth)
                {
                    // Too far behind: only the newest growth is kept, apart. It carries the size and length of everything before.
                    if (_newestGrowth is not null)
                    {
                        LeftOut.Add(1, _tags);
                    }

                    _newestGrowth = report;
                    return;
                }

                _queuedGrowth++;
            }
            else if (_newestGrowth is { } kept)
            {
                // Whatever follows (a close, a new segment) comes after the growth that was held apart.
                _newestGrowth = null;
                _queue.Enqueue(kept);
            }

            _queue.Enqueue(report);
            start = !_delivering;
            if (start)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _delivering = true;
        }

        if (start)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static self => self.Deliver(), this, preferLocal: false);
        }
    }

    private void Deliver()
    {
        while (true)
        {
            Report report;
            lock (_gate)
            {
                if (!_queue.TryDequeue(out report))
                {
                    if (_newestGrowth is { } kept)
                    {
                        _newestGrowth = null;
                        report = kept;
                    }
                    else
                    {
                        _delivering = false;
                        _idle.TrySetResult();
                        return;
                    }
                }

                if (report.Kind == Kind.Grown && _queuedGrowth > 0)
                {
                    _queuedGrowth--;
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
