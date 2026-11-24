using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Ai.Host.Replay;

/// <summary>
/// D3: an analysis replay's way to the live <see cref="InferenceWorker"/>. Its frames wait at <see cref="DetectionPriority.Replay"/>,
/// below every live slot, so the worker takes one when no live camera has a frame waiting, or, with a share
/// (<c>analysis.replay_live_impact_percent</c>), when the replay has had less than that share of the detector's time while it waited:
/// on a box whose live cameras never leave the worker idle, it would wait forever otherwise. A camera with a track in an alert zone
/// still goes first. The replay offers one frame and waits for its detections before it offers the next, so a
/// frame in this slot is never replaced and never shed. Its inferences stay out of the camera's inference series.
/// </summary>
public sealed class ReplaySlot : IDisposable
{
    private readonly Lock _gate = new();
    private readonly LatestFrameSlot _slot;
    private readonly InferenceWorker _worker;
    private readonly DetectionPriority _priority;
    private Pending? _pending;
    private long _order;
    private bool _disposed;
    private long _inferenceTicks;
    private int _inferences;

    /// <param name="priority">Where its frames wait: below every live camera.</param>
    /// <param name="detector">
    /// The replay's own model (<see cref="InferenceWorker.LoadOwn"/>), run in place of live's for this slot's frames only; null: live's. The
    /// worker owns it from here and releases it once the slot is disposed.
    /// </param>
    /// <param name="share">
    /// The percent of the detector's time the slot gets while live cameras keep the worker busy (<c>analysis.replay_live_impact_percent</c>),
    /// never taken from a camera with a track in an alert zone; 0: it waits until no live frame does.
    /// </param>
    /// <param name="passedOver">Told on the worker's thread each time this slot's waiting frame was passed over for another.</param>
    public ReplaySlot(
        string cameraId, InferenceWorker worker, DetectionPriority priority = DetectionPriority.Replay, IDetector? detector = null, int share = 0, Action? passedOver = null)
    {
        ArgumentNullException.ThrowIfNull(worker);
        _priority = priority;
        _slot = new LatestFrameSlot(cameraId);
        _worker = worker;
        worker.Add(_slot, Deliver, Dropped, measured: false, detector, share, passedOver);
    }

    /// <summary>Frames replaced before the worker took them: always 0, since one call waits for its answer before the next.</summary>
    public long Shed => _slot.Shed;

    /// <summary>The time the detector spent on this slot's frames.</summary>
    public TimeSpan Inferring => TimeSpan.FromTicks(Interlocked.Read(ref _inferenceTicks));

    /// <summary>How many of its frames the detector ran on.</summary>
    public int Inferences => Volatile.Read(ref _inferences);

    /// <summary>The slot's pooled buffers.</summary>
    internal int Buffers => _slot.Buffers;

    /// <summary>Whether a frame waits for the worker (not yet taken).</summary>
    internal bool Waiting => _slot.Waiting is not null;

    /// <summary>
    /// Copies <paramref name="frame"/> into the slot and completes with the worker's detections on it, and the model that found them.
    /// Fails with <see cref="DetectorUnavailableException"/> when the worker took the frame but could not run it. One call at a time.
    /// </summary>
    public Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> DetectAsync(DecodedFrame frame, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellation.ThrowIfCancellationRequested();
        Pending pending;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pending is not null)
            {
                throw new InvalidOperationException("A replay slot serves one frame at a time.");
            }

            pending = new Pending(++_order);
            _pending = pending;
        }

        // Registered before the frame is offered, so the worker's thread finds it set.
        pending.Registration = cancellation.Register(() => Cancel(pending, cancellation));
        _slot.Offer(frame, _priority, pending.Order);
        bool settled;
        lock (_gate)
        {
            settled = !ReferenceEquals(_pending, pending);
        }

        if (settled)
        {
            // Cancelled or disposed while the frame was being offered: it must not wait there for the worker.
            ReturnWaiting();
        }
        else
        {
            _worker.Wake();
        }

        return pending.Done.Task;
    }

    public void Dispose()
    {
        Pending? pending;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pending = _pending;
            _pending = null;
        }

        _worker.Remove(_slot);
        ReturnWaiting();
        if (pending is not null)
        {
            pending.Registration.Dispose();
            pending.Done.TrySetCanceled();
        }
    }

    // The worker's thread: the frame's detections. A frame of a call already cancelled only gives its buffer back.
    private void Deliver(SlotFrame frame, IReadOnlyList<Detection> found, DetectorIdentity model, TimeSpan elapsed)
    {
        Interlocked.Add(ref _inferenceTicks, elapsed.Ticks);
        Interlocked.Increment(ref _inferences);
        Pending? pending = Settle(frame.Order);
        _slot.Return(frame);
        if (pending is not null)
        {
            pending.Registration.Dispose();
            pending.Done.TrySetResult((found, model));
        }
    }

    // The worker's thread: the frame was taken but not run; its buffer is back already.
    private void Dropped(long order)
    {
        if (Settle(order) is { } pending)
        {
            pending.Registration.Dispose();
            pending.Done.TrySetException(new DetectorUnavailableException("The detector could not run the replay's frame."));
        }
    }

    private Pending? Settle(long order)
    {
        lock (_gate)
        {
            if (_pending is not { } pending || pending.Order != order)
            {
                return null;
            }

            _pending = null;
            return pending;
        }
    }

    private void Cancel(Pending pending, CancellationToken cancellation)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_pending, pending))
            {
                return;
            }

            _pending = null;
        }

        // Taken back before the caller hears, so its next frame never replaces this one. A frame the worker holds already comes
        // back through Deliver, which finds no call for it.
        ReturnWaiting();
        pending.Done.TrySetCanceled(cancellation);
    }

    private void ReturnWaiting()
    {
        if (_slot.Take() is { } waiting)
        {
            _slot.Return(waiting);
        }
    }

    private sealed class Pending(long order)
    {
        public long Order { get; } = order;

        public CancellationTokenRegistration Registration { get; set; }

        // Never completed on the worker's thread: the replay's next decode must not run there.
        public TaskCompletionSource<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> Done { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>The worker took a replay's frame but had no model to run it, or its detector failed (the replay ends <c>unavailable</c>).</summary>
public sealed class DetectorUnavailableException(string message) : Exception(message);
