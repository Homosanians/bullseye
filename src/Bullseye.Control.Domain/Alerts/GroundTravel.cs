using System.Buffers.Binary;

namespace Bullseye.Control.Domain.Alerts;

/// <summary>One record of a ground-point path (D8): its time from the track's start, and the point as fractions of the picture.</summary>
public readonly record struct GroundPoint(int Ms, float X, float Y);

/// <summary>
/// Whether a tracked object moves (Enters is never for standing still), read from the ground-point paths the AI host sends
/// (D8). The control host keeps its own reader: it does not reference the AI host's code. Pure.
/// </summary>
public static class GroundTravel
{
    /// <summary>
    /// How far the ground point must travel, as a fraction of the picture, to count as moving: the AI host's own distance before it reports
    /// a track (D23, <c>CameraPipeline.MovedDistance</c>), which a unit test keeps equal.
    /// </summary>
    public const float MovedDistance = 0.02f;

    /// <summary>D8's version byte.</summary>
    public const byte Version = 1;

    /// <summary>At most this many records are read, as the AI host writes.</summary>
    public const int MaxRecords = 2048;

    private const int Record = 8;

    /// <summary>
    /// The records of one path as sent: a version byte, then int32 ms and uint16 x, y (× 65535), little-endian. An unknown version or an
    /// empty input reads as empty; a partial last record is ignored. Read one change's bytes only: a stored path is the tails appended,
    /// each with its own version byte.
    /// </summary>
    public static IReadOnlyList<GroundPoint> Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 1 || bytes[0] != Version)
        {
            return [];
        }

        int count = Math.Min((bytes.Length - 1) / Record, MaxRecords);
        var points = new GroundPoint[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> span = bytes[(1 + (i * Record))..];
            points[i] = new GroundPoint(
                BinaryPrimitives.ReadInt32LittleEndian(span),
                BinaryPrimitives.ReadUInt16LittleEndian(span[4..]) / 65535f,
                BinaryPrimitives.ReadUInt16LittleEndian(span[6..]) / 65535f);
        }

        return points;
    }

    /// <summary>
    /// How soon after its confirmation an object must move to count as first seen moving (Enters fires for one "first seen there
    /// moving"): two of the AI host's updates (<c>CameraPipeline.UpdateEvery</c>, 2 s). One that stands longer and then moves off was seen
    /// standing: the zones it leaves from are no entry.
    /// </summary>
    public static readonly TimeSpan FirstSeenMovingWithin = TimeSpan.FromSeconds(4);

    /// <summary>Whether any of <paramref name="points"/> later than <paramref name="from"/> lies <see cref="MovedDistance"/> or more from it.</summary>
    public static bool Moved(GroundPoint from, IEnumerable<GroundPoint> points) => FirstMove(from, points) is not null;

    /// <summary>The first of <paramref name="points"/> later than <paramref name="from"/> that lies <see cref="MovedDistance"/> or more from it; null when none does.</summary>
    public static GroundPoint? FirstMove(GroundPoint from, IEnumerable<GroundPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        foreach (GroundPoint point in points)
        {
            float dx = point.X - from.X, dy = point.Y - from.Y;
            if (point.Ms > from.Ms && (dx * dx) + (dy * dy) >= MovedDistance * MovedDistance)
            {
                return point;
            }
        }

        return null;
    }

    /// <summary>Whether a move to <paramref name="to"/> from <paramref name="from"/> came within <see cref="FirstSeenMovingWithin"/>.</summary>
    public static bool SoonAfter(GroundPoint from, GroundPoint to) => to.Ms - (long)from.Ms <= FirstSeenMovingWithin.TotalMilliseconds;
}
