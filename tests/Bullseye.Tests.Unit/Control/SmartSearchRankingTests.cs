using System.Text.Json.Nodes;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// 1g Task 8 (D3, D13 amended): an owner scores by its best row, never an average; the words come from the model's measured bands for
/// the query's language, read from its script.
/// </summary>
public sealed class SmartSearchRankingTests
{
    // The shape of a models.json entry's bands (PR 309): per language, good and strong.
    private static readonly ScoreBands Siglip = ScoreBands.Parse(JsonNode.Parse("""
        { "en": { "good": 0.137, "strong": 0.153 }, "ru": { "good": 0.114, "strong": 0.133 } }
        """))!;

    private static readonly ScoreBands EnglishOnly = ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.285, "strong": 0.296 } }"""))!;

    [Fact]
    public void Words_follow_the_models_bands()
    {
        Assert.Equal(StrengthWords.Strong, StrengthWords.Of(0.16, Siglip.For("a man in a red jacket")));
        Assert.Equal(StrengthWords.Good, StrengthWords.Of(0.14, Siglip.For("a man in a red jacket")));
        Assert.Null(StrengthWords.Of(0.12, Siglip.For("a man in a red jacket")));

        // The same score reads stronger for a Russian query: its band is lower.
        Assert.Equal(StrengthWords.Good, StrengthWords.Of(0.12, Siglip.For("мужчина в красной куртке")));
        Assert.Equal(StrengthWords.Strong, StrengthWords.Of(0.135, Siglip.For("мужчина в красной куртке")));
        Assert.Null(StrengthWords.Of(0.11, Siglip.For("мужчина в красной куртке")));

        // A model with bands for English only: a Russian query takes the lower band there is.
        Assert.Equal(StrengthWords.Good, StrengthWords.Of(0.29, EnglishOnly.For("красная машина")));
    }

    [Theory]
    [InlineData("a red car", QueryLanguage.English)]
    [InlineData("красная машина 2", QueryLanguage.Russian)]
    [InlineData("красная car", QueryLanguage.Russian)]
    [InlineData("красная BMW", QueryLanguage.Russian)]
    [InlineData("赤い car", QueryLanguage.English)]
    [InlineData("Ünal's café", QueryLanguage.English)]
    [InlineData("1234 !?", null)]
    [InlineData("赤い車", null)]
    public void A_querys_language_is_read_from_its_letters(string text, string? language)
    {
        Assert.Equal(language, QueryLanguage.Of(text));
    }

    [Fact]
    public void Mixed_or_unknown_text_takes_the_lower_band()
    {
        Assert.Equal(new ScoreBand(0.114, 0.133), Siglip.For("12:00"));
        Assert.Equal(new ScoreBand(0.114, 0.133), Siglip.For("赤い車"));
        Assert.Equal(new ScoreBand(0.137, 0.153), Siglip.For("red car"));
    }

    [Fact]
    public void A_model_without_bands_has_no_words()
    {
        Assert.Null(ScoreBands.Parse(null));
        Assert.Null(ScoreBands.Parse(JsonNode.Parse("{}")));
        Assert.Null(ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.3 } }""")));
    }

    [Fact]
    public void Bands_whose_good_is_above_their_strong_are_refused()
    {
        Assert.Null(ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.2, "strong": 0.1 } }""")));
        Assert.NotNull(ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.2, "strong": 0.2 } }""")));
    }

    [Fact]
    public void An_owner_scores_by_its_best_row_never_an_average()
    {
        var ranking = new VectorRanking(10);
        // Three crops of one person: one shows the red top, two do not. An average would rank it under the steady one.
        ranking.Offer("object", "p1", "gate", 0.05f, 1_000);
        ranking.Offer("object", "p1", "gate", 0.31f, 2_000);
        ranking.Offer("object", "p1", "gate", 0.04f, 3_000);
        ranking.Offer("object", "p2", "gate", 0.20f, 1_500);
        ranking.Offer("object", "p2", "gate", 0.20f, 2_500);

        IReadOnlyList<RankedOwner> top = ranking.Top(10);

        Assert.Equal(["p1", "p2"], top.Select(owner => owner.OwnerId));
        Assert.Equal(0.31f, top[0].Score);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(2_000), top[0].At);
    }

    [Fact]
    public void Top_k_counts_owners_not_rows_and_ties_are_ordered_by_owner()
    {
        var ranking = new VectorRanking(3);
        for (int crop = 0; crop < 12; crop++)
        {
            ranking.Offer("object", "busy", "gate", 0.5f - (crop * 0.001f), crop);
        }

        ranking.Offer("object", "b", "gate", 0.3f, 0);
        ranking.Offer("object", "a", "gate", 0.3f, 0);
        ranking.Offer("scene", "a", "gate", 0.3f, 0);

        IReadOnlyList<RankedOwner> top = ranking.Top(3);

        Assert.Equal([("object", "busy"), ("object", "a"), ("object", "b")], top.Select(owner => (owner.OwnerKind, owner.OwnerId)));
    }

    [Fact]
    public void Only_the_owners_asked_for_are_ranked()
    {
        var ranking = new VectorRanking(1, (kind, id) => id == "b");
        ranking.Offer("object", "a", "gate", 0.9f, 0);
        ranking.Offer("object", "b", "gate", 0.1f, 0);

        Assert.Equal(["b"], ranking.Top().Select(owner => owner.OwnerId));
    }

    [Fact]
    public void Of_an_owners_rows_that_score_the_same_the_earliest_names_it()
    {
        var ranking = new VectorRanking(5);
        ranking.Offer("object", "p", "gate", 0.3f, 5_000);
        ranking.Offer("object", "p", "gate", 0.3f, 2_000);
        ranking.Offer("object", "p", "gate", 0.3f, 9_000);

        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(2_000), Assert.Single(ranking.Top()).At);
    }

    [Fact]
    public void Only_the_best_owners_are_held_and_one_pushed_out_comes_back_with_its_best()
    {
        var ranking = new VectorRanking(2);
        ranking.Offer("object", "a", "gate", 0.1f, 0);
        ranking.Offer("object", "b", "gate", 0.5f, 0);
        ranking.Offer("object", "c", "gate", 0.6f, 0);
        // a was pushed out; its later crop scores above every owner held.
        ranking.Offer("object", "a", "gate", 0.9f, 7);
        ranking.Offer("object", "d", "gate", 0.2f, 0);

        IReadOnlyList<RankedOwner> top = ranking.Top();
        Assert.Equal(["a", "c"], top.Select(owner => owner.OwnerId));
        Assert.Equal(0.9f, top[0].Score);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(7), top[0].At);
    }
}
