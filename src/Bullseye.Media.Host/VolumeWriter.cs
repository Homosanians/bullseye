using System.Collections.Concurrent;

namespace Bullseye.Media.Host;

/// <summary>
/// The one thread that writes to a volume. Every stream recorded on the volume posts its work
/// here, so the disk sees one writer and a stream's receive thread never waits for it.
/// Work runs in the order posted. Work that throws is reported and the thread goes on.
/// </summary>
public sealed class VolumeWriter : IDisposable
{
    private readonly BlockingCollection<Action> _work = [];
    private readonly Action<Exception> _onError;
    private readonly Thread _thread;
    private readonly Lock _gate = new();
    private bool _stopped;
    private bool _disposed;

    /// <param name="name">Names the thread, for a debugger or a dump.</param>
    /// <param name="onError">Told what a piece of work threw. Called on the writing thread.</param>
    public VolumeWriter(string name, Action<Exception> onError)
    {
        ArgumentNullException.ThrowIfNull(onError);
        _onError = onError;

        // A background thread: a write that hangs on a dead disk must not keep the process from ending.
        _thread = new Thread(Run) { IsBackground = true, Name = "volume-writer " + name };
        _thread.Start();
    }

    /// <summary>Queues work for the writing thread. False, and nothing queued, once the writer was told to stop.</summary>
    public bool Post(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_gate)
        {
            if (_stopped)
            {
                return false;
            }

            _work.Add(work);
            return true;
        }
    }

    /// <summary>
    /// Takes no more work, lets the thread finish what is queued and waits for it. False when the
    /// thread is still busy after <paramref name="timeout"/>, as it is when the disk hangs.
    /// </summary>
    public bool Stop(TimeSpan timeout)
    {
        lock (_gate)
        {
            if (!_stopped)
            {
                _stopped = true;
                _work.CompleteAdding();
            }
        }

        return _thread.Join(timeout);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (Stop(TimeSpan.FromSeconds(5)))
        {
            _work.Dispose();
        }
    }

    private void Run()
    {
        foreach (Action work in _work.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
#pragma warning disable CA1031 // One stream's failure must not stop the writing for every stream on the volume.
            catch (Exception error)
#pragma warning restore CA1031
            {
                Report(error);
            }
        }
    }

    /// <summary>Tells the owner. A callback that throws itself is ignored: the thread must go on writing for the other streams.</summary>
    private void Report(Exception error)
    {
        try
        {
            _onError(error);
        }
#pragma warning disable CA1031 // There is nobody left to tell, and letting it out would end the thread and with it the process.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
