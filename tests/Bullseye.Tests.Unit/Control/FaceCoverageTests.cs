using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The face coverage measurement's arithmetic over a fixture set of person tracks: a track whose nearest box is cut at the bottom, a
/// second pass skipped because the first pass matched, and a head big enough on the picture that no read reached 80 px. Synthetic boxes only.
/// </summary>
public sealed class FaceCoverageTests
{
    private const string Gate = "gate";
    private const int MainHeight = 1080;
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static byte[] Path(params Box[] boxes) => PathCodec.WriteBoxes([.. boxes.Select((box, i) => (i * 500, box))]);

    // Walks towards the camera: its largest box is cut at the bottom; 0.6 of 1080 px tall, so a head of about 93 px. Read once, at 50 px,
    // and that read matched, so its second pass was skipped.
    private static readonly CoverageTrack CutAndSkipped = new(Gate,
        Path(new Box(0.4f, 0.3f, 0.6f, 0.6f), new Box(0.3f, 0.4f, 0.7f, 1f)),
        [new CoverageRead("j1", 50, 0.2, Settles: true)]);

    // Wholly inside: read far at 40 px (no match), then near at 90 px by its second pass.
    private static readonly CoverageTrack ReadNear = new(Gate,
        Path(new Box(0.45f, 0.3f, 0.55f, 0.5f), new Box(0.3f, 0.2f, 0.7f, 0.8f)),
        [new CoverageRead("j1", 40, 0.4, Settles: false), new CoverageRead("j2", 90, 0.6, Settles: false)]);

    // Small and far: never a face.
    private static readonly CoverageTrack Far = new(Gate, Path(new Box(0.45f, 0.4f, 0.5f, 0.6f)), []);

    // Read at 85 px and matched by its first pass: skipped, though nothing was lost.
    private static readonly CoverageTrack GoodFirst = new(Gate,
        Path(new Box(0.3f, 0.2f, 0.6f, 0.7f)),
        [new CoverageRead("j1", 85, 0.5, Settles: true)]);

    private static CoverageCamera Camera(int? height = MainHeight) =>
        Assert.Single(FaceCoverage.Of([CutAndSkipped, ReadNear, Far, GoodFirst], _ => height));

    [Fact]
    public void The_head_is_a_seventh_of_the_largest_box_in_main_frame_pixels()
    {
        Assert.Equal(1.0 / 7, FaceCoverage.HeadRatio);
        Assert.Equal(93, FaceCoverage.EstimatedHead(CutAndSkipped.BoxPath, MainHeight));
        Assert.Equal(31, FaceCoverage.EstimatedHead(Far.BoxPath, MainHeight));
        Assert.Null(FaceCoverage.EstimatedHead(Far.BoxPath, null));
        Assert.Null(FaceCoverage.EstimatedHead(null, MainHeight));
    }

    [Fact]
    public void A_track_whose_largest_box_touches_an_edge_never_had_its_nearest_moment_read()
    {
        Assert.True(FaceCoverage.NearestCut(CutAndSkipped.BoxPath));
        Assert.False(FaceCoverage.NearestCut(ReadNear.BoxPath));
        Assert.False(FaceCoverage.NearestCut(null));
        Assert.Equal(1, Camera().CutNearest);
    }

    [Fact]
    public void A_second_pass_is_skipped_when_the_first_pass_alone_settled_the_track()
    {
        Assert.True(FaceCoverage.SecondSkipped(CutAndSkipped.Reads));
        Assert.True(FaceCoverage.SecondSkipped(GoodFirst.Reads));
        Assert.False(FaceCoverage.SecondSkipped(ReadNear.Reads));
        Assert.False(FaceCoverage.SecondSkipped([]));
        Assert.False(FaceCoverage.SecondSkipped([new CoverageRead("j1", 50, 0.2, Settles: false)]));
        Assert.Equal(2, Camera().SecondSkipped);
    }

    [Fact]
    public void A_head_big_enough_on_the_picture_but_never_read_at_80_px_is_lost()
    {
        CoverageCamera camera = Camera();

        Assert.Equal(1, camera.LostNotRead);
        Assert.Equal(0, Camera(height: null).LostNotRead);
        Assert.Null(Camera(height: null).HeadMedian);
    }

    [Fact]
    public void Each_camera_counts_its_tracks_its_faces_and_the_spread_of_the_best_reads()
    {
        CoverageCamera camera = Camera();

        Assert.Equal(Gate, camera.CameraId);
        Assert.Equal(4, camera.Tracks);
        Assert.Equal(3, camera.WithFace);
        Assert.Equal(2, camera.Face80);

        // The best read of each track with a face: 50, 90 and 85 px; quality 0.2, 0.6 and 0.5.
        Assert.Equal(85, camera.Height.Median);
        Assert.Equal([0, 1, 2, 0], camera.Height.Buckets);
        Assert.Equal(0.5, camera.Quality.Median);
        Assert.Equal([1, 1, 1], camera.Quality.Buckets);

        // Heads of 93, 93, 31 and 77 px.
        Assert.Equal(85, camera.HeadMedian);
    }

    [Fact]
    public void Cameras_are_reported_apart()
    {
        IReadOnlyList<CoverageCamera> cameras = FaceCoverage.Of([CutAndSkipped, GoodFirst with { CameraId = "yard" }], _ => MainHeight);

        Assert.Equal(["gate", "yard"], cameras.Select(camera => camera.CameraId));
        Assert.All(cameras, camera => Assert.Equal(1, camera.Tracks));
    }

    [Fact]
    public void A_sample_takes_the_newest_track_of_each_camera_in_turn()
    {
        (string Id, string Camera)[] newestFirst = [("g1", "gate"), ("g2", "gate"), ("g3", "gate"), ("y1", "yard"), ("y2", "yard")];

        Assert.Equal(["g1", "y1", "g2"], FaceReread.Spread(newestFirst, track => track.Camera, 3).Select(track => track.Id));
        Assert.Equal(5, FaceReread.Spread(newestFirst, track => track.Camera, 50).Count);
    }

    [Fact]
    public void A_track_is_read_every_half_second_in_jobs_of_ten_moments()
    {
        IReadOnlyList<DateTimeOffset> moments = FaceReread.Moments(T0, T0.AddSeconds(3));

        Assert.Equal(7, moments.Count);
        Assert.Equal(T0, moments[0]);
        Assert.All(moments.Zip(moments.Skip(1)), pair => Assert.Equal(FaceReread.Step, pair.Second - pair.First));

        IReadOnlyList<DateTimeOffset> longTrack = FaceReread.Moments(T0, T0.AddMinutes(10));
        Assert.Equal(FaceReread.MostMoments, longTrack.Count);
        Assert.True(longTrack[^1] <= T0.AddMinutes(10));

        IReadOnlyList<IReadOnlyList<DateTimeOffset>> jobs = FaceReread.Jobs(FaceReread.Moments(T0, T0.AddSeconds(12)));
        Assert.Equal([10, 10, 5], jobs.Select(job => job.Count));
    }

    [Fact]
    public void The_dense_reread_s_best_face_is_set_beside_what_the_normal_passes_read()
    {
        var walker = new RereadTrack("o1", Gate, T0, T0.AddSeconds(10), NormalSizePx: 40, NormalQuality: 0.3);
        var known = new RereadTrack("o2", Gate, T0, T0.AddSeconds(4), NormalSizePx: 90, NormalQuality: 0.6);
        RereadFrame[] frames =
        [
            new(T0.AddSeconds(2), 60, 0.4, Cut: false, Native: true),
            new(T0.AddSeconds(9), 110, 0.7, Cut: true, Native: true),
        ];

        RereadCamera camera = Assert.Single(FaceReread.Of([(walker, frames, true), (known, [], true)]));

        Assert.Equal(2, camera.Tracks);
        Assert.Equal(2, camera.Settled);
        Assert.Equal(110, camera.BestHeightMedian);
        Assert.Equal(0.7, camera.BestQualityMedian);
        Assert.Equal(1, camera.Best80);
        Assert.Equal(65, camera.NormalHeightMedian);
        Assert.Equal(1, camera.Normal80);
        Assert.Equal(1, camera.Gained);
        Assert.Equal(0.9, camera.WhereMedian!.Value, 3);
        Assert.Equal(1, camera.BestCut);
        Assert.Equal(1, camera.Native);
    }
}
