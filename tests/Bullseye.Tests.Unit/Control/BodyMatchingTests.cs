using System.Text.Json;
using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The body matching measurement's arithmetic: pair scores, the buckets of camera and time, the cap per person, camera and day, the
/// thresholds the false pairs set and the shares of true pairs they accept. Synthetic unit vectors only.
/// </summary>
public sealed class BodyMatchingTests
{
    private const string Gate = "gate";
    private const string Yard = "yard";
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    /// <summary>The unit vector along axis <paramref name="axis"/> of 64.</summary>
    private static float[] E(int axis)
    {
        var vector = new float[64];
        vector[axis] = 1f;
        return vector;
    }

    /// <summary>The unit vector <paramref name="x"/> along axis <paramref name="a"/> and the rest along axis <paramref name="b"/>.</summary>
    private static float[] Mix(int a, double x, int b)
    {
        var vector = new float[64];
        vector[a] = (float)x;
        vector[b] = (float)Math.Sqrt(1 - (x * x));
        return vector;
    }

    private static MatchTrack Track(string key, string? person, string camera, DateTimeOffset start, params float[][] vectors) =>
        new(key, camera, start, start.AddSeconds(30), person, vectors);

    private static MatchPair False(double score, int i) =>
        new(Track($"f{i}a", null, Gate, T0, E(0)), Track($"f{i}b", null, Yard, T0, Mix(0, score, 1)), false);

    /// <summary>200 false pairs scoring 0.000 to 0.995 in steps of 0.005.</summary>
    private static MatchPair[] Ladder() => [.. Enumerable.Range(0, 200).Select(i => False(i * 0.005, i))];

    /// <summary><paramref name="persons"/> persons, each with two tracks at the gate the same morning: one true pair each.</summary>
    private static MatchTrack[] TwoEach(int persons) =>
    [
        .. Enumerable.Range(0, persons).SelectMany(p => new[]
        {
            Track($"p{p}a", $"person{p}", Gate, T0.AddMinutes(p * 2), E(p)),
            Track($"p{p}b", $"person{p}", Gate, T0.AddMinutes((p * 2) + 1), E(p)),
        }),
    ];

    private static BucketResult Bucket(ArmResult result, MatchBucket bucket) =>
        Assert.Single(result.Buckets, each => each.Bucket == bucket.ToString());

    [Fact]
    public void BestIsTheLargestCosineOverCropPairs()
    {
        Assert.Equal(1.0, BodyMatching.Best([E(0), E(1)], [E(1)])!.Value, 6);
        Assert.Equal(0.6, BodyMatching.Best([E(0)], [Mix(0, 0.6, 1), Mix(0, 0.2, 2)])!.Value, 6);
        Assert.Null(BodyMatching.Best([], [E(1)]));
        Assert.Null(BodyMatching.Best([E(1)], []));
    }

    [Fact]
    public void VectorsOfTwoLengthsAreNeverScored()
    {
        Assert.Throws<ArgumentException>(() => BodyMatching.Best([E(0)], [new float[32]]));
        Assert.Throws<ArgumentException>(() => BodyMatching.Top3([new float[32]], [E(0)]));
    }

    [Fact]
    public void Top3IsTheMeanOfTheThreeLargestOrTheBest()
    {
        float[][] four = [Mix(0, 1.0, 1), Mix(0, 0.8, 1), Mix(0, 0.6, 1), Mix(0, 0.1, 1)];
        Assert.Equal(0.8, BodyMatching.Top3([E(0)], four)!.Value, 6);
        Assert.Equal(1.0, BodyMatching.Top3([E(0)], [Mix(0, 1.0, 1), Mix(0, 0.1, 1)])!.Value, 6);
        Assert.Equal(1.0, BodyMatching.Top3([E(0)], [Mix(0, 1.0, 1), Mix(0, 0.1, 1), Mix(0, 0.1, 2)])!.Value, 6);
        Assert.Null(BodyMatching.Top3([], [E(0)]));
    }

    [Fact]
    public void BucketsFollowCameraAndTime()
    {
        // Ends as it starts, so days apart count from T0 whole.
        MatchTrack a = Track("a", "x", Gate, T0) with { End = T0 };

        Assert.Equal(MatchBucket.SameCameraSameDay, BodyMatching.BucketOf(a, Track("b", "x", Gate, T0.AddHours(2))));
        Assert.Equal(MatchBucket.OtherCameraWithinHour, BodyMatching.BucketOf(a, Track("b", "x", Yard, T0.AddMinutes(30))));
        Assert.Equal(MatchBucket.OtherCameraSameDay, BodyMatching.BucketOf(a, Track("b", "x", Yard, T0.AddHours(5))));
        Assert.Equal(MatchBucket.Days1To7, BodyMatching.BucketOf(a, Track("b", "x", Gate, T0.AddDays(3))));
        Assert.Equal(MatchBucket.Days8To30, BodyMatching.BucketOf(a, Track("b", "x", Yard, T0.AddDays(20))));
        Assert.Null(BodyMatching.BucketOf(a, Track("b", "x", Gate, T0.AddDays(31))));

        // Either order gives the same bucket; the same key is no pair.
        Assert.Equal(MatchBucket.OtherCameraWithinHour, BodyMatching.BucketOf(Track("b", "x", Yard, T0.AddMinutes(30)), a));
        Assert.Null(BodyMatching.BucketOf(a, a with { CameraId = Yard }));
    }

    [Fact]
    public void CappedKeepsThreePerPersonCameraDayEarliestFirst()
    {
        int[] shuffled = [4, 1, 3, 0, 2];
        MatchTrack[] five = [.. shuffled.Select(i => Track($"t{i}", "x", Gate, T0.AddMinutes(i * 10)))];
        MatchTrack[] other = [Track("y", "x", Yard, T0), Track("z", "z", Gate, T0), Track("n", "x", Gate, T0.AddDays(1))];

        IReadOnlyList<MatchTrack> capped = BodyMatching.Capped([.. five, .. other]);

        Assert.Equal(["n", "t0", "t1", "t2", "y", "z"], capped.Select(track => track.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PairsAreUnorderedAndCountedOnce()
    {
        MatchTrack[] three = [.. Enumerable.Range(0, 3).Select(i => Track($"t{i}", "x", Gate, T0.AddMinutes(i * 10), E(0)))];

        ArmResult result = BodyMatching.Of("arm", three, []);

        BucketResult same = Bucket(result, MatchBucket.SameCameraSameDay);
        Assert.Equal(3, same.Best.Pairs);
        Assert.Equal(3, same.Best.Scored);
        Assert.Equal(3, same.Top3.Pairs);
        Assert.All(result.Buckets.Where(each => each != same), each => Assert.Equal(0, each.Best.Pairs));
    }

    [Fact]
    public void ThresholdAt1LetsAtMostOnePercentOfFalsePairsThrough()
    {
        ArmResult result = BodyMatching.Of("arm", [], Ladder());

        Assert.Equal(0.990, result.ThresholdAt1!.Value, 4);
        Assert.Equal(0.950, result.ThresholdAt5!.Value, 4);
        Assert.Equal(200, result.OnePicture.Pairs);
        Assert.Equal(200, result.OnePicture.Scored);
        Assert.Equal(0.495, result.OnePicture.P50!.Value, 4);
        Assert.Equal(0.985, result.OnePicture.P99!.Value, 4);
    }

    [Fact]
    public void BucketUnderTwentyPairsReportsNoShare()
    {
        BucketResult under = Bucket(BodyMatching.Of("arm", TwoEach(19), Ladder()), MatchBucket.SameCameraSameDay);
        BucketResult enough = Bucket(BodyMatching.Of("arm", TwoEach(20), Ladder()), MatchBucket.SameCameraSameDay);

        Assert.Equal(19, under.Best.Pairs);
        Assert.Null(under.AcceptedAt1);
        Assert.Null(under.AcceptedAt5);
        Assert.Equal(20, enough.Best.Pairs);
        Assert.Equal(1.0, enough.AcceptedAt1);
        Assert.Equal(1.0, enough.AcceptedAt5);
    }

    [Fact]
    public void UnscoredPairsAreCountedApart()
    {
        MatchTrack[] truth = [Track("a", "x", Gate, T0, E(0)), Track("b", "x", Gate, T0.AddMinutes(5), E(0)), Track("c", "x", Gate, T0.AddMinutes(9))];

        BucketResult same = Bucket(BodyMatching.Of("arm", truth, []), MatchBucket.SameCameraSameDay);

        Assert.Equal(3, same.Best.Pairs);
        Assert.Equal(1, same.Best.Scored);
        Assert.Null(same.Best.P50);   // one scored pair is under the spread's floor
    }

    [Fact]
    public void ASpreadOfFewerThanFiveScoredPairsHasNoPercentiles()
    {
        ArmResult four = BodyMatching.Of("arm", TwoEach(4), [.. Enumerable.Range(0, 4).Select(i => False(0.5, i))]);
        ArmResult five = BodyMatching.Of("arm", TwoEach(5), [.. Enumerable.Range(0, 5).Select(i => False(0.5, i))]);

        Assert.Equal(5, BodyMatching.LeastScoredForSpread);
        Assert.Equal(new ScoreSpread(4, 4, null, null, null, null), four.OnePicture);
        Assert.Equal(new ScoreSpread(4, 4, null, null, null, null), Bucket(four, MatchBucket.SameCameraSameDay).Best);
        Assert.Equal(new ScoreSpread(4, 4, null, null, null, null), Bucket(four, MatchBucket.SameCameraSameDay).Top3);
        Assert.Equal(0.5, five.OnePicture.P50!.Value, 4);
        Assert.Equal(1.0, Bucket(five, MatchBucket.SameCameraSameDay).Best.P10!.Value, 6);
        Assert.Equal(1.0, Bucket(five, MatchBucket.SameCameraSameDay).Top3.P99!.Value, 6);
    }

    [Fact]
    public void RightFirstCountsTheBestAnswerBeingTheSamePerson()
    {
        // Persons 0 to 7 have both tracks along their own axis: right. Person 8's first track is nearer person 9's first than its own
        // second; person 9's first is nearer person 8's first than anything of its own: two of the twenty queries go wrong.
        MatchTrack[] truth =
        [
            .. TwoEach(8),
            Track("p8a", "person8", Gate, T0.AddMinutes(30), E(8)),
            Track("p8b", "person8", Gate, T0.AddMinutes(31), Mix(8, 0.6, 30)),
            Track("p9a", "person9", Gate, T0.AddMinutes(32), Mix(8, 0.9, 31)),
            Track("p9b", "person9", Gate, T0.AddMinutes(33), Mix(9, 0.866, 31)),

            // Alone in the bucket: a candidate for the others, never a query. Its other-camera track starts another bucket.
            Track("p10a", "person10", Gate, T0.AddMinutes(34), E(40)),
            Track("p10b", "person10", Yard, T0.AddHours(6), E(40)),
        ];

        ArmResult result = BodyMatching.Of("arm", truth, []);

        Assert.Equal(0.9, Bucket(result, MatchBucket.SameCameraSameDay).RightFirst!.Value, 6);
        Assert.Null(Bucket(result, MatchBucket.OtherCameraSameDay).RightFirst);
    }

    [Fact]
    public void NoTruthGivesEmptyBucketsNotAFailure()
    {
        ArmResult result = BodyMatching.Of("arm", [], []);

        Assert.Equal("arm", result.Arm);
        Assert.Equal(Enum.GetNames<MatchBucket>(), result.Buckets.Select(each => each.Bucket));
        Assert.All(result.Buckets, each =>
        {
            Assert.Equal(0, each.Best.Pairs);
            Assert.Equal(0, each.Top3.Pairs);
            Assert.Null(each.Best.P50);
            Assert.Null(each.AcceptedAt1);
            Assert.Null(each.AcceptedAt5);
            Assert.Null(each.RightFirst);
        });
        Assert.Null(result.ThresholdAt1);
        Assert.Null(result.ThresholdAt5);
        Assert.Equal(new ScoreSpread(0, 0, null, null, null, null), result.NamedApart);
        Assert.Equal(new ScoreSpread(0, 0, null, null, null, null), result.OnePicture);
    }

    [Fact]
    public void CrossPersonPairsAreSampledToTwentyThousandWithTheFullCountReported()
    {
        // 201 persons of one track each: 20 100 pairs of two persons.
        MatchTrack[] truth = [.. Enumerable.Range(0, 201).Select(p => Track($"t{p}", $"person{p}", Gate, T0.AddMinutes(p), E(p % 64)))];

        ArmResult first = BodyMatching.Of("arm", truth, []);
        ArmResult again = BodyMatching.Of("arm", truth, []);

        Assert.Equal(20_100, first.NamedApart.Pairs);
        Assert.Equal(BodyMatching.MostFalsePairs, first.NamedApart.Scored);
        Assert.Equal(first.NamedApart, again.NamedApart);
        Assert.Equal(first.ThresholdAt1, again.ThresholdAt1);
    }

    [Fact]
    public void ResultHoldsNoKeyOrPerson()
    {
        MatchTrack[] truth =
        [
            Track("key-secret-1", "person-secret-a", Gate, T0, E(0)),
            Track("key-secret-2", "person-secret-a", Yard, T0.AddMinutes(20), E(0)),
            Track("key-secret-3", "person-secret-b", Gate, T0.AddDays(2), E(1)),
        ];

        string json = JsonSerializer.Serialize(BodyMatching.Of("arm", truth, [False(0.5, 0)]));

        Assert.DoesNotContain("secret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("f0a", json, StringComparison.Ordinal);
    }
}
