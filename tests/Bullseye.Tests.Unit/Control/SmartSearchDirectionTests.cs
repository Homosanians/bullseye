using System.Buffers.Binary;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// A track's direction from its box path (the path encoding) and ground-point path, on synthetic paths; and the shipped attribute
/// vocabulary (trimmed when the models were chosen).
/// </summary>
public sealed class SmartSearchDirectionTests
{
    /// <summary>A box path: the encoding's version byte, then int32 ms and four uint16 fractions × 65535 per box.</summary>
    internal static byte[] Boxes(params (int Ms, float X1, float Y1, float X2, float Y2)[] boxes)
    {
        byte[] bytes = new byte[1 + (boxes.Length * 12)];
        bytes[0] = 1;
        for (int i = 0; i < boxes.Length; i++)
        {
            Span<byte> record = bytes.AsSpan(1 + (i * 12), 12);
            BinaryPrimitives.WriteInt32LittleEndian(record, boxes[i].Ms);
            BinaryPrimitives.WriteUInt16LittleEndian(record[4..], (ushort)(boxes[i].X1 * 65535));
            BinaryPrimitives.WriteUInt16LittleEndian(record[6..], (ushort)(boxes[i].Y1 * 65535));
            BinaryPrimitives.WriteUInt16LittleEndian(record[8..], (ushort)(boxes[i].X2 * 65535));
            BinaryPrimitives.WriteUInt16LittleEndian(record[10..], (ushort)(boxes[i].Y2 * 65535));
        }

        return bytes;
    }

    /// <summary>A ground-point path: the encoding's version byte, then int32 ms and two uint16 fractions × 65535 per point.</summary>
    private static byte[] Points(params (int Ms, float X, float Y)[] points)
    {
        byte[] bytes = new byte[1 + (points.Length * 8)];
        bytes[0] = 1;
        for (int i = 0; i < points.Length; i++)
        {
            Span<byte> record = bytes.AsSpan(1 + (i * 8), 8);
            BinaryPrimitives.WriteInt32LittleEndian(record, points[i].Ms);
            BinaryPrimitives.WriteUInt16LittleEndian(record[4..], (ushort)(points[i].X * 65535));
            BinaryPrimitives.WriteUInt16LittleEndian(record[6..], (ushort)(points[i].Y * 65535));
        }

        return bytes;
    }

    /// <summary>A person walking towards the camera: the box grows and its foot comes down the picture.</summary>
    internal static byte[] Towards() => Boxes((0, 0.45f, 0.30f, 0.50f, 0.45f), (2000, 0.43f, 0.32f, 0.51f, 0.58f), (4000, 0.40f, 0.35f, 0.53f, 0.75f));

    [Fact]
    public void A_track_walking_towards_the_camera_is_towards()
    {
        Assert.Equal(Direction.Towards, Direction.Of(Towards(), null));
        Assert.Equal(Direction.Towards, Direction.Of(Towards(), Points((0, 0.475f, 0.45f), (4000, 0.465f, 0.75f))));
    }

    [Fact]
    public void A_track_walking_away_shrinks()
    {
        Assert.Equal(Direction.Away, Direction.Of(Boxes((0, 0.40f, 0.35f, 0.53f, 0.75f), (4000, 0.45f, 0.30f, 0.50f, 0.45f)), null));
    }

    [Fact]
    public void A_track_crossing_the_picture_is_left_or_right_by_its_ground_point()
    {
        byte[] boxes = Boxes((0, 0.70f, 0.40f, 0.76f, 0.60f), (4000, 0.20f, 0.40f, 0.26f, 0.61f));
        Assert.Equal(Direction.Left, Direction.Of(boxes, null));
        Assert.Equal(Direction.Right, Direction.Of(boxes, Points((0, 0.20f, 0.6f), (4000, 0.70f, 0.6f))));
    }

    [Fact]
    public void A_track_that_barely_moves_is_still()
    {
        Assert.Equal(Direction.Still, Direction.Of(Boxes((0, 0.40f, 0.40f, 0.46f, 0.60f), (60_000, 0.41f, 0.40f, 0.47f, 0.61f)), null));
    }

    [Fact]
    public void A_track_without_a_path_has_no_direction()
    {
        Assert.Null(Direction.Of(null, null));
        Assert.Null(Direction.Of([1, 2, 3], [9]));
        Assert.Null(Direction.Of(Boxes((0, 0.4f, 0.4f, 0.5f, 0.6f)), null));
    }

    [Fact]
    public void The_shipped_vocabulary_is_colours_and_direction()
    {
        Assert.True(Vocabulary.Knows("person", "upper_color", "red"));
        Assert.True(Vocabulary.Knows("person", "lower_color", "beige"));
        Assert.True(Vocabulary.Knows("vehicle", "color", "grey"));
        Assert.True(Vocabulary.Knows("vehicle", Vocabulary.Direction, Direction.Left));
        Assert.True(Vocabulary.Knows("person", Vocabulary.Direction, Direction.Still));
        Assert.False(Vocabulary.Knows("vehicle", "upper_color", "red"));
        Assert.False(Vocabulary.Knows("person", "upper_color", "teal"));
        Assert.False(Vocabulary.Knows("person", "bag", "backpack"));
        Assert.Equal(1, Vocabulary.Version);
    }
}
