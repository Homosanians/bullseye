using System.Buffers.Binary;
using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Paths;

/// <summary>A version byte, then little-endian records. Box: int32 ms, then uint16 x1, y1, x2, y2 as fractions × 65535. Ground point: int32 ms, then uint16 x, y.</summary>
public static class PathCodec
{
    public const byte Version = 1;
    public const int MaxRecords = 2048;

    private const int BoxRecord = 12, GroundRecord = 8;

    /// <summary>Writes the records in order; records past <see cref="MaxRecords"/> are dropped, the newest ones (the first 2048 are kept).</summary>
    public static byte[] WriteBoxes(IReadOnlyList<(int Ms, Box Box)> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        int count = Math.Min(records.Count, MaxRecords);
        byte[] bytes = new byte[1 + (count * BoxRecord)];
        bytes[0] = Version;
        for (int i = 0; i < count; i++)
        {
            Span<byte> span = bytes.AsSpan(1 + (i * BoxRecord));
            (int ms, Box box) = records[i];
            BinaryPrimitives.WriteInt32LittleEndian(span, ms);
            BinaryPrimitives.WriteUInt16LittleEndian(span[4..], Quantise(box.X1));
            BinaryPrimitives.WriteUInt16LittleEndian(span[6..], Quantise(box.Y1));
            BinaryPrimitives.WriteUInt16LittleEndian(span[8..], Quantise(box.X2));
            BinaryPrimitives.WriteUInt16LittleEndian(span[10..], Quantise(box.Y2));
        }

        return bytes;
    }

    /// <summary>Reads at most <see cref="MaxRecords"/> records; an unknown version or an empty input reads as empty, and a partial last record is ignored.</summary>
    public static IReadOnlyList<(int Ms, Box Box)> ReadBoxes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 1 || bytes[0] != Version)
        {
            return [];
        }

        int count = Math.Min((bytes.Length - 1) / BoxRecord, MaxRecords);
        var result = new (int Ms, Box Box)[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> span = bytes[(1 + (i * BoxRecord))..];
            result[i] = (
                BinaryPrimitives.ReadInt32LittleEndian(span),
                new Box(
                    Dequantise(BinaryPrimitives.ReadUInt16LittleEndian(span[4..])),
                    Dequantise(BinaryPrimitives.ReadUInt16LittleEndian(span[6..])),
                    Dequantise(BinaryPrimitives.ReadUInt16LittleEndian(span[8..])),
                    Dequantise(BinaryPrimitives.ReadUInt16LittleEndian(span[10..]))));
        }

        return result;
    }

    /// <summary>Writes the records in order; records past <see cref="MaxRecords"/> are dropped, the newest ones (the first 2048 are kept).</summary>
    public static byte[] WriteGround(IReadOnlyList<(int Ms, float X, float Y)> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        int count = Math.Min(records.Count, MaxRecords);
        byte[] bytes = new byte[1 + (count * GroundRecord)];
        bytes[0] = Version;
        for (int i = 0; i < count; i++)
        {
            Span<byte> span = bytes.AsSpan(1 + (i * GroundRecord));
            (int ms, float x, float y) = records[i];
            BinaryPrimitives.WriteInt32LittleEndian(span, ms);
            BinaryPrimitives.WriteUInt16LittleEndian(span[4..], Quantise(x));
            BinaryPrimitives.WriteUInt16LittleEndian(span[6..], Quantise(y));
        }

        return bytes;
    }

    public static IReadOnlyList<(int Ms, float X, float Y)> ReadGround(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 1 || bytes[0] != Version)
        {
            return [];
        }

        int count = Math.Min((bytes.Length - 1) / GroundRecord, MaxRecords);
        var result = new (int Ms, float X, float Y)[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> span = bytes[(1 + (i * GroundRecord))..];
            result[i] = (
                BinaryPrimitives.ReadInt32LittleEndian(span),
                Dequantise(BinaryPrimitives.ReadUInt16LittleEndian(span[4..])),
                Dequantise(BinaryPrimitives.ReadUInt16LittleEndian(span[6..])));
        }

        return result;
    }

    private static ushort Quantise(float fraction) =>
        (ushort)MathF.Round(Math.Clamp(float.IsNaN(fraction) ? 0f : fraction, 0f, 1f) * ushort.MaxValue);

    private static float Dequantise(ushort value) => value / (float)ushort.MaxValue;
}

/// <summary>Adds a record only per the path rule (at most one per 200 ms, and only on a 1 % move or after 1 s) and halves past <see cref="PathCodec.MaxRecords"/>, keeping the first and last.</summary>
public sealed class PathRecorder
{
    public const int MinIntervalMs = 200, MaxQuietMs = 1000;
    public const float MinMove = 0.01f;

    private readonly List<(int Ms, Box Box)> _records = [];

    /// <summary>Records the box when the path rule allows it; true when it did.</summary>
    public bool Add(int ms, Box box)
    {
        if (_records.Count > 0)
        {
            (int lastMs, Box last) = _records[^1];
            int elapsed = ms - lastMs;
            if (elapsed < MinIntervalMs)
            {
                return false;
            }

            if (elapsed < MaxQuietMs && Move(last, box) < MinMove)
            {
                return false;
            }
        }

        _records.Add((ms, box));
        if (_records.Count > PathCodec.MaxRecords)
        {
            Halve();
        }

        return true;
    }

    public byte[] Boxes() => PathCodec.WriteBoxes(_records);

    public byte[] Ground() =>
        PathCodec.WriteGround([.. _records.Select(r => (r.Ms, r.Box.GroundPoint.X, r.Box.GroundPoint.Y))]);

    // The 1 % move is measured on the box corners (the largest change of any of the four), as a fraction of the frame.
    private static float Move(Box a, Box b) =>
        MathF.Max(
            MathF.Max(MathF.Abs(a.X1 - b.X1), MathF.Abs(a.Y1 - b.Y1)),
            MathF.Max(MathF.Abs(a.X2 - b.X2), MathF.Abs(a.Y2 - b.Y2)));

    /// <summary>Keeps every second record and always the last one.</summary>
    private void Halve()
    {
        var kept = new List<(int Ms, Box Box)>((_records.Count / 2) + 2);
        for (int i = 0; i < _records.Count; i += 2)
        {
            kept.Add(_records[i]);
        }

        if (kept[^1] != _records[^1])
        {
            kept.Add(_records[^1]);
        }

        _records.Clear();
        _records.AddRange(kept);
    }
}
