using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Ai.Host;

/// <summary>
/// D22: a camera's latest-frame slot. The camera's thread copies a frame due for detection into a pooled buffer, once, and puts
/// it in the slot; a newer frame replaces one the worker has not taken yet, and the replaced one counts as shed (D11). The worker
/// takes the buffer, and the camera's thread gives it back once it has used the detections on it, so the detections, the best
/// frame's sharpness and its JPEG all come from the same picture. A few buffers per camera: the one being filled, the one
/// waiting, the one being inferred and the one being used. Ahead of the waiting frame, a lane of frames from before a
/// server-motion wake (<c>detection.motion_lookback_seconds</c>): lent by the camera's lookback ring, not copied, taken oldest
/// first before the waiting frame (the tracker sees frames in time order) and never shed.
/// </summary>
public sealed class LatestFrameSlot
{
    private readonly Lock _gate = new();
    private readonly Stack<SlotFrame> _spare = new();
    private readonly Queue<SlotFrame> _lane = new();
    private readonly Stack<SlotFrame> _lentSpare = new();
    private SlotFrame? _waiting;
    private long _shed;
    private long _shedByRecheck;
    private readonly RecheckLedger? _rechecks;
    private readonly Func<SlotFrame, long, bool>? _causedByRecheck;
    private readonly ModuleWorkLedger? _moduleWork;
    private long _shedByModuleWork;
    private long _copies;
    private long _lookbacks;
    private int _buffers;
    private readonly Queue<DecodedFrame> _lentReturns = new();

    /// <param name="rechecks">The second look's time in the detector, each frame stamped with it as it goes in (<see cref="InferenceWorker.Rechecks"/>);
    /// none: no frame's wait is the second look's.</param>
    /// <param name="causedByRecheck">Whether a frame replaced at the given time (Stopwatch ticks) is a skip the second look caused
    /// (<see cref="InferenceWorker.CausedByRecheck"/>); none: none is.</param>
    /// <param name="moduleWork">A module's background work computing (<see cref="InferenceWorker.ModuleWork"/>); none: no skip is counted as its.</param>
    public LatestFrameSlot(string cameraId, RecheckLedger? rechecks = null, Func<SlotFrame, long, bool>? causedByRecheck = null, ModuleWorkLedger? moduleWork = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        CameraId = cameraId;
        _rechecks = rechecks;
        _causedByRecheck = causedByRecheck;
        _moduleWork = moduleWork;
    }

    public string CameraId { get; }

    /// <summary>Frames replaced in the slot before the worker took them (D11's shed metric).</summary>
    public long Shed => Interlocked.Read(ref _shed);

    /// <summary>Of <see cref="Shed"/>, the frames replaced after waiting while a second-look frame was in the detector: the skips the second look caused.</summary>
    public long ShedByRecheck => Interlocked.Read(ref _shedByRecheck);

    /// <summary>
    /// Of <see cref="Shed"/> less <see cref="ShedByRecheck"/>, the frames replaced that a module's background work caused: it computed for half their wait or more (<see cref="ModuleWorkLedger.Caused"/>):
    /// what the background pace halves at beside the second look's skips. Never a second look's business.
    /// </summary>
    public long ShedByModuleWork => Interlocked.Read(ref _shedByModuleWork);

    /// <summary>Whether the frame the last <see cref="Offer(DecodedFrame, DetectionPriority, long)"/> replaced was a skip the second look caused. The camera's thread.</summary>
    public bool LastShedByRecheck { get; private set; }

    /// <summary>Frames copied into the slot.</summary>
    public long Copies => Interlocked.Read(ref _copies);

    /// <summary>Lookback frames queued (lent, not copied).</summary>
    public long Lookbacks => Interlocked.Read(ref _lookbacks);

    /// <summary>Pooled buffers made so far; steady, it stops growing.</summary>
    public int Buffers => Volatile.Read(ref _buffers);

    /// <summary>The next frame's priority and order, for the worker's choice (the older of the oldest lookback frame and the waiting one); null when the slot is empty.</summary>
    public (DetectionPriority Priority, long Order)? Waiting
    {
        get
        {
            lock (_gate)
            {
                SlotFrame? next = Next();
                return next is null ? null : (next.Priority, next.Order);
            }
        }
    }

    /// <summary>
    /// A frame from before a server-motion wake, lent by the camera's lookback ring: queued as it is, without a copy, ahead of the
    /// waiting frame, behind the lookback frames already queued. The camera's thread offers them oldest first, before the frame
    /// that woke the detector. It is the ring's until it comes back (<see cref="TryTakeLentReturn"/>).
    /// </summary>
    /// <param name="wake">The wake it goes to the detector for (<see cref="SlotFrame.Wake"/>).</param>
    public void OfferLookback(DecodedFrame frame, DetectionPriority priority, long order, long wake = 0)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            if (!_lentSpare.TryPop(out SlotFrame? holder))
            {
                holder = new SlotFrame();
            }

            holder.Lend(frame, priority, order, wake);
            _lane.Enqueue(holder);
            _lookbacks++;
        }
    }

    /// <summary>A lookback frame given back, on whichever thread: the camera's thread hands each to the ring that lent it.</summary>
    public bool TryTakeLentReturn([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DecodedFrame? frame)
    {
        lock (_gate)
        {
            return _lentReturns.TryDequeue(out frame);
        }
    }

    /// <summary>
    /// Copies <paramref name="frame"/> into a pooled buffer and puts it in the slot, on the camera's thread. Returns true when a
    /// frame not yet taken was replaced (and counted as shed).
    /// </summary>
    /// <param name="order">A number rising across every camera: of two frames of one priority, the worker takes the older first.</param>
    public bool Offer(DecodedFrame frame, DetectionPriority priority, long order) => Offer(frame, priority, order, out _);

    /// <inheritdoc cref="Offer(DecodedFrame, DetectionPriority, long)"/>
    /// <param name="shedAt">The time of the frame that was replaced; null when none was.</param>
    /// <param name="wake">The wake the camera is in (<see cref="SlotFrame.Wake"/>); 0 when it is asleep.</param>
    public bool Offer(DecodedFrame frame, DetectionPriority priority, long order, out DateTimeOffset? shedAt, long wake = 0)
    {
        ArgumentNullException.ThrowIfNull(frame);
        SlotFrame buffer;
        lock (_gate)
        {
            if (!_spare.TryPop(out buffer!))
            {
                buffer = new SlotFrame();
                _buffers++;
            }
        }

        // The copy is outside the lock, so the worker never waits on it.
        buffer.CopyFrom(frame, priority, order, wake);
        buffer.Recheck = _rechecks?.Stamp();
        buffer.ModuleWork = _moduleWork?.Stamp();
        buffer.OfferedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _copies);
        SlotFrame? replaced;
        bool byRecheck = false;
        lock (_gate)
        {
            replaced = _waiting;
            _waiting = buffer;
            shedAt = replaced?.Frame.At;
            if (replaced is not null)
            {
                byRecheck = _causedByRecheck?.Invoke(replaced, System.Diagnostics.Stopwatch.GetTimestamp()) == true;
                _spare.Push(replaced);
                _shed++;
                _shedByRecheck += byRecheck ? 1 : 0;
                _shedByModuleWork += !byRecheck && replaced.OfferedAt != 0 && replaced.ModuleWork is { } work && _moduleWork?.Caused(replaced.OfferedAt, work, System.Diagnostics.Stopwatch.GetTimestamp()) == true ? 1 : 0;
            }
        }

        LastShedByRecheck = byRecheck;

        return replaced is not null;
    }

    /// <summary>
    /// The worker takes the older of the oldest lookback frame and the waiting frame, by order: a frame waiting from before a
    /// wake (the 1 fps floor's) goes before the lookback frames, which go before the wake's own. Null when there is none.
    /// </summary>
    public SlotFrame? Take()
    {
        lock (_gate)
        {
            if (_lane.Count > 0 && Next() == _lane.Peek())
            {
                return _lane.Dequeue();
            }

            SlotFrame? taken = _waiting;
            _waiting = null;
            return taken;
        }
    }

    // Under the lock: the frame the worker takes next, the older by order.
    private SlotFrame? Next()
    {
        if (_lane.Count == 0)
        {
            return _waiting;
        }

        SlotFrame lent = _lane.Peek();
        return _waiting is { } waiting && waiting.Order < lent.Order ? waiting : lent;
    }

    /// <summary>The camera's thread gives a buffer back once it has used it (or the worker, for a frame it could not infer).</summary>
    public void Return(SlotFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            if (frame.Lent)
            {
                // The holder lets go of the ring's picture, so a ring dropped by new settings is not kept alive by it.
                _lentReturns.Enqueue(frame.Frame);
                frame.Release();
                _lentSpare.Push(frame);
            }
            else
            {
                _spare.Push(frame);
            }
        }
    }
}

/// <summary>One pooled copy of a decoded frame: its BGR picture and its grey plane, grown to the largest size seen and reused.</summary>
public sealed class SlotFrame
{
    private byte[] _bgr = [];
    private byte[] _grey = [];

    /// <summary>The copy, valid until the buffer goes back to its slot.</summary>
    public DecodedFrame Frame { get; private set; } = null!;

    public DetectionPriority Priority { get; private set; }

    public long Order { get; private set; }

    /// <summary>Which of the camera's wakes the frame was offered in; 0 when it was asleep. Its detections come back later, when the camera may be in another.</summary>
    public long Wake { get; private set; }

    /// <summary>What the worker found on the copy, and with which model, once it has run.</summary>
    public IReadOnlyList<Detection> Detections { get; private set; } = [];

    public DetectorIdentity Model { get; private set; }

    public TimeSpan Elapsed { get; private set; }

    /// <summary>A lookback frame: the ring's own picture, lent and not copied; its holder has no buffers.</summary>
    public bool Lent { get; private set; }

    /// <summary>When the copy went into the slot (<see cref="System.Diagnostics.Stopwatch"/> ticks); 0 for a lookback frame, old by design.</summary>
    public long OfferedAt { get; internal set; }

    /// <summary>Where the second look's detector time stood as the copy went into the slot; null from a slot that does not stamp.</summary>
    public RecheckStamp? Recheck { get; internal set; }

    /// <summary>Where background module work stood as the copy went into the slot (<see cref="ModuleWorkLedger.Stamp"/>); null from a slot that does not stamp.</summary>
    public ModuleWorkStamp? ModuleWork { get; internal set; }

    internal void Release()
    {
        Frame = null!;
        Detections = [];
        Lent = false;
    }

    internal void Lend(DecodedFrame frame, DetectionPriority priority, long order, long wake = 0)
    {
        Frame = frame;
        Priority = priority;
        Order = order;
        Wake = wake;
        Lent = true;
        OfferedAt = 0;
        Recheck = null;
        ModuleWork = null;
    }

    internal void Detected(IReadOnlyList<Detection> detections, DetectorIdentity model, TimeSpan elapsed)
    {
        Detections = detections;
        Model = model;
        Elapsed = elapsed;
    }

    internal void CopyFrom(DecodedFrame frame, DetectionPriority priority, long order, long wake = 0)
    {
        Wake = wake;
        ReadOnlySpan<byte> bgr = frame.Bgr.Span[..(frame.Width * frame.Height * 3)];
        GreyPlane grey = frame.Grey;
        ReadOnlySpan<byte> pixels = grey.Pixels.Span[..Math.Min(grey.Pixels.Length, grey.Width * grey.Height)];
        if (_bgr.Length < bgr.Length)
        {
            _bgr = new byte[bgr.Length];
        }

        if (_grey.Length < pixels.Length)
        {
            _grey = new byte[pixels.Length];
        }

        bgr.CopyTo(_bgr);
        pixels.CopyTo(_grey);
        Frame = new DecodedFrame(frame.At, frame.Width, frame.Height, _bgr.AsMemory(0, bgr.Length), new GreyPlane(grey.Width, grey.Height, _grey.AsMemory(0, pixels.Length)));
        Priority = priority;
        Order = order;
    }
}
