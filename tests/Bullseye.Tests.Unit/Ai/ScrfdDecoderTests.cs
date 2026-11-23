using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Faces;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// 1h Task 4: SCRFD's output as the spike's bench decodes it (<c>Detector.decode_scrfd</c>): per stride 8, 16 and 32, two anchors at
/// each cell's corner, distances times the stride, the five points as offsets times the stride; NMS at 0.4; back to the frame's pixels.
/// </summary>
public sealed class ScrfdDecoderTests
{
    [Fact]
    public void A_face_is_decoded_into_the_frame_s_pixels_and_its_overlaps_are_dropped()
    {
        // A 32 px canvas: 4 x 4 cells at stride 8, 2 x 2 at 16, 1 at 32, two anchors each.
        float[] scores8 = new float[32], boxes8 = new float[32 * 4], points8 = new float[32 * 10];

        // Cell (x 1, y 2), anchor 0: its centre is (8, 16); distances of 1 stride each way make the box (0, 8)-(16, 24).
        int at = (((2 * 4) + 1) * 2) + 0;
        scores8[at] = 0.9f;
        boxes8.AsSpan(at * 4, 4).Fill(1f);
        for (int p = 0; p < 5; p++)
        {
            points8[(at * 10) + (2 * p)] = p * 0.25f;
            points8[(at * 10) + (2 * p) + 1] = 0.5f;
        }

        // Anchor 1 of the same cell, a little weaker: the same box, dropped by NMS. Another cell below the floor: not a face.
        scores8[at + 1] = 0.8f;
        boxes8.AsSpan((at + 1) * 4, 4).Fill(1f);
        scores8[0] = 0.3f;
        boxes8.AsSpan(0, 4).Fill(1f);

        ScrfdLevel[] levels =
        [
            new(8, scores8, boxes8, points8),
            new(16, new float[8], new float[32], new float[80]),
            new(32, new float[2], new float[8], new float[20]),
        ];

        // The canvas showed the region (100, 50) at half its size.
        IReadOnlyList<FaceBox> faces = ScrfdDecoder.Decode(levels, 32, 0.5f, new PixelRect(100, 50, 64, 64), 640, 480);

        FaceBox face = Assert.Single(faces);
        Assert.Equal(new PixelRect(100, 66, 32, 32), face.Rect);
        Assert.Equal(0.9, face.Score, 5);
        Assert.Equal(5, face.Landmarks.Count);
        Assert.Equal(new FacePoint(116f, 82f + 8f), face.Landmarks[0]);
        Assert.Equal(new FacePoint(116f + 8f, 90f), face.Landmarks[2]);
    }

    [Fact]
    public void A_box_past_the_frame_s_edge_is_clamped_to_the_frame()
    {
        // Cell (0, 0) of stride 8: its point is (0, 0), distances of 2 strides make the box (-16, -16)-(16, 16) on the canvas.
        float[] scores8 = new float[32], boxes8 = new float[32 * 4], points8 = new float[32 * 10];
        scores8[0] = 0.9f;
        boxes8.AsSpan(0, 4).Fill(2f);
        ScrfdLevel[] levels =
        [
            new(8, scores8, boxes8, points8),
            new(16, new float[8], new float[32], new float[80]),
            new(32, new float[2], new float[8], new float[20]),
        ];

        // The region starts at the frame's corner, so the box's top left half lies outside the frame.
        FaceBox face = Assert.Single(ScrfdDecoder.Decode(levels, 32, 1f, new PixelRect(0, 0, 32, 32), 20, 12));

        Assert.Equal(new PixelRect(0, 0, 16, 12), face.Rect);
    }

    [Fact]
    public void The_outputs_are_grouped_by_their_last_dimension_and_ordered_by_size_whatever_their_order()
    {
        // A 32 px canvas: stride 8 has 32 anchors, 16 has 8, 32 has 2. Each output is filled with a value naming it.
        (long[] Shape, float[] Values) Output(int anchors, int width, float mark) => ([anchors, width], Enumerable.Repeat(mark, anchors * width).ToArray());
        (long[] Shape, float[] Values)[] outputs =
        [
            Output(8, 10, 16.10f), Output(2, 1, 32.01f), Output(32, 4, 8.04f), Output(32, 1, 8.01f), Output(2, 10, 32.10f),
            Output(8, 1, 16.01f), Output(2, 4, 32.04f), Output(8, 4, 16.04f), Output(32, 10, 8.10f),
        ];

        IReadOnlyList<ScrfdLevel> levels = ScrfdDecoder.Levels(outputs);

        Assert.Equal([8, 16, 32], levels.Select(level => level.Stride));
        Assert.Equal([8.01f, 16.01f, 32.01f], levels.Select(level => level.Scores[0]));
        Assert.Equal([8.04f, 16.04f, 32.04f], levels.Select(level => level.Boxes[0]));
        Assert.Equal([8.10f, 16.10f, 32.10f], levels.Select(level => level.Points[0]));
    }

    [Fact]
    public void Outputs_that_are_not_scrfd_s_are_refused()
    {
        (long[] Shape, float[] Values)[] outputs = [([1, 7], new float[7])];

        Assert.Throws<InvalidOperationException>(() => ScrfdDecoder.Levels(outputs));
    }
}
