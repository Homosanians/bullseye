using System.Text.Json.Nodes;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The ranked search's floor: a result stands out from its own query's scores, or it is at least good; what is below the model's plausible
/// score is never answered. Objects and scenes are judged apart and share the page.
/// </summary>
public sealed class SmartSearchRelativeFloorTests
{
    private const string Object = "object", Scene = "scene";
    private static readonly ScoreBand Band = new(0.137, 0.153);
    private static readonly DateTimeOffset At = new(2026, 11, 18, 7, 0, 0, TimeSpan.Zero);
    private const double Plausible = 0.095;

    private static RankedOwner Owner(string id, double score, string kind = Object) => new(kind, id, "gate", (float)score, At);

    private static RankedOwner[] Ranked(params double[] scores) =>
        [.. scores.OrderDescending().Select((score, n) => Owner($"o{n:000}", score))];

    /// <summary>A crowd of scores around 0.05 (half within 0.01 of it), so its floor is about 0.05 + 1.5 × 0.0148.</summary>
    private static float[] Crowd(int count = 200) =>
        [.. Enumerable.Range(0, count).Select(n => 0.03f + (0.04f * n / (count - 1)))];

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
        Assert.Equal(0, ScoreSpread.Of([]).Count);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(101)]
    [InlineData(1000)]
    public void The_median_found_by_selection_is_the_sorted_one(int count)
    {
        var random = new Random(count);
        float[] scores = [.. Enumerable.Range(0, count).Select(_ => (float)Math.Round(random.NextDouble(), 2))];
        float[] sorted = [.. scores.Order()];
        double median = count % 2 == 1 ? sorted[count / 2] : (sorted[(count / 2) - 1] + (double)sorted[count / 2]) / 2;

        Assert.Equal(median, ScoreSpread.Of(scores).Median, 6);
    }

    [Fact]
    public void What_stands_out_of_its_querys_scores_is_kept_though_it_is_below_good()
    {
        ScoreSpread spread = ScoreSpread.Of(Crowd());
        RankedOwner[] ranked = Ranked(0.130, 0.120, 0.110, 0.100, 0.098, 0.097, 0.06, 0.05);

        IReadOnlyList<RankedOwner> kept = RelativeFloor.Keep(ranked, spread, Band, Plausible);

        Assert.Equal([0.130f, 0.120f, 0.110f, 0.100f, 0.098f, 0.097f], kept.Select(owner => owner.Score));
    }

    [Fact]
    public void Below_the_relative_floor_only_the_best_few_plausible_stay()
    {
        // A wide crowd: its floor is above every candidate, so the best few are all that is answered.
        float[] wide = [.. Enumerable.Range(0, 200).Select(n => n * 0.001f)];
        RankedOwner[] ranked = Ranked(0.13, 0.12, 0.11, 0.105, 0.10);

        IReadOnlyList<RankedOwner> kept = RelativeFloor.Keep(ranked, ScoreSpread.Of(wide), Band, Plausible);

        Assert.Equal(RelativeFloor.BestFew, kept.Count);
        Assert.Equal(0.13f, kept[0].Score);
    }

    [Fact]
    public void What_is_good_is_always_kept_even_inside_the_crowd()
    {
        float[] high = [.. Enumerable.Range(0, 200).Select(n => 0.14f + (n * 0.001f))];
        RankedOwner[] ranked = Ranked(0.16, 0.15, 0.145, 0.14, 0.138);

        Assert.Equal(5, RelativeFloor.Keep(ranked, ScoreSpread.Of(high), Band, Plausible).Count);
    }

    [Fact]
    public void Nothing_below_plausible_is_answered_however_far_it_stands_out()
    {
        // The query of a thing the cameras never saw: its best stands far out of a tight crowd, and is still a poor match.
        float[] tight = [.. Enumerable.Range(0, 200).Select(n => 0.02f + (n * 0.00001f))];

        Assert.Empty(RelativeFloor.Keep(Ranked(0.09, 0.08, 0.07), ScoreSpread.Of(tight), Band, Plausible));
    }

    [Fact]
    public void A_flat_distribution_does_not_make_every_hair_above_it_a_match()
    {
        float[] flat = [.. Enumerable.Repeat(0.10f, 200)];
        RankedOwner[] ranked = [.. Enumerable.Range(0, 10).Select(n => Owner($"o{n}", 0.1001 - (n * 0.00001)))];

        // The deviation is 0; the least deviation keeps the floor above the crowd, so the best few answer.
        Assert.Equal(RelativeFloor.BestFew, RelativeFloor.Keep(ranked, ScoreSpread.Of(flat), Band, Plausible).Count);
    }

    [Fact]
    public void A_small_scope_has_no_distribution_to_stand_out_of_so_plausible_is_enough()
    {
        float[] few = [0.13f, 0.12f, 0.11f, 0.10f, 0.05f];
        RankedOwner[] ranked = Ranked(0.13, 0.12, 0.11, 0.10, 0.05);

        Assert.Equal(4, RelativeFloor.Keep(ranked, ScoreSpread.Of(few), Band, Plausible).Count);
    }

    [Fact]
    public void An_empty_scope_answers_nothing()
    {
        Assert.Empty(RelativeFloor.Keep([], ScoreSpread.Of([]), Band, Plausible));
    }

    [Fact]
    public void The_plausible_score_is_the_models_own_below_its_lowest_good()
    {
        ScoreBands siglip = ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.137, "strong": 0.153 }, "ru": { "good": 0.114, "strong": 0.133 } }"""))!;
        ScoreBands other = ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.285, "strong": 0.296 } }"""))!;

        Assert.Equal(0.095, RelativeFloor.Plausible(siglip), 6);
        Assert.Equal(0.2375, RelativeFloor.Plausible(other), 6);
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
    public void Surer_words_come_first_and_within_a_word_the_kinds_take_turns()
    {
        RankedOwner[] objects = [Owner("o1", 0.16), Owner("o2", 0.13), Owner("o3", 0.12), Owner("o4", 0.11), Owner("o5", 0.10)];
        RankedOwner[] scenes = [Owner("s1", 0.14, Scene), Owner("s2", 0.125, Scene)];

        IReadOnlyList<WordedOwner> merged = RelativeFloor.Merge([objects, scenes], Band);

        Assert.Equal(["o1", "s1", "o2", "s2", "o3", "o4", "o5"], merged.Select(one => one.Owner.OwnerId));
        Assert.Equal([StrengthWords.Strong, StrengthWords.Good], merged.Take(2).Select(one => one.Word));
        Assert.All(merged.Skip(2), one => Assert.Equal(StrengthWords.Possible, one.Word));
    }

    [Fact]
    public void The_kind_with_the_higher_score_opens_a_word()
    {
        RankedOwner[] objects = [Owner("o1", 0.11), Owner("o2", 0.10)];
        RankedOwner[] scenes = [Owner("s1", 0.12, Scene), Owner("s2", 0.105, Scene)];

        Assert.Equal(["s1", "o1", "s2", "o2"], RelativeFloor.Merge([objects, scenes], Band).Select(one => one.Owner.OwnerId));
    }

    [Fact]
    public void The_scoped_ranking_keeps_each_kinds_top_and_sees_every_owner_by_its_best_row()
    {
        var ranking = new ScopedRanking(2, (kind, id) => id != "barred");
        ranking.Offer(Object, "a", "gate", 0.1f, 1);
        ranking.Offer(Object, "a", "gate", 0.5f, 2);
        ranking.Offer(Object, "b", "gate", 0.4f, 1);
        ranking.Offer(Object, "c", "gate", 0.3f, 1);
        ranking.Offer(Object, "barred", "gate", 0.9f, 1);
        ranking.Offer(Scene, "s", "gate", 0.2f, 1);

        Assert.Equal(["a", "b"], ranking.Top(Object).Select(owner => owner.OwnerId));
        Assert.Equal(["s"], ranking.Top(Scene).Select(owner => owner.OwnerId));
        // The spread is of everything in scope: an owner the other conditions bar is still part of what the query scored.
        Assert.Equal(4, ranking.Spread(Object).Count);
        Assert.Equal(0.45, ranking.Spread(Object).Median, 5);
        Assert.Equal(0, ranking.Spread("other").Count);
    }
}
