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
/// counts the frames each stream wrote (<c>frames_written</c>). A stream that receives and wrote frames since the last
/// pass is writing; one that wrote none, stopped receiving, is gone, or whose media core is away, is not. Each change
/// is told to the subscribers (the events sockets, which tell the browsers, so the timeline's live edge grows and stops
/// with the recording). The first pass only learns what writes: it tells nothing.
/// </summary>
public sealed class RecordingWatch
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Camera, string Role), (long Written, bool Writing)> _streams = [];
    private readonly List<Action<RecordingChange>> _listeners = [];
    private bool _known;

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

    /// <summary>Compares a status with the last one and tells what started and what stopped writing.</summary>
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
                bool had = _streams.TryGetValue(key, out (long Written, bool Writing) last);
                // A counter that went back is a stream started again: what it wrote since counts.
                bool wrote = had && stream.FramesWritten != last.Written && stream.FramesWritten > 0;
                bool writing = stream.State == Wire.StreamStatusState.Receiving && wrote;
                if (had && writing != last.Writing && _known)
                {
                    changes.Add(new RecordingChange(stream.CameraId, role, writing, at));
                }

                // A stream first seen counts as writing when it receives: no change is told for it.
                _streams[key] = (stream.FramesWritten, had ? writing : stream.State == Wire.StreamStatusState.Receiving && stream.FramesWritten > 0);
            }

            foreach (var gone in _streams.Keys.Where(key => !seen.Contains(key)).ToList())
            {
                if (_streams[gone].Writing && _known)
                {
                    changes.Add(new RecordingChange(gone.Camera, gone.Role, false, at));
                }

                _streams.Remove(gone);
            }

            _known = true;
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
            changes = [.. _streams.Where(pair => pair.Value.Writing).Select(pair => new RecordingChange(pair.Key.Camera, pair.Key.Role, false, at))];
            _streams.Clear();
            _known = false;
        }

        Tell(changes);
        return changes;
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
                listener(change);
            }
        }
    }

    private static string? RoleOf(Wire.StreamRole role) => role switch
    {
        Wire.StreamRole.Main => "main",
        Wire.StreamRole.Sub => "sub",
        _ => null,
    };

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
