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
        IReadOnlyList<FaceBox> faces = ScrfdDecoder.Decode(levels, 32, 0.5f, new PixelRect(100, 50, 64, 64));

        FaceBox face = Assert.Single(faces);
        Assert.Equal(new PixelRect(100, 66, 32, 32), face.Rect);
        Assert.Equal(0.9, face.Score, 5);
        Assert.Equal(5, face.Landmarks.Count);
        Assert.Equal(new FacePoint(116f, 82f + 8f), face.Landmarks[0]);
        Assert.Equal(new FacePoint(116f + 8f, 90f), face.Landmarks[2]);
    }
}
