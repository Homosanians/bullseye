using System.Text.Json.Nodes;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The ranked search's floor, read from what the same query scored: what is answered, per owner kind, and that a filter only narrows it.
/// </summary>
public sealed class SmartSearchRelativeFloorTests
{
    private const string Object = "object", Scene = "scene";
    private static readonly ScoreBand Band = new(0.137, 0.153);
    private static readonly FloorScores Floors = new(0.095, 0.106, 0.09975, 0.03, 0.04);
    private static readonly DateTimeOffset At = new(2026, 11, 18, 7, 0, 0, TimeSpan.Zero);

    private static RankedOwner Owner(string id, double score, string kind = Object) => new(kind, id, "gate", (float)score, At);

    private static RankedOwner[] Ranked(params double[] scores) =>
        [.. scores.OrderDescending().Select((score, n) => Owner($"o{n:000}", score))];

    private static float[] Even(int count, double from, double to) =>
        [.. Enumerable.Range(0, count).Select(n => (float)(from + ((to - from) * n / (count - 1))))];

    private static KindAnswer Answer(float[] scores, params RankedOwner[] ranked) =>
        new(Object, ScoreSpread.Of(scores), ranked, [.. ranked.Take(RelativeFloor.BestFew)]);

    private static float[] Scores(IEnumerable<RankedOwner> owners) => [.. owners.Select(owner => owner.Score)];

    [Fact]
    public void The_spread_is_the_median_and_the_scaled_median_deviation_and_outliers_do_not_move_it()
    {
        ScoreSpread plain = ScoreSpread.Of([1f, 2f, 3f, 4f, 5f]);
        ScoreSpread outlier = ScoreSpread.Of([1f, 2f, 3f, 4f, 500f]);

        Assert.Equal(5, plain.Count);
        Assert.Equal(3, plain.Median, 6);
        Assert.Equal(1.4826, plain.Deviation, 4);
        Assert.Equal(plain.Median, outlier.Median, 6);
        Assert.Equal(plain.Deviation, outlier.Deviation, 4);
        Assert.Equal(0.4, plain.ShareFrom(4), 6);
        Assert.Equal(0, ScoreSpread.Of([]).Count);
        Assert.Equal(0, ScoreSpread.Of([]).ShareFrom(0));
    }

    [Fact]
    public void What_rises_above_the_querys_usual_score_is_kept_though_it_is_below_good()
    {
        KindAnswer answer = Answer(Even(200, 0.03, 0.07), Ranked(0.130, 0.120, 0.110, 0.100, 0.098, 0.097, 0.06, 0.05));

        Assert.Equal([0.130f, 0.120f, 0.110f, 0.100f, 0.098f, 0.097f], Scores(RelativeFloor.Keep(answer, Band, Floors, classes: true)));
    }

    [Fact]
    public void A_best_that_is_only_plausible_answers_no_more_than_the_best_few()
    {
        // A thing never filmed: its best is an outlier of a tight crowd, and little more.
        KindAnswer answer = Answer(Even(200, 0.02, 0.022), Ranked(0.104, 0.102, 0.10, 0.099, 0.09));

        Assert.Equal([0.104f, 0.102f], Scores(RelativeFloor.Keep(answer, Band, Floors, classes: true)));
    }

    [Fact]
    public void Below_the_floor_only_the_best_few_plausible_stay()
    {
        KindAnswer answer = Answer(Even(200, 0, 0.199), Ranked(0.13, 0.12, 0.11, 0.105, 0.10));

        Assert.Equal(RelativeFloor.BestFew, RelativeFloor.Keep(answer, Band, Floors, classes: false).Count);
    }

    [Fact]
    public void What_is_good_is_always_kept_even_inside_the_crowd()
    {
        KindAnswer answer = Answer(Even(200, 0.14, 0.339), Ranked(0.16, 0.15, 0.145, 0.14, 0.138));

        Assert.Equal(5, RelativeFloor.Keep(answer, Band, Floors, classes: true).Count);
    }

    [Fact]
    public void Nothing_below_plausible_is_answered_however_far_it_stands_from_the_crowd()
    {
        Assert.Empty(RelativeFloor.Keep(Answer(Even(200, 0.02, 0.022), Ranked(0.09, 0.08, 0.07)), Band, Floors, classes: true));
    }

    [Fact]
    public void A_broad_query_answers_its_class_down_to_the_margin_though_that_is_under_plausible()
    {
        // "person": a class is much of what was seen, so the median and the deviation describe it.
        float[] crowd = [.. Even(150, 0.07, 0.11), .. Even(50, 0.02, 0.05)];
        RankedOwner[] ranked = Ranked(0.11, 0.10, 0.09, 0.08, 0.071, 0.069, 0.05);

        Assert.Equal([0.11f, 0.10f, 0.09f, 0.08f, 0.071f], Scores(RelativeFloor.Keep(Answer(crowd, ranked), Band, Floors, classes: true)));
    }

    [Fact]
    public void A_broad_query_with_a_high_best_reaches_only_the_margin_under_it()
    {
        float[] crowd = [.. Even(150, 0.11, 0.135), .. Even(50, 0.02, 0.05)];
        RankedOwner[] ranked = Ranked(0.135, 0.12, 0.096, 0.094);

        Assert.Equal([0.135f, 0.12f, 0.096f], Scores(RelativeFloor.Keep(Answer(crowd, ranked), Band, Floors, classes: true)));
    }

    [Fact]
    public void One_outlier_over_a_crowd_of_poor_scores_is_no_class()
    {
        // The review's probe: one owner at 0.100, the rest around 0.066, nothing matching.
        float[] crowd = [0.100f, .. Even(1999, 0.060, 0.072)];
        RankedOwner[] ranked = [Owner("outlier", 0.100), .. Enumerable.Range(0, 200).Select(n => Owner($"o{n:000}", 0.072 - (n * 0.00001)))];

        Assert.Equal(["outlier"], RelativeFloor.Keep(Answer(crowd, ranked), Band, Floors, classes: true).Select(owner => owner.OwnerId));
    }

    [Fact]
    public void A_crowd_near_the_best_that_is_not_plausible_is_no_class()
    {
        // Within the band of the best, yet only 1% of the owners are plausible.
        float[] crowd = [.. Even(2, 0.096, 0.10), .. Even(198, 0.075, 0.094)];

        Assert.Equal([0.10f, 0.099f], Scores(RelativeFloor.Keep(Answer(crowd, Ranked(0.10, 0.099, 0.096)), Band, Floors, classes: true)));
    }

    [Fact]
    public void A_scene_is_of_no_class_so_a_crowd_of_scenes_does_not_make_a_query_broad()
    {
        float[] crowd = [.. Even(150, 0.07, 0.11), .. Even(50, 0.02, 0.05)];

        Assert.DoesNotContain(0.08f, Scores(RelativeFloor.Keep(Answer(crowd, Ranked(0.11, 0.10, 0.08)), Band, Floors, classes: false)));
    }

    [Fact]
    public void A_few_outliers_do_not_make_a_query_broad()
    {
        float[] crowd = [.. Even(190, 0.02, 0.05), .. Even(10, 0.09, 0.11)];

        Assert.DoesNotContain(0.08f, Scores(RelativeFloor.Keep(Answer(crowd, Ranked(0.11, 0.10, 0.08)), Band, Floors, classes: true)));
    }

    [Fact]
    public void A_crowd_near_a_best_under_the_broad_score_is_no_class()
    {
        // Gibberish reads alike against everything: a crowd, and a low best.
        float[] crowd = Even(200, 0.05, 0.09);

        Assert.Empty(RelativeFloor.Keep(Answer(crowd, Ranked(0.094, 0.09, 0.08)), Band, Floors, classes: true));
    }

    [Fact]
    public void A_flat_distribution_does_not_make_every_hair_above_it_a_match()
    {
        RankedOwner[] ranked = [.. Enumerable.Range(0, 10).Select(n => Owner($"o{n}", 0.1001 - (n * 0.00001)))];

        Assert.True(RelativeFloor.Keep(Answer([.. Enumerable.Repeat(0.02f, 200)], ranked), Band, Floors, classes: false).Count == RelativeFloor.BestFew);
    }

    [Fact]
    public void A_small_scope_has_no_distribution_to_read_so_plausible_is_enough()
    {
        KindAnswer answer = Answer([0.13f, 0.12f, 0.11f, 0.10f, 0.05f], Ranked(0.13, 0.12, 0.11, 0.10, 0.05));

        Assert.Equal(4, RelativeFloor.Keep(answer, Band, Floors, classes: true).Count);
    }

    [Fact]
    public void An_empty_scope_answers_nothing()
    {
        Assert.Empty(RelativeFloor.Keep(new KindAnswer(Object, ScoreSpread.Of([]), [], []), Band, Floors, classes: true));
    }

    [Fact]
    public void A_filter_only_narrows_the_best_few_are_of_the_whole_scope()
    {
        var ranking = new ScopedRanking(10, (_, id) => id.StartsWith("kept", StringComparison.Ordinal));
        foreach ((string id, float score) in Enumerable.Range(0, 200).Select(n => ($"crowd{n}", n * 0.0001f)))
        {
            ranking.Offer(Object, id, "gate", score, 1);
        }

        ranking.Offer(Object, "barred-a", "gate", 0.104f, 1);
        ranking.Offer(Object, "barred-b", "gate", 0.103f, 1);
        ranking.Offer(Object, "kept-a", "gate", 0.102f, 1);
        var answer = new KindAnswer(Object, ranking.Spread(Object), ranking.Best(Object), ranking.Top(Object));

        // Unfiltered, kept-a is third: not among the best few. A filter that bars the two above it does not promote it.
        Assert.Equal(["kept-a"], answer.Best.Select(owner => owner.OwnerId));
        Assert.Empty(RelativeFloor.Keep(answer, Band, Floors, classes: true));
    }

    [Fact]
    public void The_scores_are_the_models_own_below_its_lowest_good()
    {
        ScoreBands siglip = ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.137, "strong": 0.153 }, "ru": { "good": 0.114, "strong": 0.133 } }"""))!;
        ScoreBands other = ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.285, "strong": 0.296 } }"""))!;

        Assert.Equal(0.095, RelativeFloor.Scores(siglip).Plausible, 6);
        Assert.Equal(0.09975, RelativeFloor.Scores(siglip).BroadBest, 6);
        Assert.Equal(0.1059, RelativeFloor.Scores(siglip).Confident, 4);
        Assert.Equal(0.1 * 0.114 * 2.6, RelativeFloor.Scores(siglip).BroadBand, 6);
        Assert.Equal(0.285 * 0.35, RelativeFloor.Scores(other).BroadMargin, 6);
        Assert.Equal(0.2375, RelativeFloor.Scores(other).Plausible, 6);
    }

    [Fact]
    public void A_score_under_good_reads_possible_for_a_ranked_result_and_conditions_still_pass_nothing()
    {
        Assert.Equal(StrengthWords.Possible, StrengthWords.OfRanked(0.12, Band));
        Assert.Equal(StrengthWords.Good, StrengthWords.OfRanked(0.14, Band));
        Assert.Equal(StrengthWords.Strong, StrengthWords.OfRanked(0.16, Band));
        Assert.Null(StrengthWords.Of(0.12, Band));
        Assert.Null(StrengthWords.Least(StrengthWords.Possible, Band));
    }

    [Fact]
    public void Surer_words_come_first_and_within_a_word_the_score_alone_decides()
    {
        RankedOwner[] objects = [Owner("o1", 0.16), Owner("o2", 0.13), Owner("o3", 0.12), Owner("o4", 0.11)];
        RankedOwner[] scenes = [Owner("s1", 0.14, Scene), Owner("s2", 0.125, Scene), Owner("s3", 0.122, Scene)];

        IReadOnlyList<WordedOwner> merged = RelativeFloor.Merge([objects, scenes], Band);

        Assert.Equal(["o1", "s1", "o2", "s2", "s3", "o3", "o4"], merged.Select(one => one.Owner.OwnerId));
        Assert.Equal([StrengthWords.Strong, StrengthWords.Good], merged.Take(2).Select(one => one.Word));
        Assert.All(merged.Skip(2), one => Assert.Equal(StrengthWords.Possible, one.Word));
    }

    [Fact]
    public void The_scoped_ranking_keeps_each_kinds_best_and_sees_every_owner_by_its_best_row()
    {
        var ranking = new ScopedRanking(2, (_, id) => id != "barred");
        ranking.Offer(Object, "a", "gate", 0.1f, 1);
        ranking.Offer(Object, "a", "gate", 0.5f, 2);
        ranking.Offer(Object, "b", "gate", 0.4f, 1);
        ranking.Offer(Object, "c", "gate", 0.3f, 1);
        ranking.Offer(Object, "barred", "gate", 0.9f, 1);
        ranking.Offer(Scene, "s", "gate", 0.2f, 1);

        Assert.Equal(["a", "b"], ranking.Best(Object).Select(owner => owner.OwnerId));
        Assert.Equal(["barred", "a"], ranking.Top(Object).Select(owner => owner.OwnerId));
        Assert.Equal(["s"], ranking.Best(Scene).Select(owner => owner.OwnerId));
        Assert.Equal(4, ranking.Spread(Object).Count);
        Assert.Equal(0.45, ranking.Spread(Object).Median, 5);
        Assert.Equal(0, ranking.Spread("other").Count);
    }

    [Fact]
    public void A_scope_of_a_quarter_million_owners_is_sampled_within_the_bound_and_keeps_its_figures()
    {
        const int Owners = 250_000;
        var random = new Random(7);
        (string Id, float Score)[] rows =
        [
            .. Enumerable.Range(0, Owners).Select(n =>
            {
                // A normal's scores around 0.05, sigma 0.02, for ids that begin alike as global ids do.
                double normal = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                return ($"01KABCDEFGH{n:D15}", (float)(0.05 + (0.02 * normal)));
            }),
        ];
        var ranking = new ScopedRanking(10);
        foreach ((string id, float score) in rows)
        {
            ranking.Offer(Object, id, "gate", score, 1);
        }

        ScoreSpread spread = ranking.Spread(Object);

        Assert.InRange(ranking.Sampled(Object), (ScopedRanking.SampleSize / 2) - 200, ScopedRanking.SampleSize);
        Assert.InRange(spread.Count, Owners * 0.9, Owners * 1.1);
        Assert.InRange(spread.Median, 0.049, 0.051);
        Assert.InRange(spread.Deviation, 0.019, 0.021);
        Assert.InRange(spread.ShareFrom(0.05 + 0.02), 0.14, 0.18);

        // The same owners in another order are the same sample.
        var shuffled = new ScopedRanking(10);
        foreach ((string id, float score) in rows.Reverse())
        {
            shuffled.Offer(Object, id, "gate", score, 1);
        }

        Assert.Equal(spread.Median, shuffled.Spread(Object).Median);
        Assert.Equal(spread.Count, shuffled.Spread(Object).Count);
    }
}
