using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// D23: unreported boxes that have not moved, per camera, so that a parked car found again is not a new object. A box is
/// remembered when a track that never moved ends; a detection that matches one (IoU &gt;= 0.7) is absorbed and never reaches
/// the tracker. At most <see cref="Capacity"/> boxes, the least recently seen going first; a box unseen for
/// <see cref="ForgetAfter"/> is forgotten. Allocates nothing after its construction. Not thread-safe; one per camera.
/// </summary>
public sealed class StationaryMemory
{
    public const int Capacity = 64;

    public const float MatchIoU = 0.7f;

    public static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(24);

    private readonly Box[] _boxes = new Box[Capacity];
    private readonly DateTimeOffset[] _seen = new DateTimeOffset[Capacity];
    private int _count;

    /// <summary>The boxes remembered now.</summary>
    public int Count => _count;

    /// <summary>True when <paramref name="detection"/> matched a remembered box (IoU &gt;= 0.7); that box counts as seen at <paramref name="at"/>.</summary>
    public bool Absorb(Detection.Detection detection, DateTimeOffset at)
    {
        Forget(at);
        int index = Find(detection.Box);
        if (index < 0)
        {
            return false;
        }

        _seen[index] = at;
        return true;
    }

    /// <summary>Whether <paramref name="box"/> lies on a remembered box (IoU &gt;= 0.7): something stood there before. Nothing is changed.</summary>
    public bool Holds(Box box) => Find(box) >= 0;

    /// <summary>Remembers the box of a track that ended without moving. A box that matches one already held refreshes it.</summary>
    public void Remember(Box box, DateTimeOffset at)
    {
        Forget(at);
        int index = Find(box);
        if (index < 0)
        {
            index = _count < Capacity ? _count++ : LeastRecentlySeen();
        }

        _boxes[index] = box;
        _seen[index] = at;
    }

    /// <summary>On a PTZ move (D26): boxes jump, so none of them is the same place any more.</summary>
    public void Clear() => _count = 0;

    private int Find(Box box)
    {
        int best = -1;
        float bestIoU = MatchIoU;
        for (int i = 0; i < _count; i++)
        {
            float iou = Box.IoU(_boxes[i], box);
            if (iou >= bestIoU)
            {
                best = i;
                bestIoU = iou;
            }
        }

        return best;
    }

    private int LeastRecentlySeen()
    {
        int oldest = 0;
        for (int i = 1; i < _count; i++)
        {
            if (_seen[i] < _seen[oldest])
            {
                oldest = i;
            }
        }

        return oldest;
    }

    private void Forget(DateTimeOffset at)
    {
        for (int i = _count - 1; i >= 0; i--)
        {
            if (at - _seen[i] >= ForgetAfter)
            {
                _count--;
                _boxes[i] = _boxes[_count];
                _seen[i] = _seen[_count];
            }
        }
    }
}
