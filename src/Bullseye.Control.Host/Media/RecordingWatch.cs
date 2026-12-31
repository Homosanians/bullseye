using Bullseye.Control.Host.Hosting;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Media;

/// <summary>A stream of a camera started writing to its segments, or stopped.</summary>
/// <param name="CameraId">The camera.</param>
/// <param name="Role"><c>main</c> or <c>sub</c>.</param>
/// <param name="Started">True: it started writing; false: it stopped.</param>
/// <param name="At">When the control host saw it (at the status pass that showed it).</param>
public sealed record RecordingChange(string CameraId, string Role, bool Started, DateTimeOffset At);

/// <summary>
/// Which streams are writing their recordings, read from the media core's status at each pass of the link
/// (<see cref="MediaLink.Interval"/>): the media core does not tell the control host of its segments, but its status
/// counts the frames each stream wrote (<c>frames_written</c>). A stream first seen is unknown until a later pass shows
/// its count grow (writing) or stand still long enough (not writing); neither tells anything. After that, a stream
/// whose count grew while it receives is writing; one that stopped receiving, is gone, or whose media core is away has
/// stopped at once; one that receives but wrote nothing has stopped only after <see cref="StillPasses"/> passes and
/// more than <see cref="StillFor"/> without growth, because the count moves once a fragment and a fragment may be
/// longer than a pass. Each change is told to the subscribers (the events sockets, which tell the browsers, so the
/// timeline's live edge grows and stops with the recording). A subscriber that throws is logged and costs the pass and
/// the other subscribers nothing.
/// </summary>
public sealed class RecordingWatch
{
    /// <summary>The passes without growth before a receiving stream counts as not writing.</summary>
    public const int StillPasses = 2;

    /// <summary>How long without growth before a receiving stream counts as not writing: the web's <c>LIVE_EDGE_SLACK_MS</c>.</summary>
    public static readonly TimeSpan StillFor = TimeSpan.FromSeconds(15);

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Camera, string Role), Seen> _streams = [];
    private readonly List<Action<RecordingChange>> _listeners = [];
    private readonly ILogger? _logger;

    public RecordingWatch(ILoggerFactory? loggers = null)
    {
        _logger = loggers?.CreateLogger(ControlLog.MediaCategory);
    }

    /// <summary>Calls <paramref name="listener"/> for every change from now on, on the link's pass. Dispose to stop.</summary>
    public IDisposable Subscribe(Action<RecordingChange> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_gate)
        {
            _listeners.Add(listener);
        }

        return new Unsubscriber(this, listener);
    }

    /// <summary>True while a stream of the camera is known to be writing; false also while that is not known yet.</summary>
    public bool IsWriting(string cameraId)
    {
        lock (_gate)
        {
            return _streams.Any(stream => stream.Value.Writing == true && string.Equals(stream.Key.Camera, cameraId, StringComparison.Ordinal));
        }
    }

    /// <summary>Compares a status with the last ones and tells what started and what stopped writing.</summary>
    public IReadOnlyList<RecordingChange> Observe(Wire.StatusReply status, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(status);
        List<RecordingChange> changes = [];
        lock (_gate)
        {
            HashSet<(string, string)> seen = [];
            foreach (Wire.StreamStatus stream in status.Streams)
            {
                if (RoleOf(stream.Role) is not { } role)
                {
                    continue;
                }

                var key = (stream.CameraId, role);
                seen.Add(key);
                if (!_streams.TryGetValue(key, out Seen? last))
                {
                    _streams[key] = new Seen(stream.FramesWritten, null, 0, at);
                    continue;
                }

                Seen next = Next(last, stream, at);
                if (last.Writing is { } was && next.Writing is { } now && was != now)
                {
                    changes.Add(new RecordingChange(stream.CameraId, role, now, at));
                }

                _streams[key] = next;
            }

            foreach (var gone in _streams.Keys.Where(key => !seen.Contains(key)).ToList())
            {
                if (_streams[gone].Writing == true)
                {
                    changes.Add(new RecordingChange(gone.Camera, gone.Role, false, at));
                }

                _streams.Remove(gone);
            }
        }

        Tell(changes);
        return changes;
    }

    /// <summary>The media core does not answer: every stream that was writing is told stopped, and the next status is learnt afresh.</summary>
    public IReadOnlyList<RecordingChange> Lost(DateTimeOffset at)
    {
        List<RecordingChange> changes;
        lock (_gate)
        {
            changes = [.. _streams.Where(pair => pair.Value.Writing == true).Select(pair => new RecordingChange(pair.Key.Camera, pair.Key.Role, false, at))];
            _streams.Clear();
        }

        Tell(changes);
        return changes;
    }

    private static Seen Next(Seen last, Wire.StreamStatus stream, DateTimeOffset at)
    {
        // A counter that went back is a stream started again: what it wrote since counts.
        bool grew = stream.FramesWritten != last.Written && stream.FramesWritten > 0;
        if (stream.State != Wire.StreamStatusState.Receiving)
        {
            return new Seen(stream.FramesWritten, false, 0, last.LastGrowth);
        }

        if (grew)
        {
            return new Seen(stream.FramesWritten, true, 0, at);
        }

        int still = last.Still + 1;
        bool stopped = still >= StillPasses && at - last.LastGrowth > StillFor;
        return new Seen(stream.FramesWritten, stopped ? false : last.Writing, still, last.LastGrowth);
    }

    private void Tell(List<RecordingChange> changes)
    {
        if (changes.Count == 0)
        {
            return;
        }

        Action<RecordingChange>[] listeners;
        lock (_gate)
        {
            listeners = [.. _listeners];
        }

        foreach (RecordingChange change in changes)
        {
            foreach (Action<RecordingChange> listener in listeners)
            {
                try
                {
                    listener(change);
                }
#pragma warning disable CA1031 // A subscriber's fault is logged and must not end the link's pass or reach the others.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    if (_logger is not null)
                    {
                        ControlLog.RecordingListenerFailed(_logger, change.CameraId, error);
                    }
                }
            }
        }
    }

    private static string? RoleOf(Wire.StreamRole role) => role switch
    {
        Wire.StreamRole.Main => "main",
        Wire.StreamRole.Sub => "sub",
        _ => null,
    };

    /// <summary>What the last passes showed of one stream: its count, whether it writes (null: not known yet), passes without growth, the last growth.</summary>
    private sealed record Seen(long Written, bool? Writing, int Still, DateTimeOffset LastGrowth);

    private sealed class Unsubscriber(RecordingWatch watch, Action<RecordingChange> listener) : IDisposable
    {
        public void Dispose()
        {
            lock (watch._gate)
            {
                watch._listeners.Remove(listener);
            }
        }
    }
}
