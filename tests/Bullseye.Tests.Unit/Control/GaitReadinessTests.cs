using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// Whether a camera's person tracks hold enough walking for a gait model to read, and which tracks were in one picture together.
/// Synthetic boxes only, recorded every 200 ms (the detector's rate), a box 0.1 of the picture wide.
/// </summary>
public sealed class GaitReadinessTests
{
    private const string Gate = "gate";
    private const string Yard = "yard";
    private const int MainHeight = 1080;
    private const int Step = 200;
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    private static byte[] Path(IEnumerable<(int Ms, Box Box)> records) => PathCodec.WriteBoxes([.. records]);

    /// <summary>Walks left to right for the given time, 0.2 of the picture a second, its box 0.3 of the picture high.</summary>
    private static IEnumerable<(int Ms, Box Box)> Walk(int ms, float top = 0.3f, float height = 0.3f) =>
        Enumerable.Range(0, (ms / Step) + 1).Select(i => (i * Step, Walker(i * Step, top, height)));

    private static Box Walker(int ms, float top = 0.3f, float height = 0.3f)
    {
        float x = 0.2f + (ms / 5000f);
        return new Box(x, top, x + 0.1f, top + height);
    }

    private static PathTrack Track(string key, byte[]? path, string camera = Gate, int startMs = 0) =>
        new(key, camera, T0.AddMilliseconds(startMs), path);

    private static Func<string, (int Height, double? Fps)?> Stream(int height = MainHeight, double? fps = 15) => _ => (height, fps);

    [Fact]
    public void WalkingWholeAndAloneForTwoSecondsAt15FpsIsReady()
    {
        PathTrack walker = Track("w", Path(Walk(2000)));

        Assert.Equal(TimeSpan.FromSeconds(2), GaitReadiness.LongestStretch(walker, [walker], MainHeight, GaitReadiness.LeastHeightPx));
        ReadinessCamera camera = Assert.Single(GaitReadiness.Of([walker], Stream()));
        Assert.Equal(new ReadinessCamera(Gate, 1, 15, 1, 1, 2), camera);
    }

    [Fact]
    public void StandingStillIsNeverReady()
    {
        // Sways 0.0125 of the picture a second: an eighth of its width, under the quarter that counts as moving; its height stays.
        PathTrack still = Track("s", Path(Enumerable.Range(0, 21).Select(i =>
        {
            float x = 0.3f + (i * 0.0025f);
            return (i * Step, new Box(x, 0.3f, x + 0.1f, 0.6f));
        })));

        Assert.Equal(TimeSpan.Zero, GaitReadiness.LongestStretch(still, [still], MainHeight, GaitReadiness.LeastHeightPx));
        ReadinessCamera camera = Assert.Single(GaitReadiness.Of([still], Stream()));
        Assert.Equal(0, camera.Ready64);
        Assert.Null(camera.StretchMedianSeconds);
    }

    [Fact]
    public void WalkingOutAndBackIsReady()
    {
        // Two seconds out and two back: it ends where it started, yet walked all four seconds.
        PathTrack porch = Track("o", Path(Enumerable.Range(0, 21).Select(i =>
        {
            int ms = i * Step;
            return (ms, Walker(ms <= 2000 ? ms : 4000 - ms));
        })));

        Assert.Equal(TimeSpan.FromSeconds(4), GaitReadiness.LongestStretch(porch, [porch], MainHeight, GaitReadiness.LeastHeightPx));
        Assert.Equal(1, Assert.Single(GaitReadiness.Of([porch], Stream())).Ready64);
    }

    [Fact]
    public void WalkingThenStandingCountsOnlyTheWalk()
    {
        // Three seconds of walking, then twenty standing where it stopped.
        PathTrack stops = Track("t", Path(Enumerable.Range(0, 116).Select(i =>
        {
            int ms = i * Step;
            return (ms, Walker(Math.Min(ms, 3000)));
        })));

        TimeSpan stretch = GaitReadiness.LongestStretch(stops, [stops], MainHeight, GaitReadiness.LeastHeightPx);
        Assert.InRange(stretch, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void WalkingStraightAtTheCameraIsMoving()
    {
        // The centre stays put while the box grows from 0.2 to 0.6 of the picture high over four seconds.
        PathTrack nearing = Track("a", Path(Enumerable.Range(0, 21).Select(i =>
        {
            float height = 0.2f + (i * 0.02f);
            return (i * Step, new Box(0.45f, 0.5f - (height / 2), 0.55f, 0.5f + (height / 2)));
        })));

        Assert.Equal(TimeSpan.FromSeconds(4), GaitReadiness.LongestStretch(nearing, [nearing], MainHeight, GaitReadiness.LeastHeightPx));
    }

    [Fact]
    public void AGapOfASecondEndsTheStretch()
    {
        // Walks three seconds; the records from 1.0 s to 1.6 s are missing: a 1 s gap, leaving 0.8 s and 1.2 s.
        PathTrack gapped = Track("g", Path(Walk(3000).Where(record => record.Ms is < 1000 or > 1600)));
        // The same walk missing 1.0 s to 1.4 s: a gap of 0.8 s, which does not end it.
        PathTrack brief = Track("b", Path(Walk(3000).Where(record => record.Ms is < 1000 or > 1400)));

        Assert.Equal(TimeSpan.FromMilliseconds(1200), GaitReadiness.LongestStretch(gapped, [gapped], MainHeight, GaitReadiness.LeastHeightPx));
        Assert.Equal(TimeSpan.FromSeconds(3), GaitReadiness.LongestStretch(brief, [brief], MainHeight, GaitReadiness.LeastHeightPx));
    }

    [Fact]
    public void CutAtTheEdgeBreaksTheStretch()
    {
        // Three seconds of walking, but at 1.4 s the box reaches the top of the picture: 1.2 s and 1.4 s are left, 18 and 21 frames.
        PathTrack cut = Track("c", Path(Walk(3000).Select(record => record.Ms == 1400 ? (record.Ms, record.Box with { Y1 = 0f }) : record)));

        Assert.Equal(TimeSpan.FromMilliseconds(1400), GaitReadiness.LongestStretch(cut, [cut], MainHeight, GaitReadiness.LeastHeightPx));
        Assert.Equal(0, Assert.Single(GaitReadiness.Of([cut], Stream())).Ready64);
    }

    [Fact]
    public void AnOverlappingPersonBreaksTheStretch()
    {
        // Another person stands where the walker is at 1.4 s: the walker's records from 1.2 s to 1.6 s overlap them above 0.3, leaving 1 s and 1.2 s.
        PathTrack walker = Track("w", Path(Walk(3000)));
        PathTrack stander = Track("p", Path([(0, Walker(1400))]), startMs: 1400);
        PathTrack elsewhere = Track("e", Path([(0, Walker(1400))]), Yard, startMs: 1400);

        Assert.Equal(TimeSpan.FromMilliseconds(1200), GaitReadiness.LongestStretch(walker, [walker, stander], MainHeight, GaitReadiness.LeastHeightPx));
        Assert.Equal(TimeSpan.FromSeconds(3), GaitReadiness.LongestStretch(walker, [walker], MainHeight, GaitReadiness.LeastHeightPx));
        IReadOnlyList<ReadinessCamera> cameras = GaitReadiness.Of([walker, stander, elsewhere], Stream());
        Assert.Equal(0, cameras.Single(camera => camera.CameraId == Gate).Ready64);
    }

    [Fact]
    public void HeightIsCountedTwice()
    {
        // 0.1 of a 1000 px picture: 100 px high, over the 64 px floor and under the comfortable 128.
        PathTrack small = Track("h", Path(Walk(2000, top: 0.4f, height: 0.1f)));

        ReadinessCamera camera = Assert.Single(GaitReadiness.Of([small], Stream(height: 1000)));
        Assert.Equal(1, camera.Ready64);
        Assert.Equal(0, camera.Ready128);
    }

    [Fact]
    public void UnknownFrameRateGivesNullNotZero()
    {
        PathTrack walker = Track("w", Path(Walk(2000)));

        ReadinessCamera noFps = Assert.Single(GaitReadiness.Of([walker], Stream(fps: null)));
        Assert.Equal(new ReadinessCamera(Gate, 1, null, null, null, 2), noFps);
        ReadinessCamera unknown = Assert.Single(GaitReadiness.Of([walker], _ => null));
        Assert.Equal(new ReadinessCamera(Gate, 1, null, null, null, null), unknown);
    }

    [Fact]
    public void OnePicturePairsAreTracksSeenAtOneMomentOnOneCamera()
    {
        // k2 and k1 walk on the gate together; y walks in the yard at the same time; late comes to the gate a minute after.
        PathTrack k2 = Track("k2", Path(Walk(2000)));
        PathTrack k1 = Track("k1", Path(Walk(1000)), startMs: 1500);
        PathTrack yard = Track("y", Path(Walk(2000)), Yard);
        PathTrack late = Track("late", Path(Walk(2000)), startMs: 60_000);
        // Its only record falls 600 ms after k1's last: further than the spacing.
        PathTrack after = Track("after", Path([(0, Walker(0))]), startMs: 3100);

        Assert.Equal([("k1", "k2")], GaitReadiness.OnePicture([k2, k1, yard, late, after]));
    }

    [Fact]
    public void AnEmptyOrUnknownPathIsNotReadyAndPairsWithNobody()
    {
        PathTrack walker = Track("w", Path(Walk(2000)));
        PathTrack none = Track("n", null);
        PathTrack unknown = Track("u", [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        PathTrack empty = Track("e", []);

        Assert.Equal(TimeSpan.Zero, GaitReadiness.LongestStretch(none, [walker, none], MainHeight, GaitReadiness.LeastHeightPx));
        Assert.Equal(TimeSpan.Zero, GaitReadiness.LongestStretch(unknown, [walker, unknown], MainHeight, GaitReadiness.LeastHeightPx));
        ReadinessCamera camera = Assert.Single(GaitReadiness.Of([walker, none, unknown, empty], Stream()));
        Assert.Equal(new ReadinessCamera(Gate, 4, 15, 1, 1, 2), camera);
        Assert.Empty(GaitReadiness.OnePicture([walker, none, unknown, empty]));
    }
}
