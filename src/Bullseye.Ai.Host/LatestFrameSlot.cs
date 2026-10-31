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
/// waiting, the one being inferred and the one being used.
/// </summary>
public sealed class LatestFrameSlot
{
    private readonly Lock _gate = new();
    private readonly Stack<SlotFrame> _spare = new();
    private SlotFrame? _waiting;
    private long _shed;
    private long _copies;
    private int _buffers;

    public LatestFrameSlot(string cameraId)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        CameraId = cameraId;
    }

    public string CameraId { get; }

    /// <summary>Frames replaced in the slot before the worker took them (D11's shed metric).</summary>
    public long Shed => Interlocked.Read(ref _shed);

    /// <summary>Frames copied into the slot.</summary>
    public long Copies => Interlocked.Read(ref _copies);

    /// <summary>Pooled buffers made so far; steady, it stops growing.</summary>
    public int Buffers => Volatile.Read(ref _buffers);

    /// <summary>The waiting frame's priority and order, for the worker's choice; null when the slot is empty.</summary>
    public (DetectionPriority Priority, long Order)? Waiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting is null ? null : (_waiting.Priority, _waiting.Order);
            }
        }
    }

    /// <summary>
    /// Copies <paramref name="frame"/> into a pooled buffer and puts it in the slot, on the camera's thread. Returns true when a
    /// frame not yet taken was replaced (and counted as shed).
    /// </summary>
    /// <param name="order">A number rising across every camera: of two frames of one priority, the worker takes the older first.</param>
    public bool Offer(DecodedFrame frame, DetectionPriority priority, long order)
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
        buffer.CopyFrom(frame, priority, order);
        Interlocked.Increment(ref _copies);
        SlotFrame? replaced;
        lock (_gate)
        {
            replaced = _waiting;
            _waiting = buffer;
            if (replaced is not null)
            {
                _spare.Push(replaced);
                _shed++;
            }
        }

        return replaced is not null;
    }

    /// <summary>The worker takes the waiting frame; null when there is none.</summary>
    public SlotFrame? Take()
    {
        lock (_gate)
        {
            SlotFrame? taken = _waiting;
            _waiting = null;
            return taken;
        }
    }

    /// <summary>The camera's thread gives a buffer back once it has used it (or the worker, for a frame it could not infer).</summary>
    public void Return(SlotFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            _spare.Push(frame);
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

    /// <summary>What the worker found on the copy, and with which model, once it has run.</summary>
    public IReadOnlyList<Detection> Detections { get; private set; } = [];

    public DetectorIdentity Model { get; private set; }

    public TimeSpan Elapsed { get; private set; }

    internal void Detected(IReadOnlyList<Detection> detections, DetectorIdentity model, TimeSpan elapsed)
    {
        Detections = detections;
        Model = model;
        Elapsed = elapsed;
    }

    internal void CopyFrom(DecodedFrame frame, DetectionPriority priority, long order)
    {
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
